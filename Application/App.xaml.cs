using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using Microsoft.Win32;

namespace BarracudaXControl
{
    /// <summary>
    /// Barracuda Meter 的后台应用入口。
    /// 应用没有传统主窗口，生命周期由托盘图标和显式“退出”菜单管理。
    /// </summary>
    public partial class App : System.Windows.Application
    {
        private static Mutex singleInstanceMutex;
        private static EventWaitHandle activationEvent;
        private Thread activationThread;
        private HwndSource trayMessageSource;
        private uint taskbarCreatedMessage;
        private volatile bool shuttingDown;
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private BatteryMonitorService monitor;
        private MeterSettings settings;
        private StatusFlyout flyout;
        private MeterState lastState = new MeterState();
        private NotificationTracker notificationTracker = new NotificationTracker();
        private ToolStripMenuItem connectionItem;
        private ToolStripMenuItem batteryItem;
        private ToolStripMenuItem chargingItem;
        private ToolStripMenuItem exportSamplesItem;
        private ToolStripMenuItem updateItem;
        private ToolStripMenuItem lowBatteryItem;
        private ToolStripMenuItem autoAudioSwitchItem;
        private readonly AutomaticAudioSwitcher automaticAudioSwitcher =
            new AutomaticAudioSwitcher();
        private System.Windows.Threading.DispatcherTimer audioSwitchTimer;
        private bool audioSwitchPollInProgress;
        private string lastAudioSwitchError = string.Empty;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            string offlineTestPath = FindOutputArgument(e.Args, "--self-test-output=");
            if (!string.IsNullOrEmpty(offlineTestPath))
            {
                SelfTests.RunOffline(offlineTestPath);
                Shutdown();
                return;
            }

            string deviceTestPath = FindOutputArgument(e.Args, "--device-test-output=");
            if (!string.IsNullOrEmpty(deviceTestPath))
            {
                SelfTests.RunDevice(deviceTestPath);
                Shutdown();
                return;
            }

            string protocolTestPath = FindOutputArgument(
                e.Args,
                "--protocol-test-output=");
            if (!string.IsNullOrEmpty(protocolTestPath))
            {
                SelfTests.RunProtocolDiagnostics(protocolTestPath);
                Shutdown();
                return;
            }

            string audioDeviceTestPath = FindOutputArgument(
                e.Args,
                "--audio-device-test-output=");
            if (!string.IsNullOrEmpty(audioDeviceTestPath))
            {
                SelfTests.RunAudioDeviceReadOnly(audioDeviceTestPath);
                Shutdown();
                return;
            }

