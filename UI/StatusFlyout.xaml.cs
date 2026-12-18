using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.IO;
using Forms = System.Windows.Forms;

namespace BarracudaXControl
{
    /// <summary>
    /// 托盘左键打开的轻量状态浮窗。
    /// 所有显示内容都来自 MeterState，不在窗口内直接访问 HID。
    /// </summary>
    public partial class StatusFlyout : Window
    {
        private readonly BatteryMonitorService monitor;
        private readonly DispatcherTimer closeTimer;
        private bool reduceMotion;
        private bool settingsOpen;
        private readonly double preferredHeight;
        private const double CompactHeader = 168;
        private const double SmallHeader = 112;
        private const double FooterAndBorder = 64;

        // 浮窗外框一次定位，动画仅改变内部布局。底栏不会因反复移动原生窗口而抖动。
        internal static readonly DependencyProperty RevealProgressProperty =
            DependencyProperty.Register("RevealProgress", typeof(double), typeof(StatusFlyout),
                new PropertyMetadata(0.0, delegate(DependencyObject obj, DependencyPropertyChangedEventArgs args)
                {
                    ((StatusFlyout)obj).LayoutDrawer((double)args.NewValue);
                }));

        internal StatusFlyout(BatteryMonitorService monitor)
        {
            InitializeComponent();
            preferredHeight = Height;
            SettingsPanel.Height = preferredHeight - SmallHeader - FooterAndBorder;
            this.monitor = monitor;
            closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
            closeTimer.Tick += delegate
            {
                closeTimer.Stop();
                if (IsVisible) Hide();
            };
            Closed += delegate { closeTimer.Stop(); };
            IsVisibleChanged += delegate
            {
                UpdateChargingAnimation();
                if (!IsVisible) SetExpanded(false, false);
            };
            Activated += delegate { closeTimer.Stop(); };
            PreviewKeyDown += delegate(object sender, System.Windows.Input.KeyEventArgs e)
            {
                if (e.Key != System.Windows.Input.Key.Escape) return;
                if (settingsOpen) SetExpanded(false);
                else Hide();
                e.Handled = true;
            };
        }

        internal void Present(MeterState state, System.Drawing.Point screenPoint, bool expanded = false)
        {
            closeTimer.Stop();
            reduceMotion = !SystemParameters.ClientAreaAnimation;
            double workHeight = Forms.Screen.FromPoint(screenPoint).WorkingArea.Height / GetMonitorScale(screenPoint);
            Height = Math.Min(preferredHeight, Math.Max(CompactHeader + FooterAndBorder, workHeight - 24));
            SettingsPanel.Height = Height - SmallHeader - FooterAndBorder;
            PositionNearTaskbar(screenPoint);
            UpdateState(state);
            SetExpanded(expanded, false);
            Show();
            Activate();

            BeginAnimation(OpacityProperty, null);
            if (reduceMotion)
            {
                Opacity = 1;
                return;
            }

            Opacity = 0;
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }

