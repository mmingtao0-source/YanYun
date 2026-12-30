using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace YanYun
{
    public sealed class RunLog : IDisposable
    {
        // Keep disk access off the key scheduler and bound memory if the disk stalls.
        private readonly BlockingCollection<string> lines = new BlockingCollection<string>(512);
        private readonly Task writer;
        private readonly IProgress<string> warning;
        private bool full;
        private volatile bool closing;
        internal IProgress<string> Display { get; set; }

        public RunLog(string directory, IProgress<string> warning)
        {
            this.warning = warning;
            writer = Task.Run(() =>
            {
                bool failed = false;
                foreach (string line in lines.GetConsumingEnumerable())
                {
                    try
                    {
                        Directory.CreateDirectory(directory);
                        string path = Path.Combine(directory, line.Substring(0, 10) + ".log");
                        File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
                        failed = false;
                    }
                    catch (Exception ex)
                    {
                        if (!failed) warning.Report("日志写入失败 " + ex.Message);
                        failed = true;
                    }
                }
            });
        }

        public void Write(string message)
        {
            if (closing) return;
            string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            if (Display != null && !message.Contains("截图") && !message.Contains("刷新过快") &&
                !message.StartsWith("节点 YY1-"))
                Display.Report(time.Substring(11) + "    " + message.Split('|')[0].Trim());
            bool dropped;
            try { dropped = !lines.TryAdd(time + "  " + message.Replace('\r', ' ').Replace('\n', ' ')); }
            catch (InvalidOperationException) { if (closing) return; throw; }
            if (dropped && !full) warning.Report("日志队列已满，部分记录丢失");
            full = dropped;
        }

        public void Dispose()
        {
            closing = true;
            lines.CompleteAdding();
            if (writer.Wait(2000)) lines.Dispose();
            else warning.Report("日志写入超时");
        }
    }
}
