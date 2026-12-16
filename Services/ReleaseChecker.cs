using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace BarracudaXControl
{
    internal static class ReleaseChecker
    {
        private const string Repo = "LiuYaGuang702/Razer-Barracuda-X-Meter";
        internal const string DownloadPage = "https://github.com/" + Repo + "/releases/latest";
        internal static readonly string Current = typeof(ReleaseChecker).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion;

        [DataContract]
        private sealed class Release
        {
            [DataMember(Name = "tag_name", IsRequired = true)] public string Tag { get; set; }
            [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
            [DataMember(Name = "prerelease", IsRequired = true)] public bool Preview { get; set; }
        }

        internal static bool BeginAutomaticCheck(MeterSettings settings, DateTime now)
        {
            string day = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (!settings.AutoCheckUpdates || settings.LastAutoCheckDay == day) return false;
            // 先记下尝试日期，离线时当天反复启动也只请求一次。
            settings.LastAutoCheckDay = day;
            return true;
        }

        internal static bool ShouldPrompt(MeterSettings settings, string latest, bool automatic)
        {
            return IsNewer(latest, Current) &&
                (!automatic || (settings.AutoCheckUpdates && settings.SkippedRelease != latest));
        }

        internal static string Latest()
        {
            var request = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/" + Repo + "/releases/latest");
            request.UserAgent = "BarracudaMeter/" + Current;
            request.Accept = "application/vnd.github+json";
            request.Timeout = request.ReadWriteTimeout = 10000;
            request.AllowAutoRedirect = false;
            using (var response = request.GetResponse())
            using (var stream = response.GetResponseStream())
                return Parse(stream);
        }

        internal static string Parse(Stream stream)
        {
            var release = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);
            Version version;
            if (release == null || release.Draft || release.Preview || string.IsNullOrEmpty(release.Tag) ||
                !Version.TryParse(release.Tag.TrimStart('v', 'V'), out version) || version.Build < 0)
                throw new InvalidDataException();
            return version.ToString();
        }

        internal static bool IsNewer(string latest, string current)
        {
            var parts = current.Split('-');
            int order = new Version(latest).CompareTo(new Version(parts[0]));
            // 同版本正式版应当覆盖预览版。
            return order > 0 || (order == 0 && parts.Length > 1);
        }
    }
}