        internal void UpdateState(MeterState state)
        {
            bool available = state.HasReading;
            Reading.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            Empty.Visibility = RetryText.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
            EmptyTitle.Text = state.MissingTitle;
            EmptyHint.Text = state.MissingHint;
            bool full = state.IsFull;
            bool charging = state.HeadsetConnected && state.ChargingStatus == ChargingStatus.Charging && !full;
            Badge.Visibility = state.HeadsetConnected ? Visibility.Visible : Visibility.Collapsed;
            BadgeLabel.Text = charging || full ? state.ChargeLabel : "2.4G";
            Badge.ToolTip = state.IsAvnera && state.Millivolts > 0
                ? "2.4G · " + state.ChargeLabel + " · " + state.Millivolts + " mV"
                : "2.4G · " + state.ChargeLabel;
            WirelessIcon.Visibility = charging || full ? Visibility.Collapsed : Visibility.Visible;
            PlugIcon.Visibility = charging || full ? Visibility.Visible : Visibility.Collapsed;
            PercentText.Text = available ? state.DisplayBatteryPercent.ToString() : "";
            FillScale.ScaleX = available ? state.DisplayBatteryPercent / 100.0 : 0;
            // 0536 说明书红灯低电为 30% 档位，未充电且非暂留状态时标红提示。
            bool low = available && (state.IsAvnera
                ? (!state.AvneraHolding && state.DisplayBatteryPercent <= 30)
                : state.DisplayBatteryPercent <= 20);
            string accent = charging ? "MeterSuccessBrush" : low ? "MeterWarningBrush" : "MeterAccentBrush";
            EnergyLevel.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, accent);
            Bolt.Visibility = available && charging ? Visibility.Visible : Visibility.Collapsed;
            FullMark.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
            UpdateChargingAnimation();
            StatusText.Visibility = state.IsAvnera ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = state.IsAvnera ? state.LevelLabel : "";
            UpdatedText.Text = !available ? "" : state.IsRefreshing ? "正在刷新…" :
                state.AvneraSettling ? "正在确认电量档位" :
                state.AvneraUnknownState ? "状态未识别，保留上次档位" :
                state.AvneraHolding ? "显示充电前的档位" :
                state.LastSuccessfulUpdate == default(DateTime) ? "" :
                "更新于 " + state.LastSuccessfulUpdate.ToString("HH:mm");
            UpdatedText.Visibility = UpdatedText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            RefreshButton.IsEnabled = !state.IsRefreshing;
            RetryText.Text = state.IsRefreshing ? "检测中…" : "重新检测";
            RefreshButton.ToolTip = state.IsAvnera && available
                ? "立即刷新 · 上次更新 " + state.LastSuccessfulUpdate.ToString("HH:mm:ss") : "立即刷新";
        }

