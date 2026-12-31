using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;

namespace YanYun
{
    public enum EntryStep { Back, Shop, Trade, Appearance, Recommended, Favorites, FavoritesTab,
        SelectItem, OpenListings, PublicTab, Ready, Unclear, DailyClaim, ProductCard, SearchGrid,
        RareTab, RareGrid }

    // Entry and recovery only. No refresh, purchase or confirmation keys here.
    public sealed class MarketNavigation
    {
        private readonly Reader reader;
        private bool seekRare;

        public MarketNavigation(string item = Reader.DefaultItem, bool rareFirst = false)
        {
            reader = new Reader(item);
            seekRare = rareFirst;
        }

        // The active tab has gold lettering. Check only after identifying its tab bar by text.
        private static bool Selected(Bitmap frame, int x, int y, int width)
        {
            int gold = 0;
            for (int i = x; i < x + width; i += 2)
                for (int j = y; j < y + 40; j += 2)
                {
                    Color p = frame.GetPixel(i * frame.Width / 2560, j * frame.Height / 1440);
                    if (p.R > 145 && p.G > 95 && p.R - p.B > 65 && ++gold >= 12) return true;
                }
            return false;
        }

        public EntryStep Identify(Bitmap frame)
        {
            Point unused;
            Rectangle view;
            return IdentifyLayout(frame, out unused, out view);
        }

        // Some clients stretch the UI, others keep a 16:9 panel centred or
        // anchored to the upper left. Require the same page checks in every view.
        public EntryStep IdentifyLayout(Bitmap frame, out Point position, out Rectangle view)
        {
            view = new Rectangle(Point.Empty, frame.Size);
            int w = Math.Min(frame.Width, (frame.Height * 16 + 4) / 9);
            int h = Math.Min(frame.Height, (frame.Width * 9 + 8) / 16);
            EntryStep best = Identify(frame, out position);
            if (frame.Width - w < 3 && frame.Height - h < 3) return best;
            if (best != EntryStep.Back && best != EntryStep.Unclear &&
                best != EntryStep.PublicTab && best != EntryStep.Ready) return best;

            int score = LayoutScore(frame, best);
            var centered = new Rectangle((frame.Width - w) / 2, (frame.Height - h) / 2, w, h);
            foreach (Rectangle candidate in new[] { centered, new Rectangle(0, 0, w, h),
                new Rectangle(frame.Width - w, frame.Height - h, w, h) })
            {
                if (score == FullLayoutScore) break;
                using (var panel = frame.Clone(candidate, frame.PixelFormat))
                {
                    Point point;
                    EntryStep step = Identify(panel, out point);
                    int quality = LayoutScore(panel, step);
                    if (quality <= score) continue;
                    best = step;
                    score = quality;
                    position = point;
                    view = candidate;
                }
            }
            return best;
        }

        private const int FullLayoutScore = 3 + 8 + 4 + 1 + 1;

        private int LayoutScore(Bitmap frame, EntryStep step)
        {
            if (step == EntryStep.Back) return 0;
            if (step == EntryStep.Unclear) return 1;
            if (step != EntryStep.Ready) return 2;
            Reading row = reader.PublicRow(frame);
            // Prefer readable sorting, then geometry, then row data. Missing digits
            // should not shift a centred panel to a different horizontal anchor.
            return 3 + (row.Order != ListingOrder.Unknown ? 8 : 0) +
                (SortIconAligned(frame) ? 4 : 0) +
                (row.Price.HasValue ? 1 : 0) + (!String.IsNullOrEmpty(row.Clock) ? 1 : 0);
        }

        // The two upright edges of the sort icon are stable even on an empty list.
        // This only ranks already verified public panels, never infers sort order.
        private static bool SortIconAligned(Bitmap frame)
        {
            foreach (int edge in new[] { 733, 763 })
            {
                int hits = 0;
                for (int y = 306; y <= 331; y += 2)
                    for (int x = edge - 2; x <= edge + 2; x++)
                    {
                        Color p = frame.GetPixel(x * frame.Width / 2560, y * frame.Height / 1440);
                        if (p.R < 100 || Math.Abs(p.R - p.B) > 24 || Math.Abs(p.G - p.B) > 24) continue;
                        hits++;
                        break;
                    }
                if (hits < 10) return false;
            }
            return true;
        }

