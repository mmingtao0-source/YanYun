using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace YanYun
{
    // The state machine uses the configured key output. Tests supply a recording delegate.
    public sealed class Cycle
    {
        // Q and E switch tabs and cannot also serve as the refresh key.
        public const string RefreshKeys = "ABCDFGHIJKLMNOPRSTUVWXYZ0123456789";
        private readonly Action<char> tap;
        private readonly Action<char> tapWithSpace;
        private readonly Func<bool> selectTimeOrder;
        private readonly Func<bool> cancelDialog;
        private readonly Func<bool> claimDaily;
        private bool cancelSent, dailyClaimSent;
        private bool priceOrderSeen, sortRequested;
        private readonly bool repeatSuccess;
        private readonly int spaceMs, refreshMs;
        private readonly decimal target;
        private readonly bool ceiling;
        private long nextRefresh, nextSpace;
        private readonly int startDelayMs;
        private readonly decimal minimum;
        private readonly bool adaptive;
        private long roundStarted, startKeys, lastWarning;
        private int cleanRefreshes;
        private bool warningVisible;
        private decimal? dialogPrice;
        private long dialogScan;
        private long retryDialogAt;
        private const int DialogRetryMs = 1500;
        private const int MaxDialogGapMs = 800;
        public int CurrentRefreshMs { get; private set; }
        public int Warnings { get; private set; }
        public string Timing { get; private set; }
        public int ListingNumber { get { return groupIndex + 1; } }
        internal int ListingCount { get { var group = groupDue; return group == null ? 1 : group.Length; } }
        internal Reading TriggerRows { get; private set; }
        internal long EstimatedDueMs { get; private set; }
        public long SilenceLeft { get { return Buying ? Math.Max(0, startKeys - roundStarted - RoundMilliseconds) : 0; } }
        public bool Locked { get { return Buying || Returning || eligibleFrames > 0; } }
        private const int MinimumSaleMs = 70000;
        private const int WaitTimeoutMs = 70000;
        private const int GroupResultGraceMs = 10000;
        private const int MaxSaleScanAgeMs = 500;
        private long waitDeadline, pressDeadline;
        private bool saleObscured;
        private long saleScan;
        private bool canPressSpace, attempted, priceBlocked, priceConflict, sawWaiting;
        private int eligibleFrames;
        private decimal? lastRoundPrice;
        private long lastReading;
        internal bool Returning { get; private set; }
        private long nextReturn;
        private bool refreshAfterReturn;
        private Reading previousEligible;
        private readonly MinuteHistory[] history = new MinuteHistory[3];
        private readonly RowClock[] clocks = new RowClock[5];
        internal Action<Reading> PublishListings;
        private decimal? historyPrice;
        private long[] groupDue;
        private int groupIndex, clearSaleFrames;
        private bool betweenResults;
        internal bool GroupActive { get { return Buying && groupDue != null; } }
        public string GroupDecision { get; private set; }

        public bool Buying { get; private set; }
        public bool Waiting { get { return waitDeadline != 0; } }
        public char RefreshKey { get; private set; }
        public bool Finished { get; private set; }
        public int Rounds { get; private set; }
        public long RoundMilliseconds { get; private set; }
        public string FirstRow { get; private set; }
        public int Returns { get; private set; }
        public int Frames { get; private set; }
        public int ReadableRows { get; private set; }
        public int SkippedFrames { get; private set; }
        public int Successes { get; private set; }
        public int Misses { get; private set; }
        public int Refreshes { get; private set; }
        public int Spaces { get; private set; }
        public string LastResult { get; private set; }
        public string Clock { get; private set; }
        private string lastDisplayClock;
        private decimal? lastDisplayPrice;
        private long displayUntil;
        public string DisplayClock { get; private set; }
        public decimal? Price { get; private set; }
        public string Status { get; private set; }

        public Cycle(Action<char> tap, bool repeatSuccess, int spaceMs, decimal target, bool ceiling,
            int refreshMs = 600, char refreshKey = 'T', Func<bool> selectTimeOrder = null,
            Func<bool> cancelAfterMiss = null, Action<char> tapWithSpace = null, Func<bool> claimDaily = null,
            int delaySeconds = 0, decimal minimum = 0M, bool adaptive = false)
        {
            if (refreshMs < 1 || refreshMs > 60000) throw new ArgumentOutOfRangeException("refreshMs");
            if (RefreshKeys.IndexOf(refreshKey) < 0) throw new ArgumentOutOfRangeException("refreshKey");
            if (delaySeconds < 0 || delaySeconds > 65) throw new ArgumentOutOfRangeException("delaySeconds");
            if (minimum < 0 || minimum > target) throw new ArgumentOutOfRangeException("minimum");
            startDelayMs = delaySeconds * 1000;
            this.minimum = minimum;
            this.adaptive = adaptive;
            CurrentRefreshMs = this.refreshMs = refreshMs;
            RefreshKey = refreshKey;
            this.tap = tap;
            this.tapWithSpace = tapWithSpace ?? (key => { tap(key); tap(' '); });
            this.selectTimeOrder = selectTimeOrder;
            this.cancelDialog = cancelAfterMiss;
            this.claimDaily = claimDaily;
            this.repeatSuccess = repeatSuccess;
            this.spaceMs = spaceMs;
            this.target = target;
            this.ceiling = ceiling;
            Status = "等待公示页面";
            DisplayClock = Clock = "--:--";
            LastResult = "暂无";
        }

        public void ResetCountdown()
        {
            eligibleFrames = 0;
            previousEligible = null;
            priceOrderSeen = false;
        }

        internal void LeavePublicPage()
        {
            ResetCountdown();
            ClearHistory();
            sortRequested = false;
            Price = null;
            lastDisplayClock = null;
            DisplayClock = Clock = "--:--";
            FirstRow = null;
            Timing = null;
            EstimatedDueMs = 0;
        }

        public bool Eligible(decimal? price)
        {
            return price.HasValue && price.Value >= minimum && (ceiling ? price.Value <= target : price.Value == target);
        }

        public bool GoodPrice(decimal? price)
        {
            return price > 0 && price <= target * 0.95M;
        }

        // Display only. GroupSchedule still requires two actual trigger frames.
        public int PreviewCount(Reading rows)
        {
            if (rows == null || rows.PublicPrices == null || rows.PublicClocks == null) return 0;
            int count = 0, first = 0, previous = 0;
            while (count < 3 && count < rows.PublicPrices.Length && count < rows.PublicClocks.Length)
            {
                int minutes = ParseClockMinutes(rows.PublicClocks[count]);
                if (count == 0) first = minutes;
                if (minutes < previous || minutes - first > 1 || !Eligible(rows.PublicPrices[count])) break;
                previous = minutes;
                count++;
            }
            return count;
        }

        internal void InvalidateSamples()
        {
            if (!Buying && !Returning) LeavePublicPage();
            saleObscured = true;
            canPressSpace = false;
            dialogPrice = null;
            retryDialogAt = 0;
            clearSaleFrames = 0;
        }

        // HH:mm only gives a one-minute window. A confirmed minute change
        // narrows it to the first scan showing the lower value.
        private struct MinuteHistory
        {
            private int stable, candidate;
            private long lastSeen, candidateAt, estimated;
            private bool initialized, pending;

            public void Track(int minutes, long scanned)
            {
                if (minutes < 0) return;
                if (initialized && minutes == stable)
                {
                    lastSeen = scanned;
                    pending = false;
                    return;
                }
                // A short OCR gap after the change must not move the boundary.
                if (!pending || candidate != minutes || scanned - candidateAt > 10000)
                {
                    candidate = minutes;
                    candidateAt = scanned;
                    pending = true;
                    return;
                }
                estimated = initialized && stable == minutes + 1 && candidateAt - lastSeen <= 5000
                    ? candidateAt + minutes * 60000L : 0;
                stable = minutes;
                lastSeen = scanned;
                initialized = true;
                pending = false;
            }

            public long Due(int minutes, long scanned)
            {
                long latest = scanned + minutes * 60000L;
                return stable == minutes && estimated > 0 && estimated > latest - 60000 && estimated <= latest
                    ? estimated : latest;
            }
        }

        private void ClearHistory()
        {
            Array.Clear(history, 0, history.Length);
            Array.Clear(clocks, 0, clocks.Length);
            historyPrice = null;
        }

        // Compare with the last accepted sample, never the last OCR attempt.
        private struct RowClock
        {
            private string accepted, candidate;
            private decimal? candidatePrice;
            private bool hasPriceSample;
            private int repeats;
            private long lastAccepted, lastCandidate;

            public void Interrupt() { repeats = 0; }

            public string Review(string value, decimal? price, bool scannedPrice, long scanned, out bool replaced)
            {
                replaced = false;
                int minutes = ParseClockMinutes(value);
                if (minutes < 0) { Interrupt(); return null; }
                int drop = ParseClockMinutes(accepted) - minutes;
                if (accepted != null && (drop < 0 || drop > 1 + (scanned - lastAccepted) / 60000))
                {
                    // Clock-only scans omit lower-row prices. Keep the last known
                    // candidate price so a real price change still breaks the run.
                    if (candidate != value || scanned - lastCandidate > 4500 ||
                        (scannedPrice && hasPriceSample && candidatePrice != price))
                        repeats = 0;
                    candidate = value;
                    if (repeats == 0) hasPriceSample = false;
                    if (scannedPrice) { candidatePrice = price; hasPriceSample = true; }
                    lastCandidate = scanned;
                    if (++repeats < 3) return accepted;
                    replaced = true;
                }
                accepted = value;
                lastAccepted = scanned;
                repeats = 0;
                return null;
            }
        }

        internal Reading ReviewClocks(Reading frame, long scanned)
        {
            Reading reviewed = frame;
            int count = Math.Min(clocks.Length, frame.PublicClocks == null ? 1 : frame.PublicClocks.Length);
            for (int i = 0; i < Math.Max(3, count); i++)
            {
                string value = i == 0 ? frame.Clock : i < count ? frame.PublicClocks[i] : null;
                bool scannedPrice = i == 0 || (frame.PublicPrices != null && i < frame.PublicPrices.Length);
                decimal? price = i == 0 ? frame.Price : scannedPrice ? frame.PublicPrices[i] : null;
                bool replaced;
                string held = clocks[i].Review(value, price, scannedPrice, scanned, out replaced);
                if (replaced && i < history.Length) history[i] = new MinuteHistory();
                if (held == null) continue;
                if (reviewed == frame) reviewed = frame.CopyForClockReview();
                reviewed.HeldClocks[i] = held;
                if (i == 0) reviewed.Clock = "";
                if (frame.PublicClocks != null && i < count) reviewed.PublicClocks[i] = "";
            }
            return reviewed;
        }

        private void TrackClocks(Reading frame, long scanned)
        {
            if (frame.Price.HasValue && historyPrice != frame.Price)
            {
                Array.Clear(history, 0, history.Length);
                historyPrice = frame.Price;
            }
            Timing = null;
            EstimatedDueMs = 0;
            if (frame.PublicClocks == null) return;
            for (int i = 0; i < Math.Min(history.Length, frame.PublicClocks.Length); i++)
                history[i].Track(ParseClockMinutes(frame.PublicClocks[i]), scanned);
            int minutes = ParseClockMinutes(frame.Clock);
            if (minutes < 0 || !frame.Price.HasValue) return;
            long due = history[0].Due(minutes, scanned);
            // The upper bound alone is not a seconds estimate. Keep the calibrated time through Q.
            if (due < scanned + minutes * 60000L) EstimatedDueMs = due;
            DateTime latest = DateTime.Now.AddMilliseconds(due - scanned);
            Timing = due < scanned + minutes * 60000L
                ? "校时预计 " + latest.ToString("HH:mm:ss") : minutes == 0 ? "即将上架" :
                "预计 " + latest.AddMinutes(-1).ToString("HH:mm") + "–" + latest.ToString("HH:mm");
        }

        private long[] GroupSchedule(Reading first, Reading current, long scanned)
        {
            GroupDecision = "前两行未确认，单条 70 秒";
            if (first == null || first.PublicClocks == null || current.PublicClocks == null ||
                first.PublicPrices == null || current.PublicPrices == null ||
                first.PublicClocks.Length < 2 || current.PublicClocks.Length < 2 ||
                first.Clock != first.PublicClocks[0] || current.Clock != current.PublicClocks[0]) return null;
            // Only consecutive rows confirmed in both scans qualify. Never skip row two.
            int firstMinutes = ParseClockMinutes(first.Clock), currentMinutes = ParseClockMinutes(current.Clock);
            if (currentMinutes < 0 || currentMinutes > firstMinutes || firstMinutes - currentMinutes > 1) return null;
            int previous = firstMinutes, last = currentMinutes;
            var due = new long[history.Length];
            due[0] = history[0].Due(currentMinutes, scanned);
            int count = 1;
            for (int i = 1; i < due.Length; i++)
            {
                if (i >= first.PublicClocks.Length || i >= current.PublicClocks.Length ||
                    i >= first.PublicPrices.Length || i >= current.PublicPrices.Length) break;
                int a = ParseClockMinutes(first.PublicClocks[i]);
                int b = ParseClockMinutes(current.PublicClocks[i]);
                if (a < previous || b < last || b > a || a - b > 1) break;
                if (a - firstMinutes > 1 || b - currentMinutes > 1)
                {
                    GroupDecision = "公示相差超过 1 分钟，单条 70 秒";
                    break;
                }
                if (!Eligible(current.PublicPrices[i]) || current.PublicPrices[i] != first.PublicPrices[i])
                {
                    GroupDecision = "组内金额不符或未确认，单条 70 秒";
                    break;
                }
                previous = a;
                last = b;
                due[count++] = history[i].Due(b, scanned);
            }
            if (count < 2) return null;
            Array.Resize(ref due, count);
            GroupDecision = count + " 条连抢，预计距上架约 " +
                String.Join("/", Array.ConvertAll(due, t => ((t - scanned) / 1000.0).ToString("0.0"))) +
                " 秒（无跳变取上界）";
            return due;
        }

        public void Observe(Reading frame, long now, long? scanStarted = null)
        {
            if (Finished) return;
            Frames++;
            if (frame.Overlay != MarketOverlay.PurchaseConfirm || !String.IsNullOrEmpty(frame.Result) ||
                !String.IsNullOrEmpty(frame.UnconfirmedResult))
            {
                dialogPrice = null;
                retryDialogAt = 0;
            }
            canPressSpace = false;
            if ((Buying || Returning) && frame.Overlay == MarketOverlay.Waiting)
                sawWaiting = true;
            if (frame.Overlay == MarketOverlay.DailyClaim)
            {
                for (int i = 0; i < clocks.Length; i++) clocks[i].Interrupt();
                lastDisplayClock = null;
                DisplayClock = "--:--";
                ResetCountdown();
                saleObscured = true;
                clearSaleFrames = 0;
                if ((!Buying || now >= startKeys) && !dailyClaimSent && claimDaily != null && claimDaily())
                {
                    dailyClaimSent = true;
                    Spaces++;
                }
                Status = claimDaily == null ? "请手动处理月卡领取弹窗" :
                    dailyClaimSent ? "已按领取，等待恢复交易页" : "复核每日奖励";
                return;
            }
            if (frame.Page != MarketPage.Unknown && frame.Overlay == MarketOverlay.None)
                dailyClaimSent = false;
            // A new Space can open the next dialog before the second clear frame.
            // Do not cancel it or attribute its reward to the previous miss.
            if (betweenResults && attempted && (frame.Overlay == MarketOverlay.PurchaseConfirm ||
                frame.Overlay == MarketOverlay.Waiting || frame.Overlay == MarketOverlay.Duplicate ||
                (frame.Overlay == MarketOverlay.Reward && LastResult == "失之交臂") ||
                (frame.Page == MarketPage.OnSale && !String.IsNullOrEmpty(frame.Result) && frame.Result != LastResult)))
                betweenResults = false;
            // LastResult is also displayed during later attempts. Only the post-result states
            // belong to that miss. Handle the dialog before the 70 s hold and group wait.
            bool afterMiss = (betweenResults || Returning) && LastResult == "失之交臂";
            bool timedOut = Returning && LastResult == "未确认" && attempted;
            if ((afterMiss || timedOut) && frame.Overlay == MarketOverlay.PurchaseConfirm &&
                String.IsNullOrEmpty(frame.Result) && String.IsNullOrEmpty(frame.UnconfirmedResult))
            {
                saleObscured = true;
                clearSaleFrames = 0;
                // The window callback rechecks the target immediately before Escape.
                if (!cancelSent && cancelDialog != null && now - (scanStarted ?? now) <= MaxSaleScanAgeMs)
                    cancelSent = cancelDialog();
                Status = cancelSent ? "已发送取消，等待在售页" :
                    timedOut ? "确认超时，复核购买弹窗" : "失之交臂，复核购买弹窗";
                return;
            }
            if (GroupActive && !betweenResults && !attempted && frame.Overlay != MarketOverlay.Reward &&
                (!String.IsNullOrEmpty(frame.Result) || frame.Overlay == MarketOverlay.Waiting))
            {
                saleObscured = true;
                Status = "等待旧提示消失";
                return;
            }
            // A later full-screen reward supersedes a provisional miss during the hold.
            bool lateReward = (Returning || betweenResults) && frame.Overlay == MarketOverlay.Reward &&
                LastResult == "失之交臂";
            saleScan = scanStarted ?? now;
            if (betweenResults && !lateReward)
            {
                // Resume keys on the first clear sale frame. Only result counting
                // needs two clear frames so a flickering notice is not counted twice.
                bool clear = frame.Page == MarketPage.OnSale && frame.Overlay == MarketOverlay.None &&
                    String.IsNullOrEmpty(frame.Result) && String.IsNullOrEmpty(frame.UnconfirmedResult);
                clearSaleFrames = clear ? clearSaleFrames + 1 : 0;
                if (!clear)
                {
                    saleObscured = true;
                    Status = "等待结果提示消失";
                    return;
                }
                if (clearSaleFrames >= 2) betweenResults = false;
                ObserveSale(frame);
                return;
            }
            bool lateResult = Returning && LastResult == "未确认" &&
                (frame.Overlay == MarketOverlay.Reward || (frame.Page == MarketPage.OnSale &&
                (frame.Result == "抢购成功" || frame.Result == "失之交臂")));
            if (Buying || lateReward || lateResult)
            {
                // The reward covers the entire market. Ordinary notices still
                // require a sale caption in the same frame, even while paused.
                bool reward = frame.Overlay == MarketOverlay.Reward;
                bool success = reward || (frame.Page == MarketPage.OnSale && frame.Result == "抢购成功");
                bool missed = frame.Page == MarketPage.OnSale && frame.Result == "失之交臂";
                if (!success && !missed)
                {
                    if (!Waiting && (frame.Overlay == MarketOverlay.Waiting || frame.Overlay == MarketOverlay.Duplicate))
                    {
                        waitDeadline = now + WaitTimeoutMs;
                        Status = frame.Overlay == MarketOverlay.Duplicate ?
                            "重复提交，已停键等结果" : "已停键，等待结果";
                    }
                    if (frame.Overlay == MarketOverlay.PurchaseConfirm)
                    {
                        ObserveDialog(frame, now);
                        return;
                    }
                    if (!Waiting) ObserveSale(frame);
                    return;
                }
                UpdateRoundTime(now);
                waitDeadline = 0;
                if (lateReward) Misses--;
                if (success) Successes++; else Misses++;
                cancelSent = false;
                LastResult = success ? "抢购成功" : "失之交臂";
                int resultNumber = lateReward && betweenResults ? groupIndex : groupIndex + 1;
                if (success && !repeatSuccess)
                {
                    Buying = false;
                    betweenResults = false;
                    Returning = false;
                    Finished = true;
                    Status = groupDue == null ? "抢购成功，已停止" :
                        "抢购成功 " + resultNumber + "/" + groupDue.Length + "，已停止";
                    return;
                }
                if (GroupActive && (lateReward || groupIndex + 1 < groupDue.Length))
                {
                    if (!lateReward)
                    {
                        groupIndex++;
                        // Each next row gets its own window, even after a slow previous result.
                        pressDeadline = Math.Max(now + WaitTimeoutMs, groupDue[groupIndex] + GroupResultGraceMs);
                    }
                    betweenResults = true;
                    attempted = false;
                    dialogPrice = null;
                    retryDialogAt = 0;
                    clearSaleFrames = 0;
                    saleObscured = true;
                    Status = LastResult + " " + groupIndex + "/" + groupDue.Length + "，等待下一条";
                    return;
                }
                BeginReturn(now);
                if (groupDue != null) Status = LastResult + " " + resultNumber + "/" + groupDue.Length + "，" + Status;
                return;
            }

            if (Returning)
            {
                // Never use a frame collected before the deadline for an E press.
                if ((scanStarted ?? now) < roundStarted + MinimumSaleMs)
                {
                    Status = "已停键，等满 70 秒";
                    return;
                }
                if (frame.Overlay != MarketOverlay.None || !String.IsNullOrEmpty(frame.Result) ||
                    !String.IsNullOrEmpty(frame.UnconfirmedResult))
                {
                    clearSaleFrames = 0;
                    Status = "等待弹窗关闭";
                    return;
                }
                if (frame.Page != MarketPage.Public)
                {
                    Status = "等待确认公示页";
                    bool clear = frame.Page == MarketPage.OnSale && (scanStarted ?? now) >= nextReturn;
                    clearSaleFrames = clear ? clearSaleFrames + 1 : 0;
                    if (clear && (clearSaleFrames >= 2 || (!sawWaiting && LastResult != "未确认")))
                    {
                        tap('E');
                        Returns++;
                        clearSaleFrames = 0;
                        nextReturn = now + 1800;
                        Status = "正在返回公示";
                    }
                    return;
                }
                Returning = false;
                groupDue = null;
                TriggerRows = null;
                GroupDecision = null;
            }

            // The sort button toggles. One click per confirmed price-order
            // episode, then require a fresh time-order reading before arming Q.
            if (frame.Page != MarketPage.Public || frame.Order != ListingOrder.Time ||
                frame.Overlay != MarketOverlay.None)
            {
                bool priceOrder = frame.Page == MarketPage.Public && frame.Order == ListingOrder.Price &&
                    frame.Overlay == MarketOverlay.None;
                bool orderConfirmed = priceOrder && priceOrderSeen;
                Timing = null;
                if (priceOrder) ClearHistory();
                else for (int i = 0; i < clocks.Length; i++) clocks[i].Interrupt();
                ResetCountdown();
                priceOrderSeen = priceOrder;
                FirstRow = null;
                Price = null;
                lastDisplayClock = null;
                DisplayClock = Clock = "--:--";
                EstimatedDueMs = 0;
                Status = priceOrder ? "等待时间排序" : "等待确认公示排序";
                if (orderConfirmed && !sortRequested && selectTimeOrder != null)
                {
                    sortRequested = selectTimeOrder();
                    priceOrderSeen = false;
                    Status = sortRequested ? "复核时间排序" : "等待重新确认排序";
                }
                return;
            }
            // The label can show 时间排序 while rows still follow the old price order.
            if (sortRequested || refreshAfterReturn)
            {
                sortRequested = false;
                refreshAfterReturn = false;
                ResetCountdown();
                tap(RefreshKey);
                Refreshes++;
                Status = "时间排序已确认，刷新公示";
                return;
            }
            priceOrderSeen = false;
            frame = ReviewClocks(frame, scanStarted ?? now);
            if (PublishListings != null) PublishListings(frame);
            TrackClocks(frame, scanStarted ?? now);
            if (now - lastReading > 2500 || Price != frame.Price) ResetCountdown();
            lastReading = now;
            if (now >= displayUntil || (frame.Price.HasValue && frame.Price != lastDisplayPrice))
                lastDisplayClock = null;
            Price = frame.Price;
            DisplayClock = Clock = String.IsNullOrEmpty(frame.Clock) ? "--:--" : frame.Clock;
            // A single missed OCR frame may keep an explicitly labelled display value.
            // Never carry a terminal reading or pass the retained text into scheduling.
            if (Clock != "--:--")
            {
                lastDisplayClock = Price.HasValue && ParseClockMinutes(Clock) > 2 ? Clock : null;
                lastDisplayPrice = Price;
                displayUntil = now + 1500;
            }
            else if (frame.HeldClocks != null && frame.HeldClocks[0] != null)
            {
                DisplayClock = frame.HeldClocks[0];
                Timing = "倒计时跳变 · 复核中";
            }
            else if (lastDisplayClock != null)
            {
                DisplayClock = lastDisplayClock;
                Timing = "上次读数 · 复核中";
            }
            FirstRow = (Price.HasValue ? Price.Value.ToString("0.0") + " 万" : "未识别") + "    " + Clock;
            if (Price.HasValue && Clock != "--:--") ReadableRows++;
            if (Clock != "00:01" && Clock != "00:00")
            {
                ResetCountdown();
                if (Clock != "--:--" && Price.HasValue) lastRoundPrice = null;
                Status = frame.HeldClocks != null && frame.HeldClocks[0] != null ? "复核首行倒计时" :
                    Clock == "--:--" ? "等待公示首行" : "等待低于 00:02";
                return;
            }
            if (!Eligible(Price))
            {
                SkippedFrames++;
                ResetCountdown();
                Status = Price.HasValue ? "金额不符，继续监测" : "未读清金额，继续监测";
                return;
            }
            // Either terminal clock can remain on a stale first row after E.
            if (lastRoundPrice == Price)
            {
                ResetCountdown();
                Status = "已处理，等首行更新";
                return;
            }
            if (++eligibleFrames < 2)
            {
                previousEligible = frame;
                Status = "复核 " + Clock;
                return;
            }
            groupDue = GroupSchedule(previousEligible, frame, scanStarted ?? now);
            TriggerRows = frame;
            ClearHistory();
            groupIndex = 0;
            cancelSent = attempted = priceBlocked = priceConflict = sawWaiting = false;
            dialogPrice = null;
            retryDialogAt = 0;
            warningVisible = false;
            cleanRefreshes = 0;
            CurrentRefreshMs = refreshMs;
            startKeys = now + Math.Max(60, startDelayMs);
            pressDeadline = now + MinimumSaleMs;
            ResetCountdown();
            tap('Q');
            lastRoundPrice = Price;
            roundStarted = now;
            saleObscured = true;
            RoundMilliseconds = 0;
            Buying = true;
            Rounds++;
            Status = groupDue == null ? "在售抢购中" : "在售抢购中 1/" + groupDue.Length;
            nextRefresh = nextSpace = startKeys;
            if (startDelayMs > 0) Status = "在售静候 " + startDelayMs / 1000 + " 秒";
        }

        private void BeginReturn(long now, string recovery = null)
        {
            Buying = betweenResults = false;
            waitDeadline = 0;
            retryDialogAt = 0;
            clearSaleFrames = 0;
            ResetCountdown();
            Returning = true;
            nextReturn = Math.Max(now, roundStarted + MinimumSaleMs);
            lastDisplayClock = null;
            DisplayClock = Clock = "--:--";
            Price = null;
            FirstRow = null;
            if (recovery != null)
            {
                LastResult = "未确认";
                refreshAfterReturn = true;
                Status = recovery + "，复核后回公示";
            }
            else Status = now < nextReturn ? "已停键，等满 70 秒" : "等待确认在售页";
        }

        private void ObserveDialog(Reading frame, long now)
        {
            saleObscured = true;
            if (Waiting && retryDialogAt == 0) return;
            bool valid = attempted && !priceBlocked && !priceConflict && !frame.PriceConflict &&
                saleScan >= startKeys && now < pressDeadline && now - saleScan <= MaxSaleScanAgeMs &&
                String.IsNullOrEmpty(frame.Result) && String.IsNullOrEmpty(frame.UnconfirmedResult) &&
                Eligible(frame.Price);
            bool matching = valid && frame.Price == dialogPrice && saleScan > dialogScan &&
                saleScan - dialogScan <= MaxDialogGapMs;
            dialogScan = saleScan;
            dialogPrice = valid ? frame.Price : null;

            if (Waiting)
            {
                // A gap, changed amount, spinner or order notice disarms the one retry.
                if (!matching || now >= waitDeadline)
                {
                    retryDialogAt = 0;
                    Status = "已停键，等待结果";
                    return;
                }
                if (saleScan < retryDialogAt) return;
                retryDialogAt = 0;
                tap(' ');
                Spaces++;
                Status = "确认弹窗仍在，已补按一次，等待结果";
                return;
            }

            Status = !frame.Price.HasValue ? "复核弹窗金额，暂不确认" :
                !Eligible(frame.Price) ? "弹窗金额不符，暂不确认" : "复核购买金额";
            if (!matching) return;
            tap(' ');
            Spaces++;
            waitDeadline = now + WaitTimeoutMs;
            retryDialogAt = now + DialogRetryMs;
            Status = "已发送确认，等待结果";
        }

        private void ObserveSale(Reading frame)
        {
            saleObscured = frame.Page != MarketPage.OnSale || frame.Overlay != MarketOverlay.None ||
                !String.IsNullOrEmpty(frame.UnconfirmedResult);
            if (saleObscured)
            {
                Status = "已停键，复核在售页";
                return;
            }
            if (frame.TooFast)
            {
                if (!warningVisible)
                {
                    Warnings++;
                    cleanRefreshes = 0;
                    if (adaptive)
                    {
                        CurrentRefreshMs = Math.Max(refreshMs, Math.Min(1800, Math.Max(1050, CurrentRefreshMs + 100)));
                        nextRefresh = Math.Max(nextRefresh, saleScan + CurrentRefreshMs);
                    }
                }
                warningVisible = true;
                lastWarning = saleScan;
            }
            else if (saleScan - lastWarning >= 500) warningVisible = false;
            // A failed OCR read must not clear a known price violation.
            if (frame.PriceConflict) priceConflict = true;
            else if (frame.Price.HasValue || frame.EmptySale)
            {
                priceConflict = false;
                priceBlocked = frame.Price.HasValue && !Eligible(frame.Price);
            }
            canPressSpace = !priceBlocked && !priceConflict;
            Status = priceConflict ? "读价冲突，暂停空格" :
                priceBlocked ? "在售价不符，暂停空格" : "刷新并连按空格";
            if (saleScan < startKeys && startDelayMs > 0)
                Status = "在售静候 " + ((startKeys - saleScan + 999) / 1000) + " 秒";
            else if (adaptive && canPressSpace) Status = "在售刷新 " + CurrentRefreshMs + " ms";
            if (GroupActive) Status += " " + (groupIndex + 1) + "/" + groupDue.Length;
        }

        internal void UpdateRoundTime(long now)
        {
            if (Buying) RoundMilliseconds = now - roundStarted;
        }

        public void Tick(long now)
        {
            if (!Buying) return;
            UpdateRoundTime(now);
            // A blank frame or the background list reappearing is not a result.
            if (Waiting)
            {
                if (now >= waitDeadline) BeginReturn(now, GroupActive ?
                    "等待结果超时 " + (groupIndex + 1) + "/" + groupDue.Length : "等待结果超时");
                return;
            }
            if (now >= pressDeadline)
            {
                BeginReturn(now, GroupActive ? "第 " + (groupIndex + 1) + "/" + groupDue.Length + " 条结果未确认" : "单条结果未确认");
                return;
            }
            if (saleObscured || now - saleScan > MaxSaleScanAgeMs || now < startKeys ||
                (startDelayMs > 0 && saleScan < startKeys)) return;
            // A key press is an attempt, not an order acknowledgement. Run both
            // clocks independently between OCR frames, without catching up missed ticks.
            bool refresh = now >= nextRefresh;
            bool space = canPressSpace && now >= nextSpace;
            if (refresh && space) tapWithSpace(RefreshKey);
            else if (refresh) tap(RefreshKey);
            else if (space) tap(' ');
            if (space)
            {
                Spaces++;
                if (!attempted) cancelSent = false;
                if (!attempted && GroupActive && groupIndex > 0)
                    pressDeadline = Math.Max(pressDeadline, now + GroupResultGraceMs);
                attempted = true;
                nextSpace = now + spaceMs;
            }
            if (refresh)
            {
                Refreshes++;
                if (adaptive && !warningVisible && CurrentRefreshMs > Math.Max(refreshMs, 1050) && ++cleanRefreshes >= 5)
                {
                    CurrentRefreshMs = Math.Max(Math.Max(refreshMs, 1050), CurrentRefreshMs - 50);
                    cleanRefreshes = 0;
                }
                nextRefresh = now + CurrentRefreshMs;
            }
        }

        // Read-only diagnostic. A normal gap between scheduled key presses is not a pause.
        internal string SpaceBlock(long now)
        {
            if (Waiting || saleObscured || !canPressSpace || (startDelayMs > 0 && saleScan < startKeys)) return Status;
            return now - saleScan > MaxSaleScanAgeMs ? "在售画面超过 500ms 未更新" : null;
        }

        private static int ParseClockMinutes(string clock)
        {
            if (String.IsNullOrEmpty(clock) || clock.Length != 5 || clock[2] != ':') return -1;
            for (int i = 0; i < 5; i++)
                if (i != 2 && (clock[i] < '0' || clock[i] > '9')) return -1;
            if (clock[3] > '5') return -1;
            return Int32.Parse(clock.Substring(0, 2)) * 60 + Int32.Parse(clock.Substring(3, 2));
        }
    }

    public sealed class MonitorLoop
    {
        public const int PublicScanIntervalMs = 200;
        // These are minimum gaps between scan starts. At most one OCR job runs.
        public static int ScanInterval(bool buying, bool returning, bool waiting, long silenceLeft, string clock)
        {
            if (returning || waiting) return 120;
            if (buying) return silenceLeft > 1500 ? 300 : 80;
            if (String.IsNullOrEmpty(clock) || clock == "--:--") return PublicScanIntervalMs;
            return String.CompareOrdinal(clock, "00:02") <= 0 ? 120 : 500;
        }
        private readonly Func<bool> ready;
        private readonly Func<bool, Reading> read;
        private readonly Cycle cycle;
        private readonly Action<string> log;
        private readonly Action<Action<string>> enterMarket;
        private readonly Func<string> recheckLayout;
        private readonly Func<int> idleRemaining;
        private readonly Action restore;
        private volatile string stopReason;
        private string lastEvent;
        private long nextReport;
        private long nextIdleReport;
        private RoundLog round;

        // Never retain images or per-key lists. Only aggregate keys emitted by Tick,
        // excluding unrelated inputs such as the daily claim or public sort refresh.
        private sealed class RoundLog
        {
            private readonly long start;
            private long firstPrice = -1, priceDelay = -1, firstRefresh, lastRefresh, ended = -1;
            private long pauseStart, longestPause;
            private int spaces, refreshes, pauses;
            private string pauseReason, frameReason;

            public RoundLog(long now) { start = now; }

            public void Read(Reading frame, long now)
            {
                frameReason = frame.Overlay == MarketOverlay.PurchaseConfirm ? "购买确认弹窗" :
                    frame.Page == MarketPage.Unknown ? frame.Diagnostic : null;
                if (firstPrice < 0 && frame.Page == MarketPage.OnSale && frame.Price.HasValue)
                    firstPrice = now;
            }

            public void AfterTick(Cycle cycle, long now, bool refresh, bool space, Action<string> log)
            {
                if (refresh)
                {
                    if (refreshes++ == 0)
                    {
                        firstRefresh = now;
                        log("首次刷新 Q后" + (now - start) + "ms");
                    }
                    lastRefresh = now;
                }
                if (space)
                {
                    if (spaces++ == 0) log("首次空格 Q后" + (now - start) + "ms");
                    if (firstPrice >= 0 && priceDelay < 0) priceDelay = now - firstPrice;
                    if (pauseReason != null) EndPause(now, "恢复空格", log);
                }
                else if (spaces > 0 && pauseReason == null)
                {
                    string block = cycle.SpaceBlock(now);
                    if (block == null) return;
                    pauseStart = now;
                    pauseReason = frameReason ?? block;
                    pauses++;
                }
            }

            private void EndPause(long now, string action, Action<string> log)
            {
                longestPause = Math.Max(longestPause, now - pauseStart);
                if (pauses <= 6)
                    log(String.Format("{0} | 停空格原因={1} 起点=Q后{2}ms 时长={3}ms",
                        action, pauseReason, pauseStart - start, now - pauseStart));
                pauseReason = null;
            }

            public void EndKeys(long now, Action<string> log)
            {
                if (ended >= 0) return;
                ended = now;
                if (pauseReason != null) EndPause(now, "停键至抢购结束", log);
            }

            public void Finish(Cycle cycle, long now, Action<string> log)
            {
                EndKeys(now, log);
                log(String.Format("本轮统计 第 {0} 轮 {1} | 抢购耗时={2}ms {3}={4} 平均刷新间隔={5} 空格={6} " +
                    "首次读价={7} 读价后首空格={8} 停空格={9}次 最长={10}ms",
                    cycle.Rounds, cycle.Buying ? "中断" : cycle.LastResult, ended - start, cycle.RefreshKey, refreshes,
                    refreshes < 2 ? "无" : ((double)(lastRefresh - firstRefresh) / (refreshes - 1)).ToString("0.0") + "ms",
                    spaces, firstPrice < 0 ? "无" : "Q后" + (firstPrice - start) + "ms",
                    priceDelay < 0 ? "无" : priceDelay + "ms", pauses, longestPause));
            }
        }

        private void FinishRound(long now)
        {
            if (round == null) return;
            round.Finish(cycle, now, log);
            round = null;
        }

        public MonitorLoop(Cycle cycle, Func<bool> ready, Func<bool, Reading> read, Action<string> log = null,
            Action<Action<string>> enterMarket = null, Func<int> idleRemaining = null, Action restore = null,
            Func<string> recheckLayout = null)
        {
            this.cycle = cycle;
            this.ready = ready;
            this.read = read;
            this.log = log;
            this.enterMarket = enterMarket;
            this.recheckLayout = recheckLayout;
            this.idleRemaining = idleRemaining;
            this.restore = restore;
        }

        public void Stop(string reason = "停止按钮触发") { stopReason = reason; }
        internal bool StopRequested { get { return stopReason != null; } }
        private int pauseChanges;
        public bool Paused { get { return (Volatile.Read(ref pauseChanges) & 1) != 0; } }
        public void TogglePause() { Interlocked.Increment(ref pauseChanges); }

        public string EndReason { get; private set; }

        private string Counts()
        {
            return String.Format("第 {0} 轮 Q={0} E={1} {2}={3} 空格={4} 最近结果={5}",
                cycle.Rounds, cycle.Returns, cycle.RefreshKey, cycle.Refreshes, cycle.Spaces, cycle.LastResult);
        }

        private void Report(string message, long now)
        {
            if (log == null || (message == lastEvent && now < nextReport)) return;
            log(message + " | " + Counts());
            lastEvent = message;
            nextReport = now + (cycle.Buying ? 1000 : 30000);
        }

        private void ReportReading(Reading frame, long now)
        {
            // Limit noisy public OCR only. Keep the final countdown and all transitions.
            bool idle = !cycle.Buying && !cycle.Returning && !cycle.Finished &&
                frame.Overlay == MarketOverlay.None && String.IsNullOrEmpty(frame.UnconfirmedResult) &&
                frame.Clock != "00:02" && (cycle.Status == "等待低于 00:02" ||
                    cycle.Status == "等待公示首行" || cycle.Status == "等待确认公示排序");
            if (idle && now < nextIdleReport) return;
            nextIdleReport = idle ? now + 5000 : 0;
            string page = frame.Page == MarketPage.Public ? "公示" :
                frame.Page == MarketPage.OnSale ? "在售" : "未识别";
            string price = frame.Price.HasValue ? frame.Price.Value.ToString("0.0") + "万" : "未识别";
            string clock = String.IsNullOrEmpty(frame.Clock) ? "--:--" : frame.Clock;
            string detail = String.Format("页面={0} 金额={1} 倒计时={2}", page, price, clock);
            if (frame.Page == MarketPage.Public)
                detail += " 排序=" + (frame.Order == ListingOrder.Time ? "时间" :
                    frame.Order == ListingOrder.Price ? "价格" : "未识别");
            if (frame.PublicClocks != null) detail += " 公示时间=" + String.Join("/", frame.PublicClocks);
            if (frame.Page == MarketPage.Public && cycle.Buying) detail += " " + cycle.GroupDecision;
            if (frame.Overlay == MarketOverlay.Reward) detail += " 弹窗=获得";
            if (frame.Overlay == MarketOverlay.Waiting) detail += " 弹窗=等待";
            if (frame.Overlay == MarketOverlay.PurchaseConfirm) detail += " 弹窗=目标商品购买确认";
            if (frame.Overlay == MarketOverlay.Duplicate) detail += " 弹窗=重复提交";
            if (frame.Overlay == MarketOverlay.DailyClaim) detail += " 弹窗=每日领取";
            if (frame.TooFast) detail += " 提示=刷新过快 间隔=" + cycle.CurrentRefreshMs + "ms";
            if (frame.EmptySale) detail += " 暂无售价";
            if (frame.Diagnostic != null) detail += " 识别=" + frame.Diagnostic;
            if (frame.Page == MarketPage.OnSale && !String.IsNullOrEmpty(frame.Result))
                detail += " 结果=" + frame.Result;
            if (!String.IsNullOrEmpty(frame.UnconfirmedResult))
                detail += " 提示未确认=" + frame.UnconfirmedResult + "（缺少在售页或目标确认）";
            string status = cycle.Buying && frame.Page == MarketPage.OnSale ?
                cycle.SpaceBlock(now) ?? cycle.Status : cycle.Status;
            Report(detail + " | " + status, now);
        }

        public static Reading Inspect(GameWindow window, bool buying, bool returning = false, string item = Reader.DefaultItem)
        {
            var reader = new Reader(item);
            using (Bitmap frame = window.Capture())
            {
                if (buying)
                {
                    var sale = reader.SaleRow(frame, readOutcome: true);
                    if (sale.Page == MarketPage.OnSale && !reader.IsTarget(frame))
                        return new Reading { Overlay = sale.Overlay, UnconfirmedResult = sale.Result,
                            Diagnostic = "未确认商品名称 " + reader.Item };
                    return sale;
                }
                var row = reader.PublicRow(frame, returning);
                // A manual page change after entry must not arm Q for another item.
                if ((row.Page == MarketPage.Public || (returning && row.Page == MarketPage.OnSale)) &&
                    !reader.IsTarget(frame))
                    return new Reading();
                return row;
            }
        }

        private readonly Stopwatch watch = new Stopwatch();
        internal long ElapsedMs { get { return watch.ElapsedMilliseconds; } }

        public void Run(Action<string, string, string> update)
        {
            watch.Restart();
            long nextFrame = 0, nextUpdate = 0, scanStarted = 0;
            Task<Reading> pending = null;
            bool fastTimer = false;
            bool entered = enterMarket == null;
            int focusAttempts = 0, repairs = 0;
            long nextFocus = 0, unhealthySince = -1;
            int observedPause = 0;
            string failure = null;
            try
            {
                if (log != null && !StopRequested) log("开始监测");
                while (!StopRequested)
                {
                    long now = watch.ElapsedMilliseconds;
                    int changes = Volatile.Read(ref pauseChanges);
                    if (observedPause != changes)
                    {
                        observedPause = changes;
                        if (pending != null) { pending.GetAwaiter().GetResult(); pending = null; }
                        cycle.InvalidateSamples();
                        if (!cycle.Buying && !cycle.Returning) entered = enterMarket == null;
                        unhealthySince = -1;
                        repairs = 0;
                        nextFrame = nextUpdate = 0;
                        string message = Paused ? "已手动暂停" : "已恢复，重新核对画面";
                        Report(message, now);
                        update(message, "--:--", Stats());
                        continue;
                    }
                    if (Paused) { Thread.Sleep(40); continue; }
                    bool focused = ready();
                    int idle = idleRemaining == null || cycle.Buying || cycle.Returning ? 0 : idleRemaining();
                    if (!focused || (idle > 0 && !cycle.Buying && !cycle.Returning))
                    {
                        if (!focused && (cycle.Buying || cycle.Returning))
                            throw new InvalidOperationException("游戏已切出，已停止抢购。");
                        cycle.LeavePublicPage();
                        entered = enterMarket == null;
                        unhealthySince = -1;
                        repairs = 0;
                        if (pending != null)
                        {
                            // Never use a pre-interruption frame to confirm a new countdown.
                            try { pending.GetAwaiter().GetResult(); }
                            catch (InvalidOperationException) { if (ready()) throw; }
                            pending = null;
                            continue;
                        }
                        if (idle > 0)
                        {
                            focusAttempts = 0;
                            nextFocus = 0;
                        }
                        else if (restore != null && now >= nextFocus && focusAttempts < 3 && !StopRequested)
                        {
                            focusAttempts++;
                            Report("尝试切回燕云 " + focusAttempts + "/3", now);
                            restore();
                            nextFocus = now + 2000;
                            nextUpdate = 0;
                            continue;
                        }
                        if (now >= nextUpdate)
                        {
                            string status = idle > 0 ? "操作暂停，" + ((idle + 999) / 1000) + (focused ? " 秒后恢复" : " 秒后切回") :
                                focusAttempts == 3 && now >= nextFocus ? "请手动切回燕云" : "等待切回燕云";
                            Report(idle > 0 ? "检测到键鼠操作，暂停监测" : status, now);
                            update(status, "--:--", Stats());
                            nextUpdate = now + 250;
                        }
                        Thread.Sleep(40);
                        continue;
                    }

                    focusAttempts = 0;
                    nextFocus = 0;
                    if (!entered)
                    {
                        enterMarket(message => {
                            Report(message, watch.ElapsedMilliseconds);
                            update(message, "--:--", Stats());
                        });
                        entered = ready() && (idleRemaining == null || idleRemaining() == 0);
                        nextFrame = nextUpdate = 0;
                        continue;
                    }

                    // OCR runs separately so it cannot interrupt either key schedule.
                    if (pending != null && pending.IsCompleted)
                    {
                        Reading result = pending.GetAwaiter().GetResult();
                        pending = null;
                        if (stopReason != null) return;
                        if (observedPause != Volatile.Read(ref pauseChanges)) continue;
                        bool wasBuying = cycle.Buying;
                        bool timeOrder = result.Page == MarketPage.Public && result.Order == ListingOrder.Time &&
                            result.Overlay == MarketOverlay.None;
                        bool complete = timeOrder && result.Price.HasValue && !String.IsNullOrEmpty(result.Clock);
                        bool waiting = repairs >= 3 && !wasBuying && !cycle.Returning && !complete;
                        // Stay passive while waiting. A fresh time-sorted frame must still
                        // pass the ordinary two-frame trigger before any purchase.
                        cycle.Observe(waiting ? new Reading() : result, now, scanStarted);
                        if (recheckLayout != null && !wasBuying && !cycle.Buying && !cycle.Returning &&
                            !cycle.Finished && (waiting || result.Overlay == MarketOverlay.None))
                        {
                            // An empty list is normal. Only count a missing first row when
                            // the same frame contains listing data. Ignore gaps between full scans.
                            bool hasData = result.Price.HasValue || !String.IsNullOrEmpty(result.Clock) ||
                                (result.PublicClocks != null && Array.Exists(result.PublicClocks, s => !String.IsNullOrEmpty(s))) ||
                                (result.PublicPrices != null && Array.Exists(result.PublicPrices, p => p.HasValue));
                            if (complete || (timeOrder && !hasData && result.Stock != null))
                            {
                                unhealthySince = -1;
                                repairs = 0;
                            }
                            else if (unhealthySince < 0 && (!timeOrder || hasData)) unhealthySince = now;
                            else if (unhealthySince >= 0 && now - unhealthySince >= (repairs >= 3 ? 10000 : 3000))
                            {
                                cycle.LeavePublicPage();
                                repairs = Math.Min(3, repairs + 1);
                                string message = repairs < 3 ? "复核公示区域 " + repairs + "/3" : "安全等待，重新识别";
                                update(message, "--:--", Stats());
                                Report(message + " · " + recheckLayout(), watch.ElapsedMilliseconds);
                                unhealthySince = -1;
                                nextFrame = nextUpdate = 0;
                                continue;
                            }
                        }
                        if (wasBuying != cycle.Buying) nextFrame = now;
                        if (log != null)
                        {
                            if (!wasBuying && cycle.Buying) round = new RoundLog(now);
                            if (wasBuying && round != null) round.Read(result, now);
                            ReportReading(result, now);
                            // A late reward during return can still correct a provisional miss.
                            if (round != null && !cycle.Buying)
                            {
                                round.EndKeys(now, log);
                                if (!cycle.Returning) FinishRound(now);
                            }
                        }
                        nextUpdate = 0;
                    }
                    if (pending != null && now > nextFrame + 1500)
                        throw new TimeoutException("截图或识别超时，已停止。");
                    if (!cycle.Finished && pending == null && now >= nextFrame)
                    {
                        bool buying = cycle.Buying;
                        scanStarted = now;
                        pending = Task.Run(() => read(buying));
                        int interval = ScanInterval(buying, cycle.Returning, cycle.Waiting, cycle.SilenceLeft, cycle.Clock);
                        nextFrame = now + interval;
                    }
                    if (fastTimer != cycle.Buying)
                    {
                        if (cycle.Buying) timeBeginPeriod(1); else timeEndPeriod(1);
                        fastTimer = cycle.Buying;
                    }
                    if (stopReason != null) return;
                    if (observedPause != Volatile.Read(ref pauseChanges)) continue;
                    bool activeBeforeTick = cycle.Buying;
                    int refreshes = cycle.Refreshes, spaces = cycle.Spaces;
                    cycle.Tick(now);
                    if (round != null && cycle.Buying)
                        round.AfterTick(cycle, now, cycle.Refreshes != refreshes, cycle.Spaces != spaces, log);
                    if (activeBeforeTick && cycle.Returning)
                    {
                        Report(cycle.Status, now);
                        if (round != null) round.EndKeys(now, log);
                        nextFrame = nextUpdate = now;
                    }
                    if (cycle.Finished || now >= nextUpdate)
                    {
                        update(repairs >= 3 ? "安全等待，核对公示首行和时间排序" : cycle.Status, cycle.DisplayClock, Stats());
                        nextUpdate = now + 250;
                    }
                    if (cycle.Finished) return;
                    Thread.Sleep(cycle.Buying ? 1 : 15);
                }
            }
            catch (Exception ex)
            {
                failure = "异常 " + ex.GetType().Name + " " + ex.Message;
                throw;
            }
            finally
            {
                cycle.UpdateRoundTime(watch.ElapsedMilliseconds);
                if (fastTimer) timeEndPeriod(1);
                EndReason = failure ?? (cycle.Finished ? cycle.Status : stopReason);
                FinishRound(watch.ElapsedMilliseconds);
                if (log != null) log(String.Format(
                    "停止监测 原因={0} | 用时={1} | {2} | 成功={3} 失之交臂={4} 识别帧={5} 公示读全={6} 跳过帧={7}",
                    EndReason, watch.Elapsed, Counts(), cycle.Successes, cycle.Misses,
                    cycle.Frames, cycle.ReadableRows, cycle.SkippedFrames));
            }
        }

        private string Stats()
        {
            string amount = cycle.Price.HasValue ? cycle.Price.Value.ToString("0.0") + " 万" : "未识别";
            return String.Format("公示价  {0}    ·    第 {1} 轮    ·    {2}  {3}    ·    空格  {4}    ·    {5}",
                amount, cycle.Rounds, cycle.RefreshKey, cycle.Refreshes, cycle.Spaces, cycle.LastResult);
        }

        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);
    }
}