            string uiTestPath = FindOutputArgument(e.Args, "--ui-test-output=");
            if (!string.IsNullOrEmpty(uiTestPath))
            {
                BatteryMonitorService testMonitor = null;
                StatusFlyout testFlyout = null;
                try
                {
                    bool? light = Array.IndexOf(e.Args, "--light") >= 0 ? true :
                        Array.IndexOf(e.Args, "--dark") >= 0 ? (bool?)false : null;
                    ThemeHelper.Apply(Resources, light);
                    testMonitor = new BatteryMonitorService();
                    testFlyout = new StatusFlyout(testMonitor);
                    var preview = new MeterState
                        {
                            ReceiverConnected = true,
                            HeadsetConnected = true,
                            BatteryAvailable = true,
                            RawBatteryPercent = 88,
                            DisplayBatteryPercent = 88,
                            ChargingStatus = ChargingStatus.Charging,
                            LastSuccessfulUpdate = DateTime.Now
                        };
                    // 仅离线 UI 渲染可选用 0536 的实测样本，不会进入正常设备刷新路径。
                    if (Array.IndexOf(e.Args, "--avnera-preview") >= 0)
                    {
                        preview.IsAvnera = true;
                        preview.RawBatteryPercent = preview.DisplayBatteryPercent = 50;
                        preview.Millivolts = 3656;
                        preview.ChargingStatus = ChargingStatus.NotCharging;
                        if (Array.IndexOf(e.Args, "--plug-preview") >= 0)
                        {
                            preview.ChargingStatus = ChargingStatus.Charging;
                            preview.RawBatteryPercent = 80;
                            if (Array.IndexOf(e.Args, "--cold-preview") >= 0)
                            {
                                preview.BatteryAvailable = false;
                                preview.DisplayBatteryPercent = -1;
                            }
                        }
                    }
                    if (Array.IndexOf(e.Args, "--offline-preview") >= 0) preview = new MeterState();
                    if (Array.IndexOf(e.Args, "--waiting-preview") >= 0) preview = new MeterState { ReceiverConnected = true };
                    if (Array.IndexOf(e.Args, "--missing-preview") >= 0)
                        preview = new MeterState { ReceiverConnected = true, HeadsetConnected = true };
                    if (Array.IndexOf(e.Args, "--normal-preview") >= 0)
                        preview.ChargingStatus = ChargingStatus.NotCharging;
                    if (Array.IndexOf(e.Args, "--full-preview") >= 0)
                    {
                        preview.SawCharging = true;
                        preview.RawBatteryPercent = preview.DisplayBatteryPercent = 100;
                        preview.ChargingStatus = ChargingStatus.NotCharging;
                    }
                    if (Array.IndexOf(e.Args, "--low-preview") >= 0)
                    {
                        preview.RawBatteryPercent = preview.DisplayBatteryPercent = 15;
                        preview.ChargingStatus = ChargingStatus.NotCharging;
                    }
                    testFlyout.RenderTestImage(uiTestPath, preview);
                    if (Array.IndexOf(e.Args, "--settings-preview") >= 0)
                        SelfTests.TestPreferences(uiTestPath, testFlyout, preview);
                    // 输出一个确定的标记，便于无控制台的 WinExe 被脚本验证。
                    File.WriteAllText(
                        uiTestPath + ".result",
                        "UI_TEST=PASS",
                        Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    // UI 渲染失败时也必须落盘，否则调用方只能看到“没有截图”，
                    // 无法区分参数错误、WPF 环境问题和真正的控件回归。
                    try
                    {
                        File.WriteAllText(
                            uiTestPath + ".result",
                            "UI_TEST=FAIL\r\n" + ex,
                            Encoding.UTF8);
                    }
                    catch
                    {
                    }
                }
                finally
                {
                    if (testFlyout != null)
                    {
                        testFlyout.Close();
                    }
                    if (testMonitor != null)
                    {
                        testMonitor.Dispose();
                    }
                }
                Shutdown();
                return;
            }

            const string mutexName = "Personal.BarracudaMeter.SingleInstance";
            bool createdNew;
            singleInstanceMutex = new Mutex(true, mutexName, out createdNew);
            if (!createdNew)
            {
                // 第二个进程只打开了现有互斥体，并没有取得所有权。这里只关闭自己的
                // 句柄，让 OnExit 不再调用 ReleaseMutex，否则正常重复启动也会崩溃。
                singleInstanceMutex.Dispose();
                singleInstanceMutex = null;
                if (Array.IndexOf(e.Args, LoginStartup.Argument) >= 0)
                {
                    Shutdown();
                    return;
                }
                try
                {
                    using (EventWaitHandle existing = EventWaitHandle.OpenExisting(
                        "Personal.BarracudaMeter.ShowFlyout"))
                    {
                        existing.Set();
                    }
                }
                catch
                {
                }
                Shutdown();
                return;
            }

            activationEvent = new EventWaitHandle(
                false,
                EventResetMode.AutoReset,
                "Personal.BarracudaMeter.ShowFlyout");

            // Windows 10/11 的按显示器 DPI 缩放需要在创建任何窗口前设置。
            NativeMethods.SetProcessDpiAwarenessContext(new IntPtr(-4));
            ThemeHelper.Apply(Resources);
            settings = MeterSettings.Load();
            monitor = new BatteryMonitorService();
            flyout = new StatusFlyout(monitor);
            flyout.Options.ChangePreferences = ChangePreferences;
            BuildTrayMenu();
            // NotifyIcon 必须先拿到有效图标，再注册到通知区域。若先设置 Visible，
            // 某些 Windows 任务栏版本会忽略这次注册，但进程仍会正常留在后台。
            trayIcon = new NotifyIcon
            {
                Text = "梭鱼 X 电量助手",
                Icon = TrayIconRenderer.Create(lastState),
                ContextMenuStrip = trayMenu
            };
            trayIcon.MouseClick += TrayIcon_MouseClick;
            trayIcon.Visible = true;

            CreateTrayMessageWindow();

            // 等 WPF 消息循环进入空闲状态后重新提交一次图标。这样可以处理 Explorer
            // 尚未准备好通知区域时应用已经启动的情况，且不会创建普通任务栏窗口。
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(EnsureTrayIconRegistered));
            SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
            monitor.StateChanged += Monitor_StateChanged;
            monitor.Start();
            ScheduleUpdateCheck();