        // Hover can color the text before a click. Require the active tab's underline.
        private static bool RareSelected(Bitmap frame)
        {
            for (int y = 273; y <= 278; y++)
            {
                int gold = 0;
                for (int x = 740; x < 890; x += 10)
                {
                    Color p = frame.GetPixel(x * frame.Width / 2560, y * frame.Height / 1440);
                    if (p.R > 125 && p.R - p.B > 40 && ++gold >= 10) return true;
                }
            }
            return false;
        }

        public EntryStep Identify(Bitmap frame, out Point position)
        {
            position = Point.Empty;
            if (reader.IsDailyClaim(frame)) return EntryStep.DailyClaim;
            if (reader.Region(frame, 1100, 40, 290, 80, 2).Contains("交易充值") ||
                reader.Region(frame, 1100, 40, 290, 80, 1).Contains("交易充值"))
            {
                if (!Selected(frame, 1128, 65, 85)) return EntryStep.Trade;
                string categories = reader.Region(frame, 465, 200, 725, 78, 1);
                bool rare = categories.Contains("珍品外观") ||
                    reader.Region(frame, 700, 196, 218, 82, 2) == "珍品外观";
                if (categories.Contains("外观推荐") || rare)
                {
                    bool onRare = rare && RareSelected(frame);
                    if (!onRare && seekRare) return rare ? EntryStep.RareTab : EntryStep.Unclear;
                    if (!onRare && !Selected(frame, 498, 221, 170)) return EntryStep.Recommended;
                    Point favorites;
                    position = reader.FindMarketLabel(frame, out favorites);
                    if (position.IsEmpty && onRare) position = reader.FindRareTitle(frame);
                    if (!position.IsEmpty) return EntryStep.ProductCard;
                    if (onRare) return EntryStep.RareGrid;
                    // Keep the original favorite route as a fallback for the original item only.
                    if (reader.Item == Reader.DefaultItem && !favorites.IsEmpty)
                    {
                        position = favorites;
                        return EntryStep.Favorites;
                    }
                    return rare ? EntryStep.RareTab : EntryStep.SearchGrid;
                }
                return EntryStep.Appearance;
            }
            if (reader.Region(frame, 1945, 530, 110, 80, 2).Contains("商店") &&
                reader.Region(frame, 2225, 382, 172, 82, 1).Contains("武林录"))
                return EntryStep.Shop;

            bool target = reader.IsTarget(frame);
            string header = reader.Region(frame, 180, 40, 430, 82, 1);
            if (header.Contains("我的关注") && header.Contains("心愿单"))
            {
                if (seekRare) return EntryStep.Back;
                if (!Selected(frame, 205, 65, 165)) return EntryStep.FavoritesTab;
                if (!target) return reader.Item == Reader.DefaultItem ? EntryStep.SelectItem : EntryStep.Back;
                // The market's actual 购买 button occupies the same position.
                return reader.Region(frame, 2345, 1310, 167, 68, 2) == "前往购买"
                    ? EntryStep.OpenListings : EntryStep.Unclear;
            }
            string tabs = reader.Region(frame, 232, 185, 510, 85, 2);
            if (target && (!tabs.Contains("公示") || !tabs.Contains("历史成交")))
                tabs = reader.Region(frame, 215, 178, 550, 100, 1);
            if (tabs.Contains("公示") && tabs.Contains("历史成交"))
            {
                if (!target) return EntryStep.Back;
                if (!Selected(frame, 405, 210, 98)) return EntryStep.PublicTab;
                // Hovering the tab also turns it gold. The list caption identifies the actual page.
                string caption = reader.ListCaption(frame);
                if (Reader.IsPublicCaption(caption)) return EntryStep.Ready;
                if (caption.Contains("优先选取最低价") || caption.Contains("选取最低价库存"))
                    return EntryStep.PublicTab;
                return EntryStep.Unclear;
            }
            return target ? EntryStep.Unclear : EntryStep.Back;
        }

