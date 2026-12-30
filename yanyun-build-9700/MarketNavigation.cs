using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;

namespace YanYun
{
    public enum EntryStep { Back, Shop, Trade, Appearance, Recommended, Favorites, FavoritesTab,
        SelectItem, OpenListings, PublicTab, Ready, Unclear, DailyClaim, ProductCard, SearchGrid }

    // Entry and recovery only. No refresh, purchase or confirmation keys here.
    public sealed class MarketNavigation
    {
        private readonly Reader reader;

        public MarketNavigation(string item = Reader.DefaultItem)
        {
            reader = new Reader(item);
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
            return Identify(frame, out unused);
        }

        public EntryStep Identify(Bitmap frame, out Point position)
        {
            position = Point.Empty;
            if (reader.IsDailyClaim(frame)) return EntryStep.DailyClaim;
            if (reader.Region(frame, 1100, 40, 290, 80, 2).Contains("交易充值"))
            {
                if (!Selected(frame, 1128, 65, 85)) return EntryStep.Trade;
                if (reader.Region(frame, 465, 200, 725, 78, 1).Contains("外观推荐"))
                {
                    if (!Selected(frame, 498, 221, 170)) return EntryStep.Recommended;
                    Point favorites;
                    position = reader.FindMarketLabel(frame, out favorites);
                    if (!position.IsEmpty) return EntryStep.ProductCard;
                    // Keep the original favorite route as a fallback for the original item only.
                    if (reader.Item == Reader.DefaultItem && !favorites.IsEmpty)
                    {
                        position = favorites;
                        return EntryStep.Favorites;
                    }
                    return EntryStep.SearchGrid;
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
                if (!Selected(frame, 205, 65, 165)) return EntryStep.FavoritesTab;
                if (!target) return reader.Item == Reader.DefaultItem ? EntryStep.SelectItem : EntryStep.Back;
                // The market's actual 购买 button occupies the same position.
                return reader.Region(frame, 2345, 1310, 167, 68, 2) == "前往购买"
                    ? EntryStep.OpenListings : EntryStep.Unclear;
            }
            string tabs = reader.Region(frame, 232, 185, 510, 85, 2);
            if (tabs.Contains("公示") && tabs.Contains("历史成交"))
            {
                if (!target) return EntryStep.Back;
                if (!Selected(frame, 405, 210, 98)) return EntryStep.PublicTab;
                // Hovering the tab also turns it gold. The list caption identifies the actual page.
                string caption = reader.Region(frame, 150, 280, 430, 65, 2);
                if (caption.Contains("公示结束")) return EntryStep.Ready;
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
        private static int[] GridSample(Bitmap frame)
        {
            var pixels = new int[200];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = frame.GetPixel((410 + i % 20 * 100) * frame.Width / 2560,
                    (680 + i / 20 * 60) * frame.Height / 1440).G;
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

        private bool StillAt(Bitmap frame, EntryStep step, Point position)
        {
            Point current;
            return Identify(frame, out current) == step &&
                Math.Abs(position.X - current.X) <= 6 && Math.Abs(position.Y - current.Y) <= 6;
        }

        public void Enter(GameWindow game, Func<bool> stopped, Action<string> report)
        {
            EntryStep? previous = null, sent = null;
            int backs = 0, attempts = 0;
            int scrolls = 0, unchanged = 0;
            bool up = true;
            int[] lastGrid = null;
            Point previousPosition = Point.Empty;
            var sinceClick = Stopwatch.StartNew();
            bool opened = false, claimed = false;
            for (int scan = 0; scan < 40 + scrolls && !stopped(); scan++)
            {
                Rectangle area = game.NavigationBounds();
                if (area.IsEmpty && stopped()) return;
                if (area.IsEmpty) throw new InvalidOperationException("游戏已切出，停止导航。");
                EntryStep step;
                Point position;
                int[] grid = null;
                using (var frame = game.Capture())
                {
                    if (frame.Size != area.Size) throw new InvalidOperationException("游戏窗口尺寸已变化。");
                    step = Identify(frame, out position);
                    if (step == EntryStep.SearchGrid) grid = GridSample(frame);
                }
                if (stopped()) return;
                if (game.NavigationBounds() != area) throw new InvalidOperationException("游戏已切出或移动，停止导航。");
                if (previous != step || step == EntryStep.Unclear ||
                    Math.Abs(previousPosition.X - position.X) > 6 || Math.Abs(previousPosition.Y - position.Y) > 6)
                {
                    previous = step;
                    previousPosition = position;
                    Thread.Sleep(160);
                    continue;
                }
                if (step == EntryStep.Ready) { report("已确认" + reader.Item + "公示页"); return; }
                if (step == EntryStep.SearchGrid && !opened)
                {
                    unchanged = SameGrid(lastGrid, grid) ? unchanged + 1 : 0;
                    if (up && (unchanged >= 2 || scrolls >= 16))
                    {
                        up = false;
                        unchanged = 0;
                    }
                    if (unchanged >= 2 || scrolls >= 48)
                        throw new InvalidOperationException("外观推荐未找到「" + reader.Item + "」，请检查全名或手动打开公示页。");
                    report((up ? "向上找 " : "向下找 ") + reader.Item + " " + (scrolls + 1));
                    if (game.ScrollMarket(area, up, stopped, frame => Identify(frame) == EntryStep.SearchGrid))
                    {
                        scrolls++;
                        lastGrid = grid;
                    }
                    for (int i = 0; i < 12 && !stopped(); i++) Thread.Sleep(50);
                    continue;
                }
                if (step == EntryStep.DailyClaim)
                {
                    if (!claimed && game.ClaimDaily(stopped))
                    {
                        claimed = true;
                        report("已按领取，复核交易页");
                    }
                    Thread.Sleep(200);
                    continue;
                }
                // Allow the UI to settle, then retry only a freshly confirmed destination.
                if ((opened && step != EntryStep.PublicTab && step != EntryStep.OpenListings) ||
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
                    if (++attempts > 3)
                        throw new InvalidOperationException(action + "连续三次未生效，请检查页面和关注列表。");
                    report(attempts == 1 ? action : action + " 重试 " + attempts + "/3");
                    Func<Bitmap, bool> verify = null;
                    if (step == EntryStep.OpenListings || step == EntryStep.PublicTab ||
                        step == EntryStep.Favorites || step == EntryStep.ProductCard || attempts > 1)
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
