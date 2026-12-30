using System;
using System.IO;
using System.Runtime.Serialization.Json;

namespace YanYun
{
    // One set of controls. Never persist a running/paused session or a purchase request.
    public sealed class LocalSettings
    {
        public string Item, Key;
        public int Mode, Category, Compare, Interval, Space, Delay, Idle;
        public decimal Floor, Amount;
        public bool Adaptive, Repeat, Overlay, Across, Return;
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
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            using (var file = File.Create(temp))
                new DataContractJsonSerializer(typeof(LocalSettings)).WriteObject(file, this);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
    }
}