        private Point Destination(EntryStep step, Point position, out string action)
        {
            switch (step)
            {
                case EntryStep.Shop: action = "打开商店"; return new Point(1930, 570);
                case EntryStep.Trade: action = "切换到交易"; return new Point(1170, 85);
                case EntryStep.Appearance: action = "切换到外观"; return new Point(210, 265);
                case EntryStep.Recommended: action = "切换到外观推荐"; return new Point(575, 240);
                case EntryStep.RareTab: action = "切换到珍品外观"; return new Point(810, 240);
                case EntryStep.ProductCard: action = "打开" + reader.Item; return position;
                case EntryStep.Favorites: action = "打开我的关注"; return position;
                case EntryStep.FavoritesTab: action = "切换到我的关注"; return new Point(283, 85);
                case EntryStep.SelectItem: action = "核对关注第二项"; return new Point(430, 555);
                case EntryStep.OpenListings: action = "打开" + reader.Item + "交易页"; return new Point(2400, 1342);
                case EntryStep.PublicTab: action = "切换到公示"; return new Point(450, 230);
                default: throw new ArgumentOutOfRangeException("step");
            }
        }

        // Sample the cards below the animated banner. Ignore small changes such as a hover border.
        private static int[] GridSample(Bitmap frame, Rectangle view)
        {
            var pixels = new int[200];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = frame.GetPixel(view.Left + (410 + i % 20 * 100) * view.Width / 2560,
                    view.Top + (680 + i / 20 * 60) * view.Height / 1440).G;
            return pixels;
        }

        private static bool SameGrid(int[] before, int[] after)
        {
            if (before == null) return false;
            int changes = 0;
            for (int i = 0; i < before.Length; i++)
                if (Math.Abs(before[i] - after[i]) > 12 && ++changes > 10) return false;
            return true;
        }

        public static bool ShouldTryRare(EntryStep step, int attempts)
        {
            return attempts >= 3 && (step == EntryStep.Favorites || step == EntryStep.FavoritesTab ||
                step == EntryStep.SelectItem || step == EntryStep.Recommended || step == EntryStep.ProductCard ||
                step == EntryStep.OpenListings);
        }

        public static bool ContinueSearch(ref bool up, ref int unchanged, int scrolls)
        {
            if (up && (unchanged >= 5 || scrolls >= 48))
            {
                up = false;
                unchanged = 0;
            }
            return unchanged < 5 && scrolls < 144;
        }

        private bool StillAt(Bitmap frame, EntryStep step, Point position)
        {
            Point current;
            return Identify(frame, out current) == step &&
                Math.Abs(position.X - current.X) <= 6 && Math.Abs(position.Y - current.Y) <= 6;
        }

