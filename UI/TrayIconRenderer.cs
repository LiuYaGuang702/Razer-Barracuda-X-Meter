using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace BarracudaXControl
{
    internal static class TrayIconRenderer
    {
        // 以 50 × 100 为字形中心线坐标，变换后再描边，窄数字也能保持均匀笔画。
        private static void Trace(GraphicsPath p, char digit)
        {
            switch (digit)
            {
                case '0':
                    p.AddBezier(0, 36, 0, -12, 50, -12, 50, 36);
                    p.AddLine(50, 36, 50, 64);
                    p.AddBezier(50, 64, 50, 112, 0, 112, 0, 64);
                    p.CloseFigure();
                    break;
                case '1':
                    p.AddLine(0, 19, 36, 0);
                    p.AddLine(36, 0, 36, 100);
                    break;
                case '2':
                    p.AddBezier(1, 17, 10, -10, 50, -5, 50, 24);
                    p.AddBezier(50, 24, 50, 48, 12, 68, 0, 100);
                    p.AddLine(0, 100, 50, 100);
                    break;
                case '3':
                    p.AddBezier(2, 12, 18, -10, 48, -1, 48, 23);
                    p.AddBezier(48, 23, 48, 39, 38, 48, 20, 48);
                    p.AddBezier(20, 48, 40, 48, 50, 57, 50, 74);
                    p.AddBezier(50, 74, 50, 102, 17, 109, 0, 87);
                    break;
                case '4':
                    p.AddLine(38, 100, 38, 0);
                    p.AddLine(38, 0, 0, 69);
                    p.AddLine(0, 69, 52, 69);
                    break;
                case '5':
                    p.AddLine(47, 0, 6, 0);
                    p.AddLine(6, 0, 3, 45);
                    p.AddBezier(3, 45, 26, 32, 50, 41, 50, 69);
                    p.AddBezier(50, 69, 50, 102, 18, 109, 0, 89);
                    break;
                case '6':
                case '9':
                    p.AddBezier(45, 6, 14, -14, 0, 17, 0, 59);
                    p.AddBezier(0, 59, 0, 85, 8, 100, 25, 100);
                    p.AddBezier(25, 100, 58, 100, 58, 42, 26, 42);
                    p.AddBezier(26, 42, 10, 42, 0, 54, 1, 70);
                    if (digit == '9')
                        using (var flip = new Matrix(-1, 0, 0, -1, 50, 100)) p.Transform(flip);
                    break;
                case '7':
                    p.AddLine(0, 0, 50, 0);
                    p.AddBezier(50, 0, 34, 31, 17, 68, 11, 100);
                    break;
                case '8':
                    p.AddEllipse(2, 0, 46, 47);
                    p.AddEllipse(0, 47, 50, 53);
                    break;
                default:
                    p.AddLine(7, 50, 43, 50);
                    break;
            }
        }

        internal static Bitmap Render(int percent, bool charging, bool low, bool light, int size)
        {
            Color color = percent < 0 ? (light ? Color.DimGray : Color.Silver)
                : charging ? (light ? Color.FromArgb(0, 114, 74) : Color.FromArgb(85, 238, 169))
                : low ? (light ? Color.FromArgb(184, 35, 46) : Color.FromArgb(255, 119, 112))
                : light ? Color.FromArgb(20, 24, 32) : Color.White;
            string label = percent < 0 ? "--" : Math.Min(percent, 100).ToString();
            bool full = label.Length == 3;
            var bitmap = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bitmap))
            using (var pen = new Pen(color, full ? 1.65f : 2.1f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.ScaleTransform(size / 16f, size / 16f);
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                for (int i = 0; i < label.Length; i++)
                using (var path = new GraphicsPath())
                {
                    Trace(path, label[i]);
                    // 100 的首位收窄，给两个零各留出独立的内孔。
                    float x = full ? (i == 0 ? 0.95f : 5.85f + (i - 1) * 6) :
                        label.Length == 1 ? 4.8f : 1.05f + 9 * i;
                    float width = full ? 3.25f : label.Length == 1 ? 6.4f : 4.9f;
                    float height = full ? 9.2f : 10;
                    using (var transform = new Matrix(width / 50, 0, 0, height / 100,
                        x, (16 - height) / 2 - (charging ? 0.9f : 0)))
                        path.Transform(transform);
                    g.DrawPath(pen, path);
                }
                if (charging)
                {
                    pen.Width = 1.5f;
                    g.DrawLine(pen, 5, 15, 11, 15);
                }
            }
            return bitmap;
        }

        public static Icon Create(MeterState state)
        {
            int percent = state.BatteryAvailable ? state.DisplayBatteryPercent : -1;
            bool charging = state.ChargingStatus == ChargingStatus.Charging;
            bool low = percent >= 0 && (state.IsAvnera
                ? (!state.AvneraHolding && percent <= 30)
                : percent <= 20);
            using (Bitmap bitmap = Render(percent, charging, low, ThemeHelper.IsLightTheme(true),
                Math.Max(16, System.Windows.Forms.SystemInformation.SmallIconSize.Width)))
            {
                IntPtr iconPointer = bitmap.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(iconPointer).Clone();
                }
                finally
                {
                    NativeMethods.DestroyIcon(iconPointer);
                }
            }
        }
    }
}
