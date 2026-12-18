// 梭鱼 X 0536 的两条固定 Feature FF 查询。连接请求来自官方 GetLinkStatus，
// 电池请求已由 v4 实机返回。使用 Windows 内置 hid.dll，不切换远端模式。
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace BarracudaXControl
{
    internal static class AvneraProtocol
    {
        internal const ushort ProductId = 0x0536;
        // 打开前仅据路径选择访问权限。后续仍需用 HID 属性复核 VID、PID 和集合。
        internal static bool IsReceiverPath(string path)
        {
            return path.IndexOf("vid_1532&pid_0536", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static readonly byte[] BatteryHeader = { 0xFF, 0x0F, 5, 0xFE, 0x12, 4, 0x1F, 8, 5 };

        // 只接受完整电池响应。FF 01 是空闲帧，连接响应也可能在下标 11 返回 01。
        // 电压只做帧校验和诊断。档位与状态均取自设备字段。
        internal static bool TryBattery(byte[] data, out int percent, out int millivolts)
        {
            percent = -1;
            millivolts = 0;
            if (data == null || data.Length != 64) return false;
            for (int i = 0; i < BatteryHeader.Length; i++)
                if (data[i] != BatteryHeader[i]) return false;
            int mv = (data[12] << 8) | data[13];
            if (mv < 2500 || mv > 4600 || data[14] > 100) return false;
            millivolts = mv;
            percent = data[14];
            return true;
        }

        internal static bool IsIdleReply(byte[] data)
        {
            return data != null && data.Length == 64 && data[0] == 0xFF && data[1] == 1;
        }

        // 仅在 TryBattery 已验证的电池帧上调用。
        // 结合 0536 实测与雷云 4（OpenSynapse）Avnera 协议：frame[9] 为电源主状态（05 充电、03 电池供电），
        // 0536 充电报 05 03 05（同家族另见 bit3 置位 09），未充电各档位报 03 05 01/02/03。
        // 尚未在 0536 实机捕获确认的满电码（如 06 05 06）继续保留 Unknown，由日志记录后再验证。
        internal static void ApplyReading(MeterState state, byte[] frame, DateTime nowUtc)
        {
            bool charging = frame[9] == 5 && frame[10] == 3 && (frame[11] == 5 || (frame[11] & 0x08) != 0);
            bool onBattery = frame[9] == 3 && frame[10] == 5 && (frame[11] == 1 || frame[11] == 2 || frame[11] == 3);
            state.ChargingStatus = charging ? ChargingStatus.Charging :
                onBattery ? ChargingStatus.NotCharging : ChargingStatus.Unknown;
            state.RawBatteryPercent = frame[14];
            // 仅明确未充电时更新放电档位；未知状态码不覆写显示值，避免把未识别的充电或满电帧误作放电。
            // 插线后 80 可能一直不变，拔线后还曾延迟 90 秒才恢复；仅对未充电时异常的 80 等待确认。
            if (!onBattery || frame[14] != 80) state.Avnera80SinceUtc = null;
            if (onBattery && frame[14] == 80 && !state.Avnera80SinceUtc.HasValue)
                state.Avnera80SinceUtc = nowUtc;
            state.AvneraSettling = onBattery && frame[14] == 80 &&
                nowUtc - state.Avnera80SinceUtc.Value < TimeSpan.FromSeconds(90);
            if (onBattery && !state.AvneraSettling)
                state.DisplayBatteryPercent = frame[14];
            state.BatteryAvailable = state.DisplayBatteryPercent >= 0;
        }

        // 只识别 v3 查询对应的连接字段。未知响应不能触发音频切换，也不能当作明确离线。
        internal static bool TryLink(byte[] data, out bool connected)
        {
            connected = false;
            if (data == null || data.Length != 64 || data[0] != 0xFF || data[1] <= 1 ||
                data[3] != 0xFE || data[4] != 0 || data[5] != 4 || data[7] != 5 ||
                data[8] != 0x81 || data[9] != 0xAA || data[10] != 0xC6) return false;
            connected = data[11] == 1;
            return connected || data[11] == 3;
        }

        internal static byte[] Read(string path, bool battery, StringBuilder log = null)
        {
            byte[] ignored;
            return Read(path, battery, out ignored, log);
        }

        // 复用 v3 和 v4 的同步零访问句柄。每次只发送一个请求，最多等五次，
        // 让接收器有时间替换旧缓存。未匹配到合法帧时，经 unexpectedFrame 返回非空闲原始帧供日志排查。
        internal static byte[] Read(string path, bool battery, out byte[] unexpectedFrame, StringBuilder log = null)
        {
            unexpectedFrame = null;
            byte[] command = battery
                ? new byte[] { 0xFF, 0x0A, 0, 0xFD, 4, 0x12, 0xF1, 2, 5 }
                : new byte[] { 0xFF, 0x19, 0, 0xFD, 4, 0, 0xFF, 5, 0x81, 0xAA, 0xC6, 1 };
            byte[] request = new byte[64];
            command.CopyTo(request, 0);
            using (var handle = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (handle.IsInvalid)
                {
                    if (log != null) log.AppendLine("OPEN_ERROR=" + Marshal.GetLastWin32Error());
                    return null;
                }
                if (log != null) log.AppendLine("TX=" + BitConverter.ToString(request));
                // 0536 连接与电池共用单个 Feature FF 槽位，电池查询前留出短暂间隔避免撞上刚结束的连接响应。
                Thread.Sleep(battery ? 50 : 100);
                if (!HidD_SetFeature(handle, request, request.Length))
                {
                    if (log != null) log.AppendLine("SET_ERROR=" + Marshal.GetLastWin32Error());
                    return null;
                }
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    Thread.Sleep(100);
                    byte[] reply = new byte[64];
                    reply[0] = 0xFF;
                    if (!battery) { reply[1] = 0x19; reply[3] = 0xFF; }
                    if (!HidD_GetFeature(handle, reply, reply.Length))
                    {
                        if (log != null) log.AppendLine("GET_ERROR=" + Marshal.GetLastWin32Error());
                        continue;
                    }
                    if (log != null) log.AppendLine("RX=" + BitConverter.ToString(reply));
                    int level, mv;
                    bool online;
                    if (battery ? TryBattery(reply, out level, out mv) : TryLink(reply, out online))
                    {
                        unexpectedFrame = null;
                        return reply;
                    }
                    if (!IsIdleReply(reply) && (!battery || !TryLink(reply, out online)))
                    {
                        unexpectedFrame = reply;
                    }
                }
                return null;
            }
        }

        // HID 的 BOOLEAN 只有一个字节。让运行库按原生签名读回结果和错误码。
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share,
            IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_SetFeature(SafeFileHandle handle, [In] byte[] data, int length);
        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetFeature(SafeFileHandle handle, [In, Out] byte[] data, int length);
    }
}
