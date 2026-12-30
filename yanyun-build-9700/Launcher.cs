using System;
using System.Drawing;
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
[assembly: System.Reflection.AssemblyInformationalVersion(YanYun.UpdateCheck.CurrentTag)]

namespace YanYun
{
    public sealed class Launcher : Form
    {
        private readonly Color ink = Color.FromArgb(234, 241, 255);
        private readonly Color muted = Color.FromArgb(161, 181, 214);
        private readonly Color ice = Color.FromArgb(177, 212, 255);
        private readonly Color accent = Color.FromArgb(112, 174, 255);
        private readonly Color blue = Color.FromArgb(38, 99, 218);
        private readonly Color panelColor = Color.FromArgb(19, 34, 62);
        private readonly Color field = Color.FromArgb(31, 53, 91);
        private readonly Color rowColor = Color.FromArgb(22, 40, 72);
        private readonly ComboBox mode;
        private readonly CheckBox adaptive;
        private readonly LinkLabel suggested;
        private readonly NumericUpDown minimum, delay;
        private readonly Label idleLabel, sortStatus, pace, activity;
        private readonly Label[,] cells = new Label[5,6];
        private readonly Label state, clock, stats, connection;
        private readonly CheckBox repeat, autoReturn;
        private readonly StatusOverlay overlay;
        private Cycle displayCycle;
        private readonly NumericUpDown speed, amount, refreshInterval, idleSeconds;
        private readonly ComboBox compare, refreshKey, category, product;
        private readonly Button start, stop, checkUpdates;
        private bool checking, updating;
        private UpdateCheck.Release pendingUpdate;
        private readonly Panel settings, statistics;
        private readonly Label elapsed, period, keys, reason;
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
            Text = "燕云 · 抢购助手 " + UpdateCheck.CurrentTag;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(10, 20, 41);
            DoubleBuffered = true;
            ForeColor = ink;
            Font = new Font("Microsoft YaHei UI", 15, FontStyle.Regular, GraphicsUnit.Pixel);
            ClientSize = new Size(1060, 692);
            Icon = Icon.ExtractAssociatedIcon(typeof(Launcher).Assembly.Location);
            var header = Block(this, 0, 0, 1060, 54, Color.FromArgb(14, 28, 57));
            header.Controls.Add(new PictureBox { Image = Icon.ToBitmap(), Bounds = new Rectangle(22, 9, 36, 36),
                SizeMode = PictureBoxSizeMode.Zoom });
            Bold(Caption(header, "燕云抢购助手", 71, 9, 180, 34, 19, ink));
            connection = Caption(header, "", 213, 11, 410, 32, 14, muted);
            var game = GameWindow.Find(optional: true);
            connection.Text = UpdateCheck.CurrentTag + "     " + (game == null ? "未连接" : game.Description);
            checkUpdates = ActionButton(header, "检查更新", 816, 10, 105, 34, field, ice);
            checkUpdates.Click += async delegate { await CheckUpdates(false); };
            var openLogs = ActionButton(header, "日志目录", 935, 10, 105, 34, field, ice);
            openLogs.Click += OpenLogs;
            start = ActionButton(this, "开始抢购", 798, 632, 242, 44, blue, Color.White);
            start.Font = new Font(Font.FontFamily, 17, FontStyle.Bold, GraphicsUnit.Pixel);
            stop = ActionButton(this, "停止", 640, 632, 144, 44, field, muted);
            stop.Enabled = false;
            clock = Metric(0, "公示首行  /  时 : 分", "--:--", Color.FromArgb(143,198,255));
            totals[0] = Metric(1, "本次轮次", "0", ink);
            totals[1] = Metric(2, "抢购成功", "0", Color.FromArgb(114,209,255));
            totals[2] = Metric(3, "失之交臂", "0", Color.FromArgb(255,153,166));
            elapsed = Metric(4, "运行时长", "00:00:00", ice);
            var strip = Block(this, 20, 139, 1020, 34, field);
            strip.Controls.Add(new Panel { BackColor = accent, Bounds = new Rectangle(0, 0, 4, 34) });
            state = Caption(strip, "等待启动", 15, 0, 310, 34, 15, ice);
            stats = Caption(strip, "", 325, 0, 680, 34, 14, muted);
            stats.TextAlign = ContentAlignment.MiddleRight;

