using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using YanYun;

// These tests use in-memory images and fake keys. No game or input API is involved.
public static class Tests
{
    private static int passed;
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        passed++;
    }

    private static Reading Row(string clock, decimal? price)
    {
        return new Reading { Page = MarketPage.Public, Order = ListingOrder.Time, Clock = clock, Price = price };
    }

    private static void Trigger(Cycle cycle, decimal price, long end)
    {
        // A new listing may jump away from the previous round's stale clock.
        cycle.Observe(Row("00:02", price), end - 800);
        cycle.Observe(Row("00:02", price), end - 600);
        cycle.Observe(Row("00:02", price), end - 400);
        cycle.Observe(Row("00:01", price), end - 200);
        cycle.Observe(Row("00:01", price), end);
    }

    private static Reading PublicThree(string a, string b, string c)
    {
        var row = Row(a, 9624.4M);
        row.PublicClocks = new[] { a, b, c };
        row.PublicPrices = new decimal?[] { row.Price, row.Price, row.Price };
        return row;
    }

    private static void CheckOverlay()
    {
        var view = new OverlayView();
        view.Update(null, null, "等待启动", false, false, 0);
        Check(!view.Expand && view.Value == "待机", "overlay starts compact");
        string keys = "";
        var cycle = new Cycle(k => keys += k, false, 8, 10000M, true);
        var rows = PublicThree("00:08", "00:08", "00:09");
        cycle.Observe(rows, 100);
        view.Update(cycle, rows, cycle.Status, true, false, 100);
        Check(view.Count == 3 && view.Value == "00:08" && !view.Expand, "eight minutes is not eight seconds");
        cycle.Observe(Row("00:00", 9072M), 150);
        view.Update(cycle, null, cycle.Status, true, false, 150);
        Check(!view.Expand && view.Value == "00:08" && view.Header.Contains("复核中") && keys == "",
            "a jumping zero keeps the last display without an alert");
        cycle = new Cycle(k => keys += k, false, 8, 10000M, true);
        cycle.Observe(Row("00:00", 10001M), 200);
        view.Update(cycle, rows, cycle.Status, true, false, 200);
        Check(!view.Expand && keys == "", "out of range never opens an imminent alert");
        cycle.Observe(Row("00:00", 9072M), 300);
        view.Update(cycle, null, cycle.Status, true, false, 300);
        Check(view.Expand && keys == "", "imminent alert needs no keypress");
        view.Update(cycle, rows, "已暂停", true, true, 301);
        Check(!view.Expand && view.Value == "暂停" && view.Rows == null, "pause hides old prices and time");

        cycle = new Cycle(k => keys += k, false, 8, 10000M, true);
        cycle.Observe(PublicThree("00:02", "00:02", "00:02"), 0);
        cycle.Observe(PublicThree("00:02", "00:02", "00:02"), 100);
        rows = PublicThree("00:01", "00:01", "00:02");
        cycle.Observe(rows, 1000);
        cycle.Observe(rows, 1200);
        view.Update(cycle, null, cycle.Status, true, false, 51000);
        Check(view.Expand && view.Current == 1 && view.Count == 3 && view.Rows == rows &&
            view.Header.Contains("约10秒") && keys == "Q", "actual group and calibrated seconds use trigger data");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9624.4M }, 61000);
        cycle.Tick(61000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "失之交臂" }, 62000);
        view.Update(cycle, null, cycle.Status, true, false, 62000);
        Check(view.Result && view.Current == 2 && view.Value == "错过", "miss and next item are separate");
        view.Update(cycle, null, cycle.Status, true, false, 65000);
        Check(!view.Result && view.Expand && view.Current == 2, "miss clears during active group");
        cycle.Observe(new Reading { Overlay = MarketOverlay.Reward }, 65100);
        view.Update(cycle, null, cycle.Status, false, false, 90000);
        Check(view.Result && view.Expand && view.Value == "成功", "late reward corrects miss and stays after stop");
        var next = new Cycle(k => { }, false, 8, 10000M, true);
        view.Update(next, null, next.Status, true, false, 0);
        Check(!view.Result && !view.Expand, "new session clears previous result");
        Trigger(next, 9072M, 2000);
        view.Update(next, null, next.Status, true, false, 2100);
        Check(view.Expand && view.Count == 1 && !view.Header.Contains("秒"), "uncalibrated sale has no invented seconds");
        view.Update(next, null, "已停止", false, false, 0);
        Check(!view.Expand && view.Value == "停止", "stopped buying is not live");
    }

    private static void CheckAfternoonGroup()
    {
        // Relative to 13:59:00. Observed transitions and first miss from the 14:00 run.
        // Last two listings and their outcomes are simulated.
        string keys = "";
        var cycle = new Cycle(k => keys += k, false, 8, 10000M, true, 675,
            cancelAfterMiss: () => { keys += "X"; return true; });
        var three = PublicThree("00:03", "00:03", "00:03");
        var two = PublicThree("00:02", "00:02", "00:02");
        cycle.Observe(three, 2000);
        cycle.Observe(three, 2400);
        cycle.Observe(PublicThree("00:02", "00:03", "00:03"), 8588);
        cycle.Observe(PublicThree("00:02", "00:03", "00:03"), 12906);
        cycle.Observe(PublicThree("00:02", "00:02", "00:03"), 14346);
        cycle.Observe(PublicThree("00:02", "00:02", "00:03"), 18632);
        cycle.Observe(two, 19250);
        cycle.Observe(new Reading(), 20665);
        cycle.Observe(two, 25031);
        cycle.Observe(two, 62571);
        var start = PublicThree("00:01", "00:02", "00:02");
        cycle.Observe(start, 63596);
        cycle.Observe(start, 63813);
        var sale = new Reading { Page = MarketPage.OnSale, Price = 9624.4M };
        var empty = new Reading { Page = MarketPage.OnSale, EmptySale = true };
        var miss = new Reading { Page = MarketPage.OnSale, Result = "失之交臂" };
        cycle.Observe(sale, 125013);
        cycle.Tick(125013);
        cycle.Observe(miss, 130243);
        cycle.Observe(new Reading { Overlay = MarketOverlay.PurchaseConfirm }, 130796);
        cycle.Observe(sale, 132509);
        cycle.Tick(132509);
        cycle.Observe(miss, 132649);
        cycle.Observe(empty, 133915);
        cycle.Observe(empty, 134146);
        cycle.Tick(134146);
        cycle.Tick(134813);
        Check(cycle.Buying && cycle.Returns == 0 && cycle.Misses == 1,
            "14:01:14 must not expire the second listing after the first miss");
        Check(cycle.Spaces == 3 && keys.Contains("X") && cycle.Refreshes > 1,
            "resume Space on clear same-price and empty inventory, not stale scans");
        Check(cycle.GroupDecision.Contains(String.Format("{0:0.0}/{1:0.0}", 70.533, 75.437)),
            "minute transitions estimate second and third listings from the observed scan times");
        cycle.Observe(sale, 135000);
        cycle.Tick(135000);
        Check(cycle.Spaces == 4 && cycle.Status.Contains("2/3"), "second same-price restock gets immediate Space");
        cycle.Observe(miss, 139000);
        cycle.Observe(miss, 139200);
        cycle.Observe(sale, 139400);
        cycle.Observe(sale, 139600);
        cycle.Tick(139600);
        Check(cycle.Spaces == 5 && cycle.Misses == 2 && cycle.Buying, "same-price continuation for third listing");
        cycle.Observe(empty, 139800);
        cycle.Observe(sale, 140000);
        cycle.Tick(140000);
        cycle.Observe(miss, 144000);
        Check(cycle.Spaces == 6 && cycle.Misses == 3 && cycle.Status.Contains("3/3"),
            "all three individual outcomes recorded");
        cycle.Observe(sale, 144200);
        Check(cycle.Returns == 1 && keys.EndsWith("E"), "return only after third result clears");
    }

    private static void CheckConsecutiveListings()
    {
        var sale = new Reading { Page = MarketPage.OnSale, Price = 9624.4M };
        var empty = new Reading { Page = MarketPage.OnSale, EmptySale = true };
        var miss = new Reading { Page = MarketPage.OnSale, Result = "失之交臂" };
        foreach (int count in new[] { 1, 2, 3 })
        {
            var row = PublicThree("00:01", count == 1 ? "00:03" : "00:02", count == 3 ? "00:02" : "00:10");
            var cycle = new Cycle(k => { }, false, 8, 10000M, true, 680);
            cycle.Observe(row, 100);
            cycle.Observe(row, 300);
            cycle.Observe(sale, 400);
            cycle.Tick(400);
            cycle.Observe(miss, 500);
            cycle.Observe(miss, 600);
            cycle.Tick(600);
            Check(cycle.Misses == 1 && cycle.Spaces == 1 && cycle.Refreshes == 1,
                "no keys or double count through result " + count);
            for (int t = 700; t <= 2100; t++)
            {
                if (t % 100 == 0) cycle.Observe(t < 1400 ? sale : empty, t);
                cycle.Tick(t);
            }
            if (count == 1)
            {
                Check(!cycle.Buying && cycle.Refreshes == 1 && cycle.Spaces == 1, "single stays stopped after miss");
                continue;
            }
            Check(cycle.Spaces == 177 && cycle.Refreshes == 3 && cycle.Returns == 0 &&
                cycle.Status.Contains("2/" + count), "8 ms Space and 680 ms T across same price and empty " + count);
            cycle.Observe(miss, 2200);
            Check(cycle.Misses == 2 && cycle.Buying == (count == 3), "only triple continues after second result");
            if (count == 3)
            {
                cycle.Observe(empty, 2300);
                cycle.Tick(2300);
                cycle.Observe(sale, 2400);
                cycle.Tick(2400);
                cycle.Observe(miss, 2500);
                Check(cycle.Spaces == 179 && cycle.Misses == 3 && !cycle.Buying, "third listing finishes triple");
            }
            cycle.Observe(sale, 70400);
            Check(cycle.Returns == 1 && cycle.Rounds == 1, "one return on completion " + count);
        }
        var pair = PublicThree("00:01", "00:02", "00:02");
        pair.PublicPrices[2] = 10001M;
        var check = new Cycle(k => { }, false, 8, 10000M, true, 680);
        check.Observe(pair, 100);
        check.Observe(pair, 300);
        Check(check.Status.Contains("1/2"), "overpriced third leaves eligible pair");
        check.Observe(sale, 400);
        check.Tick(400);
        check.Observe(miss, 500);
        check.Observe(sale, 600);
        check.Tick(600);
        check.Observe(new Reading { Overlay = MarketOverlay.Waiting }, 700);
        check.Observe(sale, 1100);
        check.Tick(1100);
        Check(check.Waiting && check.Spaces == 2 && check.Refreshes == 1, "waiting after resumed Space stops both keys");
        check.Observe(new Reading { Page = MarketPage.OnSale, Result = "抢购成功" }, 1200);
        Check(check.Finished && check.Successes == 1 && check.Status.Contains("2/2"), "pair stops on success");

        int cancels = 0;
        var next = new Cycle(k => { }, false, 8, 10000M, true, 680, cancelAfterMiss: () => { cancels++; return true; });
        next.Observe(pair, 100);
        next.Observe(pair, 300);
        next.Observe(sale, 400);
        next.Tick(400);
        next.Observe(miss, 500);
        next.Observe(sale, 600);
        next.Tick(600);
        next.Observe(new Reading { Overlay = MarketOverlay.PurchaseConfirm }, 700);
        next.Tick(700);
        Check(cancels == 0 && next.Spaces == 2, "never cancel next purchase after first clear frame and Space");
        next.Observe(new Reading { Overlay = MarketOverlay.Reward }, 850);
        Check(next.Finished && next.Successes == 1 && next.Misses == 1, "reward belongs to second attempt");
    }

    private static void CheckGroupDeadlines()
    {
        var cycle = new Cycle(k => { }, false, 8, 9700M, true);
        var start = PublicThree("00:01", "00:02", "00:02");
        var sale = new Reading { Page = MarketPage.OnSale, Price = 9624.4M };
        var miss = new Reading { Page = MarketPage.OnSale, Result = "失之交臂" };
        cycle.Observe(start, 100);
        cycle.Observe(start, 300);
        cycle.Observe(sale, 500);
        cycle.Tick(500);
        cycle.Observe(miss, 1000);
        cycle.Tick(71000);
        Check(cycle.Buying, "without minute history allow for the full second minute");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, EmptySale = true,
            UnconfirmedResult = "失之交臂" }, 72000);
        cycle.Tick(72000);
        Check(cycle.Spaces == 1, "uncertain result blocks input");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, EmptySale = true }, 129000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9700.1M }, 129200);
        cycle.Tick(129200);
        Check(cycle.Spaces == 1, "never resume on an overpriced listing");
        cycle.Observe(sale, 130200);
        cycle.Tick(130200);
        cycle.Tick(130300);
        Check(cycle.Buying && cycle.Spaces == 3, "late restock gets time to produce its result");
        cycle.Observe(miss, 135000);
        cycle.Tick(204999);
        Check(cycle.Buying && cycle.Misses == 2, "third listing has its own deadline");
        cycle.Tick(205000);
        Check(!cycle.Buying && cycle.Misses == 2 && cycle.LastResult == "未确认" &&
            cycle.Status.Contains("3/3"), "timeout identifies the missing result without counting a miss");
    }

    private static void CheckAfterMiss()
    {
        string keys = "";
        bool visible = false;
        int checks = 0;
        Func<bool> cancel = () => {
            checks++;
            if (!visible) return false;
            keys += 'X'; // recorded Escape only, no Windows input
            return true;
        };
        var sale = new Reading { Page = MarketPage.OnSale, Price = 9344.1M };
        var dialog = new Reading { Overlay = MarketOverlay.PurchaseConfirm };
        var miss = new Reading { Page = MarketPage.OnSale, Result = "失之交臂" };
        var cycle = new Cycle(k => keys += k, false, 8, 9700M, true, cancelAfterMiss: cancel);
        Trigger(cycle, 9344.1M, 1000);
        cycle.Observe(dialog, 1100);
        cycle.Tick(1150);
        Check(checks == 0 && keys == "Q", "never cancel an initial purchase");
        cycle.Observe(miss, 1200);
        cycle.Observe(dialog, 1300);
        Check(checks == 1 && keys == "Q", "vanished dialog cannot send Escape");
        visible = true;
        cycle.Observe(dialog, 1400);
        cycle.Observe(new Reading(), 1500);
        cycle.Observe(dialog, 1600);
        cycle.Observe(sale, 1700);
        Check(checks == 2 && keys == "QX" && cycle.Misses == 1, "one Escape during hold despite OCR gaps");
        cycle.Observe(dialog, 71000);
        Check(keys == "QX", "do not return through confirmation");
        cycle.Observe(sale, 71100);
        Check(keys == "QXE", "return on fresh clear sale after original hold");
        Trigger(cycle, 9344.1M, 73000);
        cycle.Observe(dialog, 73100);
        Check(keys == "QXEQ" && checks == 2, "previous miss cannot cancel the next round");

        keys = "";
        cycle = new Cycle(k => keys += k, true, 8, 9700M, true, cancelAfterMiss: cancel);
        var group = Row("00:01", 9344.1M);
        group.PublicClocks = new[] { "00:01", "00:02", "00:02" };
        group.PublicPrices = new decimal?[] { 9344.1M, 9344.7M, 9345M };
        cycle.Observe(group, 100);
        cycle.Observe(group, 300);
        cycle.Observe(sale, 400);
        cycle.Tick(400);
        cycle.Observe(sale, 500);
        cycle.Tick(500);
        cycle.Observe(miss, 600);
        cycle.Observe(sale, 700);
        cycle.Observe(dialog, 800);
        cycle.Tick(1000);
        cycle.Observe(dialog, 1300);
        cycle.Tick(1300);
        Check(keys == "QT  X" && cycle.Buying && cycle.Misses == 1, "miss followed by confirmation blocks refresh and Space");
        cycle.Observe(sale, 1400);
        cycle.Tick(1400);
        cycle.Observe(sale, 1500);
        cycle.Tick(1500);
        cycle.Observe(dialog, 1600);
        Check(checks == 3 && cycle.Spaces == 4, "do not cancel after next row is armed");
        cycle.Observe(sale, 2050);
        cycle.Tick(2050);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9344.7M }, 2200);
        cycle.Tick(2200);
        Check(cycle.Spaces == 6 && cycle.Returns == 0, "refresh and resume second item without E");
        cycle.Observe(miss, 2300);
        cycle.Observe(dialog, 2400);
        Check(checks == 4 && keys.EndsWith("X"), "another confirmed miss can cancel once");
        cycle.Observe(new Reading { Overlay = MarketOverlay.Reward }, 2500);
        cycle.Observe(dialog, 2600);
        Check(checks == 4 && cycle.Successes == 1 && cycle.Misses == 1, "reward correction ends cancellation");
    }

    private static void CheckPurchaseDialog()
    {
        var sale = new Reading { Page = MarketPage.OnSale, Price = 9624.4M };
        var dialog = new Reading { Overlay = MarketOverlay.PurchaseConfirm, Price = 9624.4M };
        string keys = "";
        int checks = 0;
        var cycle = new Cycle(k => keys += k, false, 8, 10000M, true, cancelAfterMiss: () => {
            if (++checks == 1) return false;
            keys += "X";
            return true;
        });
        Trigger(cycle, 9624.4M, 1000);
        cycle.Observe(sale, 1100);
        cycle.Tick(1100);
        cycle.Observe(dialog, 1200);
        cycle.Observe(dialog, 1350);
        for (int t = 1500; t < 2850; t += 150) { cycle.Observe(dialog, t); cycle.Tick(t); }
        Check(keys == "QT  " && cycle.Waiting, "give the first confirmation time to settle");
        for (int t = 2850; t < 6000; t += 150) { cycle.Observe(dialog, t); cycle.Tick(t); }
        Check(keys == "QT   " && cycle.Spaces == 3 && cycle.Waiting, "retry persistent confirmation only once");
        cycle.Tick(71349);
        Check(cycle.Waiting, "confirmation keeps original wait deadline");
        cycle.Tick(71350);
        cycle.Observe(dialog, 72000, 71351);
        Check(checks == 0 && cycle.LastResult == "未确认", "no Escape on a stale dialog or invented result");
        cycle.Observe(dialog, 72100);
        cycle.Observe(dialog, 72300);
        cycle.Observe(dialog, 72500);
        Check(checks == 2 && keys == "QT   X", "recheck after timeout, cancel at most once");
        cycle.Observe(sale, 72700);
        Check(cycle.Returns == 0, "one clear frame cannot return through the modal");
        cycle.Observe(sale, 72900);
        cycle.Observe(Row("00:30", 9624.4M), 73000);
        Check(keys == "QT   XET" && cycle.Misses == 0 && cycle.Successes == 0, "recover to public after timeout");

        foreach (var interruption in new[] {
            new Reading(), sale, new Reading { Overlay = MarketOverlay.UnverifiedPurchase },
            new Reading { Overlay = MarketOverlay.Waiting }, new Reading { Overlay = MarketOverlay.Duplicate },
            new Reading { Overlay = MarketOverlay.PurchaseConfirm },
            new Reading { Overlay = MarketOverlay.PurchaseConfirm, Price = 9500M },
            new Reading { Overlay = MarketOverlay.PurchaseConfirm, Price = 11000M },
            new Reading { Overlay = MarketOverlay.PurchaseConfirm, Price = 9624.4M, PriceConflict = true },
            new Reading { Overlay = MarketOverlay.PurchaseConfirm, Price = 9624.4M, UnconfirmedResult = "失之交臂" },
            dialog })
        {
            keys = "";
            cycle = new Cycle(k => keys += k, false, 8, 10000M, true);
            Trigger(cycle, 9624.4M, 1000);
            cycle.Observe(sale, 1100);
            cycle.Tick(1100);
            cycle.Observe(dialog, 1200);
            cycle.Observe(dialog, 1350);
            cycle.Observe(interruption, 2000, interruption == dialog ? 1400 : 1900);
            for (int t = 2150; t <= 4800; t += 150) { cycle.Observe(dialog, t); cycle.Tick(t); }
            Check(keys == "QT  " && cycle.Waiting, "disarm retry after " + interruption.Overlay + " " + interruption.Price);
            cycle.Observe(new Reading { Overlay = MarketOverlay.Reward }, 5000);
            Check(cycle.Finished && cycle.Successes == 1, "accept a late result after interrupted confirmation");
        }
    }

    private static void CheckDailyClaim()
    {
        string keys = "";
        int checks = 0;
        var cycle = new Cycle(k => keys += k, false, 8, 9700M, true,
            claimDaily: () => { if (++checks == 1) return false; keys += 'D'; return true; });
        var claim = new Reading { Overlay = MarketOverlay.DailyClaim };
        var manual = new Cycle(k => keys += k, false, 8, 9700M, true);
        manual.Observe(claim, 100);
        Check(keys == "" && manual.Spaces == 0 && manual.Status.Contains("手动"), "manual claim on public page");
        Trigger(manual, 9500M, 1000);
        manual.Observe(claim, 1100);
        manual.Tick(1200);
        Check(keys == "Q" && manual.Spaces == 0 && manual.Status.Contains("手动"), "no automatic claim or sale keys");
        keys = "";
        cycle.Observe(Row("00:01", 9344.1M), 100);
        cycle.Observe(claim, 300);
        Check(keys == "", "vanished daily claim cannot send Space");
        cycle.Observe(claim, 500);
        cycle.Observe(new Reading(), 700);
        cycle.Observe(claim, 900);
        cycle.Observe(Row("00:01", 9344.1M), 1100);
        Check(keys == "D" && cycle.Spaces == 1 && checks == 2, "one claim and fresh countdown required");
        cycle.Observe(Row("00:01", 9344.1M), 1300);
        var empty = new Reading { Page = MarketPage.OnSale, EmptySale = true };
        cycle.Observe(empty, 1500);
        cycle.Tick(1500);
        cycle.Observe(claim, 1700);
        cycle.Tick(2200);
        cycle.Observe(claim, 2300);
        cycle.Tick(2300);
        Check(keys == "DQT D" && cycle.Successes == 0, "claim suspends sale keys and is not a purchase");
        cycle.Observe(empty, 2500);
        cycle.Tick(2500);
        Check(keys == "DQT DT " && cycle.Buying, "fresh sale resumes both keys after claim");
        cycle.Observe(new Reading { Overlay = MarketOverlay.Waiting }, 2700);
        cycle.Observe(claim, 2900);
        cycle.Observe(empty, 3100);
        cycle.Tick(3300);
        Check(cycle.Waiting && keys == "DQT DT D", "claim does not clear pending order");
    }

    private static void CheckDiagnosticLog()
    {
        var events = new List<string>();
        var cycle = new Cycle(k => { }, false, 8, 10000M, true, 680);
        int frame = 0;
        var loop = new MonitorLoop(cycle, () => true, buying => {
            frame++;
            if (frame <= 3)
                return PublicThree("00:18", frame % 2 == 0 ? "" : "00:20", "00:30");
            // Three matching samples replace the old clock, then confirm the trigger.
            if (frame <= 7) return Row("00:01", 9303.6M);
            if (!buying || frame > 18) throw new Exception("unexpected diagnostic run state");
            if (frame == 8) return new Reading { Page = MarketPage.OnSale, EmptySale = true };
            if (frame == 10) return new Reading { Overlay = MarketOverlay.PurchaseConfirm };
            if (frame == 11) return new Reading();
            if (frame == 13) return new Reading { Page = MarketPage.OnSale, Price = 10500M };
            if (frame == 14 || frame == 16) Thread.Sleep(600);
            return new Reading { Page = MarketPage.OnSale, Price = 9303.6M,
                Result = frame == 18 ? "抢购成功" : "" };
        }, events.Add);
        loop.Run((s, c, info) => { });
        Check(events.FindAll(s => s.Contains("倒计时=00:18")).Count == 1 &&
            events.Exists(s => s.Contains("复核 00:01")), "suppress idle OCR jitter, retain trigger");
        Check(cycle.Successes == 1 && cycle.Rounds == 1 && cycle.Spaces > 0 && cycle.Returns == 0,
            "diagnostics preserve success stop and do not generate keys");
        Check(events.Exists(s => s.Contains("恢复空格") && s.Contains("购买确认")) &&
            events.Exists(s => s.Contains("恢复空格") && s.Contains("在售价不符")) &&
            events.Exists(s => s.Contains("恢复空格") && s.Contains("500ms")),
            "record actual restart after dialog, price and stale scan pauses");
        Check(events.FindAll(s => s.Contains("本轮统计")).Count == 1 &&
            events.Exists(s => s.Contains("本轮统计") && s.Contains("空格=" + cycle.Spaces) &&
                s.Contains("T=" + cycle.Refreshes) && s.Contains("读价后首空格=") &&
                !s.Contains("读价后首空格=无") && s.Contains("抢购成功")), "one summary for completed round");

        events.Clear();
        var interrupted = new Cycle(k => { }, false, 8, 10000M, true, 680);
        var stopped = new MonitorLoop(interrupted, () => true, buying =>
            buying ? new Reading { Page = MarketPage.OnSale, EmptySale = true } : Row("00:01", 9303.6M), events.Add);
        stopped.Run((s, c, info) => { if (interrupted.Spaces > 0) stopped.Stop(); });
        Check(events.FindAll(s => s.Contains("本轮统计") && s.Contains("中断") &&
            s.Contains("首次读价=无") && s.Contains("读价后首空格=无")).Count == 1,
            "interruption reports once without inventing price or outcome");

        events.Clear();
        frame = 0;
        var corrected = new Cycle(k => { }, false, 8, 10000M, true, 680);
        var late = new MonitorLoop(corrected, () => true, buying => {
            frame++;
            if (frame <= 2) return Row("00:01", 9303.6M);
            if (frame == 18) return new Reading { Page = MarketPage.OnSale, Result = "失之交臂" };
            if (frame == 19) return new Reading { Overlay = MarketOverlay.Reward };
            if (frame > 19) throw new Exception("late reward did not end monitoring");
            return frame % 2 == 0 ? new Reading() : new Reading { Page = MarketPage.OnSale, Price = 9303.6M };
        }, events.Add);
        late.Run((s, c, info) => { });
        Check(events.FindAll(s => s.Contains("停空格原因=")).Count == 6 &&
            events.Exists(s => s.Contains("本轮统计") && s.Contains("停空格=7次")), "cap detail but count every pause");
        Check(events.FindAll(s => s.Contains("本轮统计")).Count == 1 &&
            events.Exists(s => s.Contains("本轮统计") && s.Contains("抢购成功")) &&
            corrected.Successes == 1 && corrected.Misses == 0, "late reward corrects the round summary");
    }

    private static void CheckContinuousSale()
    {
        int pairs = 0;
        var keys = new List<char>();
        var cycle = new Cycle(keys.Add, false, 8, 9700M, true, 675, 'T',
            tapWithSpace: k => { pairs++; keys.Add(k); keys.Add(' '); });
        Trigger(cycle, 9624.4M, 1000);
        var empty = new Reading { Page = MarketPage.OnSale, EmptySale = true };
        cycle.Observe(empty, 1100);
        cycle.Tick(1100);
        cycle.Tick(1107);
        Check(pairs == 1 && new string(keys.ToArray()) == "QT ", "paired refresh and Space on first empty sale");
        cycle.Tick(1108);
        Check(cycle.Spaces == 2 && cycle.Refreshes == 1, "Space repeats between OCR frames at minimum interval");
        for (int ms = 1109; ms <= 17100; ms++)
        {
            if (ms % 200 == 0) cycle.Observe(empty, ms);
            cycle.Tick(ms);
        }
        Check(!cycle.Finished && !cycle.Waiting && cycle.Spaces == 2001 && cycle.Refreshes == 24,
            "empty sale continues beyond 15 seconds at independent intervals");
        int before = keys.Count;
        cycle.Tick(17800);
        Check(keys.Count == before, "stalled scan cannot keep pressing");
        cycle.Observe(new Reading { Overlay = MarketOverlay.PurchaseConfirm }, 17810);
        cycle.Tick(17810);
        cycle.Observe(new Reading(), 17820);
        cycle.Tick(17820);
        Check(keys.Count == before, "no blind confirmation or input on unknown page");
        cycle.Observe(empty, 17900);
        cycle.Tick(17900);
        Check(keys.Count == before + 2, "fresh sale resumes without replaying missed keys");
        cycle.Observe(new Reading { Overlay = MarketOverlay.Waiting }, 18000);
        cycle.Observe(empty, 18200);
        cycle.Tick(18700);
        Check(cycle.Waiting && keys.Count == before + 2, "wait stops both schedules");
        cycle.Observe(new Reading { Overlay = MarketOverlay.Reward }, 19000);
        cycle.Tick(19000);
        Check(cycle.Finished && cycle.Successes == 1 && keys.Count == before + 2, "reward stops both schedules");

        cycle = new Cycle(keys.Add, false, 8, 9700M, true, 675);
        Trigger(cycle, 9344.1M, 1000);
        cycle.Observe(empty, 1300);
        cycle.Tick(1300);
        cycle.Observe(empty, 70999);
        cycle.Tick(70999);
        Check(cycle.Spaces == 2 && cycle.Refreshes == 2, "single sale stays active for 70 seconds after Q");
        cycle.Tick(71000);
        cycle.Observe(empty, 72100);
        cycle.Tick(72100);
        Check(cycle.Spaces == 2 && cycle.Refreshes == 2 && !cycle.Finished && !cycle.Buying &&
            cycle.Misses == 0 && cycle.Returns == 0, "no infinite keys, false miss or E after 70 seconds");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "失之交臂" }, 73000);
        cycle.Observe(empty, 73200);
        Check(cycle.Misses == 1 && cycle.Returns == 1, "late result still ends the round after keys stop");

        foreach (bool ceiling in new[] { true, false })
        {
            cycle = new Cycle(keys.Add, false, 8, 9700M, ceiling);
            Trigger(cycle, 9700M, 1000);
            cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = ceiling ? 9800M : 9600M }, 1100);
            cycle.Tick(1100);
            cycle.Observe(new Reading { Page = MarketPage.OnSale }, 1200);
            cycle.Tick(1200);
            Check(cycle.Spaces == 0 && cycle.Buying, "unreadable price cannot undo known mismatch");
            cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9700M }, 1300);
            cycle.Tick(1300);
            Check(cycle.Spaces == 1, "eligible stock releases price block");
        }
    }

    private static void CheckDuplicateSubmission()
    {
        string keys = "";
        var cycle = new Cycle(k => keys += k, false, 8, 9700M, true, 650);
        Trigger(cycle, 9344.1M, 1000);
        var stock = new Reading { Page = MarketPage.OnSale, Price = 9344.1M };
        var duplicate = new Reading { Page = MarketPage.OnSale, Price = 9344.1M, Overlay = MarketOverlay.Duplicate };
        cycle.Tick(1060);
        Check(keys == "Q", "no input until sale is confirmed");
        cycle.Observe(stock, 1100);
        cycle.Tick(1100);
        cycle.Observe(stock, 1200, 1099);
        cycle.Tick(1200);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9700.1M }, 1300);
        cycle.Tick(1300);
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 1400);
        cycle.Tick(1400);
        Check(keys == "QT  ", "known over-limit price suspends Space through an unreadable frame");
        cycle.Observe(stock, 1500, 1401);
        for (int ms = 1500; ms < 3500; ms++)
        {
            if (ms % 100 == 0) cycle.Observe(ms == 1600 ? duplicate : stock, ms);
            cycle.Tick(ms);
        }
        Check(cycle.Waiting && cycle.Spaces == 15 && cycle.Refreshes == 1 && cycle.Buying && cycle.Misses == 0,
            "duplicate notice stops both schedules through stale stock");
        string paused = keys;
        cycle.Observe(new Reading { Overlay = MarketOverlay.Waiting }, 3500);
        cycle.Observe(duplicate, 3800);
        cycle.Tick(4200);
        Check(cycle.Waiting && keys == paused, "duplicate never overrides pending order");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Overlay = MarketOverlay.Duplicate,
            Result = "失之交臂" }, 4300);
        cycle.Observe(duplicate, 71000);
        Check(cycle.Misses == 1 && !cycle.Buying && cycle.Returns == 0, "result priority, no E through duplicate");
        cycle.Observe(stock, 71100);
        Check(keys == paused, "first clear frame after pending order still holds E");
        cycle.Observe(stock, 71300);
        Check(keys == paused + "E", "normal return after notice clears");

        keys = "";
        cycle = new Cycle(k => keys += k, false, 8, 9700M, true);
        Trigger(cycle, 9344.1M, 1000);
        cycle.Observe(stock, 1100);
        cycle.Tick(1100);
        cycle.Observe(stock, 1200);
        cycle.Tick(1200);
        cycle.Observe(duplicate, 1300);
        cycle.Observe(duplicate, 16100);
        cycle.Tick(16300);
        Check(cycle.Waiting && !cycle.Finished, "duplicate survives the old 15 second timeout");
        cycle.Tick(71299);
        Check(cycle.Waiting && !cycle.Finished, "70 second wait starts at notice, not first Space");
        cycle.Tick(71300);
        Check(!cycle.Finished && !cycle.Buying && cycle.LastResult == "未确认" &&
            cycle.Misses == 0 && cycle.Returns == 0 && keys == "QT  ",
            "duplicate cannot reset wait deadline or invent an outcome");
        cycle.Observe(duplicate, 71350);
        cycle.Observe(stock, 71400);
        cycle.Observe(new Reading(), 71500);
        cycle.Observe(stock, 71600);
        Check(cycle.Returns == 0, "unknown frame breaks recovery confirmation");
        cycle.Observe(stock, 71700);
        Check(keys == "QT  E", "two clear frames recover automatically");
        cycle.Observe(Row("00:01", 9344.1M), 72000);
        cycle.Observe(Row("00:01", 9344.1M), 72200);
        cycle.Observe(Row("00:01", 9344.1M), 72400);
        Check(keys == "QT  ET" && cycle.Rounds == 1, "refresh public and reject stale last second");
        cycle.Observe(Row("00:09", 9344.1M), 72600);
        Check(cycle.DisplayClock == "00:01" && !cycle.Locked, "review new clock after stale first row");
        cycle.Observe(Row("00:09", 9344.1M), 72800);
        cycle.Observe(Row("00:09", 9344.1M), 73000);
        Check(cycle.Clock == "00:09", "read countdown after auto recovery");
        Trigger(cycle, 9344.1M, 75000);
        Check(cycle.Rounds == 2 && cycle.Buying && keys.EndsWith("ETQ"), "resume monitoring after timeout");
    }

    private static void CheckSaleLayers()
    {
        string keys = "";
        int clicks = 0;
        var cycle = new Cycle(k => keys += k, false, 8, 9700M, true, 650, 'T', () => { clicks++; return true; });
        var byPrice = Row("00:02", 9344.1M);
        byPrice.Order = ListingOrder.Price;
        cycle.Observe(byPrice, 100);
        Check(clicks == 0, "one price frame cannot flip the sort toggle");
        cycle.Observe(byPrice, 300);
        cycle.Observe(byPrice, 500);
        cycle.Observe(byPrice, 700);
        cycle.Observe(Row("00:01", 9344.1M), 900);
        Check(clicks == 1 && keys == "T" && cycle.Refreshes == 1 && cycle.Clock == "--:--",
            "toggle once, refresh only on confirmed time order and discard the stale first row");
        keys = "";
        cycle.Observe(Row("00:02", 9344.1M), 1400);
        cycle.Observe(Row("00:01", 9344.1M), 1600);
        cycle.Observe(new Reading { Page = MarketPage.Public, Price = 9344.1M, Clock = "00:01" }, 1800);
        cycle.Observe(Row("00:01", 9344.1M), 2000);
        Check(keys == "", "unknown sort disarms Q");
        cycle.Observe(Row("00:01", 9344.1M), 3000);
        var available = new Reading { Page = MarketPage.OnSale, Price = 9344.1M };
        cycle.Observe(available, 3060);
        cycle.Tick(3060);
        cycle.Observe(available, 3067);
        cycle.Tick(3067);
        var wait = new Reading { Overlay = MarketOverlay.Waiting };
        cycle.Observe(wait, 3100);
        cycle.Tick(3200);
        cycle.Observe(new Reading(), 3300);
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 3400);
        cycle.Observe(new Reading { Result = "失之交臂" }, 4000);
        cycle.Tick(5000);
        Check(cycle.Waiting && keys == "QT " && cycle.Misses == 0, "wait latched across blank and sale frames");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Overlay = MarketOverlay.Waiting,
            Result = "失之交臂" }, 5500);
        cycle.Tick(81000);
        Check(!cycle.Waiting && !cycle.Buying && cycle.Misses == 1 && keys == "QT ", "confirmed miss while paused");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Overlay = MarketOverlay.Waiting }, 83000);
        cycle.Observe(new Reading(), 84000);
        Check(keys == "QT ", "80 seconds does not bypass overlay or unknown page");
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 85000);
        Check(keys == "QT ", "a single frame after the waiting layer cannot send E");
        cycle.Observe(wait, 85100);
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 85200);
        Check(keys == "QT ", "waiting layer resets return confirmation");
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 85400);
        cycle.Observe(byPrice, 86000);
        cycle.Observe(byPrice, 86200);
        Check(keys == "QT E" && clicks == 2, "recheck sorting after returning to public");
        cycle.Observe(Row("00:00", 9344.1M), 86400);
        cycle.Observe(Row("00:00", 9344.1M), 86600);
        cycle.Observe(Row("00:00", 9344.1M), 86800);
        Check(keys == "QT ET", "refresh once after the second toggle without retriggering a stale zero");
        Trigger(cycle, 9344.1M, 88000);
        cycle.Observe(wait, 88500);
        cycle.Observe(new Reading { Overlay = MarketOverlay.Reward, Result = "失之交臂" }, 88900);
        cycle.Tick(189000);
        Check(cycle.Finished && cycle.Successes == 1 && cycle.Misses == 1 && keys == "QT ETQ",
            "reward overrides underlying result and stops without an E");

        keys = "";
        cycle = new Cycle(k => keys += k, false, 8, 9700M, true);
        Trigger(cycle, 9344.1M, 1000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 1100);
        cycle.Tick(70000);
        Check(cycle.Buying && cycle.Returns == 0, "no E before sale hold ends");
        cycle.Observe(wait, 70500);
        cycle.Observe(wait, 85000);
        cycle.Tick(85500);
        Check(cycle.Waiting && !cycle.Finished, "wait survives old 15 second timeout");
        cycle.Tick(140499);
        Check(cycle.Waiting && !cycle.Finished, "repeated wait does not reset deadline");
        cycle.Tick(140500);
        Check(!cycle.Finished && !cycle.Buying && keys == "Q" && cycle.Misses + cycle.Successes == 0,
            "wait timeout recovers without inventing an outcome");
        cycle.Observe(wait, 140700);
        cycle.Observe(new Reading { Overlay = MarketOverlay.PurchaseConfirm }, 141000);
        cycle.Observe(new Reading { Overlay = MarketOverlay.Reward }, 141500);
        Check(cycle.Finished && cycle.Successes == 1 && cycle.Misses == 0 && keys == "Q",
            "late reward during recovery stops without E or extra Space");

        keys = "";
        cycle = new Cycle(k => keys += k, false, 8, 9700M, true);
        cycle.Observe(Row("00:01", 9344.1M), 100);
        cycle.Observe(Row("00:00", 9344.1M), 300);
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 400);
        cycle.Observe(new Reading(), 500);
        cycle.Tick(600);
        Check(keys == "Q", "obscured sale suspends keys even without wait text");
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 700);
        cycle.Tick(710);
        Check(keys == "QT ", "clear sale starts both keys without waiting for price OCR");
        cycle.Observe(available, 760);
        cycle.Tick(760);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "失之交臂" }, 800);
        cycle.Observe(new Reading { Overlay = MarketOverlay.Reward }, 900);
        cycle.Tick(81000);
        Check(cycle.Finished && cycle.Misses == 0 && cycle.Successes == 1 && keys == "QT  ",
            "late reward in the 80 second hold corrects a miss once");
    }

    private static void CheckCompeting()
    {
        var reader = new Reader();
        using (var frame = new Bitmap(2560, 1440))
        using (var g = Graphics.FromImage(frame))
        using (var font = new Font("Microsoft YaHei UI", 32, GraphicsUnit.Pixel))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.FromArgb(7, 17, 23));
            g.DrawString("购买时优先选取最低价库存", font, Brushes.LightGray, 165, 290);
            g.DrawString("少侠手速有点快，请稍候再试", font, Brushes.White, 1050, 235);
            Check(reader.SaleRow(frame, true).Overlay == MarketOverlay.None, "speed warning is not a pending order");
            g.DrawString("销金窟中还有其他少侠也在出手", font, Brushes.LightGray, 1010, 838);
            var pending = reader.SaleRow(frame, true);
            Check(pending.Overlay == MarketOverlay.Waiting &&
                reader.PublicRow(frame, true).Overlay == MarketOverlay.Waiting, "competition during sale and return");
            string keys = "";
            var cycle = new Cycle(k => keys += k, false, 8, 10000M, true, 680);
            Trigger(cycle, 9624.4M, 1000);
            var sale = new Reading { Page = MarketPage.OnSale, Price = 9624.4M };
            cycle.Observe(new Reading { Page = MarketPage.OnSale, EmptySale = true }, 1100);
            cycle.Tick(1100);
            cycle.Observe(new Reading { Page = MarketPage.OnSale, PriceConflict = true }, 1800);
            cycle.Tick(1800);
            cycle.Observe(new Reading { Page = MarketPage.OnSale }, 1900);
            cycle.Tick(1900);
            Check(keys == "QT T", "price disagreement keeps refresh but blocks Space through blank prices");
            cycle.Observe(sale, 2000);
            cycle.Tick(2000);
            cycle.Observe(pending, 65500);
            cycle.Observe(sale, 66000);
            cycle.Tick(66000);
            Check(keys == "QT T " && cycle.Waiting, "competition latches both keys through OCR gaps");
            cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "失之交臂" }, 69000);
            cycle.Observe(pending, 71000);
            cycle.Observe(sale, 71200);
            cycle.Observe(pending, 71400);
            cycle.Observe(sale, 71600);
            Check(cycle.Misses == 1 && cycle.Returns == 0, "no E through flickering competition");
            cycle.Observe(sale, 71900);
            Check(keys == "QT T E", "one E after competition clears");
        }
    }

    private static void CheckNavigation()
    {
        var nav = new MarketNavigation();
        using (var frame = new Bitmap(2560, 1440))
        using (var g = Graphics.FromImage(frame))
        using (var font = new Font("Microsoft YaHei UI", 36, GraphicsUnit.Pixel))
        {
            // ClearType adds colored fringes to white labels, unlike the game renderer.
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Black);
            g.DrawString("商店", font, Brushes.Gold, 1954, 544);
            g.DrawString("武林录", font, Brushes.Gold, 2240, 390);
            Check(nav.Identify(frame) == EntryStep.Shop, "open shop from menu");
            g.Clear(Color.Black);
            g.DrawString("交易  充值", font, Brushes.White, 1120, 56);
            Check(nav.Identify(frame) == EntryStep.Trade, "switch inside shop without Escape");
            g.Clear(Color.Black);
            g.DrawString("交易  充值", font, Brushes.Gold, 1120, 56);
            g.DrawString("我的关注", font, Brushes.White, 370, 650);
            g.DrawString("外观推荐", font, Brushes.Gold, 500, 210);
            Check(nav.Identify(frame) == EntryStep.Favorites, "trade home opens favorites");
            var instrument = new MarketNavigation("八音窍");
            Point found;
            Check(instrument.Identify(frame, out found) == EntryStep.SearchGrid && found.IsEmpty,
                "a different product never uses the old favorite slot");
            foreach (Point location in new[] { new Point(1055, 840), new Point(380, 490), new Point(1740, 1080) })
            {
                g.FillRectangle(Brushes.Black, 350, 300, 2050, 960);
                g.DrawString("八音窍", font, Brushes.White, location);
                Check(instrument.Identify(frame, out found) == EntryStep.ProductCard &&
                    Math.Abs(found.X - location.X - 55) < 16 && Math.Abs(found.Y - location.Y - 23) < 12,
                    "locate a moving product " + location);
                Check(new MarketNavigation("八音").Identify(frame) == EntryStep.ProductCard,
                    "八音 resolves to 八音窍 " + location);
                Check(new MarketNavigation("音窍").Identify(frame) == EntryStep.SearchGrid,
                    "no unrelated partial name match " + location);
            }
            g.FillRectangle(Brushes.Black, 350, 300, 2050, 960);
            g.DrawString("自选商品", font, Brushes.White, 435, 670);
            Check(new MarketNavigation(" 自选商品 ").Identify(frame) == EntryStep.ProductCard, "typed item");
            g.DrawString("珍品外观", font, Brushes.White, 723, 210);
            var rare = new MarketNavigation("八音窍", true);
            Check(rare.Identify(frame) == EntryStep.RareTab, "explicit rare route skips recommended");
            Check(instrument.Identify(frame) == EntryStep.RareTab, "missing card goes to rare tab");
            Check(new MarketNavigation("自选商品").Identify(frame) == EntryStep.ProductCard,
                "auto uses visible recommended card");
            g.FillRectangle(Brushes.Black, 465, 200, 725, 78);
            g.DrawString("外观推荐", font, Brushes.White, 500, 210);
            g.DrawString("珍品外观", font, Brushes.Gold, 723, 210);
            Check(rare.Identify(frame) == EntryStep.RareTab, "hover does not select rare tab");
            g.FillRectangle(Brushes.Gold, 720, 275, 180, 2);
            Check(instrument.Identify(frame) == EntryStep.RareGrid, "stay on rare tab to scroll");
            g.DrawString("八音窍", font, Brushes.White, 1055, 753);
            Check(rare.Identify(frame, out found) == EntryStep.ProductCard && found.X > 1050 &&
                found.X < 1200 && found.Y > 750 && found.Y < 800, "rare title position");
            Check(new MarketNavigation("音窍").Identify(frame) == EntryStep.RareGrid, "rare rejects suffix");
            Check(!MarketNavigation.ShouldTryRare(EntryStep.SelectItem, 2) &&
                MarketNavigation.ShouldTryRare(EntryStep.SelectItem, 3) &&
                !MarketNavigation.ShouldTryRare(EntryStep.PublicTab, 3), "fallback only during item lookup");
            bool up = true;
            int unchanged = 3;
            Check(MarketNavigation.ContinueSearch(ref up, ref unchanged, 3) && up, "keep looking after three");
            unchanged = 5;
            Check(MarketNavigation.ContinueSearch(ref up, ref unchanged, 5) && !up && unchanged == 0,
                "reverse at top");
            unchanged = 5;
            Check(!MarketNavigation.ContinueSearch(ref up, ref unchanged, 18), "stop at bottom");
            up = true;
            unchanged = 0;
            Check(MarketNavigation.ContinueSearch(ref up, ref unchanged, 48) && !up &&
                !MarketNavigation.ContinueSearch(ref up, ref unchanged, 144), "bound scrolling on changing grids");
            g.Clear(Color.Black);
            g.DrawString("我的关注   心愿单", font, Brushes.Gold, 202, 58);
            g.DrawString("前往购买", font, Brushes.White, 2350, 1320);
            Check(nav.Identify(frame) == EntryStep.SelectItem, "do not open unverified favorite");
            Check(rare.Identify(frame) == EntryStep.Back, "leave unmatched favorites to find rare items");
            g.DrawString("岁华·碧海流辉", font, Brushes.White, 1935, 234);
            Check(nav.Identify(frame) == EntryStep.OpenListings, "verified favorite and entry button");
            g.FillRectangle(Brushes.Black, 2345, 1310, 167, 68);
            g.DrawString("购买", font, Brushes.White, 2350, 1320);
            Check(nav.Identify(frame) == EntryStep.Unclear, "never treat purchase as navigation");
            g.FillRectangle(Brushes.Black, 0, 0, 700, 160);
            g.DrawString("在售   公示   历史成交", font, Brushes.White, 265, 202);
            Check(nav.Identify(frame) == EntryStep.PublicTab, "switch to public within same listing");
            g.FillRectangle(Brushes.Gold, 430, 245, 76, 5);
            g.DrawString("购买时优先选取最低价库存", font, Brushes.White, 161, 287);
            Check(nav.Identify(frame) == EntryStep.PublicTab, "hovering the public tab is still on sale");
            g.FillRectangle(Brushes.Black, 150, 280, 430, 65);
            g.DrawString("公示结束后可以进行购买", font, Brushes.White, 161, 287);
            Check(nav.Identify(frame) == EntryStep.Ready, "confirmed target public page needs no input");
            Check(instrument.Identify(frame) != EntryStep.Ready, "wrong item cannot start a custom run");
            foreach (int top in new[] { 80, 0, 160 })
            using (var tall = new Bitmap(2560, 1600))
            {
                using (var client = Graphics.FromImage(tall)) client.DrawImageUnscaled(frame, 0, top);
                Point point;
                Rectangle view;
                Check(nav.IdentifyLayout(tall, out point, out view) == EntryStep.Ready &&
                    view == new Rectangle(0, top, 2560, 1440), "16:10 public panel at " + top + " got " + view);
                Check(instrument.Identify(tall) != EntryStep.Ready, "16:10 still requires the whole item title");
            }
            using (var window = new Bitmap(frame, 2560, 1415))
                Check(nav.Identify(window) == EntryStep.Ready, "windowed 2560x1415 public panel");
            using (var listing = (Bitmap)frame.Clone())
            {
                using (var panel = Graphics.FromImage(listing))
                using (var label = new Font("Microsoft YaHei UI", 27, GraphicsUnit.Pixel))
                {
                    panel.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    panel.DrawString("时间排序", label, Brushes.White, 605, 300);
                    panel.DrawRectangle(Pens.LightGray, 733, 304, 30, 30);
                    panel.DrawString("9870.2万", label, Brushes.White, 238, 360);
                    panel.DrawString("00:04", label, Brushes.LightGray, 696, 409);
                }
                var reader = new Reader();
                foreach (int width in new[] { 2560, 1920, 1600 })
                using (var window = new Bitmap(listing, width, width * 9 / 16))
                {
                    Point point;
                    Rectangle view;
                    Check(nav.IdentifyLayout(window, out point, out view) == EntryStep.Ready &&
                        view == new Rectangle(Point.Empty, window.Size), "public layout " + window.Size);
                    var first = reader.PublicRow(window);
                    Check(first.Order == ListingOrder.Time && first.Price == 9870.2M && first.Clock == "00:04",
                        "public OCR at " + window.Size + " got " + first.Order + " " + first.Price + " " + first.Clock);
                    Check(instrument.Identify(window) != EntryStep.Ready, "verify title at " + width);
                }
                using (var panel = Graphics.FromImage(listing))
                using (var label = new Font("Microsoft YaHei UI", 27, GraphicsUnit.Pixel))
                {
                    panel.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    panel.FillRectangle(Brushes.Black, 680, 398, 104, 60);
                    panel.DrawString("00:07", label, Brushes.LightGray, 696, 409);
                }
                foreach (int width in new[] { 2560, 1920, 1600 })
                using (var window = new Bitmap(listing, width, width * 9 / 16))
                {
                    var first = reader.PublicRow(window);
                    Check(first.Clock != "00:01" && first.Clock != "00:00", "never trigger from 00:07 at " + width);
                }
                foreach (int left in new[] { 17, 0, 34 })
                using (var window = new Bitmap(2560, 1421))
                {
                    using (var client = Graphics.FromImage(window))
                        client.DrawImage(listing, left, 0, 2526, 1421);
                    Point point;
                    Rectangle view;
                    Check(nav.IdentifyLayout(window, out point, out view) == EntryStep.Ready &&
                        view == new Rectangle(left, 0, 2526, 1421),
                        "2560x1421 public layout at " + left + " got " + view);
                }
            }
            g.FillRectangle(Brushes.Black, 1910, 220, 415, 91);
            Check(nav.Identify(frame) != EntryStep.Ready, "wrong listing cannot start monitoring");
            g.DrawString("八音窍", font, Brushes.White, 1950, 233);
            Check(instrument.Identify(frame) == EntryStep.Ready && nav.Identify(frame) != EntryStep.Ready,
                "custom listing requires the selected title");
        }
        var cycle = new Cycle(k => { throw new Exception("unexpected key"); }, false, 8, 9700M, true);
        int entries = 0;
        MonitorLoop loop = null;
        loop = new MonitorLoop(cycle, () => true, buying => {
            Check(entries == 1, "navigation completes before first scan");
            return Row("00:09", 9000M);
        }, null, report => { entries++; report("已确认公示"); });
        loop.Run((s, c, info) => { if (cycle.Frames >= 2) loop.Stop(); });
        Check(entries == 1 && cycle.Spaces == 0, "only enter once per run");
        loop = new MonitorLoop(cycle, () => true, buying => { throw new Exception("unexpected scan"); },
            null, report => loop.Stop());
        loop.Run((s, c, info) => { });
        Check(loop.EndReason == "停止按钮触发", "stop during navigation prevents monitoring");
        string keys = "";
        cycle = new Cycle(k => keys += k, false, 8, 9700M, true, 650, 'R', () => true);
        var price = Row("00:01", 9600M);
        price.Order = ListingOrder.Price;
        cycle.Observe(price, 100);
        cycle.Observe(price, 300);
        cycle.Observe(price, 500);
        Check(keys == "", "no refresh before the time-order label appears");
        cycle.Observe(Row("00:01", 9600M), 700);
        cycle.Observe(Row("00:01", 9600M), 900);
        Check(keys == "R" && !cycle.Buying, "configured refresh key once, require two fresh eligible rows");
    }

    private static void CheckClockReview()
    {
        string keys = "";
        var cycle = new Cycle(k => keys += k, false, 8, 10000M, true);
        cycle.Observe(Row("01:33", 9500M), 0);
        int now = 0;
        foreach (string jump in new[] { "07:33", "01:03", "00:00", "00:00" })
        {
            cycle.Observe(Row(jump, 9500M), now += 500);
            Check(cycle.Clock == "--:--" && cycle.DisplayClock == "01:33" && !cycle.Locked &&
                cycle.Timing.Contains("复核") && keys == "", "discard jump " + jump);
        }
        cycle.Observe(Row("01:32", 9500M), 2500);
        Check(cycle.Clock == "01:32" && cycle.DisplayClock == "01:32", "normal minute change resumes immediately");
        cycle.Observe(Row("01:30", 9500M), 63000);
        Check(cycle.Clock == "01:30", "allow elapsed time plus minute rounding");
        cycle.Observe(Row("00:01", 9500M), 63500);
        cycle.Observe(Row("00:01", 9500M), 64000);
        cycle.Observe(Row("", 9500M), 64500);
        cycle.Observe(Row("00:01", 9500M), 65000);
        cycle.Observe(Row("00:01", 9500M), 65500);
        Check(!cycle.Locked && cycle.DisplayClock == "01:30", "missing clock breaks replacement streak");
        cycle.Observe(Row("00:01", 9600M), 66000);
        cycle.Observe(Row("00:01", 9600M), 66500);
        Check(!cycle.Locked && cycle.DisplayClock == "01:30", "changed price breaks replacement streak");
        cycle.Observe(Row("00:01", 9600M), 67000);
        Check(cycle.Locked && cycle.Clock == "00:01" && keys == "", "replacement starts fresh trigger confirmation");
        cycle.Observe(Row("00:01", 9600M), 67500);
        Check(keys == "Q", "new listing can trigger after confirmation");

        // Drive the real session publication path with synthetic full and quick scans.
        cycle = new Cycle(k => { throw new Exception("unexpected key during review"); }, false, 8, 10000M, true);
        var type = typeof(Cycle).Assembly.GetType("YanYun.MarketSession", true);
        var session = Activator.CreateInstance(type, new object[] { null, Reader.DefaultItem, cycle, null, null });
        Func<Reading> published = () => (Reading)type.GetField("Listings").GetValue(session);
        var heldField = typeof(Reading).GetField("HeldClocks",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var full = Row("01:33", 9624.4M);
        full.PublicPrices = new decimal?[] { full.Price, full.Price, full.Price, full.Price, full.Price };
        full.Stock = new int?[5];
        full.PublicClocks = new[] { "01:33", "01:34", "01:35", "01:36", "01:37" };
        cycle.Observe(full, 0);
        var quick = PublicThree("00:00", "01:33", "00:01");
        cycle.Observe(quick, 500);
        var listed = published();
        var held = (string[])heldField.GetValue(listed);
        Check(held[0] == "01:33" && held[2] == "01:35" && held[3] == "01:36" && held[4] == "01:37" &&
            listed.PublicClocks[1] == "01:33" && cycle.PreviewCount(listed) == 0, "review quick scan independently");
        Check(quick.Clock == "00:00" && quick.PublicClocks[2] == "00:01", "preserve raw OCR for diagnostics");
        full.PublicClocks = new[] { "01:33", "01:33", "01:35", "07:36", "00:00" };
        cycle.Observe(full, 1000);
        listed = published();
        held = (string[])heldField.GetValue(listed);
        Check(held[3] == "01:36" && held[4] == "01:37" && listed.PublicClocks[3] == "" &&
            listed.PublicClocks[4] == "" && cycle.PreviewCount(listed) == 2, "review lower rows independently");
        var partial = PublicThree("01:33", "02:34", "01:35");
        partial.PublicPrices = null;
        cycle.Observe(partial, 1500);
        full.PublicClocks[1] = "02:34";
        cycle.Observe(full, 2000);
        cycle.Observe(partial, 2500);
        cycle.Observe(full, 3000);
        Check(published().PublicClocks[1] == "02:34" && published().PublicClocks[3] == "07:36" &&
            published().PublicClocks[4] == "00:00", "clock-only scans preserve full-scan review progress");

        foreach (int bad in new[] { 1, 2 })
        {
            keys = "";
            cycle = new Cycle(k => keys += k, false, 8, 10000M, true);
            cycle.Observe(PublicThree("00:02", bad == 1 ? "00:09" : "00:02", "00:09"), 0);
            var near = PublicThree("00:01", "00:02", "00:02");
            cycle.Observe(near, 500);
            cycle.Observe(near, 750);
            var view = new OverlayView();
            view.Update(cycle, null, cycle.Status, true, false, 750);
            Check(keys == "Q" && view.Count == bad && view.Rows.PublicClocks[bad] == "",
                "do not include or skip a jumping group row " + bad);
        }
    }

    private static void CheckPublicRecovery()
    {
        var keys = new List<char>();
        var cycle = new Cycle(keys.Add, false, 8, 10500M, true);
        cycle.Observe(Row("00:32", 10000M), 0);
        cycle.Observe(Row("", 10000M), 300);
        Check(cycle.DisplayClock == "00:32" && cycle.Clock == "--:--" && cycle.Timing.Contains("上次") &&
            !cycle.Locked, "brief dropout is display only");
        cycle.Observe(Row("", null), 600);
        Check(cycle.DisplayClock == "00:32" && cycle.Clock == "--:--" && !cycle.Price.HasValue &&
            !cycle.Locked, "missing price and time never reuse trigger data");
        cycle.Observe(Row("", 10000M), 1600);
        Check(cycle.DisplayClock == "--:--", "do not extend stale text on repeated dropouts");
        cycle.Observe(Row("00:09", 10000M), 1800);
        cycle.Observe(Row("", 9000M), 1900);
        Check(cycle.DisplayClock == "--:--", "changed price clears display");
        cycle.Observe(Row("00:01", 9000M), 2000);
        cycle.Observe(Row("", 9000M), 2100);
        Check(cycle.DisplayClock == "--:--" && !cycle.Locked, "never hold a trigger clock");

        int entries = 0, checks = 0, afterWait = 0;
        int before = cycle.ReadableRows;
        var watch = Stopwatch.StartNew();
        var loop = new MonitorLoop(cycle, () => true, buying => {
            if (watch.ElapsedMilliseconds > 20000) throw new Exception("public recovery timed out");
            if (buying) return new Reading { Page = MarketPage.OnSale };
            if (checks == 0)
            {
                var missing = PublicThree("", "00:01", "00:01");
                missing.Price = missing.PublicPrices[0] = null;
                return missing;
            }
            if (checks < 3) return new Reading();
            if (++afterWait <= 2) return new Reading { Page = MarketPage.Public, Order = ListingOrder.Price };
            return Row("00:01", 10000M);
        }, null, report => entries++, recheckLayout: () => {
            checks++;
            return "复核";
        });
        bool waited = false;
        loop.Run((status, time, info) => {
            if (status.Contains("安全等待")) waited = true;
            if (cycle.Buying) loop.Stop();
        });
        Check(entries == 1 && checks == 3 && waited && afterWait == 4,
            "recover without navigating or stopping after three checks");
        Check(cycle.ReadableRows == before + 2 && new string(keys.ToArray()) == "Q",
            "wait for two fresh target frames after recovery, got " + (cycle.ReadableRows - before) +
            " frames, keys " + new string(keys.ToArray()));
    }

    private static void CheckVersionOne()
    {
        var keys = new List<char>();
        var sale = new Reading { Page = MarketPage.OnSale, EmptySale = true };
        var warning = new Reading { Page = MarketPage.OnSale, TooFast = true };
        var cycle = new Cycle(keys.Add, false, 8, 10000M, true, 680, delaySeconds: 50, minimum: 9000M, adaptive: true);
        Check(cycle.Eligible(9000M) && cycle.Eligible(10000M) && !cycle.Eligible(8999.9M) &&
            !cycle.Eligible(10000.1M) && !cycle.Eligible(null), "inclusive price band");
        Trigger(cycle, 8900M, 1000);
        Check(keys.Count == 0, "floor protects public page");
        Trigger(cycle, 9700M, 3000);
        cycle.Observe(sale, 52999);
        cycle.Tick(52999);
        cycle.Tick(53000);
        Check(keys.Count == 1 && keys[0] == 'Q', "silent until post-delay screenshot");
        cycle.Observe(sale, 53025, 52995);
        cycle.Tick(53025);
        Check(keys.Count == 1, "cannot start on frame captured before 50 seconds");
        cycle.Observe(sale, 53100, 53000);
        cycle.Tick(53100);
        Check(new String(keys.ToArray()) == "QT ", "first pair without sale price after Q + 50s");
        cycle.Observe(warning, 53300);
        cycle.Observe(warning, 53700);
        cycle.Tick(53800);
        Check(cycle.Warnings == 1 && cycle.CurrentRefreshMs == 1050 &&
            cycle.Refreshes == 1 && cycle.Spaces == 2, "one warning slows only refresh");
        cycle.Observe(sale, 54300);
        cycle.Observe(warning, 54500);
        Check(cycle.Warnings == 2 && cycle.CurrentRefreshMs == 1150, "another notice increases interval");
        for (int i = 1; i <= 5; i++)
        {
            cycle.Observe(sale, 54500 + i * 1200);
            cycle.Tick(54500 + i * 1200);
        }
        Check(cycle.CurrentRefreshMs == 1100, "recover after five clean refreshes");
        cycle.Tick(73000);
        Check(!cycle.Buying && cycle.LastResult == "未确认", "delay does not extend the Q deadline");
        keys.Clear();
        cycle = new Cycle(keys.Add, false, 8, 10000M, true, 680, delaySeconds: 50);
        var group = PublicThree("00:01", "00:01", "00:02");
        cycle.Observe(group, 100);
        cycle.Observe(group, 300);
        cycle.Observe(sale, 50300);
        cycle.Tick(50300);
        cycle.Observe(warning, 50700);
        Check(cycle.CurrentRefreshMs == 680, "adaptive opt-out");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "失之交臂" }, 51000);
        cycle.Observe(sale, 51200);
        cycle.Tick(51200);
        Check(cycle.ListingNumber == 2 && cycle.Spaces == 2, "delay once per group");
        cycle = new Cycle(keys.Add, false, 8, 10000M, true, 680, minimum: 9000M);
        Trigger(cycle, 9624.4M, 1000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 8999.9M }, 1150);
        cycle.Tick(1150);
        Check(cycle.Spaces == 0, "sale floor protection");
        cycle.Observe(sale, 1300);
        cycle.Tick(1300);
        var dialog = new Reading { Overlay = MarketOverlay.PurchaseConfirm, Price = 10000.1M };
        cycle.Observe(dialog, 1450);
        cycle.Observe(dialog, 1600);
        Check(cycle.Spaces == 1, "never confirm over ceiling");
        dialog.Price = 9624.4M;
        cycle.Observe(dialog, 1750);
        Check(cycle.Spaces == 1, "one price sample cannot submit");
        cycle.Observe(dialog, 1900);
        cycle.Observe(dialog, 2050);
        cycle.Tick(2200);
        Check(cycle.Waiting && cycle.Spaces == 2, "confirm once and wait");
        Check(MonitorLoop.ScanInterval(false, false, false, 0, "00:02") <
            MonitorLoop.ScanInterval(false, false, false, 0, "00:03"), "accelerate near deadline");
        Check(MonitorLoop.ScanInterval(true, false, false, 1000, "") <
            MonitorLoop.ScanInterval(true, false, false, 50000, ""), "accelerate near first T");
        var trigger = new Cycle(keys.Add, false, 8, 10000M, true);
        trigger.Observe(PublicThree("00:05","00:06","00:07"), 100);
        trigger.Observe(PublicThree("00:05","00:06","00:07"), 600);
        trigger.Observe(PublicThree("00:04","00:06","00:07"), 1100);
        trigger.Observe(PublicThree("00:04","00:06","00:07"), 1600);
        Check(trigger.Timing.StartsWith("校时预计") && !trigger.Buying, "calibration alone never buys");
    }

    private static void CheckUpdates()
    {
        Check(UpdateCheck.IsNewer("v1.10", "v1.9"), "numeric version comparison");
        Check(UpdateCheck.IsNewer("2.0.1", "V2.0"), "patch and optional version prefix");
        Check(!UpdateCheck.IsNewer("v1.1.0.0", "v1.1"), "missing version components are zero");
        Check(!UpdateCheck.IsNewer("v1.0", "v1.1"), "no downgrade");
        Check(!UpdateCheck.IsNewer(UpdateCheck.CurrentTag, typeof(UpdateCheck).Assembly.GetName().Version.ToString()) &&
            !UpdateCheck.IsNewer(typeof(UpdateCheck).Assembly.GetName().Version.ToString(), UpdateCheck.CurrentTag),
            "launcher version matches binary");
        string json = @"{""tag_name"":""v1.2"",""draft"":false,""prerelease"":false,""html_url"":""https://example.invalid""}";
        string tag = UpdateCheck.ReadRelease(json).Tag;
        Check(UpdateCheck.ReadRelease(json.Replace("{", "{\"body\":\"更新内容\",")).Notes == "更新内容",
            "show release notes as text");
        Check(tag == "v1.2", "read release tag");
        var renamed = UpdateCheck.ReadRelease(json.Replace("{", "{\"name\":\"燕云抢购助手 v1.1.1\","));
        Check(renamed.DisplayVersion == "v1.1.1" && renamed.Tag == "v1.2", "renamed release keeps its update tag");
        Check(UpdateCheck.ReadRelease(json).DisplayVersion == tag, "missing release title falls back to tag");
        Check(new UpdateCheck.Release { Tag = UpdateCheck.CurrentTag }.DisplayVersion == UpdateCheck.DisplayVersion &&
            UpdateCheck.IsNewer(UpdateCheck.CurrentTag, "v1.5"), "display version does not roll back installer version");
        Check(UpdateCheck.ReleasePage(tag) == "https://github.com/mmingtao0-source/YanYun/releases/tag/v1.2",
            "only open the configured GitHub release");
        string assetJson = @"{""tag_name"":""v99.0"",""draft"":false,""prerelease"":false,""assets"":[{
            ""name"":""YanYun.exe"",""size"":3,""state"":""uploaded"",
            ""digest"":""sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad""}]}";
        var asset = UpdateCheck.Installer(UpdateCheck.ReadRelease(assetJson));
        var future = UpdateCheck.ReadRelease(assetJson.Replace("{\"tag_name\"", "{\"name\":\"燕云抢购助手 v1.2.1 · 测试\",\"tag_name\""));
        Check(future.DisplayVersion == "v1.2.1" && future.Tag == "v99.0" &&
            UpdateCheck.Installer(future).Name == "YanYun.exe", "future releases update by tag despite lower display number");
        UpdateCheck.Verify(asset, new byte[] { 97, 98, 99 });
        Check(asset.Name == "YanYun.exe" && asset.Size == 3, "verified release asset");
        foreach (var invalid in new[] { assetJson.Replace("YanYun.exe", "other.exe"),
            assetJson.Replace("sha256:", ""), assetJson.Replace("uploaded", "open"),
            assetJson.Replace("v99.0", UpdateCheck.CurrentTag), assetJson.Replace("v99.0", "v1.0"),
            assetJson.Replace(@"size"":3", @"size"":999999999") })
        {
            bool rejected = false;
            try { UpdateCheck.Installer(UpdateCheck.ReadRelease(invalid)); }
            catch (System.IO.InvalidDataException) { rejected = true; }
            Check(rejected, "reject untrusted or obsolete update");
        }
        foreach (byte[] invalid in new[] { new byte[] { 97, 98 }, new byte[] { 97, 98, 0 } })
        {
            bool rejected = false;
            try { UpdateCheck.Verify(asset, invalid); }
            catch (System.IO.InvalidDataException) { rejected = true; }
            Check(rejected, "reject incomplete or corrupted download");
        }
        foreach (string invalid in new[] { "{}", "invalid", "null", json.Replace("false", "true"),
            json.Replace("prerelease\":false", "prerelease\":true"), json.Replace("v1.2", "v1.2-beta"),
            json.Replace("v1.2", "../other"), json.Replace("v1.2", "v1.99999999999999") })
        {
            bool rejected = false;
            try { UpdateCheck.ReadRelease(invalid); }
            catch (System.IO.InvalidDataException) { rejected = true; }
            Check(rejected, "reject invalid release: " + invalid);
        }
    }

    private static void CheckRunTotals()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        string path = Path.Combine(directory, "statistics.json");
        string first = Path.Combine(directory, "2026-12-29.log");
        string second = Path.Combine(directory, "2026-12-30.log");
        try
        {
            var now = new DateTime(2026, 12, 30, 23, 59, 59);
            Check(RunStatistics.Load(path, now).Frames == 0, "new installation has no history");
            Directory.CreateDirectory(directory);
            string line = "2026-12-29 12:13:14.123  停止监测 原因=关闭窗口 | 用时=00:00:03.5000000 | " +
                "第 2 轮 Q=2 E=1 T=4 空格=20 最近结果=失之交臂 | 成功=1 失之交臂=1 识别帧=80 公示读全=50 跳过帧=5";
            File.WriteAllLines(second, new[] { "本轮统计 第 2 轮", line.Substring(0, 75),
                line.Replace("12-29", "12-30").Replace("T=4", "R=7").Replace("关闭窗口", "停止按钮触发") });
            File.WriteAllText(first, line);
            var history = RunStatistics.Load(path, now);
            Check(history.Frames == 160 && history.ReadableRows == 100 && history.SkippedFrames == 10 &&
                history.Successes == 2 && history.Misses == 2 && history.Rounds == 4 && history.Returns == 2 &&
                history.Refreshes == 11 && history.Spaces == 40 && history.ElapsedTicks == TimeSpan.FromSeconds(7).Ticks,
                "import only completed sessions across dates and different refresh keys");
            Check(history.LastStop == "2026-12-30 12:13:14" && history.LastReason == "停止按钮触发", "latest stop");
            Check(history.Today.Frames == 80 && history.Today.Refreshes == 7 && history.Today.Rounds == 2,
                "today includes only current date");
            File.WriteAllText(path, "{\"Rounds\":8,\"Successes\":2,\"Misses\":3,\"ElapsedTicks\":70000000," +
                "\"Frames\":200,\"ReadableRows\":100,\"SkippedFrames\":10,\"Returns\":2,\"Refreshes\":11,\"Spaces\":40}");
            history = RunStatistics.Load(path, now);
            Check(history.NeedsSave && history.Frames == 200 && history.Today.Frames == 80,
                "legacy totals preserved even if older logs are incomplete");
            history.Save(path);
            var cycle = new Cycle(key => {}, false, 8, 10000M, true);
            Trigger(cycle, 9500M, 1000);
            history.Update(cycle, TimeSpan.FromSeconds(2), now, null);
            history.Update(cycle, TimeSpan.FromSeconds(2), now, null);
            Check(history.Frames == 200 + cycle.Frames && history.Today.Frames == 80 + cycle.Frames &&
                history.Rounds == 9 && history.Today.Rounds == 3, "view switches never double count");
            cycle.Observe(new Reading { Page = MarketPage.OnSale, EmptySale = true }, 2000);
            cycle.Tick(2000);
            now = now.AddSeconds(3);
            history.Update(cycle, TimeSpan.FromSeconds(5), now, "关闭窗口");
            Check(history.Today.Rounds == 0 && history.Today.Frames == 1 && history.Today.Spaces == 1 &&
                history.Today.ElapsedTicks == TimeSpan.FromSeconds(2).Ticks &&
                history.ElapsedTicks == TimeSpan.FromSeconds(12).Ticks, "midnight splits live session and elapsed time");
            history.Save(path);
            var restored = RunStatistics.Load(path, now);
            Check(!restored.NeedsSave && restored.Frames == history.Frames && restored.Today.Frames == 1 &&
                restored.Rounds == 9 && restored.Today.LastReason == "关闭窗口", "restart skips already imported logs");
            restored.Update(cycle, TimeSpan.FromSeconds(1), now.AddSeconds(1), "停止按钮触发");
            restored.Save(path);
            Check(restored.Rounds == 10 && restored.Today.Rounds == 1, "second session adds to both totals");
            var tomorrow = RunStatistics.Load(path, now.AddDays(1));
            Check(tomorrow.Today.Frames == 0 && tomorrow.Today.LastStop == null && tomorrow.Rounds == 10 &&
                tomorrow.LastReason == "停止按钮触发", "new day resets only daily totals and status");
            File.WriteAllText(path, "null");
            bool rejected = false;
            try { RunStatistics.Load(path, now); } catch (InvalidDataException) { rejected = true; }
            Check(rejected && File.ReadAllText(path) == "null", "invalid totals are not overwritten");
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
            File.Delete(path);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    private static void CheckLocalFeatures()
    {
        Check(Reader.RecoverEveningHour("1&25", "7&25", "78:25") == "18:25", "confirm 18 across scales");
        Check(Reader.RecoverEveningHour("1&25", "78:24") == "" &&
            Reader.RecoverEveningHour("1&25", "7&25") == "" &&
            Reader.RecoverEveningHour("00:01", "00:01") == "", "reject inconsistent clock correction");
        var now = DateTime.UtcNow;
        var s = new LocalSettings { Item = "岁华·碧海流辉", Key = "T", Interval = 680,
            Idle = 3, Space = 8, Amount = 10000M, Mode = 2, Compare = 1, Delay = 50, Adaptive = true };
        Check(s.CheckDue(now), "first automatic update check");
        s.LastCheckUtc = now.Ticks;
        Check(!s.CheckDue(now.AddHours(12).AddTicks(-1)) && s.CheckDue(now.AddHours(12)),
            "one automatic check every 12 hours");
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            s.Save(file);
            s.Amount = 9500.5M;
            s.OverlayOpacity = 82;
            s.Save(file);
            var saved = LocalSettings.Load(file);
            Check(saved.OverlayOpacity == 82, "overlay opacity survives restart");
            Check(!saved.DisableAutoClaim, "monthly pass claim enabled by default");
            s.DisableAutoClaim = true;
            s.Save(file);
            Check(LocalSettings.Load(file).DisableAutoClaim, "monthly pass opt-out survives restart");
            Check(saved.Item == s.Item && saved.Amount == s.Amount && saved.Mode == 2 &&
                saved.Adaptive && !saved.CheckDue(now.AddHours(6)), "preferences survive restart");
            s.Space = 0;
            s.Save(file);
            bool rejected = false;
            try { LocalSettings.Load(file); } catch (System.IO.InvalidDataException) { rejected = true; }
            Check(rejected, "reject invalid settings");
        }
        finally { System.IO.File.Delete(file); }

        var keys = new List<char>();
        var cycle = new Cycle(keys.Add, false, 8, 10000M, true, minimum: 9000M);
        Check(cycle.GoodPrice(9500M) && !cycle.GoodPrice(9500.1M) && !cycle.GoodPrice(null),
            "highlight inclusive 5 percent discount");
        Check(cycle.GoodPrice(8999M) && !cycle.Eligible(8999M) && cycle.Eligible(9999M),
            "highlight never changes buying limits");
        var sample = PublicThree("00:10", "00:11", "00:11");
        Check(cycle.PreviewCount(sample) == 3 && keys.Count == 0, "preview does not buy");
        sample.PublicClocks[2] = "00:12";
        Check(cycle.PreviewCount(sample) == 2, "preview uses first row as reference");
        sample.PublicPrices[1] = null;
        Check(cycle.PreviewCount(sample) == 1, "preview never skips a row");
        cycle.Observe(sample, 100);
        Check(cycle.Timing.StartsWith("预计 ") && !cycle.Buying, "estimate before minute boundary");

        int reads = 0, resumed = 0;
        MonitorLoop loop = null;
        loop = new MonitorLoop(cycle, () => true, buying => {
            reads++;
            if (reads == 1) loop.TogglePause();
            if (reads == 3) loop.Stop();
            return Row("00:01", 9400M);
        });
        var watch = Stopwatch.StartNew();
        loop.Run((status, clock, info) => {
            if (watch.ElapsedMilliseconds > 4000) throw new Exception("pause test timed out");
            if (status == "已手动暂停") { resumed++; loop.TogglePause(); }
        });
        Check(reads == 3 && resumed == 1 && keys.Count == 0, "resume discards pre-pause confirmation");
    }

    public static void Run()
    {
        CheckLocalFeatures();
        CheckRunTotals();
        CheckUpdates();
        Check(!GameWindow.UseBackground(WindowMode.Automatic, true), "auto uses foreground for the focused game");
        Check(GameWindow.UseBackground(WindowMode.Automatic, false), "auto switches to background on focus loss");
        Check(!GameWindow.UseBackground(WindowMode.Automatic, true), "auto returns on refocus");
        Check(GameWindow.UseBackground(WindowMode.Background, true) &&
            GameWindow.UseBackground(WindowMode.Background, false), "manual background remains targeted");
        Check(!GameWindow.UseBackground(WindowMode.Foreground, false) &&
            !GameWindow.UseBackground(WindowMode.Foreground, true), "manual foreground never posts background keys");
        var activity = new ActivityPause();
        for (uint i = 0; i <= 3000; i += 300)
            Check(activity.Update(false, i, i, true, 3000) == 0, "other windows never pause");
        Check(activity.Update(true, 3000, 3000, false, 3000) == 0, "new focus resets input");
        for (uint i = 3100; i < 5100; i += 250)
            Check(activity.Update(true, i, i, false, 3000) == 0, "ignore short foreground input");
        Check(activity.Update(true, 5099, 5099, false, 3000) == 0, "1999 ms is short");
        Check(activity.Update(true, 5100, 5100, false, 3000) == 3000, "2 seconds pauses");
        Check(activity.Update(true, 5100, 8099, false, 3000) == 1, "wait for full idle");
        Check(activity.Update(true, 5100, 8100, false, 3000) == 0, "resume after 3 seconds");
        for (uint i = 8500; i <= 10500; i += 200) activity.Update(true, 8500, i, true, 3000);
        Check(activity.Update(true, 8500, 10501, false, 3000) > 0, "held button");
        Check(activity.Update(false, 8500, 10502, false, 3000) == 0, "blur clears pause immediately");
        CheckVersionOne();
        CheckOverlay();
        CheckClockReview();
        CheckNavigation();
        CheckPublicRecovery();
        CheckCompeting();
        CheckAfternoonGroup();
        CheckConsecutiveListings();
        CheckGroupDeadlines();
        CheckAfterMiss();
        CheckPurchaseDialog();
        CheckDailyClaim();
        CheckDiagnosticLog();
        CheckContinuousSale();
        CheckDuplicateSubmission();
        CheckSaleLayers();
        Check(Reader.ParsePrice("9072.0万") == 9072M, "decimal");
        Check(Reader.ParsePrice("9072,1万") == 9072.1M, "OCR decimal comma");
        Check(Reader.ParsePrice("1.2亿") == 12000M, "unit conversion");
        Check(!Reader.ParsePrice("90720万").HasValue && !Reader.ParsePrice("9072刀万").HasValue,
            "reject unreadable price");
        string keys = "";
        var cycle = new Cycle(k => keys += k, false, 8, 9072M, false);
        Check(cycle.FirstRow == null && cycle.RoundMilliseconds == 0, "empty overlay before first reading");
        cycle.Observe(Row("00:07", 9072M), 0);
        Check(cycle.FirstRow.Contains("9072") && cycle.FirstRow.Contains("00:07"), "public row for overlay");
        cycle.Observe(Row("00:01", null), 1);
        cycle.Observe(Row("00:01", 9071M), 2);
        cycle.Observe(Row("00:01", 9073M), 3);
        Check(keys == "", "skip incorrect time, missing, lower and higher prices");
        cycle.Observe(Row("00:11", 9072M), 4);
        cycle.Observe(Row("00:01", 9072M), 5);
        Check(keys == "", "00:11 followed by one 00:01 never triggers");
        cycle.Observe(Row("00:02", 9072M), 10);
        cycle.Observe(Row("00:01", 9072M), 11);
        Check(keys == "", "one eligible frame is not enough");
        cycle.Observe(Row("00:02", 9072M), 20);
        cycle.Observe(Row("00:02", 9072M), 21);
        cycle.Observe(Row("00:11", 9072M), 22);
        cycle.Observe(Row("00:01", 9072M), 23);
        cycle.Observe(Row("00:02", 9072M), 24);
        Check(keys == "", "jump to 00:11 resets the countdown");
        cycle.Observe(Row("00:02", 9072M), 97);
        cycle.Observe(Row("00:02", 9072M), 98);
        cycle.Observe(Row("00:01", 9072M), 99);
        Check(keys == "", "single 00:01 is not enough");
        cycle.Observe(Row("00:01", 9072M), 100);
        cycle.Tick(159);
        Check(keys == "Q", "switch once");
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 160);
        cycle.Tick(160); cycle.Tick(167); cycle.Tick(168);
        Check(keys == "QT  ", "start together, respect 8 ms between Spaces");
        cycle.Observe(Row("00:30", 9999M), 180);
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 600);
        cycle.Tick(759);
        Check(cycle.FirstRow.Contains("9072") && cycle.FirstRow.Contains("00:01") &&
            cycle.RoundMilliseconds == 659, "retain trigger row and time from Q");
        Check(cycle.Refreshes == 1 && cycle.Spaces == 3, "new on-sale frame continues Space");
        cycle.Tick(760);
        Check(cycle.Refreshes == 2, "600 ms refresh");
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 770);
        foreach (string result in new[] { "失之交臂", "抢购成功" })
        {
            cycle.Observe(new Reading { Page = MarketPage.Unknown, Result = result }, 780);
            cycle.Observe(new Reading { Page = MarketPage.Public, Result = result }, 780);
            Check(cycle.Buying && !cycle.Finished && cycle.LastResult == "暂无" &&
                cycle.Misses == 0 && cycle.Successes == 0 && cycle.Returns == 0,
                "previous sale frame cannot validate a later result " + result);
        }
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "失之交臂" }, 801);
        Check(!cycle.Buying && !keys.EndsWith("E"), "stop tapping before leaving result");
        keys = "";
        cycle.Tick(1800);
        Check(cycle.RoundMilliseconds == 701 && cycle.FirstRow == null && cycle.LastResult == "失之交臂",
            "freeze duration at miss and clear stale row during return");
        cycle.Observe(new Reading(), 1000);
        Check(keys == "", "no blind E, refresh or space on unknown page");
        var sale = new Reading { Page = MarketPage.OnSale };
        cycle.Observe(sale, 71001);
        Check(keys == "E", "return after 70 seconds when the three clocks are unavailable");
        cycle.Observe(sale, 71002);
        Check(keys == "E", "rate limit repeated E while sale page remains");
        cycle.Observe(sale, 73000);
        Check(keys == "EE", "retry only if still on sale");
        Check(cycle.Returns == 2 && cycle.Misses == 1 && cycle.Successes == 0, "return and miss totals");
        keys = "";
        cycle.Observe(Row("00:02", 9072M), 83000);
        cycle.Observe(Row("00:01", 9072M), 84000);
        Check(keys == "" && cycle.Clock == "00:01", "resume monitoring without stale confirmation");
        Trigger(cycle, 9072M, 90000);
        Check(cycle.RoundMilliseconds == 0 && cycle.LastResult == "失之交臂",
            "reset only the timer at the next Q");
        Check(keys == "Q" && cycle.Rounds == 2, "next round");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "抢购成功" }, 91000);
        cycle.Tick(92000);
        Check(cycle.RoundMilliseconds == 1000 && cycle.LastResult == "抢购成功", "freeze duration at success");
        Check(cycle.Finished && keys == "Q", "success stops by default");
        Check(cycle.Successes == 1 && cycle.Misses == 1 && cycle.Rounds == 2, "totals across rounds");

        var interrupted = new Cycle(k => { }, false, 8, 9072M, false);
        int samples = 0;
        var manual = new MonitorLoop(interrupted, () => true, buying =>
            Row(++samples <= 2 ? "00:02" : "00:01", 9072M));
        manual.Run((s, c, info) => {
            if (interrupted.Buying) { Thread.Sleep(25); manual.Stop(); }
            if (samples > 8) throw new Exception("round never started");
        });
        Check(interrupted.RoundMilliseconds >= 20 && interrupted.LastResult == "暂无",
            "manual stop records elapsed round without inventing a result");

        keys = "";
        cycle = new Cycle(k => keys += k, true, 8, 9072M, false);
        Trigger(cycle, 9072M, 3000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = null }, 4000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9000M }, 5000);
        Check(cycle.Buying && keys.StartsWith("Q"), "empty or mismatched sale price does not end the round");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "失之交臂" }, 6000);
        Check(!cycle.Buying && cycle.LastResult == "失之交臂", "missed result ends the round");
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 83000);
        Check(keys.EndsWith("E"), "missed result uses existing return flow");

        keys = "";
        cycle = new Cycle(k => keys += k, true, 8, 9072M, false);
        Trigger(cycle, 9072M, 3000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9000M }, 4000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9000M }, 5000);
        Check(cycle.Buying && keys.IndexOf('E') < 0, "mismatched price alone does not return to public");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "抢购成功" }, 6000);
        Check(!cycle.Buying && !cycle.Finished && cycle.LastResult == "抢购成功",
            "success result ends the round and continues when enabled");
        cycle = new Cycle(k => keys += k, true, 8, 9072M, false);
        Trigger(cycle, 9072M, 8000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9000M }, 9000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "失之交臂" }, 10000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 88000);
        Check(keys.EndsWith("E"), "after missed result return to public");
        cycle.Observe(Row("00:08", 9072M), 89000);
        Check(!cycle.Buying && cycle.Clock == "00:08", "resume public monitoring after mismatch");
        Trigger(cycle, 9072M, 96000);
        Check(cycle.Buying && cycle.Rounds == 2 && keys.EndsWith("Q"),
            "start next round after missed result returns public");

        cycle = new Cycle(k => keys += k, true, 8, 9200M, true);
        Trigger(cycle, 9200.1M, 3000);
        Check(!cycle.Buying, "reject above ceiling");
        cycle.Observe(Row("00:02", 9100M), 4000);
        cycle.Observe(Row("00:01", 9100M), 5000);
        cycle.Observe(Row("00:01", 9000M), 6000);
        Check(!cycle.Buying, "even an eligible price change resets confirmation");
        cycle.Observe(Row("00:02", 9100M), 8000);
        cycle.Observe(Row("00:01", 9100M), 9000);
        cycle.ResetCountdown();
        cycle.Observe(Row("00:01", 9100M), 10000);
        Check(!cycle.Buying, "cannot carry confirmation across focus loss");
        Trigger(cycle, 9100M, 15000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "抢购成功" }, 16000);
        cycle.Observe(Row("00:08", 9100M), 95000);
        Check(!cycle.Finished && !cycle.Buying && keys.EndsWith("Q") && cycle.Clock == "00:08",
            "already public after success: do not press E again");

        keys = "";
        cycle = new Cycle(k => keys += k, false, 80, 10000M, true, 350, 'R');
        Trigger(cycle, 9072M, 3000);
        var pricedSale = new Reading { Page = MarketPage.OnSale, Price = 9072M };
        cycle.Observe(pricedSale, 3060);
        cycle.Tick(3060);
        cycle.Observe(pricedSale, 3300);
        cycle.Tick(3409);
        Check(keys == "QR  ", "custom refresh key before deadline");
        cycle.Tick(3410);
        Check(keys == "QR  R", "custom 350 ms refresh independent of space");
        foreach (char key in "QE ")
        {
            bool rejected = false;
            try { new Cycle(k => { }, false, 8, 10000M, true, 600, key); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            Check(rejected, "reserved key " + key);
        }

        foreach (var clock in new[] { "00:00", "00:01", "00:02", "00:10", "01:00", "--:--" })
        {
            keys = "";
            cycle = new Cycle(k => keys += k, false, 8, 9700M, true);
            cycle.Observe(Row(clock, 9700M), 100);
            cycle.Observe(Row(clock, 9700M), 300);
            Check(keys == ((clock == "00:00" || clock == "00:01") ? "Q" : ""), "direct start " + clock);
        }
        keys = "";
        cycle = new Cycle(k => keys += k, true, 8, 9700M, true);
        var closeGroup = Row("00:01", 9700M);
        closeGroup.PublicClocks = new[] { "00:01", "00:02", "00:02" };
        closeGroup.PublicPrices = new decimal?[] { 9700M, 9344.1M, 9344.7M };
        cycle.Observe(closeGroup, 100);
        cycle.Observe(closeGroup, 1000);
        var miss = new Reading { Page = MarketPage.OnSale, Result = "失之交臂" };
        cycle.Observe(sale, 1060);
        cycle.Tick(1060);
        cycle.Observe(pricedSale, 1080);
        cycle.Tick(1080);
        cycle.Observe(miss, 1100);
        cycle.Observe(miss, 1200);
        cycle.Observe(sale, 1400);
        cycle.Tick(1500);
        Check(keys == "QT   " && cycle.Misses == 1 && cycle.Buying, "one result, resume Space without early E");
        cycle.Observe(sale, 9001, 8999);
        cycle.Tick(9001);
        Check(cycle.Refreshes == 2 && cycle.Spaces == 4, "resume both schedules on an unpriced sale page");
        cycle.Observe(sale, 9100);
        cycle.Tick(9100);
        cycle.Observe(pricedSale, 9600);
        cycle.Tick(9601);
        cycle.Observe(sale, 9650);
        cycle.Tick(9650);
        cycle.Observe(pricedSale, 9700);
        cycle.Tick(9700);
        Check(cycle.Refreshes == 3 && cycle.Spaces == 8, "keep refreshing and pressing through same price and OCR gaps");
        cycle.Observe(new Reading { Page = MarketPage.OnSale, EmptySale = true }, 9800);
        cycle.Tick(9800);
        cycle.Observe(pricedSale, 9900);
        cycle.Tick(9900);
        Check(cycle.Spaces == 10, "continue through empty and same-price restock");
        cycle.Observe(miss, 10000);
        cycle.Observe(new Reading { Overlay = MarketOverlay.Reward }, 10100);
        cycle.Observe(new Reading { Overlay = MarketOverlay.Reward }, 10200);
        Check(cycle.Misses == 1 && cycle.Successes == 1 && cycle.Buying, "late reward corrects one result");
        cycle.Observe(sale, 61000);
        cycle.Observe(new Reading(), 61100);
        cycle.Tick(61100);
        Check(cycle.Spaces == 10, "unknown page stops group keys");
        cycle.Observe(sale, 61200);
        cycle.Tick(61200);
        Check(cycle.Spaces == 11 && cycle.Returns == 0, "first clear frame resumes third listing");
        cycle.Observe(sale, 61300);
        cycle.Tick(61300);
        cycle.Observe(sale, 61800);
        cycle.Tick(61800);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9344.7M }, 61900);
        cycle.Tick(61900);
        cycle.Observe(miss, 62000);
        cycle.Observe(miss, 62100);
        Check(cycle.Spaces == 14 && cycle.Misses == 2 && !cycle.Buying && cycle.Returns == 0,
            "third result stops keys until clear");
        cycle.Observe(sale, 62200);
        cycle.Observe(sale, 71000, 70999);
        Check(cycle.Returns == 0, "group must wait 70 seconds and discard pre-deadline scans");
        cycle.Observe(sale, 71100, 71000);
        Check(keys.EndsWith("E") && cycle.Returns == 1 && cycle.Rounds == 1, "one return after all three results");
        Trigger(cycle, 9700M, 76000);
        cycle.Observe(miss, 76100);
        cycle.Observe(sale, 76200);
        Check(cycle.Rounds == 2 && cycle.Returns == 1, "fresh round cannot inherit old group");

        keys = "";
        cycle = new Cycle(k => keys += k, true, 8, 9700M, true);
        var wideGroup = Row("00:01", 9700M);
        wideGroup.PublicClocks = new[] { "00:01", "00:04", "00:20" };
        wideGroup.PublicPrices = closeGroup.PublicPrices;
        cycle.Observe(wideGroup, 100);
        cycle.Observe(wideGroup, 1000);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "失之交臂" }, 1100);
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 70999);
        Check(keys == "Q" && cycle.Returns == 0 && cycle.Status == "已停键，等满 70 秒",
            "wide public group holds for 70 seconds");
        cycle.Observe(new Reading { Page = MarketPage.OnSale }, 71000);
        Check(keys == "QE", "wide public group returns after 70 seconds");

        foreach (var clock in new[] { "00:76", "", "00:04", "00:01" })
        {
            keys = "";
            cycle = new Cycle(k => keys += k, false, 8, 9700M, true);
            var mixed = Row("00:01", 9700M);
            mixed.PublicClocks = new[] { "00:01", "00:02", clock };
            mixed.PublicPrices = closeGroup.PublicPrices;
            cycle.Observe(mixed, 100);
            cycle.Observe(mixed, 300);
            Check(cycle.Status.Contains("1/2") && keys == "Q", "unreliable third leaves a valid pair " + clock);
        }
        var tied = Row("00:01", 9700M);
        tied.PublicClocks = new[] { "00:01", "00:01", "00:01" };
        foreach (decimal? other in new decimal?[] { null, 9700.1M, 9700M })
        {
            keys = "";
            cycle = new Cycle(k => keys += k, false, 8, 9700M, true);
            tied.PublicPrices = new decimal?[] { 9700M, other, 9700M };
            cycle.Observe(tied, 100);
            cycle.Observe(tied, 300);
            cycle.Observe(sale, 500);
            cycle.Tick(500);
            cycle.Observe(pricedSale, 550);
            cycle.Tick(550);
            cycle.Observe(miss, 600);
            Check(cycle.Buying == (other == 9700M), "tied clocks require all eligible prices " + other);
        }
        cycle.Observe(sale, 800);
        cycle.Observe(sale, 1000);
        cycle.Tick(1000);
        cycle.Tick(1100);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Price = 9700M }, 1200);
        cycle.Tick(1200);
        cycle.Observe(new Reading { Page = MarketPage.OnSale, Result = "抢购成功" }, 1300);
        Check(cycle.Finished && cycle.Successes == 1 && cycle.Misses == 1 && cycle.Returns == 0,
            "success before third row respects default stop");
        cycle = new Cycle(k => { }, true, 8, 9700M, true);
        cycle.Observe(tied, 100);
        cycle.Observe(tied, 300);
        cycle.Observe(sale, 500);
        cycle.Tick(500);
        cycle.Observe(pricedSale, 550);
        cycle.Tick(550);
        cycle.Observe(miss, 600);
        cycle.Tick(15300);
        Check(cycle.Buying && !cycle.Finished, "group survives old 15 second timeout");
        cycle.Tick(70299);
        Check(cycle.Buying && !cycle.Finished, "group waits at least 70 seconds from Q");
        cycle.Tick(70599);
        Check(cycle.Buying, "second listing gets its own 70 seconds from the previous result");
        cycle.Tick(70600);
        Check(!cycle.Finished && !cycle.Buying && cycle.Misses == 1 && cycle.Returns == 0 && cycle.Spaces == 2,
            "missing group outcomes recover without fabricating results");
        cycle.Observe(sale, 70700);
        cycle.Observe(sale, 70900);
        Check(cycle.Returns == 1, "group timeout returns after verification");

        var reader = new Reader();
        using (var frame = new Bitmap(2560, 1440))
        using (var g = Graphics.FromImage(frame))
        using (var label = new Font("Microsoft YaHei UI", 27, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var digits = new Font("Trebuchet MS", 28, FontStyle.Italic, GraphicsUnit.Pixel))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            foreach (string order in new[] { "价格排序", "时间排序" })
            {
                g.Clear(Color.FromArgb(7, 17, 23));
                g.DrawString("公示结束后可以进行购买", label, Brushes.LightGray, 180, 300);
                g.DrawString(order, label, Brushes.LightGray, 602, 300);
                Check(reader.PublicRow(frame).Order == (order == "价格排序" ? ListingOrder.Price : ListingOrder.Time),
                    "sort OCR " + order);
            }
            g.Clear(Color.Black);
            g.DrawString("是否使用9344.7万购买岁华·碧海流辉？", label, Brushes.White, 970, 620);
            g.DrawString("Esc 取消     Space 确认", label, Brushes.White, 1100, 820);
            Check(reader.SaleRow(frame, true).Price == 9344.7M, "parse price inside matching purchase dialog");
            Check(reader.SaleRow(frame, true).Overlay == MarketOverlay.PurchaseConfirm &&
                reader.PublicRow(frame, true).Overlay == MarketOverlay.PurchaseConfirm,
                "purchase dialog OCR in sale and return scans");
            foreach (string amount in new[] { "9624.4万", "1.0亿", "10944.7万" })
            {
                g.Clear(Color.Black);
                g.DrawString("是否使用" + amount + "购买岁华·碧海流辉？", label, Brushes.White, 970, 620);
                g.DrawString("Esc 取消     Space 确认", label, Brushes.White, 1100, 820);
                foreach (int width in new[] { 2560, 1920, 1600 })
                using (var panel = new Bitmap(frame, width, width * 9 / 16))
                {
                    var modal = reader.SaleRow(panel, true);
                    bool safePrice = modal.Price == Reader.ParsePrice(amount) ||
                        (amount == "10944.7万" && !modal.Price.HasValue);
                    Check(modal.Overlay == MarketOverlay.PurchaseConfirm && safePrice,
                        "confirm price " + amount + " at " + width + " got " + modal.Overlay + "/" + modal.Price);
                }
            }
            g.Clear(Color.Black);
            g.DrawString("是否使用9344.7万购买其他商品？", label, Brushes.White, 970, 620);
            g.DrawString("Esc 取消     Space 确认", label, Brushes.White, 1100, 820);
            Check(reader.SaleRow(frame, true).Overlay != MarketOverlay.PurchaseConfirm, "ignore unrelated purchase");
            Check(new Reader("其他商品").SaleRow(frame, true).Overlay == MarketOverlay.PurchaseConfirm &&
                new Reader("其他").SaleRow(frame, true).Overlay != MarketOverlay.PurchaseConfirm,
                "confirmation requires the whole selected name");
            g.Clear(Color.Black);
            g.DrawString("月度礼金", label, Brushes.White, 1200, 285);
            Check(reader.PublicRow(frame).Overlay != MarketOverlay.DailyClaim, "title alone cannot claim");
            g.DrawString("Space", label, Brushes.White, 1200, 1210);
            Check(reader.PublicRow(frame).Overlay == MarketOverlay.DailyClaim &&
                reader.PublicRow(frame, true).Overlay == MarketOverlay.DailyClaim &&
                reader.SaleRow(frame, true).Overlay == MarketOverlay.DailyClaim &&
                new MarketNavigation().Identify(frame) == EntryStep.DailyClaim, "daily claim on every monitoring path");
            g.DrawString("是否购买月卡", label, Brushes.White, 1100, 650);
            Check(reader.PublicRow(frame).Overlay != MarketOverlay.DailyClaim, "do not purchase a monthly pass");
            g.Clear(Color.Black);
            g.DrawString("Space 领取", label, Brushes.White, 1200, 1210);
            Check(reader.PublicRow(frame).Overlay != MarketOverlay.DailyClaim, "unknown prompt cannot claim");
            g.Clear(Color.Black);
            g.DrawString("请勿重复提交", label, Brushes.White, 1150, 620);
            Check(reader.SaleRow(frame, true).Overlay == MarketOverlay.Duplicate, "duplicate notice OCR");
            g.Clear(Color.Black);
            g.DrawString("优先选取最低价库存", label, Brushes.White, 165, 290);
            g.DrawString("暂无售价", label, Brushes.LightGray, 390, 774);
            Check(reader.SaleRow(frame, true).EmptySale, "explicit empty sale OCR");
            g.Clear(Color.Black);
            g.DrawString("失之交臂", label, Brushes.White, 1180, 620);
            var unconfirmed = reader.SaleRow(frame, true);
            Check(unconfirmed.Page == MarketPage.Unknown && unconfirmed.UnconfirmedResult == "失之交臂" &&
                String.IsNullOrEmpty(unconfirmed.Result), "log notice without confirming an unknown page");
            g.Clear(Color.FromArgb(7, 17, 23));
            g.DrawString("等待中", label, Brushes.White, 1220, 785);
            Check(reader.SaleRow(frame, true).Overlay == MarketOverlay.Waiting, "wait with hidden caption");
            g.Clear(Color.FromArgb(7, 17, 23));
            g.DrawString("获得", label, Brushes.White, 1250, 190);
            Check(reader.SaleRow(frame, true).Overlay == MarketOverlay.None, "reward needs footer");
            g.DrawString("Space 继续", label, Brushes.White, 1200, 1210);
            g.DrawString("失之交臂", label, Brushes.White, 1180, 620);
            Check(reader.SaleRow(frame, true).Overlay == MarketOverlay.Reward, "reward above notice");
            Check(reader.PublicRow(frame, true).Overlay == MarketOverlay.Reward, "do not return through reward");
            using (var priceFont = new Font("Arial", 28, FontStyle.Italic, GraphicsUnit.Pixel))
            using (var unit = new Font("Microsoft YaHei UI", 26, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                foreach (string price in new[] { "9344.1", "9344.7", "9700.0", "9700.7" })
                {
                    g.Clear(Color.FromArgb(7, 17, 23));
                    int x = price == "9700.7" ? 234 : 240;
                    g.DrawString(price, priceFont, Brushes.LightGray, x, 358);
                    g.DrawString("万", unit, Brushes.LightGray, 331, 358);
                    Check(reader.PublicRow(frame).Price == Reader.ParsePrice(price + "万"),
                        "double-read price " + price);
                }
                g.Clear(Color.FromArgb(7, 17, 23));
                g.DrawString("1.0", digits, Brushes.LightGray, 238, 358);
                g.DrawString("亿", unit, Brushes.LightGray, 284, 358);
                g.DrawString("7.0", priceFont, Brushes.LightGray, 240, 491);
                g.DrawString("亿", unit, Brushes.LightGray, 286, 491);
                var amounts = reader.PublicRow(frame);
                amounts.Order = ListingOrder.Time;
                reader.FillListings(frame, amounts);
                Check(amounts.Price == 10000M && amounts.PublicPrices[0] == 10000M,
                    "italic 1.0 yi on the first row");
                Check(amounts.PublicPrices[1] == 70000M, "real 7.0 yi must remain above the limit");
                g.DrawString("购买时优先选取最低价库存", label, Brushes.LightGray, 160, 300);
                Check(reader.SaleRow(frame).Price == 10000M, "sale and public use the same price checks");
                g.Clear(Color.FromArgb(7, 17, 23));
                g.DrawString("公示结束后可以进行购买", label, Brushes.LightGray, 180, 300);
                g.DrawString("时间排序", label, Brushes.LightGray, 602, 300);
                for (int i = 0; i < 5; i++)
                {
                    g.DrawString("1.0", digits, Brushes.LightGray, 238, 358 + 133 * i);
                    g.DrawString("亿", unit, Brushes.LightGray, 284, 358 + 133 * i);
                    g.DrawString("00:10", digits, Brushes.LightGray, 698, 410 + 133 * i);
                }
                foreach (int width in new[] { 2560, 2516 })
                using (var panel = new Bitmap(frame, width, 1415))
                {
                    var listing = reader.PublicRow(panel);
                    Check(listing.Order == ListingOrder.Time && listing.Price == 10000M && listing.Clock == "00:10",
                        "windowed first row " + width + " " + listing.Order + "/" + listing.Price + "/" + listing.Clock);
                    reader.FillListings(panel, listing);
                    Check(Array.TrueForAll(listing.PublicPrices, p => p == 10000M),
                        "windowed list " + width + " " + String.Join("/", listing.PublicPrices));
                }
            }
            foreach (string time in new[] { "00:01", "00:07", "01:33", "07:33" })
            {
                g.Clear(Color.FromArgb(7, 17, 23));
                g.DrawString(time, digits, Brushes.LightGray, 698, 410);
                foreach (int width in new[] { 2560, 1920, 1600 })
                using (var panel = new Bitmap(frame, width, width * 9 / 16))
                {
                    string read = reader.PublicRow(panel).Clock;
                    Check(read == time, "italic clock " + time + " at " + width + " got " + read);
                }
            }
            foreach (string time in new[] { "00:00", "00:02", "00:01", "00:07", "00:11", "00:12", "00:57", "07:20", "07:50", "01:50" })
            {
                g.Clear(Color.FromArgb(7, 17, 23));
                g.DrawString("公示结束后可以进行购买", label, Brushes.LightGray, 180, 300);
                g.DrawString(time, digits, Brushes.LightGray, 698, 410);
                Check(reader.PublicRow(frame).Clock == time, "clock recognition " + time);
            }
            g.Clear(Color.FromArgb(7, 17, 23));
            g.DrawString("公示结束后可以进行购买", label, Brushes.LightGray, 180, 300);
            string[] rowClocks = { "01:13", "01:21", "01:33" };
            for (int row = 0; row < rowClocks.Length; row++)
                g.DrawString(rowClocks[row], digits, Brushes.LightGray, 698, 410 + row * 133);
            var threeRows = reader.PublicRow(frame).PublicClocks;
            Check(threeRows != null && threeRows.Length == 3 &&
                threeRows[0] == rowClocks[0] && threeRows[1] == rowClocks[1] && threeRows[2] == rowClocks[2],
                "read three public clocks independently and in row order: " +
                (threeRows == null ? "null" : String.Join(",", threeRows)));
            for (int i = 3; i < 5; i++)
                g.DrawString(i == 3 ? "01:50" : "02:35", digits, Brushes.LightGray, 698, 410 + i * 133);
            var rows = reader.PublicRow(frame);
            rows.Order = ListingOrder.Time;
            reader.FillListings(frame, rows);
            Check(rows.PublicClocks.Length == 5 && rows.Stock.Length == 5 && rows.PublicPrices.Length == 5 &&
                rows.PublicClocks[3] == "01:50" && rows.PublicClocks[4] == "02:35",
                "five rows use their own OCR regions: " + String.Join("/", rows.PublicClocks));
            // The narrower font should be rejected rather than interpreted as 00:01.
            using (var narrow = new Font("Calibri", 28, FontStyle.Italic, GraphicsUnit.Pixel))
            {
                g.Clear(Color.FromArgb(7, 17, 23));
                g.DrawString("公示结束后可以进行购买", label, Brushes.LightGray, 180, 300);
                g.DrawString("00:11", narrow, Brushes.LightGray, 698, 410);
                Check(reader.PublicRow(frame).Clock != "00:01", "ambiguous 00:11");
            }
        }
        using (var frame = new Bitmap(1280, 720))
        using (var g = Graphics.FromImage(frame))
        using (var font = new Font("Microsoft YaHei UI", 28))
        using (var caption = new Font("Microsoft YaHei UI", 18, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            foreach (string label in new[] { "抢购成功", "失之交臂", "公示期" })
            {
                g.Clear(Color.FromArgb(10, 20, 28));
                g.DrawString(label, font, Brushes.LightGoldenrodYellow, 490, 295);
                var unknown = reader.SaleRow(frame, readOutcome: true);
                Check(unknown.Page == MarketPage.Unknown && String.IsNullOrEmpty(unknown.Result),
                    "ignore result without sale caption " + label);
                g.DrawString("公示结束后可以购买", caption, Brushes.White, 80, 142);
                Check(String.IsNullOrEmpty(reader.SaleRow(frame, readOutcome: true).Result),
                    "ignore public caption " + label);
                g.FillRectangle(Brushes.Black, 75, 140, 215, 33);
                g.DrawString("优先选取最低价库存", caption, Brushes.White, 80, 142);
                var reading = reader.SaleRow(frame, readOutcome: true);
                Check(reading.Page == MarketPage.OnSale && reading.Result == (label == "公示期" ? "" : label),
                    "sale OCR " + label + " got " + reading.Page + "/" + reading.Result + "/" + reading.Overlay);
                Check(String.IsNullOrEmpty(reader.PublicRow(frame).Result), "no result during return " + label);
            }
        }

        var events = new List<string>();
        cycle = new Cycle(k => { throw new Exception("unexpected key"); }, false, 8, 9700M, true);
        var stopped = new MonitorLoop(cycle, () => true, buying => Row("00:01", 9701M), events.Add);
        stopped.Run((s, c, info) => { if (cycle.Frames == 2) stopped.Stop(); });
        Check(cycle.SkippedFrames == 2 && cycle.ReadableRows == 2, "skipped readings count by frame");
        Check(events.FindAll(s => s.Contains("金额不符") && s.Contains("9701") && s.Contains("00:01")).Count == 1,
            "duplicate OCR decisions logged once");
        Check(events[events.Count - 1].Contains("停止按钮触发") && stopped.EndReason == "停止按钮触发",
            "stop button logged");
        events.Clear();
        var waiting = new MonitorLoop(cycle, () => false, buying => null, events.Add);
        waiting.Run((s, c, info) => waiting.Stop("关闭窗口"));
        Check(events.Exists(s => s.Contains("等待切回")) && waiting.EndReason == "关闭窗口", "focus and close log");
        events.Clear();
        var cancelled = new MonitorLoop(cycle, () => { throw new Exception("unexpected focus check"); },
            buying => { throw new Exception("unexpected capture"); }, events.Add);
        cancelled.Stop();
        cancelled.Run((s, c, info) => { throw new Exception("unexpected update"); });
        Check(cancelled.EndReason == "停止按钮触发" && !events.Contains("开始监测"),
            "stop during activation cancels monitoring before first frame");
        events.Clear();
        bool focused = false;
        int reads = 0;
        var resumed = new MonitorLoop(cycle, () => focused, buying => {
            if (!focused) throw new Exception("background capture");
            reads++;
            return Row("00:08", 9700M);
        }, events.Add);
        resumed.Run((s, c, info) => {
            if (!focused) focused = true;
            else if (c == "00:08") resumed.Stop();
        });
        Check(reads == 1 && events.Exists(s => s.Contains("等待切回")), "manual focus resumes monitoring");
        int idle = 10000, restores = 0, entries = 0;
        focused = false;
        var idleCycle = new Cycle(k => { if (k != 'Q') throw new Exception("unexpected key after idle"); }, false, 8, 9700M, true);
        var idleLoop = new MonitorLoop(idleCycle, () => focused, buying => Row("00:01", 9700M), null,
            report => { entries++; }, () => idle, () => { restores++; focused = true; });
        idleLoop.Run((s, c, info) => {
            if (idle > 0)
            {
                Check(s.Contains("10 秒") && restores == 0 && entries == 0, "idle pause has priority");
                idle = 0;
            }
            else if (idleCycle.Frames > 0) idleLoop.Stop();
        });
        Check(restores == 1 && entries == 1 && idleCycle.Frames == 1, "restore and recheck before fresh scan");
        var activeKeys = new List<char>();
        var activeCycle = new Cycle(k => activeKeys.Add(k), false, 8, 9700M, true);
        Trigger(activeCycle, 9700M, 5000);
        var activeLoop = new MonitorLoop(activeCycle, () => true,
            buying => new Reading { Page = MarketPage.OnSale, Price = 9700M }, null, null, () => 10000);
        activeLoop.Run((s, c, info) => { if (activeKeys.Contains(' ')) activeLoop.Stop(); });
        Check(activeCycle.Frames > 0 && activeKeys.Contains(' ') && activeLoop.EndReason == "停止按钮触发",
            "continuous user activity does not pause purchase or prevent Space");
        Trigger(idleCycle, 9700M, 5000);
        var lost = new MonitorLoop(idleCycle, () => false, buying => { throw new Exception("background scan"); });
        try { lost.Run((s, c, info) => { }); }
        catch (InvalidOperationException) { }
        Check(lost.EndReason != null && lost.EndReason.Contains("切出") && idleCycle.Spaces == 0,
            "losing focus during purchase never sends keys");
        events.Clear();
        var failed = new MonitorLoop(cycle, () => true, buying => { throw new TimeoutException("模拟识别超时"); }, events.Add);
        bool timeout = false;
        try { failed.Run((s, c, info) => { }); }
        catch (TimeoutException) { timeout = true; }
        Check(timeout && events.Exists(s => s.Contains("模拟识别超时")), "errors logged and rethrown");
        events.Clear();
        var t = new List<long>();
        var spaces = new List<long>();
        var publicReads = new List<long>();
        var watch = Stopwatch.StartNew();
        int frames = 0;
        cycle = new Cycle(k => {
            if (k == 'T') t.Add(watch.ElapsedMilliseconds);
            if (k == ' ') spaces.Add(watch.ElapsedMilliseconds);
        }, false, 8, 9072M, false);
        var loop = new MonitorLoop(cycle, () => true, buying => {
            frames++;
            if (!buying) publicReads.Add(watch.ElapsedMilliseconds);
            if (!buying) return Row(frames <= 2 ? "00:02" : "00:01", 9072M);
            Thread.Sleep(120); // Simulate OCR latency.
            if (frames == 5) return new Reading { Result = "失之交臂" };
            return new Reading { Page = MarketPage.OnSale, Price = 9072M, Result = frames == 20 ? "抢购成功" : "" };
        }, events.Add);
        loop.Run((s, c, info) => {
            if (watch.ElapsedMilliseconds >= 9000) throw new TimeoutException("test timeout");
        });
        Check(frames == 20 && cycle.Finished && t.Count >= 3 && spaces.Count > 100 && spaces[0] - t[0] < 8 &&
            watch.ElapsedMilliseconds < 5500, "slow OCR does not block paired start or independent repeats");
        Check(!events.Exists(s => s.Contains("结果=失之交臂")), "unconfirmed result excluded from logs");
        Check(events.Exists(s => s.Contains("页面=在售") && s.Contains(" 结果=抢购成功")) &&
            loop.EndReason == "抢购成功，已停止",
            "success logged with reason");
        string end = events[events.Count - 1];
        Check(end.Contains("Q=1") && end.Contains("T=" + t.Count) && end.Contains("空格=" + spaces.Count)
            && cycle.Frames == 20 && cycle.ReadableRows == 4 && cycle.SkippedFrames == 0, "final counters");
        Check(publicReads.Count >= 4 && publicReads[1] - publicReads[0] < 500 &&
            publicReads[2] - publicReads[1] < 500 && publicReads[3] - publicReads[2] < 500,
            "public rows are sampled several times per second");
        Console.WriteLine("Mock run: {0} frames in {1} ms, {2} T, {3} spaces", frames, watch.ElapsedMilliseconds,
            t.Count, spaces.Count);
        Console.WriteLine("Mean T interval {0:F2} ms", (double)(t[t.Count - 1] - t[0]) / (t.Count - 1));
        Console.WriteLine("PASS ({0} assertions)", passed);
    }
}
