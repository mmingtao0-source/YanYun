using System;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;

namespace YanYun
{
    // One set of controls. Never persist a running/paused session or a purchase request.
    public sealed class LocalSettings
    {
        public string Item, Key;
        public int Mode, Category, Compare, Interval, Space, Delay, Idle;
        public decimal Floor, Amount;
        public bool Adaptive, Repeat, Overlay, Across, Return;
        public int OverlayOpacity;
        // Older settings have no opt-out and keep automatic claiming enabled.
        public bool DisableAutoClaim;
        public long LastCheckUtc;

        public bool CheckDue(DateTime utc)
        {
            return LastCheckUtc <= 0 || LastCheckUtc > utc.Ticks ||
                utc.Ticks - LastCheckUtc >= TimeSpan.FromHours(12).Ticks;
        }

        public static LocalSettings Load(string path)
        {
            if (!File.Exists(path)) return null;
            LocalSettings s;
            using (var file = File.OpenRead(path))
                s = (LocalSettings)new DataContractJsonSerializer(typeof(LocalSettings)).ReadObject(file);
            if (s == null || s.Item == null || s.Item.Length > 32 || s.Mode < 0 || s.Mode > 2 ||
                s.Category < 0 || s.Category > 1 || s.Compare < 0 || s.Compare > 1 ||
                s.Floor < 0 || s.Floor > 99999.9M || s.Amount < 0 || s.Amount > 99999.9M ||
                s.Interval < 1 || s.Interval > 60000 || s.Space < 1 || s.Space > 1000 ||
                s.Delay < 0 || s.Delay > 65 || s.Idle < 3 || s.Idle > 600 ||
                String.IsNullOrEmpty(s.Key) || s.Key.Length != 1 || Cycle.RefreshKeys.IndexOf(s.Key[0]) < 0)
                throw new InvalidDataException("设置缺失或超出范围，请重新核对。");
            return s;
        }

        public void Save(string path)
        {
            LocalJson.Save(path, this);
        }
    }

    [DataContract]
    public class RunTotals
    {
        [DataMember(IsRequired = true)] public long Rounds, Successes, Misses, ElapsedTicks;
        [DataMember(IsRequired = true)] public long Frames, ReadableRows, SkippedFrames;
        [DataMember(IsRequired = true)] public long Returns, Refreshes, Spaces;
        [DataMember] public string LastStop, LastReason;

        internal void Validate()
        {
            if (ElapsedTicks < 0 || Rounds < 0 || Successes < 0 || Misses < 0 || Frames < 0 ||
                ReadableRows < 0 || SkippedFrames < 0 || Returns < 0 || Refreshes < 0 || Spaces < 0)
                throw new InvalidDataException("累计统计数据无效。");
        }

        internal void AddDelta(RunTotals current, RunTotals previous)
        {
            Rounds += current.Rounds - previous.Rounds;
            Successes += current.Successes - previous.Successes;
            // A late reward can reverse a miss recorded before midnight.
            Misses = Math.Max(0, Misses + current.Misses - previous.Misses);
            ElapsedTicks += current.ElapsedTicks - previous.ElapsedTicks;
            Frames += current.Frames - previous.Frames;
            ReadableRows += current.ReadableRows - previous.ReadableRows;
            SkippedFrames += current.SkippedFrames - previous.SkippedFrames;
            Returns += current.Returns - previous.Returns;
            Refreshes += current.Refreshes - previous.Refreshes;
            Spaces += current.Spaces - previous.Spaces;
        }
    }

    // The original top-level counters remain the all-time totals.
    [DataContract]
    public sealed class RunStatistics : RunTotals
    {
        [DataMember] public RunTotals Today;
        [DataMember] public string Day;
        private RunTotals previous;
        public bool NeedsSave { get; private set; }

        public bool ChangeDay(DateTime now)
        {
            string day = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (Day == day) return false;
            Day = day;
            Today = new RunTotals();
            return true;
        }

