using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("燕云抢购助手")]
[assembly: System.Reflection.AssemblyProduct("燕云抢购助手")]
[assembly: System.Reflection.AssemblyVersion(YanYun.UpdateCheck.Number)]
[assembly: System.Reflection.AssemblyFileVersion(YanYun.UpdateCheck.Number)]
[assembly: System.Reflection.AssemblyInformationalVersion(YanYun.UpdateCheck.DisplayVersion)]

namespace YanYun
{
    public sealed class Launcher : Form
    {
        private static readonly Color ink = Color.FromArgb(24, 26, 30);
        private static readonly Color muted = Color.FromArgb(83, 93, 106);
        private static readonly Color accent = Color.FromArgb(33, 83, 134);
        private static readonly Color gold = Color.FromArgb(116, 75, 14);
        private static readonly Color field = Color.FromArgb(242, 246, 251);
        private static readonly Color sky = Color.FromArgb(216, 234, 255);
        private static readonly Color pearl = Color.FromArgb(255, 234, 189);
        private readonly System.Collections.Generic.Dictionary<Control, Label> lockedValues =
            new System.Collections.Generic.Dictionary<Control, Label>();
        private readonly ComboBox mode;
        private readonly CheckBox adaptive;
        private readonly LinkLabel suggested;
        private readonly NumericUpDown minimum, delay;
        private readonly Label idleLabel, sortStatus, pace, activity;
        private readonly Label[,] cells = new Label[5,6];
        private readonly Label state, clock, stats, connection;
        private readonly CheckBox repeat, autoReturn, autoClaim;
        private readonly StatusOverlay overlay;
        private Cycle displayCycle;
        private Reading displayRows;
        private readonly NumericUpDown overlayOpacity;
        private readonly NumericUpDown speed, amount, refreshInterval, idleSeconds;
        private readonly ComboBox compare, refreshKey, category, product;
        private readonly Button start, stop, pause, checkUpdates, selfCheck, overview;
        private readonly Label itemName, limit, firstPrice, timing;
        private readonly CheckBox showStatus, across;
        private readonly Label preview, previewNote;
        private readonly LocalSettings preferences;
        private readonly string settingsFile;
        private readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer { Interval = 60000 };
        private bool checking, updating, showingSnapshot;
        private UpdateCheck.Release pendingUpdate;
        private readonly Panel settings, statistics;
        private readonly Label elapsed, period, reason, totalsWarning;
        private readonly Label[] outcomes, presses;
        private readonly string totalsFile;
        private readonly StatsRange statsRange;
        private readonly RunStatistics counts;
        private readonly bool canSaveTotals;
        private string sessionStart;
        private readonly Label[] totals = new Label[6];
        private readonly Stopwatch duration = new Stopwatch();
        private readonly RunLog log;
        private readonly string logDirectory;
        private bool closing;
        private MonitorLoop active;

        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--install-update")
            {
                try { UpdateCheck.Install(args[1]); }
                catch (Exception ex) { MessageBox.Show("未能完成更新，请重新打开助手。\r\n" + ex.Message, "更新失败"); }
                return;
            }
            if (args.Length == 2 && args[0] == "--updated") UpdateCheck.Cleanup(args[1]);
            bool first;
            using (var mutex = new Mutex(true, @"Local\YanYunMarketMonitor", out first))
            {
                if (!first) { MessageBox.Show("启动器已在运行，请从任务栏打开。"); return; }
                GameWindow.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new Launcher(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YanYun", "Logs")));
            }
        }