        private void UpdateChargingAnimation()
        {
            if (!IsVisible || reduceMotion || Bolt.Visibility != Visibility.Visible)
                Bolt.BeginAnimation(OpacityProperty, null);
            else if (!Bolt.HasAnimatedProperties)
                Bolt.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.55, TimeSpan.FromSeconds(1.1))
                {
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
                });
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            SetExpanded(!settingsOpen);
        }

        private void SetExpanded(bool expanded, bool animate = true)
        {
            settingsOpen = expanded;
            if (expanded)
            {
                Options.RefreshStartup();
                SettingsPanel.ScrollToTop();
            }
            else if (SettingsPanel.IsKeyboardFocusWithin)
                SettingsButton.Focus();

            SettingsButton.Content = expanded ? "\uE70E" : "\uE713";
            SettingsButton.ToolTip = expanded ? "收起设置" : "展开设置";
            System.Windows.Automation.AutomationProperties.SetName(SettingsButton, (string)SettingsButton.ToolTip);

            double from = (double)GetValue(RevealProgressProperty);
            double to = expanded ? 1.0 : 0.0;
            // 保留正在播放的帧，允许中途反向。动画结束后使用目标基值。
            if (!animate || !IsVisible || !SystemParameters.ClientAreaAnimation || Math.Abs(to - from) < 0.001)
            {
                SetValue(RevealProgressProperty, to);
                BeginAnimation(RevealProgressProperty, null);
                LayoutDrawer(to);
                return;
            }
            double ms = (expanded ? 300 : 245) * Math.Sqrt(Math.Abs(to - from));
            var slide = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            };
            BeginAnimation(RevealProgressProperty, slide, HandoffBehavior.SnapshotAndReplace);
            SetValue(RevealProgressProperty, to);
        }

        private void LayoutDrawer(double progress)
        {
            // 设置从底部露出时，电量文本、进度条和状态始终在单独的上方区域。
            Header.Height = CompactHeader + (SmallHeader - CompactHeader) * progress;
            Artwork.Width = 138 - 54 * progress;
            Reading.Width = Empty.Width = 188 + 42 * progress;
            Artwork.Margin = new Thickness(10, 24 - 22 * progress, 12, 0);
            NumberRow.Margin = new Thickness(-2, 6 - 9 * progress, 0, 8);
            PercentText.FontSize = 48 - 14 * progress;
            Reveal.Height = SettingsPanel.Height * progress;
            SettingsPanel.Visibility =
                progress > 0 ? Visibility.Visible : Visibility.Collapsed;
            SettingsPanel.IsHitTestVisible = progress >= 1;
            System.Windows.Input.KeyboardNavigation.SetTabNavigation(SettingsPanel,
                progress >= 1 ? System.Windows.Input.KeyboardNavigationMode.Continue : System.Windows.Input.KeyboardNavigationMode.None);
        }

        internal void RenderTestImage(string outputPath, MeterState state)
        {
            UpdateState(state);
            Opacity = 1;
            RenderPanel(outputPath, Surface, (int)Width, (int)Math.Ceiling(Header.Height + Reveal.Height + FooterAndBorder));
        }

        internal static void RenderPanel(string outputPath, FrameworkElement panel, int width, int height = 0)
        {
            panel.Measure(new Size(width, height > 0 ? height : double.PositiveInfinity));
            if (height == 0) height = (int)Math.Ceiling(panel.DesiredSize.Height);
            panel.Arrange(new Rect(0, 0, width, height));
            panel.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(outputPath)) encoder.Save(stream);
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            monitor.RequestRefresh(true);
        }

        /// <summary>
        /// 根据光标所在显示器的工作区和DPI定位浮窗。
        /// 用户点击的正是托盘图标，因此光标位置比猜测固定任务栏方向更可靠。
        /// </summary>
        private void PositionNearTaskbar(System.Drawing.Point point)
        {
            Forms.Screen screen = Forms.Screen.FromPoint(point);
            double scale = GetMonitorScale(point);
            double widthPixels = Width * scale;
            double heightPixels = Height * scale;
            System.Drawing.Rectangle work = screen.WorkingArea;
            System.Drawing.Rectangle bounds = screen.Bounds;

            double leftPixels;
            double topPixels;
            if (work.Bottom < bounds.Bottom)
            {
                leftPixels = Clamp(point.X - widthPixels + 18, work.Left + 8, work.Right - widthPixels - 8);
                topPixels = work.Bottom - heightPixels - 10;
            }
            else if (work.Top > bounds.Top)
            {
                leftPixels = Clamp(point.X - widthPixels + 18, work.Left + 8, work.Right - widthPixels - 8);
                topPixels = work.Top + 10;
            }
            else if (work.Left > bounds.Left)
            {
                leftPixels = work.Left + 10;
                topPixels = Clamp(point.Y - heightPixels + 18, work.Top + 8, work.Bottom - heightPixels - 8);
            }
            else
            {
                leftPixels = work.Right - widthPixels - 10;
                topPixels = Clamp(point.Y - heightPixels + 18, work.Top + 8, work.Bottom - heightPixels - 8);
            }

            Left = leftPixels / scale;
            Top = topPixels / scale;
        }

        private static double GetMonitorScale(System.Drawing.Point point)
        {
            try
            {
                var nativePoint = new NativeMethods.POINT { X = point.X, Y = point.Y };
                IntPtr monitor = NativeMethods.MonitorFromPoint(nativePoint, 2);
                uint dpiX;
                uint dpiY;
                if (monitor != IntPtr.Zero && NativeMethods.GetDpiForMonitor(monitor, 0, out dpiX, out dpiY) == 0)
                {
                    return Math.Max(1.0, dpiX / 96.0);
                }
            }
            catch
            {
            }
            return 1.0;
        }

        private static double Clamp(double value, double minimum, double maximum)
        {
            return Math.Max(minimum, Math.Min(maximum, value));
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);
            closeTimer.Start();
        }
    }
}
