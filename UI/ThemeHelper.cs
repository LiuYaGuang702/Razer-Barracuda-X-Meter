using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace BarracudaXControl
{
    /// <summary>
    /// 读取 Windows 的应用主题，并向 WPF 动态资源写入对应颜色。
    /// 这样同一套布局可以同时服务 Windows 10/11 深色、浅色和高对比度模式。
    /// </summary>
    internal static class ThemeHelper
    {
        public static bool IsWindows11
        {
            get { return Environment.OSVersion.Version.Build >= 22000; }
        }

        public static bool IsLightTheme(bool taskbar = false)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object value = key == null ? null : key.GetValue(taskbar ? "SystemUsesLightTheme" : "AppsUseLightTheme");
                    return value is int && (int)value != 0;
                }
            }
            catch
            {
                return false;
            }
        }

        public static void Apply(ResourceDictionary resources, bool? previewLight = null)
        {
            if (SystemParameters.HighContrast)
            {
                resources["MeterSurfaceBrush"] = SystemColors.WindowBrush;
                resources["MeterBorderBrush"] = SystemColors.WindowTextBrush;
                resources["MeterTextBrush"] = SystemColors.WindowTextBrush;
                resources["MeterMutedBrush"] = SystemColors.GrayTextBrush;
                resources["MeterTrackBrush"] = SystemColors.ControlDarkBrush;
                resources["GroupBrush"] = SystemColors.WindowBrush;
                resources["ActionBrush"] = SystemColors.ControlBrush;
                resources["SwitchOffBrush"] = SystemColors.ControlTextBrush;
                resources["ProductLight"] = Brushes.Transparent;
                resources["MeterAccentBrush"] = SystemColors.HighlightBrush;
                resources["MeterOnAccentBrush"] = SystemColors.HighlightTextBrush;
                resources["MeterHoverBrush"] = SystemColors.ControlBrush;
                resources["MeterSuccessBrush"] = SystemColors.WindowTextBrush;
                resources["MeterWarningBrush"] = SystemColors.WindowTextBrush;
                return;
            }

            bool light = previewLight ?? IsLightTheme();
            resources["MeterSurfaceBrush"] = BrushFrom(light ? "#FAFAFC" : "#1C1C1E");
            resources["MeterBorderBrush"] = BrushFrom(light ? "#DDDDE2" : "#3D3D41");
            resources["MeterTextBrush"] = BrushFrom(light ? "#1D1D1F" : "#FAFAFC");
            resources["MeterMutedBrush"] = BrushFrom(light ? "#626269" : "#B2B2BA");
            resources["MeterTrackBrush"] = BrushFrom(light ? "#DFDFE4" : "#404045");
            resources["MeterHoverBrush"] = BrushFrom(light ? "#DADAE0" : "#48484A");
            resources["MeterAccentBrush"] = BrushFrom(light ? "#268B45" : "#30D158");
            resources["MeterOnAccentBrush"] = Brushes.White;
            resources["MeterSuccessBrush"] = BrushFrom(light ? "#19843A" : "#30D158");
            resources["MeterWarningBrush"] = BrushFrom(light ? "#CF3526" : "#FF6961");
            resources["GroupBrush"] = BrushFrom(light ? "#EFEFF3" : "#2C2C2E");
            resources["ActionBrush"] = BrushFrom(light ? "#ECECF0" : "#323235");
            resources["SwitchOffBrush"] = BrushFrom(light ? "#B9BBC2" : "#606066");
            resources["ProductLight"] = new RadialGradientBrush(
                light ? Color.FromArgb(24, 20, 24, 48) : Color.FromArgb(62, 190, 199, 223),
                Colors.Transparent);
        }

        private static SolidColorBrush BrushFrom(string value)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            brush.Freeze();
            return brush;
        }
    }
}