        public Launcher(string logDirectory)
        {
            Text = "燕云 · 抢购助手 " + UpdateCheck.DisplayVersion;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = field;
            DoubleBuffered = true;
            ForeColor = ink;
            Font = new Font("Microsoft YaHei UI", 14, FontStyle.Regular, GraphicsUnit.Pixel);
            ClientSize = new Size(1086, 624);
            Backdrop(this);
            Icon = Icon.ExtractAssociatedIcon(typeof(Launcher).Assembly.Location);
            var rail = GlassPanel(12, 12, 172, 600);
            Bold(Caption(rail, "燕云抢购助手", 15, 12, 150, 38, 17, ink));
            connection = Caption(rail, "", 17, 506, 148, 79, 13, muted);
            var section = Caption(this, "监测总览", 202, 7, 196, 22, 13, muted);
            itemName = Caption(this, "", 201, 28, 376, 34, 20, ink);
            Bold(itemName);
            limit = Caption(this, "", 451, 28, 335, 34, 14, ink);
            var game = GameWindow.Find(optional: true);
            connection.Text = ConnectionText(game);
            checkUpdates = NavButton(rail, "检查更新", NavIcon.Update, 404);
            checkUpdates.Click += async delegate { await CheckUpdates(false); };
            selfCheck = NavButton(rail, "环境自检", NavIcon.Check, 363);
            selfCheck.Click += delegate { ShowStartupNotice(); };
            var openLogs = NavButton(rail, "日志目录", NavIcon.Folder, 445);
            openLogs.Click += OpenLogs;
            start = ActionButton(this, "开始抢购", 925, 20, 141, 39, ink, Color.White);
            stop = ActionButton(this, "停止监测", 826, 20, 110, 39, Color.White, ink);
            stop.Visible = stop.Enabled = false;
            pause = ActionButton(this, "暂停", 945, 20, 121, 39, ink, Color.White);
            pause.Visible = pause.Enabled = false;
            pause.Click += delegate {
                if (active == null) return;
                active.TogglePause();
                pause.Text = active.Paused ? "恢复监测" : "暂停";
                state.Text = active.Paused ? "正在暂停" : "正在复核画面";
            };
            var board = GlassPanel(198, 69, 598, 487);
            Caption(board, "首行倒计时   时 / 分", 20, 17, 186, 26, 13, muted);
            clock = Caption(board, "--:--", 17, 43, 164, 43, 30, ink);
            clock.Font = new Font("Segoe UI Semibold", 30, GraphicsUnit.Pixel);
            timing = Caption(board, "等待校时", 20, 88, 221, 25, 13, accent);
            Block(board, 249, 25, 1, 83, Color.FromArgb(30, ink));
            Caption(board, "首行价格 / 万", 276, 17, 202, 26, 13, muted);
            firstPrice = Caption(board, "—", 274, 43, 216, 43, 28, ink);
            firstPrice.Font = new Font("Segoe UI Semibold", 28, GraphicsUnit.Pixel);
            activity = Caption(board, "等待采样", 277, 88, 278, 25, 13, muted);
            Block(board, 22, 134, 553, 1, Color.FromArgb(28, ink));
            var plan = GlassPanel(808, 69, 260, 187);
            Heading(plan, "连抢预览", 9);
            preview = Caption(plan, "等待监测", 17, 57, 223, 34, 20, ink);
            Bold(preview);
            previewNote = Caption(plan, "开始监测后显示预计抢购数量", 18, 96, 222, 47, 13, muted);
            previewNote.TextAlign = ContentAlignment.TopLeft;
            Block(plan, 20, 136, 218, 1, Color.FromArgb(27, ink));
            Caption(plan, "只看前三行，与首行相差 ≤ 1 分钟", 18, 143, 225, 28, 13, muted);
            var metrics = GlassPanel(808, 268, 260, 288);
            Heading(metrics, "本次监测", 9);
            totals[0] = Metric(metrics, 0, "轮次", "0");
            totals[1] = Metric(metrics, 1, "抢购成功", "0");
            totals[2] = Metric(metrics, 2, "失之交臂", "0");
            elapsed = Metric(metrics, 3, "运行时长", "00:00:00");

            var strip = GlassPanel(198, 568, 870, 44);
            state = Caption(strip, "等待启动", 17, 1, 253, 42, 14, ink);
            Bold(state);
            stats = Caption(strip, "请先核对商品和价格，再开始抢购", 271, 1, 582, 42, 13, muted);
            stats.TextAlign = ContentAlignment.MiddleRight;

            settings = GlassPanel(198, 69, 870, 487);
            Heading(settings, "商品与价格", 12);
            Caption(settings, "运行模式", 461, 63, 165, 28, 14, muted);
            Caption(settings, "分类", 300, 63, 100, 28, 14, muted);
            Caption(settings, "目标商品", 23, 63, 211, 28, 14, muted);
            mode = Choice(settings, 462, 98, 159, "自动模式", "后台模式", "前台模式");
            category = Choice(settings, 301, 98, 105, "自动", "珍品");
            product = Choice(settings, 24, 98, 253, Reader.DefaultItem, "八音窍", "岁华·景星现");
            product.DropDownStyle = ComboBoxStyle.DropDown;
            product.MaxLength = 32;
            Caption(settings, "价格条件", 23, 151, 102, 28, 14, muted);
            Caption(settings, "下限 / 万", 147, 151, 119, 28, 14, muted);
            Caption(settings, "上限 / 万", 285, 151, 119, 28, 14, muted);
            compare = Choice(settings, 24, 186, 102, "等于", "区间");
            compare.SelectedIndex = 1;
            minimum = Number(settings, 148, 186, 116, 0, 99999.9M, 0, true);
            amount = Number(settings, 286, 186, 120, 0, 99999.9M, 10000M, true);
            product.TextChanged += delegate { amount.Value = minimum.Value = 0M; };
            compare.SelectedIndexChanged += delegate { minimum.Enabled = compare.SelectedIndex == 1; };
            Caption(settings, "刷新键", 461, 151, 80, 28, 14, muted);
            Caption(settings, "刷新 / ms", 578, 151, 118, 28, 14, muted);
            Caption(settings, "空格 / ms", 721, 151, 117, 28, 14, muted);
            refreshKey = Choice(settings, 462, 186, 95, "T");
            foreach (char key in Cycle.RefreshKeys) if (key != 'T') refreshKey.Items.Add(key.ToString());
            refreshInterval = Number(settings, 579, 186, 121, 1, 60000, 680);
            speed = Number(settings, 722, 186, 120, 1, 1000, 8);
            Caption(settings, "Q 后静候 / 秒", 461, 235, 158, 28, 14, muted);
            delay = Number(settings, 462, 270, 119, 0, 65, 50);
            adaptive = Toggle(settings, "动态刷新", 595, 267, 122, true);
            suggested = new LinkLabel { BackColor = Color.Transparent, Text = "设为 1050 ms", Bounds = new Rectangle(717, 268, 124, 30),
                TextAlign = ContentAlignment.MiddleRight, LinkColor = accent, LinkBehavior = LinkBehavior.HoverUnderline };
            suggested.Click += delegate { refreshInterval.Value = 1050; };
            settings.Controls.Add(suggested);
            repeat = Toggle(settings, "成功后继续监测", 654, 95, 188, false);
            autoClaim = Toggle(settings, "自动领取月卡", 654, 19, 188, true);
            showStatus = Toggle(settings, "悬浮球", 24, 319, 110, false);
            across = Toggle(settings, "跨窗口显示", 141, 319, 138, true);
            var reset = ActionButton(settings, "位置复位", 285, 320, 123, 30, Color.White, ink);
            Caption(settings, "不透明度", 24, 362, 73, 30, 14, muted);
            overlayOpacity = Number(settings, 101, 363, 68, 60, 100, 94);
            Caption(settings, "%    单击看详情，拖动可移位", 175, 362, 237, 30, 14, muted);
            autoReturn = Toggle(settings, "空闲", 462, 330, 93, true);
            idleSeconds = Number(settings, 556, 332, 80, 3, 600, 3);
            idleLabel = Caption(settings, "秒后切回燕云", 650, 330, 172, 32, 14, muted);
            Caption(settings, "切换商品后请重新设价。金色价格比上限低至少 5%。", 22, 220, 392, 40, 13, muted);
            Heading(settings, "窗口显示", 263);
            Block(settings, 435, 26, 1, 360, Color.FromArgb(40, ink));
            Bold(Caption(settings, "监测与按键", 461, 18, 180, 34, 16, ink));
            Caption(settings, "开始监测或正常退出时自动保存设置", 22, 417, 572, 43, 13, muted);
            mode.SelectedIndexChanged += delegate { SetMode(); };
            autoReturn.CheckedChanged += delegate { idleSeconds.Enabled = autoReturn.Checked && active == null; };
            SetMode();
            Heading(board, "公示列表", 145);
            sortStatus = Caption(board, "等待公示", 158, 152, 419, 34, 13, muted);
            sortStatus.TextAlign = ContentAlignment.MiddleRight;
            string[] columns = { "序号", "价格 / 万", "库存", "倒计时", "状态", "预计顺序" };
            int[] xs = { 10, 68, 207, 276, 368, 481, 562 };
            for (int i = 0; i < 6; i++)
            {
                var line = Block(board, 13, 198 + i * 39, 572, 39, i == 0 ? Color.FromArgb(19, ink) : i % 2 == 0 ? Color.FromArgb(78, Color.White) : Color.Transparent);
                for (int j = 0; j < 6; j++)
                {
                    var cell = Caption(line, i == 0 ? columns[j] : j == 0 ? i.ToString("00") : "—",
                        xs[j], 0, xs[j+1] - xs[j], 39, i == 0 ? 13 : 14, i == 0 || j == 0 ? muted : ink);
                    if (i == 0) continue;
                    cells[i-1,j] = cell;
                    if (j == 1) cell.Font = new Font("Segoe UI Semibold", 15, FontStyle.Regular, GraphicsUnit.Pixel);
                    if (j == 3) cell.Font = new Font("Segoe UI", 15, FontStyle.Regular, GraphicsUnit.Pixel);
                }
            }
            pace = Caption(board, "", 20, 442, 555, 28, 13, muted);
            var records = GlassPanel(198, 69, 870, 487);
            var recordTitle = Caption(records, "", 21, 13, 285, 42, 17, ink);
            Bold(recordTitle);
            statsRange = new StatsRange { Bounds = new Rectangle(305, 17, 260, 36), Visible = false };
            statsRange.Changed += delegate { RefreshStatistics(); };
            records.Controls.Add(statsRange);
            var today = ActionButton(records, "打开今日日志", 693, 16, 154, 38, Color.White, ink);
            today.Click += delegate {
                string file = Path.Combine(logDirectory, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                if (!File.Exists(file)) { OpenLogs(null, null); return; }
                try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法打开日志"); }
            };
            var live = LogBox(records);
            var history = LogBox(records);
            history.Visible = false;
            statistics = Block(records, 21, 74, 822, 395, Color.Transparent);
            statistics.Visible = false;
            string[] names = { "识别帧数", "公示读全", "跳过帧数" };
            for (int i = 0; i < 3; i++)
            {
                Caption(statistics, names[i], i*270+3, 0, 96, 42, 17, muted);
                totals[i+3] = Caption(statistics, "0", i*270+110, 0, 155, 42, 23, ink);
            }
            Block(statistics, 4, 60, 812, 1, Color.FromArgb(32, ink));
            outcomes = StatisticsRow(77, "轮次", "抢购成功", "失之交臂", "运行时长");
            presses = StatisticsRow(164, "Q 次数", "E 次数", "刷新次数", "空格次数");
            Block(statistics, 4, 249, 812, 1, Color.FromArgb(32, ink));
            period = Caption(statistics, "", 3, 260, 810, 38, 15, muted);
            reason = Caption(statistics, "尚未启动", 3, 299, 810, 55, 15, muted);
            totalsWarning = Caption(statistics, "", 3, 354, 810, 36, 15, gold);
            Caption(rail, "工作区", 16, 61, 138, 25, 13, muted);
            overview = NavButton(rail, "监测总览", NavIcon.Overview, 97);
            var edit = NavButton(rail, "运行设置", NavIcon.Settings, 138);
            var totalsTab = NavButton(rail, "运行统计", NavIcon.Stats, 179);
            var liveTab = NavButton(rail, "运行日志", NavIcon.Logs, 220);
            var historyTab = NavButton(rail, "历史记录", NavIcon.History, 261);
            Block(rail, 17, 319, 138, 1, Color.FromArgb(37, ink));
            Block(rail, 17, 500, 138, 1, Color.FromArgb(37, ink));
            Caption(rail, "工具", 16, 332, 134, 23, 13, muted);
            var tabs = new[] { overview, edit, totalsTab, liveTab, historyTab };
            foreach (GlassButton tab in tabs) tab.Click += delegate {
                foreach (GlassButton other in tabs)
                {
                    other.Surface = tab == other ? ink : Color.Transparent;
                    other.ForeColor = tab == other ? Color.White : ink;
                    other.Invalidate();
                }
                section.Text = tab.Text;
                plan.Visible = board.Visible = metrics.Visible = tab == overview;
                settings.Visible = tab == edit;
                records.Visible = tab == liveTab || tab == historyTab || tab == totalsTab;
                recordTitle.Text = tab.Text;
                live.Visible = tab == liveTab;
                history.Visible = tab == historyTab;
                statsRange.Visible = statistics.Visible = tab == totalsTab;
                if (tab == totalsTab) RefreshStatistics();
                if (tab == historyTab) LoadHistory(history);
            };
            settings.Visible = records.Visible = false;
            ((GlassButton)overview).Surface = ink;
            overview.ForeColor = Color.White;
            var details = ActionButton(metrics, "查看详细统计", 18, 231, 221, 36, Color.White, ink);
            details.Click += delegate { totalsTab.PerformClick(); };
            var back = ActionButton(settings, "返回总览", 681, 417, 162, 44, Color.White, ink);
            back.Click += delegate { overview.PerformClick(); };
            product.TextChanged += UpdateTarget;
            amount.ValueChanged += UpdateTarget;
            minimum.ValueChanged += UpdateTarget;
            compare.SelectedIndexChanged += UpdateTarget;
            mode.SelectedIndexChanged += UpdateTarget;
            UpdateTarget(null, EventArgs.Empty);
            foreach (Control input in new Control[] { mode, category, product, compare, minimum, amount,
                refreshKey, refreshInterval, speed, delay, idleSeconds })
            {
                var value = Caption(settings, "", input.Left, input.Top, input.Width, 28, 15, ink);
                value.TextAlign = ContentAlignment.MiddleCenter;
                value.Visible = false;
                lockedValues.Add(input, value);
            }
            var tips = new ToolTip();
            tips.SetToolTip(pause, "暂停期间不发送按键，游戏倒计时仍会继续。恢复后重新识别。");
            foreach (var part in new[] { preview, previewNote })
                tips.SetToolTip(part, "按时间排序的前三行估算，连续符合金额且与首行相差不超过 1 分钟。触发时再复核。");
            const string hint = "金色表示价格比上限低至少 5%，是否抢购仍按价格条件判断。";
            tips.SetToolTip(firstPrice, hint);
            for (int row = 0; row < 5; row++) tips.SetToolTip(cells[row,1], hint);
            tips.SetToolTip(start, "连按可能超价、重复购买或封号。月卡自动领取可在运行设置中关闭。");
            tips.SetToolTip(autoClaim, "识别并复核领取页后自动领取。关闭后请手动处理弹窗。");
            tips.SetToolTip(mode, "自动模式跟随燕云窗口焦点切换前后台，不主动切回。允许遮挡，请勿最小化游戏。");
            tips.SetToolTip(delay, "从 Q 开始计时，单条 70 秒，连抢仅首次静候。");
            tips.SetToolTip(product, "选择商品或输入商品全名，切换商品后请重新设置金额。");
            tips.SetToolTip(category, "自动查找未命中会转到珍品外观。选「珍品」可直接进入该分类查找。");
            tips.SetToolTip(suggested, "将刷新间隔设为 1050 ms");
            this.logDirectory = logDirectory;
            log = new RunLog(logDirectory, new Progress<string>(message => Text = "燕云 · 抢购助手 | " + message));
            var displayLog = new Progress<string>(line => {
                if (live.IsDisposed) return;
                if (live.Items.Count >= 160) live.Items.RemoveAt(159);
                live.Items.Insert(0, line);
                if (live.SelectedIndex < 0) live.TopIndex = 0;
            });
            log.Display = displayLog;
            overlay = new StatusOverlay(logDirectory, log.Write);
            reset.Click += delegate { overlay.ResetPosition(); };
            tips.SetToolTip(reset, "将悬浮球移回右上角。详情区可穿透点击。");
            log.Write("助手启动 " + UpdateCheck.CurrentTag);
            totalsFile = Path.Combine(logDirectory, "statistics.json");
            try
            {
                counts = RunStatistics.Load(totalsFile, DateTime.Now);
                canSaveTotals = true;
                if (counts.NeedsSave) SaveTotals();
            }
            catch (Exception ex)
            {
                counts = new RunStatistics();
                counts.ChangeDay(DateTime.Now);
                totalsWarning.Text = "历史统计读取失败，已保留原文件，本次仅在窗口中显示。";
                log.Write(totalsWarning.Text + " " + ex.Message);
            }
            var overlayTimer = new System.Windows.Forms.Timer { Interval = 100 };
            GameWindow target = null;
            overlayTimer.Tick += delegate
            {
                if (target == null || !target.Exists) target = GameWindow.Find(optional: true);
                overlayTimer.Interval = target == null ? 1000 : 100;
                var bounds = target == null ? Rectangle.Empty : target.VisibleBounds();
                if (across.Checked && bounds.IsEmpty) bounds = Screen.FromControl(this).WorkingArea;
                overlay.UpdateStatus(bounds, state.Text, displayCycle, displayRows, active,
                    (int)overlayOpacity.Value);
            };
            showStatus.CheckedChanged += delegate
            {
                overlayTimer.Enabled = showStatus.Checked;
                if (!showStatus.Checked) overlay.Hide();
            };
            start.Click += Start;
            settingsFile = Path.Combine(logDirectory, "settings.json");
            try { preferences = LocalSettings.Load(settingsFile); }
            catch (Exception ex) { stats.Text = "设置读取失败，请核对参数"; log.Write(stats.Text + " " + ex.Message); }
            if (preferences == null) preferences = new LocalSettings();
            else RestoreSettings();
            updateTimer.Tick += async delegate {
                if (statistics.Visible) RefreshStatistics();
                await CheckUpdates(true);
            };
            Shown += async delegate {
                ShowStartupNotice();
                if (!IsDisposed && !Disposing) { updateTimer.Start(); await CheckUpdates(true); }
            };
            stop.Click += delegate { if (active != null) active.Stop(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (updating && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
                if (active == null) return;
                closing = true;
                e.Cancel = true;
                active.Stop("关闭窗口");
            };
            FormClosed += delegate
            {
                updateTimer.Dispose();
                if (counts.NeedsSave) SaveTotals();
                SaveSettings();
                tips.Dispose();
                overlayTimer.Dispose();
                overlay.Dispose();
                log.Write("助手退出");
                log.Dispose();
            };
        }

        private static string ConnectionText(GameWindow window)
        {
            return "版本  " + UpdateCheck.DisplayVersion + "\r\n" +
                (window == null ? "游戏未连接" : window.Description.Replace("     ", "\r\n"));
        }

        private void UpdateTarget(object sender, EventArgs args)
        {
            string item = Reader.ResolveItem(product.Text);
            itemName.Text = item.Length == 0 ? "未选择商品" : item;
            if (showingSnapshot) ClearSnapshot();
            itemName.Width = Math.Min(347, TextRenderer.MeasureText(itemName.Text, itemName.Font).Width + 8);
            limit.Left = itemName.Right + 12;
            limit.Width = 812 - limit.Left;
            string price = amount.Value <= 0 ? "请设置价格" :
                compare.SelectedIndex == 0 ? "仅限 " + amount.Value.ToString("0.#") + " 万" :
                minimum.Value == 0 ? "不高于 " + amount.Value.ToString("0.#") + " 万" :
                minimum.Value.ToString("0.#") + " 至 " + amount.Value.ToString("0.#") + " 万";
            limit.Text = price + "     ·     " + mode.Text;
        }

        private void RestoreSettings()
        {
            var s = preferences;
            mode.SelectedIndex = s.Mode;
            category.SelectedIndex = s.Category;
            product.Text = s.Item;
            compare.SelectedIndex = s.Compare;
            minimum.Value = s.Floor;
            amount.Value = s.Amount;
            refreshKey.SelectedItem = s.Key;
            refreshInterval.Value = s.Interval;
            speed.Value = s.Space;
            delay.Value = s.Delay;
            adaptive.Checked = s.Adaptive;
            repeat.Checked = s.Repeat;
            autoClaim.Checked = !s.DisableAutoClaim;
            across.Checked = s.Across;
            if (s.OverlayOpacity >= 60 && s.OverlayOpacity <= 100) overlayOpacity.Value = s.OverlayOpacity;
            showStatus.Checked = s.Overlay;
            autoReturn.Checked = s.Return;
            idleSeconds.Value = s.Idle;
        }

        private void SaveSettings()
        {
            var s = preferences;
            s.Mode = mode.SelectedIndex;
            s.Category = category.SelectedIndex;
            s.Item = product.Text;
            s.Compare = compare.SelectedIndex;
            s.Floor = minimum.Value;
            s.Amount = amount.Value;
            s.Key = refreshKey.Text;
            s.Interval = (int)refreshInterval.Value;
            s.Space = (int)speed.Value;
            s.Delay = (int)delay.Value;
            s.Adaptive = adaptive.Checked;
            s.Repeat = repeat.Checked;
            s.DisableAutoClaim = !autoClaim.Checked;
            s.Across = across.Checked;
            s.Overlay = showStatus.Checked;
            s.OverlayOpacity = (int)overlayOpacity.Value;
            s.Return = autoReturn.Checked;
            s.Idle = (int)idleSeconds.Value;
            try { s.Save(settingsFile); }
            catch (Exception ex) { log.Write("保存设置失败 " + ex.Message); }
        }

        private void SetMode()
        {
            bool front = (WindowMode)mode.SelectedIndex == WindowMode.Foreground;
            autoReturn.Visible = idleSeconds.Visible = idleLabel.Visible = front;

        }

        internal static GraphicsPath Rounded(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // Cache the optics once. Live OCR updates only need to repaint text.
        private static void SetSurface(Control control, Action<Graphics> draw)
        {
            var image = new Bitmap(control.ClientSize.Width, control.ClientSize.Height);
            using (var g = Graphics.FromImage(image))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                draw(g);
            }
            control.BackgroundImageLayout = ImageLayout.None;
            control.BackgroundImage = image;
            control.Disposed += delegate { image.Dispose(); };
        }

        private static void Backdrop(Form form)
        {
            SetSurface(form, g => {
                using (var light = new LinearGradientBrush(form.ClientRectangle, sky, pearl, 36f))
                {
                    light.InterpolationColors = new ColorBlend {
                        Colors = new[] { Color.FromArgb(220, 229, 240), Color.FromArgb(233, 237, 242),
                            Color.FromArgb(239, 236, 229), Color.FromArgb(212, 224, 239) },
                        Positions = new[] { 0f, .37f, .66f, 1f } };
                    g.FillRectangle(light, form.ClientRectangle);
                }
                using (var gleam = new LinearGradientBrush(form.ClientRectangle,
                    Color.FromArgb(98, Color.White), Color.FromArgb(0, Color.White), 60f))
                {
                    g.FillEllipse(gleam, -230, -255, 940, 535);
                    g.FillEllipse(gleam, 442, 219, 940, 610);
                }
            });
        }

        private Panel GlassPanel(int x, int y, int width, int height)
        {
            var panel = Block(this, x, y, width, height, field);
            SetSurface(panel, g => {
                g.DrawImageUnscaled(BackgroundImage, -x, -y);
                var rect = new Rectangle(1, 1, width - 3, height - 4);
                using (var shape = Rounded(rect, Math.Min(16, rect.Height / 2)))
                using (var glass = new LinearGradientBrush(rect,
                    Color.FromArgb(228, Color.White),
                    Color.FromArgb(158, Color.White), 70f))
                using (var shade = new Pen(Color.FromArgb(36, ink), 3))
                using (var rim = new Pen(Color.FromArgb(235, Color.White), 1.6f))
                {
                    g.DrawPath(shade, shape);
                    g.FillPath(glass, shape);
                    g.DrawPath(rim, shape);
                }
            });
            return panel;
        }

        private void Heading(Control panel, string text, int y)
        {
            Bold(Caption(panel, text, 17, y+6, 138, 34, 16, ink));
        }

        private ComboBox Choice(Control panel, int x, int y, int width, params string[] names)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(x, y), Width = width };
            box.FlatStyle = FlatStyle.Flat;
            box.BackColor = field;
            box.ForeColor = ink;
            if (names[0] != Reader.DefaultItem)
            {
                box.DrawMode = DrawMode.OwnerDrawFixed;
                box.ItemHeight = 22;
                box.DrawItem += delegate(object sender, DrawItemEventArgs e) {
                    if (e.Index < 0) return;
                    Color fill = (e.State & DrawItemState.Selected) != 0 && box.DroppedDown ? sky : field;
                    using (var brush = new SolidBrush(fill)) e.Graphics.FillRectangle(brush, e.Bounds);
                    TextRenderer.DrawText(e.Graphics, box.Items[e.Index].ToString(), box.Font, e.Bounds,
                        ink, fill,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                };
            }
            box.Items.AddRange(names);
            box.SelectedIndex = 0;
            panel.Controls.Add(box);
            return box;
        }

        private NumericUpDown Number(Control panel, int x, int y, int width, decimal min, decimal max, decimal value, bool price = false)
        {
            var number = new NumericUpDown { Location = new Point(x, y), Width = width, Minimum = min, Maximum = max,
                DecimalPlaces = price ? 1 : 0, Increment = price ? 0.1M : 1M, Value = value, TextAlign = HorizontalAlignment.Center };
            number.BackColor = field;
            number.ForeColor = ink;
            number.BorderStyle = BorderStyle.FixedSingle;
            panel.Controls.Add(number);
            return number;
        }

        private CheckBox Toggle(Control panel, string text, int x, int y, int width, bool check)
        {
            var box = new GlassSwitch { Text = text, Bounds = new Rectangle(x, y, width, 32), Checked = check };
            panel.Controls.Add(box);
            return box;
        }

        // Run only while moving. Starting from the displayed value allows a quick reversal.
        private sealed class Transition : IDisposable
        {
            private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15 };
            private readonly Stopwatch clock = new Stopwatch();
            private readonly Control owner;
            private float from, to;
            public float Value { get; private set; }

            public Transition(Control control)
            {
                owner = control;
                timer.Tick += delegate {
                    float t = Math.Min(1f, clock.ElapsedMilliseconds / 175f);
                    Value = from + (to - from) * t * t * (3 - 2 * t);
                    if (t >= 1) { timer.Stop(); Value = to; }
                    owner.Invalidate();
                };
                owner.Disposed += delegate { Dispose(); };
            }

            public void Move(bool on)
            {
                from = Value;
                to = on ? 1 : 0;
                if (!owner.IsHandleCreated || !owner.Visible || !SystemInformation.IsMenuAnimationEnabled ||
                    SystemInformation.HighContrast || from == to)
                {
                    timer.Stop();
                    Value = to;
                    owner.Invalidate();
                    return;
                }
                clock.Restart();
                timer.Start();
            }

            public void Dispose() { timer.Dispose(); }
        }

        // A raised lens with a translucent centre, a bright upper lip and a soft lower edge.
        private static void DrawLens(Graphics g, Rectangle rect, bool dark)
        {
            int radius = rect.Width / 2;
            for (int i = 2; i >= 0; i--)
            {
                var shadow = Rectangle.Inflate(rect, i, i);
                shadow.Offset(0, 1);
                using (var path = Rounded(shadow, radius + i))
                using (var brush = new SolidBrush(Color.FromArgb(10 + (2 - i) * 6, 30, 56, 85)))
                    g.FillPath(brush, path);
            }
            using (var path = Rounded(rect, radius))
            using (var glass = new LinearGradientBrush(rect, Color.White, sky, 72f))
            using (var edge = new LinearGradientBrush(rect, Color.White, Color.FromArgb(157, 183, 211), 65f))
            using (var rim = new Pen(edge, 1f))
            {
                glass.InterpolationColors = new ColorBlend {
                    Colors = dark ? new[] { Color.FromArgb(156, 175, 200), Color.FromArgb(38, 48, 64), Color.FromArgb(98, 123, 150) }
                        : new[] { Color.White, Color.FromArgb(224, 241, 246, 251), Color.FromArgb(193, 219, 241) },
                    Positions = new[] { 0f, .52f, 1f } };
                g.FillPath(glass, path);
                g.DrawPath(rim, path);
            }
            using (var light = new Pen(Color.FromArgb(190, Color.White), 1f))
                g.DrawArc(light, rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Width - 2, 204, 93);
        }

        private static void RestoreBackground(Control control, Graphics g)
        {
            var parent = control.Parent;
            if (parent != null && parent.BackgroundImage != null)
                g.DrawImage(parent.BackgroundImage, control.ClientRectangle, control.Bounds, GraphicsUnit.Pixel);
            else
                g.Clear(parent == null ? control.BackColor : parent.BackColor);
        }

        private sealed class StatsRange : Control
        {
            private readonly Transition slide;
            public bool All { get; private set; }
            public event Action Changed;

            public StatsRange()
            {
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
                TabStop = true;
                AccessibleName = "统计范围";
                Text = "今日";
                slide = new Transition(this);
            }

            private void SelectRange(bool all)
            {
                if (all == All) return;
                All = all;
                Text = all ? "全部" : "今日";
                slide.Move(all);
                if (Changed != null) Changed();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Left) { Focus(); SelectRange(e.X >= Width / 2); }
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys key)
            {
                if (key != Keys.Left && key != Keys.Right && key != Keys.Space)
                    return base.ProcessCmdKey(ref msg, key);
                SelectRange(key == Keys.Space ? !All : key == Keys.Right);
                return true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                RestoreBackground(this, g);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                int half = Width / 2;
                var track = new Rectangle(1, 1, Width - 3, Height - 3);
                var thumb = new Rectangle(4 + (int)Math.Round((half - 4) * slide.Value), 4, half - 4, Height - 8);
                using (var outer = Rounded(track, track.Height / 2))
                using (var inner = Rounded(thumb, thumb.Height / 2))
                using (var rim = new Pen(Color.FromArgb(30, ink)))
                using (var fill = new LinearGradientBrush(thumb, Color.FromArgb(57, 75, 96), Color.FromArgb(33, 44, 59), 90f))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillPath(Brushes.WhiteSmoke, outer);
                    g.DrawPath(rim, outer);
                    Action<Brush> labels = brush => {
                        g.DrawString("今日", Font, brush, new RectangleF(0, 0, half, Height), format);
                        g.DrawString("全部", Font, brush, new RectangleF(half, 0, half, Height), format);
                    };
                    labels(Brushes.Black);
                    g.FillPath(fill, inner);
                    var state = g.Save();
                    g.SetClip(inner);
                    labels(Brushes.White);
                    g.Restore(state);
                }
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(thumb, -10, -4));
            }
        }

        private sealed class GlassSwitch : CheckBox
        {
            private readonly Transition slide;
            public GlassSwitch()
            {
                DoubleBuffered = true;
                BackColor = Color.Transparent;
                Cursor = Cursors.Hand;
                slide = new Transition(this);
                CheckedChanged += delegate { slide.Move(Checked); };
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                RestoreBackground(this, g);
                if (SystemInformation.HighContrast) { base.OnPaint(e); return; }
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var track = new Rectangle(2, 6, 50, 20);
                using (var path = Rounded(track, 10))
                using (var baseFill = new LinearGradientBrush(track, Color.FromArgb(202, 212, 224), Color.FromArgb(224, 231, 239), 90f))
                using (var tint = new SolidBrush(Color.FromArgb((int)(slide.Value * (Enabled ? 238 : 120)), Color.FromArgb(37, 53, 73))))
                using (var rim = new Pen(Color.FromArgb(38, ink)))
                {
                    g.FillPath(baseFill, path);
                    g.FillPath(tint, path);
                    g.DrawPath(rim, path);
                }
                int x = track.X + track.Height / 2 + (int)Math.Round((track.Width - track.Height) * slide.Value);
                var thumb = new Rectangle(x - 8, 8, 16, 16);
                using (var shadow = new SolidBrush(Color.FromArgb(35, ink)))
                    g.FillEllipse(shadow, x - 8, 9, 16, 16);
                using (var glass = new LinearGradientBrush(thumb, Color.White, field, 90f))
                    g.FillEllipse(glass, thumb);
                using (var pen = new Pen(Checked && Enabled ? accent : muted, 1.6f))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    if (Checked) g.DrawLines(pen, new[] { new Point(x-4,16), new Point(x-1,19), new Point(x+4,13) });
                    else g.DrawLine(pen, x-3, 16, x+3, 16);
                }
                var label = new Rectangle(60, 0, Width - 60, Height);
                TextRenderer.DrawText(g, Text, Font, label, Enabled ? ForeColor : muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, label);
            }
        }

        private Panel Block(Control parent, int x, int y, int width, int height, Color color)
        {
            var panel = new Panel { Bounds = new Rectangle(x, y, width, height), BackColor = color };
            parent.Controls.Add(panel);
            return panel;
        }

        private void Bold(Label label)
        {
            label.Font = new Font(label.Font, FontStyle.Bold);
        }

        private Label Metric(Panel panel, int index, string name, string value)
        {
            int y = 54 + index * 41;
            Caption(panel, name, 19, y, 94, 39, 14, muted);
            var label = Caption(panel, value, 122, y, 116, 39, 16, ink);
            label.Font = new Font("Segoe UI Semibold", 16, GraphicsUnit.Pixel);
            label.TextAlign = ContentAlignment.MiddleRight;
            return label;
        }

        private ListBox LogBox(Control panel)
        {
            var box = new ListBox { Bounds = new Rectangle(23, 74, 822, 388),
                BackColor = field, ForeColor = ink, BorderStyle = BorderStyle.None,
                IntegralHeight = false, HorizontalScrollbar = true, Font = new Font(Font.FontFamily, 14, GraphicsUnit.Pixel) };
            panel.Controls.Add(box);
            return box;
        }

        private async void LoadHistory(ListBox history)
        {
            history.Items.Clear();
            history.Items.Add("读取中…");
            try
            {
                string[] lines = await Task.Run(() => {
                    var recent = new System.Collections.Generic.List<string>();
                    var files = Directory.GetFiles(logDirectory, "????-??-??.log");
                    Array.Sort(files, StringComparer.Ordinal);
                    for (int i = files.Length - 1; i >= 0 && recent.Count < 100; i--)
                    {
                        var day = new System.Collections.Generic.List<string>();
                        using (var stream = File.Open(files[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var reader = new StreamReader(stream))
                        {
                            string line;
                            while ((line = reader.ReadLine()) != null)
                                if (line.Contains("本轮统计") || line.Contains("停止监测 原因=")) day.Add(line);
                        }
                        for (int j = day.Count - 1; j >= 0 && recent.Count < 100; j--) recent.Add(day[j]);
                    }
                    if (recent.Count == 0) recent.Add("暂无历史记录");
                    return recent.ToArray();
                });
                if (!history.IsDisposed) { history.Items.Clear(); history.Items.AddRange(lines); }
            }
            catch (Exception ex)
            {
                if (!history.IsDisposed) { history.Items.Clear(); history.Items.Add("读取失败 " + ex.Message); }
            }
        }

        private int ShowPreview(Cycle cycle, Reading rows)
        {
            int count = cycle.PreviewCount(rows);
            preview.ForeColor = ink;
            if (active != null && active.Paused)
            {
                preview.Text = "已暂停";
                previewNote.Text = "恢复监测后重新读取列表";
            }
            else if (cycle.Buying || cycle.Returning)
            {
                preview.Text = cycle.Returning ? "本轮已结束" : "正在抢第 " + cycle.ListingNumber + " 条";
                previewNote.Text = "返回公示页后自动更新预览";
            }
            else if (rows == null || !rows.PublicPrices[0].HasValue || String.IsNullOrEmpty(rows.PublicClocks[0]))
            {
                preview.Text = "等待读取";
                previewNote.Text = "正在确认首行价格和倒计时";
            }
            else if (count == 0)
            {
                preview.Text = "暂不抢购";
                previewNote.Text = "首行价格不符合设置，继续监测";
            }
            else
            {
                preview.Text = count == 1 ? "预计只抢 1 条" : "预计连抢 " + count + " 条";
                preview.ForeColor = count > 1 ? accent : ink;
                previewNote.Text = count > 1 ? "前 " + count + " 行均符合条件，开抢前再次核对" :
                    !rows.PublicPrices[1].HasValue || String.IsNullOrEmpty(rows.PublicClocks[1]) ?
                    "第 2 行信息不全，暂按首行估算" :
                    !cycle.Eligible(rows.PublicPrices[1]) ? "第 2 行价格不符合设置" :
                    "第 2 行与首行的时间差不符合连抢条件";
                return count;
            }
            return 0;
        }

        private void UpdateBoard(MarketSession session, Cycle cycle)
        {
            var rows = session.Listings;
            displayRows = rows;
            int count = ShowPreview(cycle, rows);
            bool paused = active != null && active.Paused;
            sortStatus.Text = paused ? "已暂停，显示上次采样" : session.Page + "   /   " + session.Verification;
            timing.Text = paused ? "已暂停" : cycle.Timing ?? "等待校时";
            pace.Text = String.Format("{0}  {1} ms     ·     动态 OCR  {2} ms",
                cycle.RefreshKey, cycle.CurrentRefreshMs, session.ScanMs);
            if (rows != null)
            {
                activity.Text = (cycle.Buying ? "触发前采样" : "最近采样") + "  " + rows.SampleTime;
            }
            else activity.Text = "";
            for (int i = 0; i < 5; i++)
            {
                decimal? price = rows == null ? null : rows.PublicPrices[i];
                string when = rows == null ? "" : rows.PublicClocks[i];
                string held = rows == null || rows.HeldClocks == null ? null : rows.HeldClocks[i];
                bool eligible = cycle.Eligible(price);
                bool marked = i == 0 && cycle.Locked;
                cells[i,1].Text = price.HasValue ? price.Value.ToString("0.0") : "—";
                cells[i,1].ForeColor = cycle.GoodPrice(price) ? gold : ink;
                if (i == 0)
                {
                    firstPrice.Text = cells[i,1].Text;
                    firstPrice.ForeColor = cells[i,1].ForeColor;
                }
                cells[i,2].Text = rows != null && rows.Stock[i].HasValue ? rows.Stock[i].ToString() : "—";
                cells[i,3].Text = held ?? (String.IsNullOrEmpty(when) ? "—" : when);
                cells[i,4].Text = held != null ? "复核中" : marked ? "首行复核" : !price.HasValue ? "—" : !eligible ? "金额不符" :
                    String.IsNullOrEmpty(when) ? "复核中" : i == 0 ? "监测中" : "候选";
                if (paused) cells[i,4].Text = "已暂停";
                else if (marked && cycle.Buying) cells[i,4].Text = "已锁定";
                if (!paused && cycle.Returning && i == 0) cells[i,4].Text = "已结束";
                cells[i,4].ForeColor = eligible || marked ? accent : muted;
                cells[i,5].Text = paused ? "—" : i < count ? "第 " + (i + 1) + " 条" : marked && cycle.Buying ? "已触发" : "—";
                cells[i,5].ForeColor = i < count ? ink : muted;
                if (i == 0) cells[i,0].Parent.BackColor = marked || eligible ? sky : Color.Transparent;
            }
        }

        private Label[] StatisticsRow(int y, params string[] titles)
        {
            var values = new Label[titles.Length];
            for (int i = 0; i < titles.Length; i++)
            {
                int x = 3 + 205 * i;
                Caption(statistics, titles[i], x, y, 195, 25, 15, muted);
                values[i] = Caption(statistics, "0", x, y + 26, 195, 37, 22, ink);
                values[i].Font = new Font("Segoe UI Semibold", 22, GraphicsUnit.Pixel);
            }
            return values;
        }

        private void SaveTotals()
        {
            if (!canSaveTotals) return;
            try
            {
                counts.Save(totalsFile);
                totalsWarning.Text = "";
            }
            catch (Exception ex)
            {
                totalsWarning.Text = "累计统计保存失败，退出时将重试。";
                log.Write(totalsWarning.Text + " " + ex.Message);
            }
        }

        private void RefreshStatistics()
        {
            if (active == null) counts.ChangeDay(DateTime.Now);
            else counts.Update(displayCycle, duration.Elapsed, DateTime.Now, null);
            ShowCumulative(active != null);
        }

        private void ShowCumulative(bool running)
        {
            RunTotals sum = statsRange.All ? counts : counts.Today;
            totals[3].Text = sum.Frames.ToString();
            totals[4].Text = sum.ReadableRows.ToString();
            totals[5].Text = sum.SkippedFrames.ToString();
            var time = TimeSpan.FromTicks(sum.ElapsedTicks);
            outcomes[0].Text = presses[0].Text = sum.Rounds.ToString();
            outcomes[1].Text = sum.Successes.ToString();
            outcomes[2].Text = sum.Misses.ToString();
            outcomes[3].Text = String.Format("{0:00}:{1:00}:{2:00}", (long)time.TotalHours, time.Minutes, time.Seconds);
            presses[1].Text = sum.Returns.ToString();
            presses[2].Text = sum.Refreshes.ToString();
            presses[3].Text = sum.Spaces.ToString();
            string scope = statsRange.All ? "全部" : "今日    " + counts.Day;
            string lastStop = sum.LastStop;
            if (!statsRange.All && lastStop != null && lastStop.StartsWith(counts.Day + " "))
                lastStop = lastStop.Substring(counts.Day.Length + 1);
            period.Text = scope + (running ? "    ·    本次开始    " + sessionStart :
                lastStop == null ? "" : "    ·    上次结束    " + lastStop);
            reason.Text = running ? "监测中" : sum.LastReason == null ? "暂无监测记录" : "停止原因    " + sum.LastReason;
        }

        private void ShowTotals(Cycle cycle, string endReason)
        {
            TimeSpan time = duration.Elapsed;
            elapsed.Text = String.Format("{0:00}:{1:00}:{2:00}", (long)time.TotalHours, time.Minutes, time.Seconds);
            totals[0].Text = cycle.Rounds.ToString();
            totals[1].Text = cycle.Successes.ToString();
            totals[2].Text = cycle.Misses.ToString();
            counts.Update(cycle, time, DateTime.Now, endReason);
            if (statistics.Visible) ShowCumulative(endReason == null);
        }

        private sealed class GlassLabel : Label
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                // Grayscale antialiasing avoids colored subpixel fringes on the glass.
                e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                base.OnPaint(e);
            }
        }

        private Label Caption(Control parent, string text, int x, int y, int w, int h, int size, Color color)
        {
            var label = new GlassLabel { Text = text, UseCompatibleTextRendering = true, BackColor = Color.Transparent, AutoEllipsis = true, UseMnemonic = false, Bounds = new Rectangle(x, y, w, h),
                ForeColor = color, Font = new Font(Font.FontFamily, size, FontStyle.Regular, GraphicsUnit.Pixel),
                TextAlign = ContentAlignment.MiddleLeft };
            parent.Controls.Add(label);
            return label;
        }

        private enum NavIcon { None, Overview, Settings, Logs, History, Stats, Check, Update, Folder }

        private sealed class GlassButton : Button
        {
            public Color Surface;
            private readonly NavIcon icon;
            private readonly Transition lift;
            private int highlight = -1;
            private bool pressed;

            public GlassButton(NavIcon icon)
            {
                this.icon = icon;
                if (icon != NavIcon.None) lift = new Transition(this);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                SetStyle(ControlStyles.Opaque, true);
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (highlight < 0 && lift != null) lift.Move(true);
                if (highlight != e.X) { highlight = e.X; Invalidate(); }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (lift != null) lift.Move(false);
                highlight = -1;
                pressed = false;
                Invalidate();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                pressed = e.Button == MouseButtons.Left;
                Invalidate();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                pressed = false;
                Invalidate();
            }

            private void DrawIcon(Graphics g)
            {
                var state = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float t = Enabled ? lift.Value : 0;
                g.TranslateTransform(23, 18 + (pressed ? 1 : -2 * t));
                DrawLens(g, new Rectangle(-12, -12, 24, 24), false);
                using (var p = new Pen(Enabled ? ink : muted, 1.65f))
                {
                    p.StartCap = p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    switch (icon)
                    {
                        case NavIcon.Overview:
                            g.DrawArc(p, -4, -6, 8, 8, 195, 150);
                            g.DrawLine(p, -6, 0, 6, 0);
                            g.DrawBezier(p, -5, 4, -1, 1, 1, 7, 5, 4);
                            break;
                        case NavIcon.Settings:
                            for (int i = -1; i <= 1; i += 2)
                            {
                                float x = i * (3 - 5 * t);
                                g.DrawLine(p, -6, i*3, x-2, i*3);
                                g.DrawLine(p, x+2, i*3, 6, i*3);
                                g.DrawEllipse(p, x-2, i*3-2, 4, 4);
                            }
                            break;
                        case NavIcon.Logs:
                            using (var page = Rounded(new Rectangle(-5, -6, 10, 12), 2)) g.DrawPath(p, page);
                            g.DrawLine(p, -2, -2, 2, -2);
                            g.DrawLine(p, -2, 2, 1, 2);
                            break;
                        case NavIcon.History:
                            g.DrawArc(p, -6, -6, 12, 12, 210, 305);
                            g.DrawLines(p, new[] { new Point(-6,-6), new Point(-6,-2), new Point(-3,-2) });
                            g.DrawLines(p, new[] { new Point(0,-3), new Point(0,0), new Point(2,2) });
                            break;
                        case NavIcon.Stats:
                            p.Width = 2.6f;
                            g.DrawLine(p, -5, 4, -5, 1 - 3*t);
                            g.DrawLine(p, 0, 4, 0, -5 + t);
                            g.DrawLine(p, 5, 4, 5, -2 - 4*t);
                            break;
                        case NavIcon.Check:
                            g.DrawEllipse(p, -6, -6, 12, 12);
                            g.DrawLines(p, new[] { new Point(-3,0), new Point(-1,2), new Point(3,-2) });
                            break;
                        case NavIcon.Update:
                            g.RotateTransform(t * 60);
                            for (int i = 0; i < 2; i++)
                            {
                                g.DrawArc(p, -6, -6, 12, 12, 195, 126);
                                g.DrawLines(p, new[] { new Point(5,-6), new Point(5,-3), new Point(2,-3) });
                                g.RotateTransform(180);
                            }
                            break;
                        case NavIcon.Folder:
                            g.DrawPolygon(p, new[] { new Point(-6,-5), new Point(-2,-5), new Point(0,-3),
                                new Point(6,-3), new Point(6,5), new Point(-6,5) });
                            g.DrawLine(p, -6, 0, 6, 0);
                            break;
                    }
                }
                g.Restore(state);
            }

            // Supersample only the shape. Keep text and icons on the native pixel grid.
            private void DrawSurface(Graphics target, bool hover, bool focus)
            {
                const int scale = 4;
                bool dark = Enabled && Surface == ink;
                var rect = new Rectangle(0, 0, Width * scale, Height * scale);
                using (var layer = new Bitmap(rect.Width, rect.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(layer))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    var shape = Rectangle.Inflate(rect, -scale, -scale);
                    int radius = icon == NavIcon.None ? shape.Height / 2 : 10 * scale;
                    Color top = dark ? Color.FromArgb(41, 45, 51) : Color.White;
                    Color bottom = dark ? ink : field;
                    if (pressed && hover) top = bottom = dark ? Color.Black : sky;
                    using (var path = Rounded(shape, radius))
                    {
                        if (Surface != Color.Transparent || hover)
                        {
                            if (!Enabled) top = bottom = Color.FromArgb(124, Color.White);
                            using (var fill = new LinearGradientBrush(rect, top, bottom, 90f))
                                g.FillPath(fill, path);
                        }
                        if (!dark || focus)
                        {
                            Color edge = focus ? accent : Enabled ? Color.FromArgb(166, 177, 191) : Color.LightGray;
                            using (var rim = new Pen(edge, focus ? 2 * scale : scale))
                            {
                                rim.Alignment = PenAlignment.Inset;
                                g.DrawPath(rim, path);
                            }
                        }
                    }
                    if (hover && !focus)
                    {
                        var spot = new Rectangle((highlight - 68) * scale, 0, 136 * scale, rect.Height);
                        Color shine = dark ? pearl : accent;
                        using (var light = new LinearGradientBrush(spot, Color.FromArgb(0, shine), shine, 0f))
                        using (var inner = Rounded(Rectangle.Inflate(shape, -scale, -scale), radius - scale))
                        {
                            light.SetBlendTriangularShape(.5f);
                            g.IntersectClip(spot);
                            using (var glint = new Pen(light, scale)) g.DrawPath(glint, inner);
                        }
                    }
                    // Two exact 2:1 reductions average each 4x4 block without bleeding across straight edges.
                    using (var half = new Bitmap(rect.Width / 2, rect.Height / 2, layer.PixelFormat))
                    {
                        using (var mid = Graphics.FromImage(half)) Reduce(mid, layer);
                        var state = target.Save();
                        try { Reduce(target, half); }
                        finally { target.Restore(state); }
                    }
                }
            }

            private static void Reduce(Graphics g, Bitmap image)
            {
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(image, new Rectangle(0, 0, image.Width / 2, image.Height / 2),
                    0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                // A reused paint buffer can contain another button. Restore the entire
                // background, including the corners and unselected navigation rows.
                RestoreBackground(this, g);

                bool hover = Enabled && highlight >= 0;
                bool focus = Focused && ShowFocusCues;
                if (Surface != Color.Transparent || hover || focus) DrawSurface(g, hover, focus);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                Color color = Enabled ? ForeColor : muted;
                const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                var bounds = ClientRectangle;
                if (icon != NavIcon.None)
                {
                    DrawIcon(g);
                    bounds = new Rectangle(46, 0, Width-48, Height);
                }
                TextRenderer.DrawText(g, Text, Font, bounds, color,
                    flags | (icon == NavIcon.None ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
            }
        }

        private Button NavButton(Panel rail, string text, NavIcon icon, int y)
        {
            return ActionButton(rail, text, 11, y, 150, 37, Color.Transparent, ink, icon);
        }

        private Button ActionButton(Control panel, string text, int x, int y, int width, int height, Color bg, Color fg,
            NavIcon icon = NavIcon.None)
        {
            var button = new GlassButton(icon) { Text = text, Bounds = new Rectangle(x, y, width, height),
                Surface = bg, ForeColor = fg };
            panel.Controls.Add(button);
            return button;
        }

        private void ClearSnapshot()
        {
            showingSnapshot = false;
            firstPrice.Text = "—";
            firstPrice.ForeColor = ink;
            clock.Text = "--:--";
            timing.Text = "等待校时";
            sortStatus.Text = "等待公示";
            activity.Text = "等待采样";
            pace.Text = "";
            stats.Text = "请先核对商品和价格，再开始抢购";
            for (int i = 0; i < 5; i++)
            {
                cells[i,1].ForeColor = ink;
                for (int j = 1; j < 6; j++) cells[i,j].Text = "—";
            }
        }

        private void SetRunning(bool running)
        {
            showingSnapshot = !running;
            if (!running)
            {
                preview.Text = "监测已停止";
                preview.ForeColor = muted;
                previewNote.Text = "重新开始后自动更新预览";
                timing.Text = "监测已停止";
                sortStatus.Text = "上次监测快照";
                for (int i = 0; i < 5; i++)
                {
                    cells[i,4].Text = cells[i,5].Text = "—";
                }
                cells[0,0].Parent.BackColor = Color.Transparent;
            }
            start.Visible = !running;
            pause.Visible = stop.Visible = running;
            pause.Enabled = running;
            pause.Text = "暂停";
            selfCheck.Enabled = !running;
            checkUpdates.Enabled = !running && !checking;
            mode.Enabled = category.Enabled = delay.Enabled = adaptive.Enabled = autoClaim.Enabled = suggested.Enabled = !running;
            minimum.Enabled = !running && compare.SelectedIndex == 1;
            product.Enabled = amount.Enabled = compare.Enabled = repeat.Enabled = !running;
            autoReturn.Enabled = !running;
            idleSeconds.Enabled = !running && autoReturn.Checked;
            refreshKey.Enabled = refreshInterval.Enabled = speed.Enabled = !running;
            start.Enabled = !running;
            stop.Enabled = running;
            suggested.Visible = !running;
            foreach (var pair in lockedValues)
            {
                var input = pair.Key;
                bool applicable = input != idleSeconds || (WindowMode)mode.SelectedIndex == WindowMode.Foreground;
                input.Visible = !running && applicable;
                var value = pair.Value;
                value.Visible = running && applicable;
                if (running)
                {
                    value.Text = input == minimum && compare.SelectedIndex != 1 ? "—" : input.Text;
                    value.BackColor = input == amount ? sky : field;
                }
            }
        }

        private Form Dialog(string title, int height)
        {
            var dialog = new Form { Text = title, ClientSize = new Size(508, height), Font = Font, Icon = Icon,
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, AutoScaleMode = AutoScaleMode.None,
                BackColor = field, ForeColor = ink };
            Backdrop(dialog);
            return dialog;
        }

        private static string Diagnose(string item)
        {
            try
            {
                if (item.Length == 0) return "请先填写目标商品名称。";
                var reader = new Reader(item);
                if (!reader.OcrReady) return "缺少 Windows 简体中文 OCR 组件。";
                var window = GameWindow.Find();
                using (var frame = window.Capture())
                {
                    Point point;
                    Rectangle view;
                    var step = new MarketNavigation(item).IdentifyLayout(frame, out point, out view);
                    string result = "简体中文 OCR 可用    截图 " + frame.Width + " × " + frame.Height;
                    if (step != EntryStep.Ready)
                        return result + "\r\n未确认「" + item + "」公示页。可打开该页后重新自检。";
                    using (var panel = frame.Clone(view, frame.PixelFormat))
                    {
                        Reading row = reader.PublicRow(panel);
                        return result + "\r\n已确认「" + item + "」公示页\r\n首行价格 " +
                            (row.Price.HasValue ? row.Price.Value.ToString("0.0") + " 万" : "未读清") +
                            "    倒计时 " + (String.IsNullOrEmpty(row.Clock) ? "未读清" : row.Clock);
                    }
                }
            }
            catch (Exception ex) { return "自检提示    " + ex.Message; }
        }

        private void ShowStartupNotice()
        {
            using (var dialog = Dialog("燕云抢购助手 · 环境自检", 367))
            using (var identity = WindowsIdentity.GetCurrent())
            {
                bool admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                Bold(Caption(dialog, admin ? "管理员权限已启用" : "请以管理员身份运行", 24, 15, 460, 35,
                    20, admin ? accent : gold));
                Caption(dialog, admin ? "当前已获得管理员权限，无需重新打开。" :
                    "若游戏截图失败，请退出助手，右键 YanYun.exe，\r\n选择「以管理员身份运行」。", 24, 54, 460, 52, 15, ink);
                Bold(Caption(dialog, "请先收藏目标商品", 24, 116, 460, 34, 20, gold));
                Caption(dialog, "在游戏交易页点击商品星标，确认已加入「我的关注」。", 24, 153, 460, 34, 15, ink);
                var result = Caption(dialog, "正在检查游戏截图与文字识别…", 24, 187, 460, 107, 15, ink);
                string item = Reader.ResolveItem(product.Text);
                dialog.Shown += async delegate {
                    string message = await Task.Run(() => Diagnose(item));
                    if (!dialog.IsDisposed && !dialog.Disposing) result.Text = message;
                };
                var ok = ActionButton(dialog, "知道了", 174, 308, 160, 39, ink, Color.White);
                ok.DialogResult = DialogResult.OK;
                dialog.AcceptButton = ok;
                dialog.ShowDialog(this);
            }
        }

        private async void ShowPendingUpdate()
        {
            if (pendingUpdate == null || active != null || closing || IsDisposed || Disposing) return;
            var release = pendingUpdate;
            pendingUpdate = null;
            using (var dialog = Dialog("发现新版本", 325))
            {
                Bold(Caption(dialog, "燕云抢购助手 " + release.DisplayVersion + " 已发布", 20, 10, 465, 40, 19, ink));
                dialog.Controls.Add(new TextBox { Bounds = new Rectangle(20, 58, 468, 146), ReadOnly = true,
                    BorderStyle = BorderStyle.None, Multiline = true, ScrollBars = ScrollBars.Vertical, BackColor = field, ForeColor = ink,
                    Text = String.IsNullOrWhiteSpace(release.Notes) ? "发布者未填写更新说明。" : release.Notes });
                Caption(dialog, "将下载并校验新版，自动替换并重开助手。监测不会自动启动。", 20, 212, 470, 32, 14, muted);
                var later = ActionButton(dialog, "稍后提醒", 206, 262, 130, 40, field, ink);
                var download = ActionButton(dialog, "立即更新", 350, 262, 138, 40, ink, Color.White);
                later.DialogResult = DialogResult.Cancel;
                download.DialogResult = DialogResult.OK;
                dialog.CancelButton = later;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            }
            if (active != null || updating || closing) return;
            updating = true;
            start.Enabled = selfCheck.Enabled = checkUpdates.Enabled = false;
            checkUpdates.Text = "更新中…";
            stats.Text = "正在下载并校验 " + release.DisplayVersion + "，请稍候";
            try
            {
                byte[] data = await UpdateCheck.DownloadAsync(release);
                if (IsDisposed || Disposing) return;
                UpdateCheck.StartInstaller(release, data);
                log.Write("新版已校验，退出并更新到 " + release.Tag);
                updating = false;
                Close();
            }
            catch (Exception ex)
            {
                updating = false;
                if (IsDisposed || Disposing) return;
                start.Enabled = selfCheck.Enabled = checkUpdates.Enabled = true;
                checkUpdates.Text = "检查更新";
                stats.Text = "更新失败，已保留当前版本";
                string error = ex is TaskCanceledException ? "下载超时，请稍后重试。" : ex.Message;
                log.Write("更新失败 " + error);
                MessageBox.Show(this, error + "\r\n已保留当前版本，可稍后重新检查更新。", "更新失败");
            }
        }

        private async Task CheckUpdates(bool automatic)
        {
            if (checking || updating || closing || (!automatic && active != null)) return;
            if (automatic && !preferences.CheckDue(DateTime.UtcNow)) return;
            checking = true;
            preferences.LastCheckUtc = DateTime.UtcNow.Ticks;
            SaveSettings();
            checkUpdates.Enabled = false;
            checkUpdates.Text = "检查中…";
            try
            {
                var release = await UpdateCheck.LatestAsync();
                if (IsDisposed || Disposing) return;
                string tag = release.Tag;
                bool newer = UpdateCheck.IsNewer(tag, UpdateCheck.CurrentTag);
                string message = "当前版本 " + UpdateCheck.DisplayVersion + "，最新正式版 " + release.DisplayVersion + "。";
                if (!newer) message += "无需更新。";
                log.Write(message);
                if (newer)
                {
                    pendingUpdate = release;
                    ShowPendingUpdate();
                }
                else if (!automatic && active == null) MessageBox.Show(this, message, "检查更新");
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;
                string error = ex is TaskCanceledException ? "连接 GitHub 超时，请稍后重试。" : ex.Message;
                log.Write("检查更新失败 " + error);
                if (!automatic && active == null) MessageBox.Show(this, error, "检查更新失败");
            }
            finally
            {
                checking = false;
                if (!IsDisposed && !Disposing && !updating)
                {
                    checkUpdates.Text = "检查更新";
                    checkUpdates.Enabled = active == null;
                }
            }
        }

        private void OpenLogs(object sender, EventArgs args)
        {
            try
            {
                Directory.CreateDirectory(logDirectory);
                Process.Start(new ProcessStartInfo(logDirectory) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法打开日志目录"); }
        }

        private async void Start(object sender, EventArgs args)
        {
            if (active != null || updating) return;
            string item = Reader.ResolveItem(product.Text);
            if (item.Length == 0 || amount.Value <= 0M)
            {
                stats.Text = item.Length == 0 ? "请选择或输入商品全名。" : "请为「" + item + "」设置目标金额。";
                return;
            }
            decimal floor = compare.SelectedIndex == 1 ? minimum.Value : 0;
            if (floor > amount.Value) { stats.Text = "最低价格不能高于最高价格。"; return; }
            SaveSettings();
            WindowMode selectedMode = (WindowMode)mode.SelectedIndex;
            bool rareFirst = category.SelectedIndex == 1;
            bool forceFront = selectedMode == WindowMode.Foreground;
            Cycle cycle = null;
            displayCycle = null;
            displayRows = null;
            log.Write(String.Format("请求监测 " + UpdateCheck.CurrentTag + " 商品={0} 目标={1}{2:0.0}万 刷新={3}/{4}ms 空格={5}ms 成功后继续={6}",
                item, compare.SelectedIndex == 1 ? floor + " 至 " : "等于", amount.Value, refreshKey.Text, refreshInterval.Value, speed.Value, repeat.Checked));
            try
            {
                GameWindow window = GameWindow.Find();
                MonitorLoop loop = null;
                connection.Text = ConnectionText(window);
                window.Mode = selectedMode;
                bool resume = forceFront && autoReturn.Checked;
                log.Write(mode.Text + " 静候=" + delay.Value + "秒 自适应=" + adaptive.Checked);
                if (resume) window.EnableIdleReturn((int)idleSeconds.Value);
                log.Write(resume ? "自动切回，空闲秒数=" + idleSeconds.Value : "自动切回已关闭");
                Func<bool> paused = () => loop.StopRequested || loop.Paused || window.IdleRemaining() > 0;
                bool claimEnabled = autoClaim.Checked;
                Func<bool> claimDaily = null;
                if (claimEnabled) claimDaily = () => window.ClaimDaily(() => loop.StopRequested || loop.Paused);
                cycle = new Cycle(window.Tap, repeat.Checked, (int)speed.Value, amount.Value,
                    compare.SelectedIndex == 1, (int)refreshInterval.Value, refreshKey.Text[0],
                    () => window.SelectTimeOrder(paused, item), () => window.CancelPurchaseDialog(paused, item), window.TapWithSpace,
                    claimDaily, (int)delay.Value, floor, adaptive.Checked);
                displayCycle = cycle;
                var session = new MarketSession(window, item, cycle, log.Write,
                    Path.Combine(logDirectory, UpdateCheck.CurrentTag));
                loop = new MonitorLoop(cycle, () => window.Ready, session.Inspect, log.Write,
                    report => {
                        Func<bool> interrupted = () => paused() || !window.Ready;
                        new MarketNavigation(item, rareFirst).Enter(window, interrupted, report, claimEnabled);
                        session.VerifySort(interrupted, report);
                    }, window.IdleRemaining, resume ? (Action)window.RestoreAfterIdle : null, session.RecheckLayout);
                active = loop;
                duration.Restart();
                sessionStart = DateTime.Now.ToString("MM-dd HH:mm:ss");
                ShowTotals(cycle, null);
                SetRunning(true);
                overview.PerformClick();
                UpdateBoard(session, cycle);
                state.Text = forceFront ? "正在切换到燕云" : "正在连接燕云";
                clock.Text = "--:--";
                stats.Text = mode.Text + "   ·   " + item + "   ·   正在核对交易页";
                if (forceFront)
                {
                    bool activated = await window.ActivateAsync(Handle, () => loop.StopRequested || loop.Paused);
                    if (!loop.StopRequested)
                        log.Write(activated ? "已确认燕云窗口在前台" : "自动切换未完成，等待切回燕云");
                }
                await Task.Run(() => loop.Run((status, time, summary) =>
                {
                    if (!IsDisposed && IsHandleCreated)
                        BeginInvoke((Action)delegate
                        {
                            if (active != loop) return;
                            string currentWindow = ConnectionText(window);
                            if (connection.Text != currentWindow) connection.Text = currentWindow;
                            state.Text = status;
                            clock.Text = time;
                            stats.Text = (window.Background ? "后台" : "前台") + "    ·    " + summary;
                            UpdateBoard(session, cycle);
                            ShowTotals(cycle, null);
                        });
                }));
                state.Text = cycle.Finished ? cycle.Status : "已停止";
            }
            catch (Exception ex)
            {
                state.Text = "已停止";
                stats.Text = ex.Message;
                if (active == null || active.EndReason == null)
                {
                    log.Write("启动监测失败 " + ex.GetType().Name + " " + ex.Message);
                    reason.Text = "启动失败    " + ex.Message;
                }
            }
            finally
            {
                duration.Stop();
                if (active != null)
                {
                    ShowTotals(cycle, active.EndReason ?? "启动失败");
                    SaveTotals();
                }
                active = null;
                SetRunning(false);
                if (closing) Close();
                else ShowPendingUpdate();
            }
        }
    }
}