            settings = Block(this, 20, 185, 348, 491, panelColor);
            Heading(settings, "运行设置", 0);
            Caption(settings, "运行模式", 16, 53, 93, 23, 14, muted);
            Caption(settings, "分类", 116, 53, 65, 23, 14, muted);
            Caption(settings, "目标商品", 192, 53, 138, 23, 14, muted);
            mode = Choice(settings, 17, 80, 93, "自动模式", "后台模式", "前台模式");
            category = Choice(settings, 117, 80, 68, "自动", "珍品");
            product = Choice(settings, 193, 80, 137, Reader.DefaultItem, "八音窍", "岁华·景星现");
            product.DropDownStyle = ComboBoxStyle.DropDown;
            product.MaxLength = 32;
            Caption(settings, "价格条件", 16, 119, 92, 23, 14, muted);
            Caption(settings, "下限 / 万", 116, 119, 96, 23, 14, muted);
            Caption(settings, "上限 / 万", 229, 119, 101, 23, 14, muted);
            compare = Choice(settings, 17, 146, 87, "等于", "区间");
            compare.SelectedIndex = 1;
            minimum = Number(settings, 117, 146, 100, 0, 99999.9M, 0, true);
            amount = Number(settings, 230, 146, 100, 0, 99999.9M, 10000M, true);
            product.TextChanged += delegate { amount.Value = minimum.Value = 0M; };
            compare.SelectedIndexChanged += delegate { minimum.Enabled = compare.SelectedIndex == 1; };
            Caption(settings, "刷新键", 16, 185, 77, 23, 14, muted);
            Caption(settings, "刷新 / ms", 116, 185, 110, 23, 14, muted);
            Caption(settings, "空格 / ms", 229, 185, 104, 23, 14, muted);
            refreshKey = Choice(settings, 17, 212, 87, "T");
            foreach (char key in Cycle.RefreshKeys) if (key != 'T') refreshKey.Items.Add(key.ToString());
            refreshInterval = Number(settings, 117, 212, 100, 1, 60000, 680);
            speed = Number(settings, 230, 212, 100, 1, 1000, 8);
            Caption(settings, "Q 后静候 / 秒", 16, 251, 150, 23, 14, muted);
            delay = Number(settings, 17, 278, 115, 0, 65, 50);
            adaptive = Toggle(settings, "动态刷新", 145, 274, 110, true);
            suggested = new LinkLabel { Text = "设 1050", Bounds = new Rectangle(252, 275, 80, 30),
                TextAlign = ContentAlignment.MiddleRight, LinkColor = accent, LinkBehavior = LinkBehavior.HoverUnderline };
            suggested.Click += delegate { refreshInterval.Value = 1050; };
            settings.Controls.Add(suggested);
            Block(settings, 18, 324, 312, 1, field);
            repeat = Toggle(settings, "成功后继续监测", 18, 339, 300, false);
            var showStatus = Toggle(settings, "悬浮窗", 18, 380, 88, false);
            var across = Toggle(settings, "跨窗口显示", 111, 380, 125, true);
            var reset = ActionButton(settings, "位置复位", 237, 381, 94, 30, field, ice);
            autoReturn = Toggle(settings, "空闲", 18, 423, 70, true);
            idleSeconds = Number(settings, 89, 426, 74, 3, 600, 3);
            idleLabel = Caption(settings, "秒后切回燕云", 174, 425, 151, 29, 14, muted);
            mode.SelectedIndexChanged += delegate { SetMode(); };
            autoReturn.CheckedChanged += delegate { idleSeconds.Enabled = autoReturn.Checked && active == null; };
            SetMode();

            var board = Block(this, 382, 185, 658, 263, panelColor);
            Heading(board, "公示列表", 0);
            sortStatus = Caption(board, "等待公示", 205, 9, 435, 34, 14, ice);
            sortStatus.TextAlign = ContentAlignment.MiddleRight;
            string[] columns = { "序号", "价格 / 万", "库存", "时 : 分", "状态", "目标" };
            int[] xs = { 18, 89, 218, 302, 413, 558, 648 };
            for (int i = 0; i < 6; i++)
            {
                var line = Block(board, 0, 45 + i * 31, 658, 31, i == 0 ? field : i % 2 == 0 ? rowColor : panelColor);
                for (int j = 0; j < 6; j++)
                {
                    var cell = Caption(line, i == 0 ? columns[j] : j == 0 ? i.ToString("00") : "—",
                        xs[j], 0, xs[j+1] - xs[j], 31, i == 0 ? 13 : 14, i == 0 || j == 0 ? muted : ink);
                    if (i > 0) cells[i-1,j] = cell;
                }
            }
            activity = Caption(board, "", 17, 231, 241, 30, 13, muted);
            pace = Caption(board, "", 260, 231, 380, 30, 13, muted);
            pace.TextAlign = ContentAlignment.MiddleRight;

