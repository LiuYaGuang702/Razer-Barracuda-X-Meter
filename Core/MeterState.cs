using System;

namespace BarracudaXControl
{
    internal sealed class MeterState
    {
        public bool ReceiverConnected;
        public bool HeadsetConnected;
        public bool BatteryAvailable;
        // 0536 测试读数需标注来源，未取得新帧时清空电压。
        public bool IsAvnera;
        public DateTime? Avnera80SinceUtc;
        public bool AvneraSettling;
        public bool AvneraUnknownState
        {
            get { return IsAvnera && HeadsetConnected && RawBatteryPercent >= 0 && ChargingStatus == ChargingStatus.Unknown; }
        }
        public bool AvneraHolding
        {
            get { return IsAvnera && (ChargingStatus == ChargingStatus.Charging || AvneraSettling || AvneraUnknownState); }
        }
        public string LevelLabel
        {
            get { return !AvneraHolding ? "设备档位" : (AvneraSettling || AvneraUnknownState) ? "上次读数" : "充电前"; }
        }
        public int Millivolts;
        public int RawBatteryPercent = -1;
        public int DisplayBatteryPercent = -1;
        public ChargingStatus ChargingStatus = ChargingStatus.Unknown;
        public bool SawCharging;
        public bool IsRefreshing;
        public int ConsecutiveFailures;
        public DateTime LastSuccessfulUpdate;

        public bool HasReading
        {
            get { return HeadsetConnected && BatteryAvailable && DisplayBatteryPercent >= 0 && DisplayBatteryPercent <= 100; }
        }

        public string MissingTitle
        {
            get { return AvneraHolding ? "等待电量更新" :
                !ReceiverConnected ? "未检测到接收器" : !HeadsetConnected ? "等待耳机连接" : "暂未读到电量"; }
        }

        public string MissingHint
        {
            get { return AvneraHolding ? (AvneraSettling ? "正在确认设备返回的档位" :
                    AvneraUnknownState ? "设备状态未识别，暂不采用当前读数" : "充电期间暂无可靠读数") :
                !ReceiverConnected ? "请插入耳机的 USB 接收器" :
                !HeadsetConnected ? "请将耳机切到 2.4G 模式" : "耳机在线，稍后将自动重试"; }
        }

        // 满电可能停止充电。只认本次连接已观察到的充电和有效的满电读数。
        public bool IsFull
        {
            get { return HasReading && !IsAvnera && ConsecutiveFailures == 0 &&
                RawBatteryPercent == 100 && DisplayBatteryPercent == 100 &&
                (ChargingStatus == ChargingStatus.Charging || SawCharging); }
        }

        public string ChargeLabel
        {
            get { return IsFull ? "已充满" : ChargingStatus == ChargingStatus.Charging ? "充电中" :
                ChargingStatus == ChargingStatus.NotCharging ? "未充电" : "充电状态未知"; }
        }

        public MeterState Clone()
        {
            return (MeterState)MemberwiseClone();
        }
    }

    internal sealed class MeterStateChangedEventArgs : EventArgs
    {
        public MeterStateChangedEventArgs(MeterState state)
        {
            State = state;
        }

        public MeterState State { get; private set; }
    }
}

