using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace BarracudaXControl
{
    // 由 BatteryMonitorService 的 stateLock 串行访问。测试可只使用内存。
    internal sealed class SampleLog
    {
        private readonly string folder;
        private readonly Queue<string> pending = new Queue<string>();
        private bool hasHistory;
        private bool first = true;
        internal bool WriteFailed { get; private set; }
        internal bool HasSamples { get { return hasHistory || pending.Count != 0; } }

        internal SampleLog(string path)
        {
            folder = path;
            if (path == null) return;
            try { hasHistory = Files().Length > 0; }
            catch (IOException) { WriteFailed = true; }
            catch (UnauthorizedAccessException) { WriteFailed = true; }
        }

        private string[] Files()
        {
            if (folder == null || !Directory.Exists(folder)) return new string[0];
            string[] files = Directory.GetFiles(folder, "PID0536-????-??-??.txt");
            Array.Sort(files, StringComparer.Ordinal);
            return files;
        }

        internal void Add(DateTime time, string value)
        {
            string stamp = time.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
            if (first)
            {
                pending.Enqueue(stamp + " | START " + System.Windows.Forms.Application.ProductVersion);
                first = false;
            }
            pending.Enqueue(stamp + " | " + value);
            if (folder == null) return;
            try
            {
                Directory.CreateDirectory(folder);
                while (pending.Count > 0)
                {
                    string line = pending.Peek();
                    string file = Path.Combine(folder, "PID0536-" + line.Substring(0, 10) + ".txt");
                    File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
                    pending.Dequeue();
                    hasHistory = true;
                }
                WriteFailed = false;
            }
            catch (IOException) { WriteFailed = true; }
            catch (UnauthorizedAccessException) { WriteFailed = true; }
            // 长期无法写盘时限制内存占用，下一次采样再尝试补写。
            while (pending.Count > 2880) pending.Dequeue();
        }

        internal void Export(TextWriter writer)
        {
            writer.WriteLine("PID=0536  local_time | mV | byte14 | raw[0..14]");
            foreach (string file in Files())
                foreach (string line in File.ReadLines(file, Encoding.UTF8))
                    writer.WriteLine(line);
            foreach (string line in pending) writer.WriteLine(line);
        }

        internal void Save(string destination)
        {
            if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(destination)), folder,
                StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择自动记录目录以外的位置，以免覆盖原始数据。");
            using (var writer = new StreamWriter(destination, false, Encoding.UTF8)) Export(writer);
        }
    }
}