            var records = Block(this, 382, 460, 658, 160, panelColor);
            var liveTab = ActionButton(records, "运行日志", 13, 10, 96, 32, blue, ink);
            var historyTab = ActionButton(records, "历史记录", 116, 10, 96, 32, panelColor, muted);
            var totalsTab = ActionButton(records, "运行统计", 219, 10, 96, 32, panelColor, muted);
            var today = ActionButton(records, "打开今日日志", 522, 10, 123, 32, field, ice);
            today.Click += delegate {
                string file = Path.Combine(logDirectory, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                if (!File.Exists(file)) { OpenLogs(null, null); return; }
                try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法打开日志"); }
            };
            var live = LogBox(records);
            var history = LogBox(records);
            history.Visible = false;
            statistics = Block(records, 13, 46, 632, 111, panelColor);
            statistics.Visible = false;
            string[] names = { "识别帧数", "公示读全", "跳过帧数" };
            for (int i = 0; i < 3; i++)
            {
                Caption(statistics, names[i], i*211+3, 0, 90, 30, 14, muted);
                totals[i+3] = Caption(statistics, "0", i*211+99, 0, 100, 30, 17, ice);
            }
            period = Caption(statistics, "", 3, 32, 610, 26, 14, muted);
            keys = Caption(statistics, "按键累计    Q  0    E  0    刷新  0    空格  0", 3, 59, 610, 30, 14, ink);
            reason = Caption(statistics, "尚未启动", 3, 86, 610, 25, 14, muted);
            var tabs = new[] { liveTab, historyTab, totalsTab };
            foreach (var tab in tabs) tab.Click += delegate {
                foreach (var other in tabs)
                {
                    other.BackColor = tab == other ? blue : panelColor;
                    other.ForeColor = tab == other ? ink : muted;
                }
                live.Visible = tab == liveTab;
                history.Visible = tab == historyTab;
                statistics.Visible = tab == totalsTab;
                if (tab == historyTab) LoadHistory(history);
            };
            var tips = new ToolTip();
            tips.SetToolTip(start, "连按可能超价、重复购买或封号。识别到月卡领取页会自动领取。");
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
            tips.SetToolTip(reset, "拖动悬浮窗左侧手柄移动，点击此按钮恢复默认位置。");
            log.Write("助手启动 " + UpdateCheck.CurrentTag);
            var overlayTimer = new System.Windows.Forms.Timer { Interval = 100 };
            GameWindow target = null;
            overlayTimer.Tick += delegate
            {
                if (target == null || !target.Exists) target = GameWindow.Find(optional: true);
                overlayTimer.Interval = target == null ? 1000 : 100;
                var bounds = target == null ? Rectangle.Empty : target.VisibleBounds();
                if (across.Checked && bounds.IsEmpty) bounds = Screen.FromControl(this).WorkingArea;
                overlay.UpdateStatus(bounds,
                    state.Text, displayCycle, active != null);
            };
            showStatus.CheckedChanged += delegate
            {
                overlayTimer.Enabled = showStatus.Checked;
                if (!showStatus.Checked) overlay.Hide();
            };
            start.Click += Start;
            Shown += async delegate {
                ShowStartupNotice();
                if (!IsDisposed && !Disposing) await CheckUpdates(true);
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
                tips.Dispose();
                overlayTimer.Dispose();
                overlay.Dispose();
                log.Write("助手退出");
                log.Dispose();
            };
        }

        private void SetMode()
        {
            bool front = (WindowMode)mode.SelectedIndex == WindowMode.Foreground;
            autoReturn.Visible = idleSeconds.Visible = idleLabel.Visible = front;

        }