        public void Enter(GameWindow game, Func<bool> stopped, Action<string> report, bool claimEnabled)
        {
            EntryStep? previous = null, sent = null;
            int backs = 0, attempts = 0;
            int scrolls = 0, unchanged = 0;
            bool up = true;
            int[] lastGrid = null;
            Point previousPosition = Point.Empty;
            Rectangle previousView = Rectangle.Empty;
            var sinceClick = Stopwatch.StartNew();
            bool opened = false, claimed = false;
            int scans = 0;
            while (++scans <= 100 && !stopped())
            {
                Rectangle area = game.NavigationBounds();
                if (area.IsEmpty && stopped()) return;
                if (area.IsEmpty) throw new InvalidOperationException("游戏已切出，停止导航。");
                EntryStep step;
                Point position;
                int[] grid = null;
                Rectangle view;
                using (var frame = game.CaptureClient())
                {
                    if (frame.Size != area.Size) throw new InvalidOperationException("游戏窗口尺寸已变化。");
                    step = IdentifyLayout(frame, out position, out view);
                    if (step == EntryStep.SearchGrid || step == EntryStep.RareGrid)
                        grid = GridSample(frame, view);
                }
                if (stopped()) return;
                if (game.NavigationBounds() != area) throw new InvalidOperationException("游戏已切出或移动，停止导航。");
                if (previous != step || previousView != view || step == EntryStep.Unclear ||
                    Math.Abs(previousPosition.X - position.X) > 6 || Math.Abs(previousPosition.Y - position.Y) > 6)
                {
                    previous = step;
                    previousView = view;
                    previousPosition = position;
                    Thread.Sleep(160);
                    continue;
                }
                game.SetLayout(area.Size, view);
                if (step == EntryStep.Ready)
                {
                    report("已确认" + reader.Item + "公示页 识别区域=" + view);
                    return;
                }
                if (step == EntryStep.RareTab || step == EntryStep.RareGrid ||
                    (step == EntryStep.Back && (sent == EntryStep.Favorites || sent == EntryStep.SelectItem)))
                    seekRare = true;
                if (grid != null && !opened)
                {
                    unchanged = SameGrid(lastGrid, grid) ? unchanged + 1 : 0;
                    if (!ContinueSearch(ref up, ref unchanged, scrolls))
                    {
                        if (step == EntryStep.RareGrid)
                            throw new InvalidOperationException("珍品外观未找到「" + reader.Item + "」，请检查全名或手动打开公示页。");
                        seekRare = true;
                        scrolls = unchanged = 0;
                        up = true;
                        lastGrid = null;
                        previous = null;
                        report("外观推荐未找到，转到珍品外观");
                        continue;
                    }
                    report((seekRare ? "珍品外观 " : "外观推荐 ") + (up ? "向上找 " : "向下找 ") +
                        reader.Item + " " + (scrolls + 1));
                    if (game.ScrollMarket(area, up, stopped, frame => StillAt(frame, step, Point.Empty)))
                    {
                        scans--;
                        scrolls++;
                        lastGrid = grid;
                    }
                    for (int i = 0; i < 22 && !stopped(); i++) Thread.Sleep(50);
                    continue;
                }
                if (step == EntryStep.DailyClaim)
                {
                    if (!claimEnabled)
                    {
                        report("请手动处理月卡领取弹窗");
                        scans--;
                    }
                    else if (!claimed && game.ClaimDaily(stopped))
                    {
                        claimed = true;
                        report("已按领取，复核交易页");
                    }
                    Thread.Sleep(200);
                    continue;
                }
                // Allow the UI to settle, then retry only a freshly confirmed destination.
                if (opened && (step == EntryStep.Back || grid != null || step == EntryStep.RareTab) &&
                    sinceClick.ElapsedMilliseconds >= 2500)
                {
                    opened = false;
                    seekRare = true;
                    previous = null;
                    continue;
                }
                if ((opened && step != EntryStep.PublicTab && step != EntryStep.OpenListings && step != EntryStep.ProductCard) ||
                    (sent == step && step != EntryStep.Back && sinceClick.ElapsedMilliseconds < 2000))
                {
                    Thread.Sleep(160);
                    continue;
                }
                if (step == EntryStep.Back && ++backs > 6)
                    throw new InvalidOperationException("返回次数已达上限，请检查游戏画面。");
                if (step == EntryStep.Back)
                {
                    report("返回上一级");
                    if (stopped()) return;
                    game.Tap('\x1b');
                }
                else
                {
                    string action;
                    Point point = Destination(step, position, out action);
                    if (sent != step) attempts = 0;
                    if (!seekRare && ShouldTryRare(step, attempts))
                    {
                        report("未能打开「" + reader.Item + "」，改从珍品外观查找");
                        seekRare = true;
                        opened = false;
                        previous = sent = null;
                        attempts = scrolls = unchanged = 0;
                        up = true;
                        lastGrid = null;
                        continue;
                    }
                    int limit = step == EntryStep.RareTab || (seekRare && step == EntryStep.ProductCard) ? 6 : 3;
                    if (++attempts > limit)
                        throw new InvalidOperationException(action + "未生效，请检查页面或手动打开目标公示页。");
                    report(attempts == 1 ? action : action + " 重试 " + attempts + "/" + limit);
                    Func<Bitmap, bool> verify = null;
                    if (step == EntryStep.OpenListings || step == EntryStep.PublicTab ||
                        step == EntryStep.Favorites || step == EntryStep.ProductCard || step == EntryStep.RareTab ||
                        step == EntryStep.SelectItem || attempts > 1)
                        verify = frame => StillAt(frame, step, position);
                    if (!game.Click(area, point.X, point.Y, stopped, verify))
                    {
                        if (stopped()) return;
                        report("点击未生效，复核画面");
                    }
                    else if (step == EntryStep.OpenListings || step == EntryStep.ProductCard) opened = true;
                    sinceClick.Restart();
                }
                sent = step;
                previous = null;
                for (int i = 0; i < 14 && !stopped(); i++) Thread.Sleep(50);
            }
            if (!stopped()) throw new TimeoutException("未能确认" + reader.Item + "公示页，已停止。");
        }
    }
}
