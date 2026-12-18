using System;
using System.IO;
using System.Threading;

namespace BarracudaXControl
{
    internal sealed class BatteryMonitorService : IDisposable
    {
        private const int RefreshIntervalMilliseconds = 30000;
        private const int ManualRefreshThrottleMilliseconds = 5000;
        private const int FailuresBeforeUnavailable = 3;

        private readonly object stateLock = new object();
        private readonly ChargingStatusMonitor chargingMonitor = new ChargingStatusMonitor();
        private readonly BatterySampleSmoother smoother = new BatterySampleSmoother();
        private readonly Func<HeadsetLinkSnapshot> readConnection;
        private readonly BatteryReader readBattery;
        private MeterState state = new MeterState();
        private ushort lastProductId;
        private readonly SampleLog samples;
        private Timer refreshTimer;
        private DateTime lastManualRefreshUtc = DateTime.MinValue;
        private int refreshInProgress;
        private bool started;
        private bool disposed;

        public event EventHandler<MeterStateChangedEventArgs> StateChanged;

        /// <summary>默认构造使用真实硬件；测试通过另一个构造函数注入内存读取器。</summary>
        public BatteryMonitorService()
        {
            samples = new SampleLog(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BarracudaMeter", "PID0536"));
            readConnection = HeadsetConnectionProbe.Read;
            readBattery = chargingMonitor.TryReadBattery;
        }

        /// <summary>只替换硬件边界，不替换刷新、状态更新、锁和事件，验证真实生产流程。</summary>
        internal BatteryMonitorService(Func<HeadsetLinkSnapshot> connectionReader, BatteryReader batteryReader)
        {
            samples = new SampleLog(null);
            readConnection = connectionReader;
            readBattery = batteryReader;
        }

        internal delegate bool BatteryReader(ushort productId, out int percent, out byte[] avneraFrame);

        internal bool HasSamples { get { lock (stateLock) return samples.HasSamples; } }
        internal bool LogWriteFailed { get { lock (stateLock) return samples.WriteFailed; } }

        internal void SaveSamples(string path)
        {
            lock (stateLock) samples.Save(path);
        }

        internal string ExportSamples()
        {
            using (var writer = new StringWriter())
            {
                lock (stateLock) samples.Export(writer);
                return writer.ToString();
            }
        }

        /// <summary>音频轮询也暂停同一监听器，防止它抢走原生连接查询响应。</summary>
        internal HeadsetLinkSnapshot ReadConnectionStatus()
        {
            return chargingMonitor.RunExclusiveQuery(readConnection);
        }

        public MeterState CurrentState
        {
            get
            {
                lock (stateLock)
                {
                    return state.Clone();
                }
            }
        }

        public void Start()
        {
            if (started)
            {
                return;
            }

            started = true;
            chargingMonitor.StatusChanged += OnChargingStatusChanged;
            chargingMonitor.Start();
            refreshTimer = new Timer(
                delegate { RequestRefresh(false); },
                null,
                0,
                RefreshIntervalMilliseconds);
        }

        public bool RequestRefresh(bool manual)
        {
            if (disposed)
            {
                return false;
            }

            if (manual)
            {
                lock (stateLock)
                {
                    if ((DateTime.UtcNow - lastManualRefreshUtc).TotalMilliseconds <
                        ManualRefreshThrottleMilliseconds)
                    {
                        return false;
                    }
                    lastManualRefreshUtc = DateTime.UtcNow;
                }
            }

            if (Interlocked.CompareExchange(ref refreshInProgress, 1, 0) != 0)
            {
                return false;
            }

            lock (stateLock)
            {
                state.IsRefreshing = true;
            }
            PublishState();
            ThreadPool.QueueUserWorkItem(RefreshWorker);
            return true;
        }

        private void RefreshWorker(object ignored)
        {
            try
            {
                // 从 DLL 初始化、连接确认到真实 SOC 查询必须作为一个不可穿插的事务。
                // HeadsetConnectionProbe.Read 内部会重入同一把 Monitor 锁，这是 C# 支持的；
                // 音频轮询线程则会等待整个电量事务结束后再读取连接状态。
                chargingMonitor.RunExclusiveQuery(delegate
                {
                    HeadsetLinkSnapshot link = readConnection();
                    bool avnera = link.ReceiverProductId == AvneraProtocol.ProductId;
                    // 更换接收器后，上一台设备的平滑样本和状态不能出现在新设备上。
                    if (lastProductId != link.ReceiverProductId)
                    {
                        smoother.Reset();
                        chargingMonitor.ResetObservedStatus();
                        lock (stateLock)
                        {
                            state = new MeterState { IsRefreshing = true, IsAvnera = avnera };
                            if (lastProductId == AvneraProtocol.ProductId && samples.HasSamples)
                            {
                                samples.Add(DateTime.Now, "END_OF_SESSION");
                            }
                        }
                        lastProductId = link.ReceiverProductId;
                    }
                    if (!link.ReceiverConnected ||
                        (link.ConnectionStatusKnown && !link.HeadsetConnected))
                    {
                        smoother.Reset();
                        chargingMonitor.ResetObservedStatus();
                        lock (stateLock)
                        {
                            state.ReceiverConnected = link.ReceiverConnected;
                            state.HeadsetConnected = false;
                            state.Avnera80SinceUtc = null;
                            state.AvneraSettling = false;
                            state.SawCharging = false;
                            state.BatteryAvailable = false;
                            state.Millivolts = 0;
                            state.LastSuccessfulUpdate = default(DateTime);
                            state.RawBatteryPercent = -1;
                            state.DisplayBatteryPercent = -1;
                            state.ChargingStatus = ChargingStatus.Unknown;
                            state.ConsecutiveFailures = 0;
                        }
                        return false;
                    }

                    int rawPercent;
                    // 连接未知仍允许尝试 SOC。有效电量可以证明通信成功；
                    // 已明确离线则不查 SOC，避免设备缓存的旧电量造成假在线。
                    byte[] frame;
                    bool batteryRead = readBattery(link.ReceiverProductId, out rawPercent, out frame);
                    int mv = 0;
                    if (avnera)
                        batteryRead = batteryRead && AvneraProtocol.TryBattery(frame, out rawPercent, out mv);
                    batteryRead = batteryRead && rawPercent >= 0 && rawPercent <= 100;
                    if (!batteryRead && !link.HeadsetConnected)
                    {
                        smoother.Reset();
                        chargingMonitor.ResetObservedStatus();
                    }
                    lock (stateLock)
                    {
                        state.ReceiverConnected = true;
                        if (!avnera)
                        {
                            state.ChargingStatus = chargingMonitor.CurrentStatus;
                        }
                        if (!batteryRead && !link.HeadsetConnected) state.SawCharging = false;
                        else if (!avnera && state.ChargingStatus == ChargingStatus.Charging) state.SawCharging = true;
                        state.Millivolts = mv;
                        if (avnera)
                        {
                            string entry = batteryRead
                                ? mv + " | " + rawPercent + " | " + BitConverter.ToString(frame, 0, 15)
                                : (frame != null && frame.Length >= 16 && !AvneraProtocol.IsIdleReply(frame)
                                    ? "UNEXPECTED_FRAME | " + BitConverter.ToString(frame, 0, 16)
                                    : "NO_VALID_FRAME");
                            samples.Add(DateTime.Now, entry);
                        }

                        if (batteryRead)
                        {
                            // 真实 SOC 响应只能来自已连接且可通信的耳机，因此它同时
                            // 是原生 HID 方案下最可靠的耳机在线确认。
                            state.HeadsetConnected = true;
                            state.RawBatteryPercent = rawPercent;
                            if (avnera) AvneraProtocol.ApplyReading(state, frame, DateTime.UtcNow);
                            else
                            {
                                state.DisplayBatteryPercent = smoother.AddSample(rawPercent);
                                state.BatteryAvailable = true;
                            }
                            state.ConsecutiveFailures = 0;
                            state.LastSuccessfulUpdate = DateTime.Now;
                        }
                        else
                        {
                            // 连接探测已经确认接收器和耳机在线；SOC 查询失败只代表
                            // 当前电量不可用，不能把已在线的耳机误报成断开。
                            // 0536 与其他型号同样容忍偶发丢帧，避免充电期间偶发 1 次空闲帧永久抹掉充电前档位。
                            state.HeadsetConnected = link.HeadsetConnected;
                            state.ConsecutiveFailures++;
                            if (!link.HeadsetConnected ||
                                state.ConsecutiveFailures >= FailuresBeforeUnavailable)
                            {
                                state.Avnera80SinceUtc = null;
                                state.AvneraSettling = false;
                                state.BatteryAvailable = false;
                                state.RawBatteryPercent = -1;
                                state.DisplayBatteryPercent = -1;
                                if (avnera) state.ChargingStatus = ChargingStatus.Unknown;
                            }
                        }
                    }
                    return batteryRead;
                });
            }
            catch (Exception)
            {
                // 第三方 HID 库或设备热插拔可能在任意一步抛出异常。
                // 刷新线程不能把未处理异常带出 ThreadPool；把本轮读数标记为失败，
                // 连续失败达到阈值后由现有逻辑显示 --%，下一轮仍可自动恢复。
                lock (stateLock)
                {
                    state.ConsecutiveFailures++;
                    if (state.ConsecutiveFailures >= FailuresBeforeUnavailable)
                    {
                        state.Millivolts = 0;
                        state.Avnera80SinceUtc = null;
                        state.AvneraSettling = false;
                        state.BatteryAvailable = false;
                        state.RawBatteryPercent = -1;
                        state.DisplayBatteryPercent = -1;
                        state.ChargingStatus = ChargingStatus.Unknown;
                    }
                }
            }
            finally
            {
                lock (stateLock)
                {
                    state.IsRefreshing = false;
                }
                Interlocked.Exchange(ref refreshInProgress, 0);
                PublishState();
            }
        }

        private void OnChargingStatusChanged(
            object sender,
            ChargingStatusChangedEventArgs eventArgs)
        {
            lock (stateLock)
            {
                if (state.IsAvnera) return; // PA 输入帧不能给 0536 决定充电状态。
                if (!state.HeadsetConnected && eventArgs.Status != ChargingStatus.Unknown)
                {
                    state.ReceiverConnected = true;
                    state.HeadsetConnected = true;
                }
                state.ChargingStatus = eventArgs.Status;
                if (eventArgs.Status == ChargingStatus.Charging) state.SawCharging = true;
            }
            PublishState();
        }

        private void PublishState()
        {
            EventHandler<MeterStateChangedEventArgs> handler = StateChanged;
            if (handler != null)
            {
                handler(this, new MeterStateChangedEventArgs(CurrentState));
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;

            if (refreshTimer != null)
            {
                refreshTimer.Dispose();
                refreshTimer = null;
            }

            // 设备读取在 ThreadPool 上执行。先等待当前一轮结束，再释放协议对象，
            // 避免后台线程在 Dispose 后继续访问 HID 或第三方 DLL。
            DateTime deadline = DateTime.UtcNow.AddSeconds(2);
            while (Interlocked.CompareExchange(ref refreshInProgress, 0, 0) != 0 &&
                   DateTime.UtcNow < deadline)
            {
                Thread.Sleep(10);
            }
            chargingMonitor.StatusChanged -= OnChargingStatusChanged;
            chargingMonitor.Dispose();
        }
    }
}