            // 电量保持 30 秒刷新；音频切换只额外读取轻量连接状态，2.5 秒响应耳机开关机。
            // DispatcherTimer 的 Tick 在 WPF UI 线程执行，真正的 USB 查询会转到后台任务，
            // 因此官方 DLL 的等待时间不会卡住托盘菜单和浮窗动画。
            audioSwitchTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(2500)
            };
            audioSwitchTimer.Tick += AudioSwitchTimer_Tick;
            audioSwitchTimer.Start();
            Dispatcher.BeginInvoke(new Action(PollAudioSwitchAsync));
            ApplyMenuTheme();
            activationThread = new Thread(ActivationLoop)
            {
                IsBackground = true,
                Name = "BarracudaMeter-Activation"
            };
            activationThread.Start();
        }

        private void CreateTrayMessageWindow()
        {
            taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");
            var parameters = new HwndSourceParameters("BarracudaMeterTrayHost")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ExtendedWindowStyle = NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate
            };
            trayMessageSource = new HwndSource(parameters);
            trayMessageSource.AddHook(TrayMessageWindowProc);
        }

        private IntPtr TrayMessageWindowProc(
            IntPtr hwnd,
            int message,
            IntPtr wParam,
            IntPtr lParam,
            ref bool handled)
        {
            if ((uint)message == taskbarCreatedMessage)
            {
                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                    new Action(EnsureTrayIconRegistered));
            }
            return IntPtr.Zero;
        }

        private void EnsureTrayIconRegistered()
        {
            if (trayIcon == null || shuttingDown)
            {
                return;
            }

            trayIcon.Visible = false;
            trayIcon.Visible = true;
        }

        /// <summary>
        /// 第二次启动只发送一个本机命名事件；已有实例收到后在UI线程显示浮窗。
        /// 这样既保持单实例，也不会让用户误以为第二次双击没有反应。
        /// </summary>
        private void ActivationLoop()
        {
            while (!shuttingDown && activationEvent != null)
            {
                if (!activationEvent.WaitOne(500))
                {
                    continue;
                }
                if (shuttingDown)
                {
                    return;
                }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (flyout != null)
                    {
                        flyout.Present(lastState, Cursor.Position);
                    }
                }));
            }
        }

        private static string FindOutputArgument(string[] arguments, string prefix)
        {
            foreach (string argument in arguments)
            {
                if (argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return argument.Substring(prefix.Length).Trim('"');
                }
            }
            return null;
        }

        private void BuildTrayMenu()
        {
            trayMenu = new ContextMenuStrip();
            connectionItem = new ToolStripMenuItem("梭鱼 X · 未连接") { Enabled = false };
            batteryItem = new ToolStripMenuItem("电量：--%") { Enabled = false };
            chargingItem = new ToolStripMenuItem("状态未知") { Enabled = false };
            // 允许未连接设备时导出历史记录。
            exportSamplesItem = new ToolStripMenuItem("导出 0536 读数…") { Available = false };
            exportSamplesItem.Click += delegate
            {
                using (var dialog = new System.Windows.Forms.SaveFileDialog())
                {
                    dialog.FileName = "PID0536-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt";
                    dialog.Filter = "文本文件 (*.txt)|*.txt";
                    if (dialog.ShowDialog() != DialogResult.OK) return;
                    try { monitor.SaveSamples(dialog.FileName); }
                    catch (Exception ex)
                    {
                        System.Windows.Forms.MessageBox.Show("保存失败，请换个目录重试。\n" + ex.Message, "梭鱼 X");
                    }
                }
            };
            ToolStripMenuItem refreshItem = new ToolStripMenuItem("立即刷新");
            refreshItem.Click += delegate { monitor.RequestRefresh(true); };
            lowBatteryItem = new ToolStripMenuItem("低电量通知");
            lowBatteryItem.Click += delegate { ChangePreferences(!settings.LowBatteryNotificationsEnabled, settings.AutoSwitchAudioDevice, settings.AutoCheckUpdates); };
            autoAudioSwitchItem = new ToolStripMenuItem("自动切换音频");
            autoAudioSwitchItem.Click += delegate { ChangePreferences(settings.LowBatteryNotificationsEnabled, !settings.AutoSwitchAudioDevice, settings.AutoCheckUpdates); };
            SyncPreferences();
            var settingsItem = new ToolStripMenuItem("设置…");
            settingsItem.Click += delegate
            {
                var point = Cursor.Position;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (!shuttingDown) flyout.Present(lastState, point, true);
                }));
            };
            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { Shutdown(); };
            trayMenu.Items.Add(connectionItem);
            trayMenu.Items.Add(batteryItem);
            trayMenu.Items.Add(chargingItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(refreshItem);
            trayMenu.Items.Add(exportSamplesItem);
            trayMenu.Items.Add(lowBatteryItem);
            trayMenu.Items.Add(autoAudioSwitchItem);
            trayMenu.Items.Add(settingsItem);
            updateItem = new ToolStripMenuItem("检查更新…");
            updateItem.Click += async delegate { await CheckUpdatesAsync(false); };
            trayMenu.Items.Add(updateItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(exitItem);
        }

        private async void ScheduleUpdateCheck()
        {
            await Task.Delay(TimeSpan.FromSeconds(15));
            if (!shuttingDown && updateItem.Enabled &&
                ReleaseChecker.BeginAutomaticCheck(settings, DateTime.Now))
            {
                if (settings.Save()) await CheckUpdatesAsync(true);
            }
        }

        private async Task CheckUpdatesAsync(bool automatic)
        {
            if (shuttingDown || !updateItem.Enabled) return;
            updateItem.Enabled = false;
            updateItem.Text = "正在检查更新…";
            try
            {
                string latest = await Task.Run(() => ReleaseChecker.Latest());
                if (shuttingDown || updateItem.IsDisposed) return;
                if (!ReleaseChecker.ShouldPrompt(settings, latest, automatic))
                {
                    if (!automatic)
                        System.Windows.Forms.MessageBox.Show("当前版本  v" + ReleaseChecker.Current +
                            "\n最新正式版  v" + latest + "\n\n暂无更新的正式版。", "梭鱼 X · 检查更新");
                    return;
                }
                DialogResult choice = ShowReleasePrompt(latest);
                if (shuttingDown) return;
                if (choice == DialogResult.Ignore)
                {
                    settings.SkippedRelease = latest;
                    if (!settings.Save())
                        System.Windows.MessageBox.Show("未能保存跳过设置，下次启动时可能再次提醒。", "梭鱼 X");
                }
                else if (choice == DialogResult.OK)
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        ReleaseChecker.DownloadPage) { UseShellExecute = true }); }
                    catch (Exception)
                    {
                        System.Windows.Forms.MessageBox.Show("无法打开浏览器，请访问\n" + ReleaseChecker.DownloadPage, "梭鱼 X");
                    }
                }
            }
            catch (Exception)
            {
                if (!automatic && !shuttingDown)
                    System.Windows.Forms.MessageBox.Show("暂时无法从 GitHub 获取版本信息，请稍后再试。", "梭鱼 X · 检查更新");
            }
            finally
            {
                if (!shuttingDown && !updateItem.IsDisposed)
                {
                    updateItem.Enabled = true;
                    updateItem.Text = "检查更新…";
                }
            }
        }

        internal static DialogResult ShowReleasePrompt(string latest)
        {
            using (var form = new Form())
            using (var titleFont = new Font(System.Drawing.SystemFonts.MessageBoxFont.FontFamily, 14, System.Drawing.FontStyle.Bold))
            {
                form.Text = "梭鱼 X 电量助手";
                form.Font = System.Drawing.SystemFonts.MessageBoxFont;
                form.AutoScaleDimensions = new SizeF(96, 96);
                form.AutoScaleMode = AutoScaleMode.Dpi;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MinimizeBox = form.MaximizeBox = false;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.ClientSize = new System.Drawing.Size(390, 164);
                form.Controls.Add(new Label { Left = 20, Top = 18, Width = 350, Height = 34,
                    Font = titleFont, Text = "发现新版本  v" + latest });
                form.Controls.Add(new Label { Left = 22, Top = 58, Width = 350, Height = 48,
                    Text = "当前版本为 v" + ReleaseChecker.Current +
                        "。选择“立即下载”将打开 GitHub 下载页，程序不会自动安装。" });
                var later = new Button { Text = "稍后提醒", Left = 144, Top = 112,
                    Width = 100, Height = 34, DialogResult = DialogResult.Cancel };
                form.Controls.Add(later);
                form.CancelButton = later;
                form.Controls.Add(new Button { Text = "跳过此版本", Left = 18, Top = 112,
                    Width = 110, Height = 34, DialogResult = DialogResult.Ignore });
                form.Controls.Add(new Button { Text = "立即下载", Left = 254, Top = 112,
                    Width = 116, Height = 34, DialogResult = DialogResult.OK });
                return form.ShowDialog();
            }
        }

        private void SyncPreferences()
        {
            lowBatteryItem.Checked = !lastState.IsAvnera && settings.LowBatteryNotificationsEnabled;
            lowBatteryItem.Enabled = !lastState.IsAvnera;
            autoAudioSwitchItem.Checked = settings.AutoSwitchAudioDevice;
            flyout.Options.Sync(settings, lastState.IsAvnera);
        }

        private void ChangePreferences(bool lowBattery, bool audio, bool updates)
        {
            bool oldUpdates = settings.AutoCheckUpdates;
            settings.AutoCheckUpdates = updates;
            bool oldLow = settings.LowBatteryNotificationsEnabled;
            bool oldAudio = settings.AutoSwitchAudioDevice;
            if (lastState.IsAvnera) lowBattery = oldLow;
            settings.LowBatteryNotificationsEnabled = lowBattery;
            settings.AutoSwitchAudioDevice = audio;
            bool saved = settings.Save();
            if (!saved)
            {
                settings.AutoCheckUpdates = oldUpdates;
                settings.LowBatteryNotificationsEnabled = oldLow;
                settings.AutoSwitchAudioDevice = oldAudio;
            }
            SyncPreferences();
            if (!saved)
                System.Windows.MessageBox.Show("未能保存设置，已恢复原值。请检查文件写入权限。\n" +
                    MeterSettings.SettingsPath, "梭鱼 X 电量助手");
            else if (oldAudio != audio)
                PollAudioSwitchAsync();
        }

        private void TrayIcon_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || flyout == null)
            {
                return;
            }

            System.Drawing.Point point = Cursor.Position;
            flyout.Present(lastState, point);
        }

        private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                ThemeHelper.Apply(Resources);
                ApplyMenuTheme();
                ApplyState(lastState);
            }));
        }

        private void ApplyMenuTheme()
        {
            if (trayMenu == null)
            {
                return;
            }

            bool light = ThemeHelper.IsLightTheme();
            trayMenu.BackColor = light ? Color.FromArgb(249, 249, 249) : Color.FromArgb(43, 43, 43);
            trayMenu.ForeColor = light ? Color.FromArgb(26, 26, 26) : Color.White;
            trayMenu.Font = new Font("Segoe UI", 9.0f, System.Drawing.FontStyle.Regular);
            foreach (ToolStripItem item in trayMenu.Items)
            {
                item.BackColor = trayMenu.BackColor;
                item.ForeColor = item.Enabled ? trayMenu.ForeColor : (light ? System.Drawing.Color.FromArgb(95, 103, 95) : System.Drawing.Color.FromArgb(155, 163, 155));
            }
        }

        private void Monitor_StateChanged(object sender, MeterStateChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action<MeterState>(ApplyState), e.State);
        }

        /// <summary>
        /// 音频定时器只负责启动一次异步轮询。上一轮未完成时跳过本轮，避免 USB 查询堆积。
        /// </summary>
        private void AudioSwitchTimer_Tick(object sender, EventArgs e)
        {
            PollAudioSwitchAsync();
        }

        /// <summary>
        /// 读取真实 2.4G 连接状态，再让自动切换状态机决定接管、恢复或尊重手动选择。
        /// </summary>
        private async void PollAudioSwitchAsync()
        {
            if (shuttingDown || audioSwitchPollInProgress || settings == null)
            {
                return;
            }

            // 功能关闭且没有遗留恢复现场时完全停止查询，避免不必要地访问接收器。
            if (!settings.AutoSwitchAudioDevice &&
                !settings.AudioSwitchSessionActive &&
                !settings.AudioSwitchManualOverrideActive)
            {
                return;
            }

            audioSwitchPollInProgress = true;
            try
            {
                HeadsetLinkSnapshot link = settings.AutoSwitchAudioDevice
                    ? await Task.Run(delegate { return monitor.ReadConnectionStatus(); })
                    : new HeadsetLinkSnapshot();
                // 超时或未知状态不是断线证据，不应来回恢复/接管声音输出；
                // 退出后的异步结果也不能再次更改用户默认播放设备。
                if (shuttingDown || (settings.AutoSwitchAudioDevice && link.ReceiverConnected && !link.ConnectionStatusKnown))
                {
                    return;
                }
                bool usbHeadsetConnected =
                    link.ReceiverConnected && link.HeadsetConnected;

                // await 后回到 WPF Dispatcher，PolicyConfig COM 调用因此在 STA UI 线程执行。
                AutomaticAudioSwitchResult result = automaticAudioSwitcher.Poll(
                    usbHeadsetConnected,
                    settings);
                if (result.SettingsChanged)
                {
                    settings.Save();
                }

                // 自动切换失败不能影响电量监控；相同错误只通知一次，避免每轮弹窗。
                if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                {
                    if (!string.Equals(
                        lastAudioSwitchError,
                        result.ErrorMessage,
                        StringComparison.Ordinal))
                    {
                        lastAudioSwitchError = result.ErrorMessage;
                        if (trayIcon != null)
                        {
                            trayIcon.ShowBalloonTip(
                                3500,
                                "梭鱼 X",
                                result.ErrorMessage,
                                ToolTipIcon.Warning);
                        }
                    }
                }
                else
                {
                    lastAudioSwitchError = string.Empty;
                }
            }
            catch (Exception ex)
            {
                // async void 事件中的异常不能向 Dispatcher 泄漏，否则会结束整个托盘程序。
                lastAudioSwitchError = "自动切换音频失败：" + ex.Message;
            }
            finally
            {
                audioSwitchPollInProgress = false;
            }
        }

        private void ApplyState(MeterState state)
        {
            bool deviceChanged = lastState.IsAvnera != state.IsAvnera;
            lastState = state;
            if (deviceChanged && !shuttingDown) SyncPreferences();
            if (trayIcon != null)
            {
                Icon oldIcon = trayIcon.Icon;
                trayIcon.Icon = TrayIconRenderer.Create(state);
                if (oldIcon != null)
                {
                    oldIcon.Dispose();
                }
                trayIcon.Text = monitor.LogWriteFailed ? "0536 自动保存失败，正在重试，请及时导出" : BuildTooltip(state);
            }

            if (connectionItem != null)
            {
                connectionItem.Text = state.HeadsetConnected
                    ? "梭鱼 X · 2.4G 在线"
                    : state.ReceiverConnected ? "梭鱼 X · 接收器已识别" : "梭鱼 X · 未连接";
                batteryItem.Text = state.BatteryAvailable ? "电量：" + state.DisplayBatteryPercent + "%" : "电量：--%";
                chargingItem.Text = state.ChargeLabel;
                exportSamplesItem.Available = state.IsAvnera || monitor.HasSamples;
                exportSamplesItem.Text = monitor.LogWriteFailed ? "自动保存失败，请导出 0536 读数…" : "导出 0536 读数…";
                if (state.IsAvnera && state.HasReading)
                    batteryItem.Text = state.LevelLabel + "：" + state.DisplayBatteryPercent + "%";
            }

            if (flyout != null && flyout.IsVisible)
            {
                flyout.UpdateState(state);
            }

            MeterNotificationKind notification = notificationTracker.Evaluate(state, settings.LowBatteryNotificationsEnabled);
            if (notification != MeterNotificationKind.None)
            {
                ShowNotification(notification, state);
            }
        }

        private void ShowNotification(MeterNotificationKind kind, MeterState state)
        {
            if (trayIcon == null)
            {
                return;
            }

            string title = "梭鱼 X";
            string message;
            if (kind == MeterNotificationKind.LowBattery)
            {
                message = "电量已降至 20% 或更低，请及时充电。";
            }
            else if (kind == MeterNotificationKind.ChargingStarted)
            {
                message = "已开始充电。";
            }
            else
            {
                message = "电量已充满。";
            }
            trayIcon.ShowBalloonTip(3500, title, message, ToolTipIcon.Info);
        }

        private static string BuildTooltip(MeterState state)
        {
            string connection = state.HeadsetConnected
                ? "2.4G 在线"
                : state.ReceiverConnected ? "接收器已识别" : "未连接";
            string battery = state.BatteryAvailable ? state.DisplayBatteryPercent + "%" : "--%";
            if (state.IsAvnera && state.BatteryAvailable)
                battery = state.LevelLabel + " " + battery;
            string charging = state.ChargeLabel;
            return "梭鱼 X | " + connection + " | " + battery + " | " + charging;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            shuttingDown = true;
            if (audioSwitchTimer != null)
            {
                audioSwitchTimer.Stop();
                audioSwitchTimer.Tick -= AudioSwitchTimer_Tick;
                audioSwitchTimer = null;
            }
            if (activationEvent != null)
            {
                activationEvent.Set();
            }
            if (monitor != null)
            {
                monitor.StateChanged -= Monitor_StateChanged;
                monitor.Dispose();
                monitor = null;
            }
            SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
                trayIcon = null;
            }
            if (trayMenu != null)
            {
                trayMenu.Dispose();
                trayMenu = null;
            }
            if (trayMessageSource != null)
            {
                trayMessageSource.RemoveHook(TrayMessageWindowProc);
                trayMessageSource.Dispose();
                trayMessageSource = null;
            }
            if (singleInstanceMutex != null)
            {
                singleInstanceMutex.ReleaseMutex();
                singleInstanceMutex.Dispose();
                singleInstanceMutex = null;
            }
            if (activationThread != null && activationThread != Thread.CurrentThread)
            {
                activationThread.Join(1200);
                activationThread = null;
            }
            if (activationEvent != null)
            {
                activationEvent.Dispose();
                activationEvent = null;
            }
            base.OnExit(e);
        }
    }
}
