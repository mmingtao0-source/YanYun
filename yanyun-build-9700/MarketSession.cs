using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace YanYun
{
    // One session per Start. Only the OCR worker owns the bitmap.
    internal sealed class MarketSession
    {
        private readonly GameWindow game;
        private readonly Reader reader;
        private readonly Cycle cycle;
        private readonly Action<string> log;
        private readonly string directory;
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private readonly HashSet<string> captured = new HashSet<string>();
        private long nextList;
        private Reading previous;
        private long previousAt;
        private int lastRound, lastIndex;
        private int pending;
        private bool checkedSort;
        private const long MaxBytes = 50L * 1024 * 1024;
        public volatile Reading Listings;
        public volatile string Verification = "等待公示";
        public volatile string Page = "识别中";
        public volatile int ScanMs;

        public MarketSession(GameWindow window, string item, Cycle current, Action<string> write, string screenshots)
        {
            game = window;
            reader = new Reader(item);
            cycle = current;
            cycle.PublishListings = Publish;
            log = write;
            directory = screenshots;
        }

        private Reading Sample()
        {
            using (var frame = game.Capture())
            {
                var row = reader.PublicRow(frame, true);
                if (row.Page != MarketPage.Public || !reader.IsTarget(frame)) return new Reading();
                reader.FillListings(frame, row);
                return row;
            }
        }

        private Reading WaitOrder(ListingOrder expected, Func<bool> stopped)
        {
            // The caption flips before the server replaces the old list.
            Reading prior = null;
            for (int i = 0; i < 6 && !stopped(); i++)
            {
                for (int j = 0; j < (i == 0 ? 13 : 3) && !stopped(); j++) Thread.Sleep(50);
                if (stopped()) break;
                Reading row = Sample();
                if (row.Order != expected) { prior = null; continue; }
                if (prior != null)
                {
                    bool stable = true;
                    int matches = 0;
                    for (int j = 0; j < 5; j++)
                    {
                        if (!row.PublicPrices[j].HasValue || !prior.PublicPrices[j].HasValue) continue;
                        if (row.PublicPrices[j] != prior.PublicPrices[j]) stable = false;
                        else matches++;
                    }
                    if (stable && matches > 0) return row;
                }
                prior = row;
            }
            return null;
        }

        // Only switch once on entry, away from the last two minutes. The normal cycle
        // also rechecks the actual time sort and repairs it after a missed toggle.
        public void VerifySort(Func<bool> stopped, Action<string> report)
        {
            previous = Listings = null;
            nextList = 0;
            if (stopped() || checkedSort) return;
            var first = Sample();
            if (stopped()) return;
            if (first.Order == ListingOrder.Unknown || (first.Order == ListingOrder.Time && String.IsNullOrEmpty(first.Clock)))
                first = WaitOrder(ListingOrder.Time, stopped) ?? first;
            if (first.Order == ListingOrder.Time &&
                (String.IsNullOrEmpty(first.Clock) || String.CompareOrdinal(first.Clock, "00:02") <= 0))
            {
                Verification = "时间排序 · 跳过切换";
                return;
            }
            if (first.Order == ListingOrder.Unknown) return;
            report("核对价格排序");
            Reading prices = first;
            if (first.Order == ListingOrder.Time)
            {
                if (!game.ChangeOrder(stopped, reader.Item, ListingOrder.Time)) return;
                prices = WaitOrder(ListingOrder.Price, stopped);
            }
            if (stopped() || prices == null) { Verification = "价格排序未确认"; return; }
            // Identical top rows may be cached. Refresh only on a verified public page.
            if (first.Order == ListingOrder.Time && first.PublicPrices[0] == prices.PublicPrices[0] &&
                first.PublicPrices[1] == prices.PublicPrices[1] && !stopped())
            {
                var current = Sample();
                if (!stopped() && current.Order == ListingOrder.Price)
                {
                    game.Tap(cycle.RefreshKey);
                    prices = WaitOrder(ListingOrder.Price, stopped) ?? prices;
                }
            }
            report("复核时间排序");
            // A transition or animated effect may obscure just the revalidation frame.
            // Retry only a rejected click, never repeat an accepted toggle.
            bool switched = false;
            for (int i = 0; i < 4 && !stopped() && !switched; i++)
            {
                Thread.Sleep(160);
                switched = game.ChangeOrder(stopped, reader.Item, ListingOrder.Price);
            }
            if (!switched) { Verification = "等待时间排序"; return; }
            var times = WaitOrder(ListingOrder.Time, stopped);
            if (times == null || stopped()) { Verification = "等待时间排序"; return; }
            checkedSort = true;
            // Different top fives are expected. Check ordering independently and
            // distinguish a matching listing from two valid non-overlapping lists.
            int pricePairs = 0, timePairs = 0;
            for (int i = 1; i < 5; i++)
            {
                if (prices.PublicPrices[i-1].HasValue && prices.PublicPrices[i].HasValue)
                    pricePairs += prices.PublicPrices[i-1] <= prices.PublicPrices[i] ? 1 : -5;
                if (!String.IsNullOrEmpty(times.PublicClocks[i-1]) && !String.IsNullOrEmpty(times.PublicClocks[i]))
                    timePairs += Minutes(times.PublicClocks[i-1]) <= Minutes(times.PublicClocks[i]) ? 1 : -5;
            }
            bool match = false;
            for (int i = 0; i < prices.PublicPrices.Length; i++)
                if (times.Price.HasValue && prices.PublicPrices[i] == times.Price &&
                    !String.IsNullOrEmpty(times.Clock) && prices.PublicClocks[i] == times.Clock)
                    match = true;
            bool same = String.Join("/", prices.PublicPrices) == String.Join("/", times.PublicPrices);
            Verification = same ? "两序同价 · 时间排序" :
                pricePairs <= 0 || timePairs <= 0 ? "时间排序 · 部分读数缺失" :
                match ? "双排序 · 首行匹配" : "双排序已核对";
            log(Verification + " 价格序=" + String.Join("/", prices.PublicPrices) +
                " 时间序=" + String.Join("/", times.PublicPrices));
            Publish(cycle.ReviewClocks(times, 0));
        }

        // Never feed display history back into the decision frame. On a jumping
        // value wait for a matching second sample instead of showing a false price.
        private void Publish(Reading row)
        {
            // Fast scans have only the three decision rows. They must pass the
            // same review as full scans before the dashboard sees them.
            if (row.Stock == null)
            {
                if (row.PublicPrices == null || row.PublicClocks == null) return;
                var quick = new Reading { PublicPrices = new decimal?[5], PublicClocks = new string[5],
                    HeldClocks = row.HeldClocks, Stock = new int?[5], SampleTime = DateTime.Now.ToString("HH:mm:ss") };
                Array.Copy(row.PublicPrices, quick.PublicPrices, 3);
                Array.Copy(row.PublicClocks, quick.PublicClocks, 3);
                var prior = Listings;
                if (prior != null && row.HeldClocks != null && row.HeldClocks[0] != null)
                {
                    // A spurious terminal clock skipped rows four and five.
                    // Retain their text only, never prices or decision clocks.
                    quick.HeldClocks = (string[])row.HeldClocks.Clone();
                    for (int i = 3; i < 5; i++)
                    {
                        string time = (prior.HeldClocks == null ? null : prior.HeldClocks[i]) ?? prior.PublicClocks[i];
                        if (!String.IsNullOrEmpty(time)) quick.HeldClocks[i] = time;
                    }
                }
                Listings = quick;
                return;
            }
            long now = watch.ElapsedMilliseconds;
            var display = new Reading { PublicPrices = (decimal?[])row.PublicPrices.Clone(),
                PublicClocks = row.PublicClocks, HeldClocks = row.HeldClocks, Stock = row.Stock, SampleTime = row.SampleTime };
            bool retry = row.HeldClocks != null;
            // A price without a clock (or vice versa) can be a transient effect.
            // Sample again soon, without borrowing a previous frame for decisions.
            for (int i = 0; i < 5; i++)
            {
                bool hasClock = !String.IsNullOrEmpty(row.PublicClocks[i]);
                if (row.PublicPrices[i].HasValue != hasClock) retry = true;
            }
            if (previous != null && now - previousAt <= 4500)
            {
                for (int i = 0; i < 5; i++)
                {
                    if (previous.PublicPrices[i].HasValue && previous.PublicPrices[i] != row.PublicPrices[i])
                    {
                        display.PublicPrices[i] = null;
                        retry = true;
                    }
                }
            }
            previous = row;
            previousAt = now;
            Listings = display;
            nextList = now + (retry ? 500 : 2000);
        }

        private static int Minutes(string value)
        {
            return Int32.Parse(value.Substring(0, 2)) * 60 + Int32.Parse(value.Substring(3, 2));
        }

        // Called between scans, never during sale/return. Re-evaluate the whole client
        // without navigating or feeding this calibration frame to the purchase cycle.
        public string RecheckLayout()
        {
            previous = Listings = null;
            nextList = 0;
            Verification = "等待公示";
            using (var frame = game.CaptureClient())
            {
                Point point;
                Rectangle view;
                if (new MarketNavigation(reader.Item).IdentifyLayout(frame, out point, out view) != EntryStep.Ready)
                    return "等待目标公示页";
                using (var panel = frame.Clone(view, frame.PixelFormat))
                {
                    var row = reader.PublicRow(panel);
                    if (row.Order == ListingOrder.Unknown) return "等待确认公示排序";
                }
                game.SetLayout(frame.Size, view);
                return "重新定位公示列表 " + view;
            }
        }

        public Reading Inspect(bool buying)
        {
            long start = watch.ElapsedMilliseconds;
            bool returning = cycle.Returning;
            using (Bitmap frame = game.Capture(waitForLayout: !buying && !returning))
            {
                if (frame == null)
                {
                    previous = Listings = null;
                    Page = "窗口尺寸已变化";
                    Verification = "等待重新定位";
                    return new Reading { Diagnostic = Page };
                }
                var row = buying ? reader.SaleRow(frame, true) : reader.PublicRow(frame, returning);
                bool knownPage = row.Page != MarketPage.Unknown;
                if (knownPage && !reader.IsTarget(frame))
                {
                    previous = Listings = null;
                    Page = "待核对商品";
                    return new Reading { Overlay = row.Overlay, UnconfirmedResult = row.Result,
                        Diagnostic = "未确认商品名称 " + reader.Item };
                }
                Page = row.Overlay == MarketOverlay.PurchaseConfirm ? "确认弹窗" :
                    row.Overlay == MarketOverlay.Waiting ? "等待结果" :
                    row.Page == MarketPage.Public ? "公示" : row.Page == MarketPage.OnSale ? "在售" : "复核中";
                if (!buying && !returning && row.Order == ListingOrder.Time)
                {
                    if (Verification == "等待公示" || Verification == "等待时间排序" ||
                        Verification == "等待重新定位") Verification = "时间排序";
                    if (row.Clock != "00:00" && row.Clock != "00:01" && start >= nextList)
                        reader.FillListings(frame, row);
                }
                else if (!buying && !returning)
                {
                    previous = Listings = null;
                    nextList = 0;
                    Verification = "等待时间排序";
                }
                if (buying || returning) Record(frame, row);
                ScanMs = (int)(watch.ElapsedMilliseconds - start);
                return row;
            }
        }

        private void Record(Bitmap frame, Reading row)
        {
            if (lastRound != cycle.Rounds || lastIndex != cycle.ListingNumber)
            {
                captured.Clear();
                lastRound = cycle.Rounds;
                lastIndex = cycle.ListingNumber;
            }
            string tag = row.Overlay == MarketOverlay.Reward ? "获得" :
                row.Overlay == MarketOverlay.PurchaseConfirm ? "购买确认" :
                row.Overlay == MarketOverlay.Waiting ? "等待结果" :
                row.Overlay == MarketOverlay.Duplicate ? "重复提交" :
                !String.IsNullOrEmpty(row.Result) ? row.Result :
                row.TooFast ? "刷新过快" : row.PriceConflict ? "价格冲突" :
                row.Page == MarketPage.OnSale && row.Price.HasValue ? "首次售价" :
                row.Page == MarketPage.Unknown ? "页面未识别" : null;
            if (tag == null || !captured.Add(tag)) return;
            string name = "YY1-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + lastRound + "-" + lastIndex + "-" + tag;
            log("节点 " + name + " Q后约" + cycle.RoundMilliseconds + "ms 金额=" + row.Price);
            if (directory == null) return;
            if (Interlocked.Increment(ref pending) > 3)
            {
                Interlocked.Decrement(ref pending);
                log("截图队列已满，跳过 " + name);
                return;
            }
            bool price = tag == "首次售价" || tag == "价格冲突";
            var crop = new Bitmap(price ? 425 : 720, price ? 160 : 490);
            using (var g = Graphics.FromImage(crop))
                g.DrawImage(frame, new Rectangle(Point.Empty, crop.Size),
                    (price ? 110 : 560) * frame.Width / 2560, (price ? 210 : 70) * frame.Height / 1440,
                    crop.Width * 2 * frame.Width / 2560, crop.Height * 2 * frame.Height / 1440, GraphicsUnit.Pixel);
            Task.Run(() => {
                try
                {
                    using (crop)
                    using (var stream = new MemoryStream())
                    {
                        crop.Save(stream, ImageFormat.Jpeg);
                        WriteShot(directory, name, stream, MaxBytes);
                    }
                }
                catch (Exception e) { log("保存截图失败 " + e.Message); }
                finally { Interlocked.Decrement(ref pending); }
            });
        }

        private static readonly object capturedFiles = new object();
        private static readonly Regex ShotName = new Regex(
            @"^YY1-\d{8}-\d{6}-\d{3}-\d+-[123]-(获得|抢购成功|失之交臂|购买确认|等待结果|重复提交|刷新过快|价格冲突|首次售价|页面未识别)\.jpg$");

        internal static void WriteShot(string folder, string name, MemoryStream data, long limit)
        {
            string fileName = name + ".jpg";
            if (!ShotName.IsMatch(fileName) || data.Length > limit) throw new IOException("截图名称或大小异常");
            lock (capturedFiles)
            {
                var dir = Directory.CreateDirectory(folder);
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("截图目录不可为链接");
                var shots = new List<FileInfo>();
                long size = data.Length;
                foreach (FileInfo shot in dir.EnumerateFiles("YY1-*.jpg"))
                {
                    if (!ShotName.IsMatch(shot.Name) || (shot.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    shots.Add(shot);
                    size += shot.Length;
                }
                shots.Sort((a, b) => String.CompareOrdinal(a.Name, b.Name));
                foreach (var shot in shots)
                {
                    if (size <= limit) break;
                    long bytes = shot.Length;
                    shot.Delete();
                    size -= bytes;
                }
                using (var file = new FileStream(Path.Combine(folder, fileName), FileMode.CreateNew))
                    data.WriteTo(file);
            }
        }
    }
}