        public void Update(Cycle cycle, TimeSpan elapsed, DateTime now, string endReason)
        {
            var current = new RunTotals {
                Rounds = cycle.Rounds, Successes = cycle.Successes, Misses = cycle.Misses,
                ElapsedTicks = elapsed.Ticks, Frames = cycle.Frames, ReadableRows = cycle.ReadableRows,
                SkippedFrames = cycle.SkippedFrames, Returns = cycle.Returns,
                Refreshes = cycle.Refreshes, Spaces = cycle.Spaces
            };
            if (previous == null) previous = new RunTotals();
            AddDelta(current, previous);
            if (ChangeDay(now))
                previous.ElapsedTicks = Math.Max(previous.ElapsedTicks, elapsed.Ticks - now.TimeOfDay.Ticks);
            Today.AddDelta(current, previous);
            previous = current;
            if (endReason == null) return;
            LastStop = Today.LastStop = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            LastReason = Today.LastReason = endReason;
            previous = null;
            NeedsSave = true;
        }

        public void Save(string path)
        {
            LocalJson.Save(path, this);
            NeedsSave = false;
        }

        public static RunStatistics Load(string path, DateTime now)
        {
            RunStatistics saved;
            if (File.Exists(path))
            {
                using (var file = File.OpenRead(path))
                    saved = (RunStatistics)new DataContractJsonSerializer(typeof(RunStatistics)).ReadObject(file);
                if (saved == null) throw new InvalidDataException("累计统计数据无效。");
                saved.Validate();
                if (saved.Today != null && saved.Day != null)
                {
                    saved.Today.Validate();
                    saved.ChangeDay(now);
                    return saved;
                }
            }
            else
            {
                saved = new RunStatistics();
                ImportLogs(Path.GetDirectoryName(path), "????-??-??.log", saved);
            }
            saved.ChangeDay(now);
            ImportLogs(Path.GetDirectoryName(path), saved.Day + ".log", saved.Today);
            saved.NeedsSave = true;
            return saved;
        }

        // Legacy logs only have complete counts at stop time.
        private static void ImportLogs(string directory, string pattern, RunTotals sum)
        {
            if (!Directory.Exists(directory)) return;
            var files = Directory.GetFiles(directory, pattern);
            Array.Sort(files, StringComparer.Ordinal);
            var stop = new Regex(@"^(?<stop>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\.\d{3}  停止监测 原因=(?<reason>.*?) " +
                @"\| 用时=(?<time>[\d.:]+) \| 第 (?<rounds>\d{1,10}) 轮 Q=\k<rounds> E=(?<returns>\d{1,10}) " +
                @"[A-Z0-9]=(?<refreshes>\d{1,10}) 空格=(?<spaces>\d{1,10}) 最近结果=.* " +
                @"\| 成功=(?<successes>\d{1,10}) 失之交臂=(?<misses>\d{1,10}) 识别帧=(?<frames>\d{1,10}) " +
                @"公示读全=(?<readable>\d{1,10}) 跳过帧=(?<skipped>\d{1,10})$");
            foreach (string file in files)
            using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.Contains("停止监测 原因=")) continue;
                    var match = stop.Match(line);
                    var fields = match.Groups;
                    TimeSpan elapsed;
                    if (!match.Success || !TimeSpan.TryParseExact(fields["time"].Value, "c", CultureInfo.InvariantCulture, out elapsed))
                        continue;
                    sum.LastStop = fields["stop"].Value;
                    sum.LastReason = fields["reason"].Value;
                    sum.ElapsedTicks += elapsed.Ticks;
                    sum.Rounds += Int64.Parse(fields["rounds"].Value);
                    sum.Returns += Int64.Parse(fields["returns"].Value);
                    sum.Refreshes += Int64.Parse(fields["refreshes"].Value);
                    sum.Spaces += Int64.Parse(fields["spaces"].Value);
                    sum.Successes += Int64.Parse(fields["successes"].Value);
                    sum.Misses += Int64.Parse(fields["misses"].Value);
                    sum.Frames += Int64.Parse(fields["frames"].Value);
                    sum.ReadableRows += Int64.Parse(fields["readable"].Value);
                    sum.SkippedFrames += Int64.Parse(fields["skipped"].Value);
                }
            }
        }
    }

    internal static class LocalJson
    {
        internal static void Save(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            using (var file = File.Create(temp))
                new DataContractJsonSerializer(value.GetType()).WriteObject(file, value);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
    }
}