        private void Heading(Control panel, string text, int y)
        {
            panel.Controls.Add(new Panel { BackColor = accent, Bounds = new Rectangle(18, y+19, 4, 17) });
            var title = Caption(panel, text, 33, y+9, 220, 36, 18, ink);
            title.Font = new Font(Font.FontFamily, 17, FontStyle.Bold, GraphicsUnit.Pixel);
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
                    Color fill = (e.State & DrawItemState.Selected) != 0 && box.DroppedDown ? blue : field;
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
            var field = new NumericUpDown { Location = new Point(x, y), Width = width, Minimum = min, Maximum = max,
                DecimalPlaces = price ? 1 : 0, Increment = price ? 0.1M : 1M, Value = value, TextAlign = HorizontalAlignment.Center };
            field.BackColor = this.field;
            field.ForeColor = ink;
            field.BorderStyle = BorderStyle.FixedSingle;
            panel.Controls.Add(field);
            return field;
        }

        private CheckBox Toggle(Control panel, string text, int x, int y, int width, bool check)
        {
            var box = new CheckBox { Text = text, Bounds = new Rectangle(x, y, width, 32), Checked = check };
            panel.Controls.Add(box);
            return box;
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

        private Label Metric(int index, string name, string value, Color color)
        {
            var card = Block(this, 20 + index * 206, 65, 196, 64, panelColor);
            Caption(card, name, 14, 4, 174, 23, 13, muted);
            var label = Caption(card, value, 13, 24, 176, 36, 21, color);
            Bold(label);
            return label;
        }

        private ListBox LogBox(Control panel)
        {
            var box = new ListBox { Bounds = new Rectangle(13, 49, 632, 103),
                BackColor = BackColor, ForeColor = ice, BorderStyle = BorderStyle.None,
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

        private void UpdateBoard(MarketSession session, Cycle cycle)
        {
            var rows = session.Listings;
            sortStatus.Text = session.Page + "   /   " + session.Verification + "   ·   " + (cycle.Timing ?? "等待校时");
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
                bool eligible = cycle.Eligible(price);
                bool marked = i == 0 && cycle.Locked;
                cells[i,1].Text = price.HasValue ? price.Value.ToString("0.0") : "—";
                cells[i,2].Text = rows != null && rows.Stock[i].HasValue ? rows.Stock[i].ToString() : "—";
                cells[i,3].Text = String.IsNullOrEmpty(when) ? "—" : when;
                cells[i,4].Text = marked ? "首行复核" : !price.HasValue ? "—" : !eligible ? "金额不符" :
                    String.IsNullOrEmpty(when) ? "复核中" : i == 0 ? "监测中" : "候选";
                if (marked && cycle.Buying) cells[i,4].Text = "已锁定";
                if (cycle.Returning && i == 0) cells[i,4].Text = "已结束";
                cells[i,4].ForeColor = eligible || marked ? accent : muted;
                cells[i,5].Text = marked ? "目标" : "—";
                cells[i,5].ForeColor = ice;
                if (i == 0) cells[i,0].Parent.BackColor = marked || eligible ? field : panelColor;
            }
        }

        private void ShowTotals(Cycle cycle, string endReason)
        {
            TimeSpan time = duration.Elapsed;
            elapsed.Text = String.Format("{0:00}:{1:00}:{2:00}", (long)time.TotalHours, time.Minutes, time.Seconds);
            totals[0].Text = cycle.Rounds.ToString();
            totals[1].Text = cycle.Successes.ToString();
            totals[2].Text = cycle.Misses.ToString();
            totals[3].Text = cycle.Frames.ToString();
            totals[4].Text = cycle.ReadableRows.ToString();
            totals[5].Text = cycle.SkippedFrames.ToString();
            keys.Text = String.Format("按键累计    Q  {0}    E  {1}    {2}  {3}    空格  {4}",
                cycle.Rounds, cycle.Returns, cycle.RefreshKey, cycle.Refreshes, cycle.Spaces);
            reason.Text = "停止原因    " + (endReason ?? "监测中");
        }

        private Label Caption(Control parent, string text, int x, int y, int w, int h, int size, Color color)
        {
            var label = new Label { Text = text, BackColor = Color.Transparent, AutoEllipsis = true, UseMnemonic = false, Bounds = new Rectangle(x, y, w, h),
                ForeColor = color, Font = new Font(Font.FontFamily, size, FontStyle.Regular, GraphicsUnit.Pixel),
                TextAlign = ContentAlignment.MiddleLeft };
            parent.Controls.Add(label);
            return label;
        }

        private Button ActionButton(Control panel, string text, int x, int y, int width, int height, Color bg, Color fg)
        {
            var button = new Button { Text = text, Bounds = new Rectangle(x, y, width, height), BackColor = bg,
                ForeColor = fg, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
            button.FlatAppearance.BorderSize = 0;
            button.Paint += delegate(object sender, PaintEventArgs e) {
                if (button.Enabled) return;
                e.Graphics.Clear(field);
                TextRenderer.DrawText(e.Graphics, button.Text, button.Font, button.ClientRectangle,
                    muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            };
            panel.Controls.Add(button);
            return button;
        }

        private void SetRunning(bool running)
        {
            checkUpdates.Enabled = !running && !checking;
            mode.Enabled = category.Enabled = delay.Enabled = adaptive.Enabled = suggested.Enabled = !running;
            minimum.Enabled = !running && compare.SelectedIndex == 1;
            product.Enabled = amount.Enabled = compare.Enabled = repeat.Enabled = !running;
            autoReturn.Enabled = !running;
            idleSeconds.Enabled = !running && autoReturn.Checked;
            refreshKey.Enabled = refreshInterval.Enabled = speed.Enabled = !running;
            start.Enabled = !running;
            stop.Enabled = running;
            stop.BackColor = running ? Color.FromArgb(125,43,71) : field;
            stop.ForeColor = running ? Color.White : muted;
        }

        private Form Dialog(string title, int height)
        {
            return new Form { Text = title, ClientSize = new Size(508, height), Font = Font, Icon = Icon,
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, AutoScaleMode = AutoScaleMode.None,
                BackColor = panelColor, ForeColor = ink };
        }

        private void ShowStartupNotice()
        {
            using (var dialog = Dialog("燕云抢购助手 · 启动提醒", 264))
            using (var identity = WindowsIdentity.GetCurrent())
            {
                bool admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                Bold(Caption(dialog, admin ? "管理员权限已启用" : "请以管理员身份运行", 24, 15, 460, 35,
                    20, admin ? Color.LightGreen : Color.Gold));
                Caption(dialog, admin ? "当前已获得管理员权限，无需重新打开。" :
                    "若游戏截图失败，请退出助手，右键 YanYun.exe，\r\n选择「以管理员身份运行」。", 24, 54, 460, 52, 15, ink);
                Bold(Caption(dialog, "请先收藏目标商品", 24, 116, 460, 34, 20, Color.Gold));
                Caption(dialog, "在游戏交易页点击商品星标，确认已加入「我的关注」。", 24, 153, 460, 34, 15, ink);
                var ok = ActionButton(dialog, "知道了", 174, 205, 160, 39, blue, Color.White);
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
                Bold(Caption(dialog, "燕云抢购助手 " + release.Tag + " 已发布", 20, 10, 465, 40, 19, ice));
                dialog.Controls.Add(new TextBox { Bounds = new Rectangle(20, 58, 468, 146), ReadOnly = true,
                    Multiline = true, ScrollBars = ScrollBars.Vertical, BackColor = field, ForeColor = ink,
                    Text = String.IsNullOrWhiteSpace(release.Notes) ? "发布者未填写更新说明。" : release.Notes });
                Caption(dialog, "将下载并校验新版，自动替换并重开助手。监测不会自动启动。", 20, 212, 470, 32, 14, muted);
                var later = ActionButton(dialog, "稍后提醒", 206, 262, 130, 40, field, ice);
                var download = ActionButton(dialog, "立即更新", 350, 262, 138, 40, blue, Color.White);
                later.DialogResult = DialogResult.Cancel;
                download.DialogResult = DialogResult.OK;
                dialog.CancelButton = later;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            }
            if (active != null || updating || closing) return;
            updating = true;
            start.Enabled = checkUpdates.Enabled = false;
            checkUpdates.Text = "更新中…";
            stats.Text = "正在下载并校验 " + release.Tag + "，请稍候";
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
                start.Enabled = checkUpdates.Enabled = true;
                checkUpdates.Text = "检查更新";
                stats.Text = "更新失败，已保留当前版本";
                string error = ex is TaskCanceledException ? "下载超时，请稍后重试。" : ex.Message;
                log.Write("更新失败 " + error);
                MessageBox.Show(this, error + "\r\n已保留当前版本，可稍后重新检查更新。", "更新失败");
            }
        }

        private async Task CheckUpdates(bool automatic)
        {
            if (checking || updating || active != null) return;
            checking = true;
            checkUpdates.Enabled = false;
            checkUpdates.Text = "检查中…";
            try
            {
                var release = await UpdateCheck.LatestAsync();
                if (IsDisposed || Disposing) return;
                string tag = release.Tag;
                bool newer = UpdateCheck.IsNewer(tag, UpdateCheck.CurrentTag);
                string message = "当前版本 " + UpdateCheck.CurrentTag + "，最新正式版 " + tag + "。";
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
            WindowMode selectedMode = (WindowMode)mode.SelectedIndex;
            bool rareFirst = category.SelectedIndex == 1;
            bool forceFront = selectedMode == WindowMode.Foreground;
            Cycle cycle = null;
            displayCycle = null;
            log.Write(String.Format("请求监测 " + UpdateCheck.CurrentTag + " 商品={0} 目标={1}{2:0.0}万 刷新={3}/{4}ms 空格={5}ms 成功后继续={6}",
                item, compare.SelectedIndex == 1 ? floor + " 至 " : "等于", amount.Value, refreshKey.Text, refreshInterval.Value, speed.Value, repeat.Checked));
            try
            {
                GameWindow window = GameWindow.Find();
                MonitorLoop loop = null;
                connection.Text = UpdateCheck.CurrentTag + "     " + window.Description;
                window.Mode = selectedMode;
                bool resume = forceFront && autoReturn.Checked;
                log.Write(mode.Text + " 静候=" + delay.Value + "秒 自适应=" + adaptive.Checked);
                if (resume) window.EnableIdleReturn((int)idleSeconds.Value);
                log.Write(resume ? "自动切回，空闲秒数=" + idleSeconds.Value : "自动切回已关闭");
                Func<bool> paused = () => loop.StopRequested || window.IdleRemaining() > 0;
                cycle = new Cycle(window.Tap, repeat.Checked, (int)speed.Value, amount.Value,
                    compare.SelectedIndex == 1, (int)refreshInterval.Value, refreshKey.Text[0],
                    () => window.SelectTimeOrder(paused, item), () => window.CancelAfterMiss(paused, item), window.TapWithSpace,
                    () => window.ClaimDaily(() => loop.StopRequested), (int)delay.Value, floor, adaptive.Checked);
                displayCycle = cycle;
                var session = new MarketSession(window, item, cycle, log.Write,
                    Path.Combine(logDirectory, UpdateCheck.CurrentTag));
                loop = new MonitorLoop(cycle, () => window.Ready, session.Inspect, log.Write,
                    report => {
                        Func<bool> interrupted = () => paused() || !window.Ready;
                        new MarketNavigation(item, rareFirst).Enter(window, interrupted, report);
                        session.VerifySort(interrupted, report);
                    }, window.IdleRemaining, resume ? (Action)window.RestoreAfterIdle : null);
                active = loop;
                duration.Restart();
                period.Text = DateTime.Now.ToString("HH:mm:ss") + "  开始";
                ShowTotals(cycle, null);
                SetRunning(true);
                UpdateBoard(session, cycle);
                state.Text = forceFront ? "正在切换到燕云" : "正在连接燕云";
                clock.Text = "--:--";
                stats.Text = mode.Text + "   ·   " + item + "   ·   正在核对交易页";
                if (forceFront)
                {
                    bool activated = await window.ActivateAsync(Handle, () => loop.StopRequested);
                    if (!loop.StopRequested)
                        log.Write(activated ? "已确认燕云窗口在前台" : "自动切换未完成，等待切回燕云");
                }
                await Task.Run(() => loop.Run((status, time, summary) =>
                {
                    if (!IsDisposed && IsHandleCreated)
                        BeginInvoke((Action)delegate
                        {
                            if (active != loop) return;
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
                    period.Text += "    " + DateTime.Now.ToString("HH:mm:ss") + "  结束";
                    if (active.EndReason != null) ShowTotals(cycle, active.EndReason);
                }
                active = null;
                SetRunning(false);
                if (closing) Close();
                else ShowPendingUpdate();
            }
        }
    }
}
