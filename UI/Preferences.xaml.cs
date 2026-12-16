using System;
using System.Windows;
using System.Windows.Controls;

namespace BarracudaXControl
{
    public partial class Preferences : UserControl
    {
        internal LoginStartup StartupLink = new LoginStartup();
        internal Action<bool, bool, bool> ChangePreferences;

        public Preferences() { InitializeComponent(); }

        internal void Sync(MeterSettings settings, bool avnera)
        {
            LowBattery.IsChecked = !avnera && settings.LowBatteryNotificationsEnabled;
            Updates.IsChecked = settings.AutoCheckUpdates;
            Audio.IsChecked = settings.AutoSwitchAudioDevice;
            LowBattery.IsEnabled = !avnera;
            BatteryDetail.Text = avnera ? "0536 电量仅供参考，已暂停提醒"
                : "电量降至 20% 或更低时提醒";
        }

        private void Preference_Click(object sender, RoutedEventArgs e)
        {
            ChangePreferences(LowBattery.IsChecked == true, Audio.IsChecked == true, Updates.IsChecked == true);
        }

        private void Startup_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                StartupLink.Set(Startup.IsChecked == true);
                RefreshStartup();
            }
            catch (Exception ex)
            {
                RefreshStartup();
                ShowError(ex);
            }
        }

        internal void RefreshStartup()
        {
            ErrorText.Visibility = Visibility.Collapsed;
            try
            {
                StartupState state = StartupLink.Read();
                Startup.IsEnabled = true;
                Startup.IsChecked = state != StartupState.Off;
                StartupDetail.Text = state == StartupState.OtherLocation
                    ? "指向另一目录。关闭后重新开启可改用当前版本。"
                    : "登录 Windows 后在系统托盘运行";
            }
            catch (Exception ex)
            {
                Startup.IsEnabled = false;
                Startup.IsChecked = null;
                StartupDetail.Text = "无法读取启动快捷方式。";
                ShowError(ex);
            }
        }

        private void ShowError(Exception ex)
        {
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
    }
}
