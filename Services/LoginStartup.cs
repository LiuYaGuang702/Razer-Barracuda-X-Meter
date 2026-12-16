using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace BarracudaXControl
{
    internal enum StartupState { Off, Enabled, OtherLocation }

    // 以当前用户的启动快捷方式为唯一来源，避免便携版搬家后 JSON 开关与实际路径不一致。
    internal sealed class LoginStartup
    {
        private const string Label = "BarracudaMeter - 梭鱼 X 电量助手";
        internal const string Argument = "--startup";
        private readonly string folder;
        private readonly string executable;

        internal LoginStartup() : this(Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                                      Assembly.GetExecutingAssembly().Location) { }

        internal LoginStartup(string folder, string executable)
        {
            this.folder = folder;
            this.executable = executable;
        }

        internal StartupState Read()
        {
            return Access(null);
        }

        internal void Set(bool enabled)
        {
            Access(enabled);
            if (Read() != (enabled ? StartupState.Enabled : StartupState.Off))
                throw new IOException("未能确认启动快捷方式，请检查 Windows 启动文件夹。");
        }

        private StartupState Access(bool? enable)
        {
            if (!Directory.Exists(folder))
                throw new DirectoryNotFoundException("无法访问当前用户的启动文件夹。");
            string path = Path.Combine(folder, "BarracudaMeter.lnk");
            bool exists = File.Exists(path);
            if (!exists && enable != true) return StartupState.Off;

            object shell = null;
            object link = null;
            try
            {
                // Windows 内置 COM 组件，无需额外的互操作 DLL。
                Type type = Type.GetTypeFromProgID("WScript.Shell", true);
                shell = Activator.CreateInstance(type);
                link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                Type shortcut = link.GetType();
                if (exists)
                {
                    if ((string)shortcut.InvokeMember("Description", BindingFlags.GetProperty, null, link, null) != Label ||
                        (string)shortcut.InvokeMember("Arguments", BindingFlags.GetProperty, null, link, null) != Argument)
                        throw new IOException("启动文件夹中已有同名快捷方式，请先检查 BarracudaMeter.lnk。");
                    string target = (string)shortcut.InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null);
                    if (enable == false)
                    {
                        File.Delete(path);
                        return StartupState.Off;
                    }
                    return string.Equals(target, executable, StringComparison.OrdinalIgnoreCase)
                        ? StartupState.Enabled : StartupState.OtherLocation;
                }
                shortcut.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { executable });
                shortcut.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(executable) });
                shortcut.InvokeMember("Arguments", BindingFlags.SetProperty, null, link, new object[] { Argument });
                shortcut.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { Label });
                shortcut.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                return StartupState.Enabled;
            }
            finally
            {
                if (link != null) Marshal.FinalReleaseComObject(link);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }
    }
}
