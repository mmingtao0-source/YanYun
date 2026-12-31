using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;

namespace YanYun
{
    // Read-only presentation state. Times use the monitor's monotonic clock.
    public sealed class OverlayView
    {
        private Cycle previous;
        private int successes, misses;
        private long resultUntil;
        public string Label, Value, Header, Detail;
        public bool Expand, Result;
        public int Count, Current;
        public Reading Rows;

        public void Update(Cycle cycle, Reading rows, string state, bool running, bool paused, long now)
        {
            if (cycle != previous)
            {
                previous = cycle;
                successes = misses = 0;
                resultUntil = 0;
            }
            if (cycle != null && (successes != cycle.Successes || misses != cycle.Misses))
            {
                successes = cycle.Successes;
                misses = cycle.Misses;
                resultUntil = now + 3000;
            }
            bool finished = cycle != null && cycle.Finished;
            bool buying = running && cycle != null && cycle.Buying;
            bool returning = running && cycle != null && cycle.Returning;
            bool triggered = !paused && (buying || returning || finished);
            bool live = running && cycle != null && !triggered && !paused && cycle.FirstRow != null;
            Rows = triggered ? cycle.TriggerRows : live ? rows : null;
            Count = triggered ? cycle.ListingCount : live ? cycle.PreviewCount(rows) : 0;
            Current = buying ? cycle.ListingNumber : 0;
            Result = finished || (running && !paused && now < resultUntil && cycle != null &&
                (cycle.LastResult == "抢购成功" || cycle.LastResult == "失之交臂"));
            Expand = false;
            Label = "燕云";
            Value = cycle == null ? "待机" : "停止";
            Header = state;
            Detail = "最近结果   " + (cycle == null ? "暂无" : cycle.LastResult);
            if (cycle == null) return;

            var time = TimeSpan.FromMilliseconds(cycle.RoundMilliseconds);
            string elapsed = String.Format("{0:00}:{1:00}", (long)time.TotalMinutes, time.Seconds);
            string round = "第 " + cycle.Rounds + " 轮    用时 " + elapsed + "." + time.Milliseconds / 100;
            if (paused)
            {
                Value = "暂停";
                Header = "已暂停";
                return;
            }
            if (Result)
            {
                bool success = cycle.LastResult == "抢购成功";
                Label = "结果";
                Value = success ? "成功" : "错过";
                Header = cycle.LastResult + (finished ? "    已停止" : buying ? "    继续连抢" : "    等待返回");
                Detail = round;
                Expand = true;
                return;
            }
            if (!running) return;
            long left = cycle.EstimatedDueMs - now;
            bool calibrated = cycle.EstimatedDueMs > 0 && left > 0 && left <= 60000;
            string seconds = "约" + ((left + 999) / 1000) + "秒";
            if (buying)
            {
                Expand = true;
                Label = cycle.Waiting ? "等结果" : cycle.SilenceLeft > 0 ? "静候" : "抢购";
                Value = elapsed;
                Header = "第 " + cycle.Rounds + " 轮  " + (Count > 1 ? "连抢 " + Current + "/" + Count : "单条抢购");
                if (calibrated && Current == 1) Header += "  " + seconds + "后";
                Detail = (Count == 1 && cycle.Price.HasValue ? cycle.Price.Value.ToString("0.#") + " 万    " : "") + cycle.Status;
            }
            else if (returning)
            {
                Label = "等待";
                Value = "返回";
                Header = cycle.Status;
            }
            else
            {
                Label = "公示";
                Value = live ? cycle.DisplayClock : "--:--";
                if (live)
                {
                    bool eligible = cycle.Eligible(cycle.Price);
                    bool soon = eligible && (cycle.Clock == "00:00" || (calibrated && left <= 10000));
                    Expand = soon;
                    Header = (cycle.Price.HasValue ? cycle.Price.Value.ToString("0.#") + " 万" : "价格待确认") +
                        "  " + (cycle.DisplayClock != cycle.Clock ? cycle.DisplayClock + " 复核中" :
                            calibrated ? seconds + "后上架" : "公示 " + cycle.Clock + " 时/分");
                    Detail = (Count > 1 ? "预计连抢 " + Count + " 条" : state) + "  最近 " + cycle.LastResult;
                }
            }
        }
    }

    // Only the ball receives mouse input. The separate details window stays click-through.
    internal sealed class StatusOverlay : Form
    {
        private sealed class Details : Form
        {
            internal Details()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = DoubleBuffered = true;
                BackColor = background;
            }

            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams p = base.CreateParams;
                    p.ExStyle |= 0x08000000 | 0x80 | 0x20; // NOACTIVATE, TOOLWINDOW, TRANSPARENT
                    return p;
                }
            }
        }

        private const int diameter = 90, cardWidth = 308;
        private static readonly Color background = Color.FromArgb(241, 241, 241);
        private static readonly Color muted = Color.FromArgb(64, 64, 64);
        private static readonly Color ink = Color.FromArgb(22, 22, 22);
        private readonly Details card = new Details();
        private readonly OverlayView view = new OverlayView();
        private readonly string positionFile;
        private readonly Action<string> report;
        private readonly Timer animation = new Timer { Interval = 15 };
        private readonly Stopwatch motion = new Stopwatch();
        private readonly Timer flow = new Timer();
        private int frame;
        private Point? custom;
        private Point anchor;
        private bool pressed, dragging, open, automatic, showRows;
        private float from, progress, pulse;
        private double opacity;
        private int revealStart, revealWidth;
        private string lastPaint;

        public StatusOverlay(string directory, Action<string> report)
        {
            positionFile = Path.Combine(directory, "overlay-position.txt");
            this.report = report;
            try
            {
                if (File.Exists(positionFile))
                {
                    string[] parts = File.ReadAllText(positionFile).Split(',');
                    int x, y;
                    if (parts.Length == 2 && Int32.TryParse(parts[0], out x) && Int32.TryParse(parts[1], out y))
                        custom = new Point(x, y);
                }
            }
            catch (Exception ex) { report("读取悬浮窗位置失败 " + ex.Message); }
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = DoubleBuffered = true;
            ClientSize = new Size(diameter, diameter);
            Cursor = Cursors.Hand;
            BackColor = background;
            using (var circle = new GraphicsPath())
            {
                circle.AddEllipse(ClientRectangle);
                Region = new Region(circle);
            }
            card.Paint += (s, e) => DrawCard(e.Graphics, view, showRows, pulse);
            animation.Tick += delegate { Animate(); };
            flow.Tick += delegate { frame = (frame + 1) % frameCount; Invalidate(); };
            VisibleChanged += delegate {
                if (Visible) return;
                animation.Stop();
                flow.Stop();
                motion.Reset();
                from = 0;
                card.Hide();
                open = automatic = pressed = dragging = false;
                progress = pulse = 0;
            };
            Disposed += delegate { animation.Dispose(); flow.Dispose(); card.Dispose(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x80;
                return p;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // MA_NOACTIVATE
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            anchor = e.Location;
            pressed = true;
            dragging = false;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!pressed || !Capture) return;
            int dx = e.X - anchor.X, dy = e.Y - anchor.Y;
            if (!dragging && Math.Abs(dx) < 5 && Math.Abs(dy) < 5) return;
            dragging = true;
            Place(new Point(Left + dx, Top + dy), false);
            PlaceCard();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!pressed || e.Button != MouseButtons.Left) return;
            pressed = false;
            if (dragging)
            {
                Place(Location, true);
                custom = Location;
                SavePosition();
                PlaceCard();
            }
            else Toggle(!open);
            dragging = false;
            Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) pressed = dragging = false;
        }

        private void Place(Point point, bool snap)
        {
            Rectangle area = Screen.FromPoint(new Point(point.X + Width / 2, point.Y + Height / 2)).WorkingArea;
            int x = Math.Max(area.Left, Math.Min(area.Right - Width, point.X));
            int y = Math.Max(area.Top, Math.Min(area.Bottom - Height, point.Y));
            if (snap)
            {
                if (x - area.Left < 16) x = area.Left;
                if (area.Right - x - Width < 16) x = area.Right - Width;
                if (y - area.Top < 16) y = area.Top;
                if (area.Bottom - y - Height < 16) y = area.Bottom - Height;
            }
            Location = new Point(x, y);
        }

        private void SavePosition()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(positionFile));
                File.WriteAllText(positionFile, custom.HasValue ? custom.Value.X + "," + custom.Value.Y : "default");
            }
            catch (Exception ex) { report("保存悬浮窗位置失败 " + ex.Message); }
        }

        public void ResetPosition()
        {
            custom = null;
            SavePosition();
        }

        private void Toggle(bool expand)
        {
            open = expand;
            from = progress;
            motion.Restart();
            animation.Start();
            Animate();
        }

        internal static float Ease(long ms)
        {
            float t = Math.Min(1, ms / 300f);
            return t * t * (3 - 2 * t);
        }

        internal static float Glow(long ms)
        {
            return Math.Max(0, 1 - ms / 480f);
        }

        private void Animate()
        {
            long ms = SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast
                ? motion.ElapsedMilliseconds : 500;
            progress = from + ((open ? 1 : 0) - from) * Ease(ms);
            pulse = open && view.Result ? Glow(ms) : 0;
            PlaceCard();
            if (ms >= 300 && pulse == 0) animation.Stop();
            card.Invalidate();
            Invalidate();
        }

        private void PlaceCard()
        {
            if (progress <= 0) { if (card.Visible) card.Hide(); return; }
            Rectangle area = Screen.FromControl(this).WorkingArea;
            const int gap = 8;
            int x = area.Right - Right >= cardWidth + gap ? Right + gap : Left - cardWidth - gap;
            int height = showRows ? 192 : diameter;
            int y = Math.Min(Top, area.Bottom - height);
            int width = Math.Max(1, (int)(cardWidth * progress));
            int start = x < Left ? cardWidth - width : 0;
            if (card.Height != height || start != revealStart || width != revealWidth)
            {
                card.ClientSize = new Size(cardWidth, height);
                using (var shape = Launcher.Rounded(card.ClientRectangle, 19))
                {
                    var visible = new Region(shape);
                    visible.Intersect(new Rectangle(start, 0, width, height));
                    card.Region = visible;
                }
                revealStart = start;
                revealWidth = width;
            }
            card.Location = new Point(Math.Max(area.Left, x), Math.Max(area.Top, y));
            // WinForms removes WS_EX_LAYERED at 1.0, which would break click-through.
            double alpha = Math.Max(0.01, Math.Min(0.999, opacity * progress));
            if (card.Opacity != alpha) card.Opacity = alpha;
            if (!card.Visible) card.Show();
        }

        public void UpdateStatus(Rectangle game, string state, Cycle cycle, Reading rows, MonitorLoop loop, int percent)
        {
            const int margin = 18;
            if (game.Width < Width + margin || game.Height < Height + margin)
            {
                if (Visible) Hide();
                return;
            }
            if (!pressed) Place(custom ?? new Point(game.Right - Width - margin, game.Top + margin), false);
            opacity = percent / 100.0;
            if (Opacity != opacity) Opacity = opacity;
            bool wasResult = view.Result;
            int oldCurrent = view.Current;
            var oldRows = view.Rows;
            view.Update(cycle, rows, state, loop != null, loop != null && loop.Paused, loop == null ? 0 : loop.ElapsedMs);
            showRows = view.Count > 1 && (!view.Result || view.Current > 0);
            if (!Visible) Show();
            int interval = view.Current > 0 ? 42 : 75;
            if (flow.Interval != interval) flow.Interval = interval;
            flow.Enabled = (loop == null || !loop.Paused) && !SystemInformation.HighContrast;
            if (automatic != view.Expand || wasResult != view.Result || (view.Current > 0 && oldCurrent == 0))
            {
                automatic = view.Expand;
                Toggle(automatic);
            }
            else PlaceCard();
            string key = view.Label + view.Value + view.Header + view.Detail + view.Current + view.Count;
            if (key == lastPaint && (!showRows || oldRows == view.Rows)) return;
            lastPaint = key;
            Invalidate();
            if (card.Visible) card.Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            DrawBall(e.Graphics, view, frame);
        }

        private static void TextLine(Graphics g, string text, Rectangle rect, int size, Color color,
            bool bold = false, StringAlignment align = StringAlignment.Near)
        {
            using (var font = new Font(text != null && text.Contains(":") && text.Length == 5 ? "Times New Roman" : "KaiTi", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(text, font, brush, rect, format);
        }

        // Animate only the ink under the glass. The time and hit target never move.
        private const int frameCount = 120;
        private static readonly Bitmap[] frames = new Bitmap[frameCount];
        private static readonly byte[] pigment = InkMap();
        private static readonly double[] wave = Waves();

        private static byte[] InkMap()
        {
            var map = new byte[256 * 256];
            using (var stream = typeof(StatusOverlay).Assembly.GetManifestResourceStream("Moon.png"))
            using (var art = new Bitmap(stream))
            using (var scaled = new Bitmap(art, 256, 256))
            {
                for (int y = 0; y < 256; y++)
                for (int x = 0; x < 256; x++)
                {
                    var pixel = scaled.GetPixel(x, y);
                    // Use neutral ink only, leaving the center and colored accents clear.
                    map[y * 256 + x] = (byte)(pixel.R - pixel.G > 20 ? 0 : Math.Max(0, 246 - pixel.R));
                }
            }
            return map;
        }

        private static double[] Waves()
        {
            var table = new double[1024];
            for (int i = 0; i < table.Length; i++) table[i] = Math.Sin(i * Math.PI / 512);
            return table;
        }

        private static double Sin(double radians)
        {
            return wave[(int)(radians * (512 / Math.PI)) & 1023];
        }

        // Two scales of swirling flow displace the ink and carry wisps into the white margin.
        // Each frame is generated once on demand. The full loop uses under 4 MB.
        private static Bitmap GlassMoon(int frame)
        {
            if (frames[frame] != null) return frames[frame];
            double t = frame * 2 * Math.PI / frameCount;
            var image = new Bitmap(diameter, diameter);
            var pixels = new int[diameter * diameter];
            for (int y = 0; y < diameter; y++)
            for (int x = 0; x < diameter; x++)
            {
                double dx = (2 * x + 1.0) / diameter - 1, dy = (2 * y + 1.0) / diameter - 1;
                double r = Math.Sqrt(dx * dx + dy * dy);
                if (r > 1) continue;
                double curl = 2.9 * (1 - r) + t;
                double u = dx * Sin(curl + Math.PI/2) - dy * Sin(curl);
                double v = dy * Sin(curl + Math.PI/2) + dx * Sin(curl);
                double a = Sin(5 * u + t + Sin(7 * v - t)) + .38 * Sin(14 * v + 4 * u + t);
                double b = Sin(6 * v - t + 2 * a) + .26 * Sin(16 * u + 3 * a);
                double edge = Math.Max(0, (r - .88) / .12);
                double bend = 1.055 + .12 * b + .065 * a - .18 * edge * edge;
                int sx = (int)(128 + 125 * (u * bend + .07 * a));
                int sy = (int)(128 + 125 * (v * bend + .05 * b));
                int density = sx < 0 || sx > 255 || sy < 0 || sy > 255 ? 0 : pigment[sy * 256 + sx];
                double wash = Math.Max(0, 1 - Math.Abs(r - .83 + .09 * a + .06 * b) * 6);
                double mask = Math.Max(0, Math.Min(1, (r - .57) * 5));
                int shade = 248 - (int)(Math.Min(238, density + wash * (75 + 32 * b)) * mask);
                pixels[y * diameter + x] = Color.FromArgb(shade, shade, shade).ToArgb();
            }
            var bits = image.LockBits(new Rectangle(0, 0, diameter, diameter),
                System.Drawing.Imaging.ImageLockMode.WriteOnly, image.PixelFormat);
            try { System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length); }
            finally { image.UnlockBits(bits); }
            using (var g = Graphics.FromImage(image))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(0, 0, diameter, diameter);
                    using (var lens = new PathGradientBrush(path))
                    {
                        lens.InterpolationColors = new ColorBlend {
                            Colors = new[] { Color.White, Color.FromArgb(177, 54, 54, 54),
                                Color.FromArgb(168, Color.White), Color.Transparent, Color.Transparent },
                            Positions = new[] { 0f, .035f, .072f, .16f, 1f } };
                        g.FillPath(lens, path);
                    }
                }
                using (var shine = new Pen(Color.FromArgb(228, Color.White), 1.65f))
                {
                    shine.StartCap = shine.EndCap = LineCap.Round;
                    g.DrawArc(shine, 2, 2, 86, 86, 184 + (float)Sin(t) * 20, 91);
                    g.DrawArc(shine, 4, 4, 82, 82, 27 + (float)Sin(t) * 20, 47);
                    g.DrawArc(shine, 7, 7, 76, 76, 210 + (float)Sin(t) * 24, 21);
                }
            }
            return frames[frame] = image;
        }

        internal static void DrawBall(Graphics g, OverlayView v, int frame)
        {
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.DrawImageUnscaled(GlassMoon(frame), 0, 0);
            TextLine(g, v.Label, new Rectangle(8, 21, 74, 21), 16, ink, true, StringAlignment.Center);
            TextLine(g, v.Value, new Rectangle(8, 38, 74, 29), v.Value.Contains(":") ? 21 : 20,
                ink, true, StringAlignment.Center);
        }

        internal static void DrawCard(Graphics g, OverlayView v, bool rows, float glow)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            int h = rows ? 192 : diameter;
            using (var body = Launcher.Rounded(new Rectangle(1, 1, cardWidth - 2, h - 2), 18))
            using (var fill = new LinearGradientBrush(new Rectangle(0, 0, cardWidth, h),
                Color.FromArgb(253, 253, 253), Color.FromArgb(225, 225, 225), 72f))
            using (var rim = new Pen(Color.White, 2))
            using (var edge = new Pen(Color.FromArgb(90, 120, 120, 120), 1))
            using (var inside = Launcher.Rounded(new Rectangle(3, 3, cardWidth - 6, h - 6), 16))
            {
                g.FillPath(fill, body);
                g.DrawPath(rim, body);
                g.DrawPath(edge, inside);
            }
            TextLine(g, v.Header, new Rectangle(18, 13, 246, 30), 16, ink, true);
            TextLine(g, v.Detail, new Rectangle(18, 42, 248, 27), 14, muted);
            int offset = (int)(glow * 4);
            var stamp = new Rectangle(265 - offset, 21 - offset, 21 + 2 * offset, 39 + 2 * offset);
            using (var seal = new SolidBrush(ink))
            using (var border = Launcher.Rounded(stamp, 3))
            using (var pen = new Pen(Color.White, .8f))
            {
                g.FillPath(seal, border);
                g.DrawRectangle(pen, stamp.X + 2, stamp.Y + 2, stamp.Width - 4, stamp.Height - 4);
            }
            string sealText = v.Result ? v.Value : "燕云";
            for (int i = 0; i < 2; i++)
                TextLine(g, sealText[i].ToString(), new Rectangle(263, 24 + 16 * i, 25, 17), 14, Color.White,
                    true, StringAlignment.Center);
            if (!rows) return;
            TextLine(g, v.Current > 0 ? "触发时公示" : "公示预览", new Rectangle(22, 74, 92, 20), 13, muted);
            TextLine(g, "价格 / 万", new Rectangle(110, 74, 80, 20), 13, muted, false, StringAlignment.Far);
            TextLine(g, "时 / 分", new Rectangle(196, 74, 80, 20), 13, muted, false, StringAlignment.Far);
            for (int i = 0; i < 3; i++)
            {
                int y = 97 + i * 26;
                bool current = i + 1 == v.Current;
                if (current)
                    using (var band = new SolidBrush(Color.FromArgb(215, 16, 16, 16)))
                    using (var rect = Launcher.Rounded(new Rectangle(15, y, cardWidth - 30, 26), 5))
                        g.FillPath(band, rect);
                var price = v.Rows == null || v.Rows.PublicPrices == null || v.Rows.PublicPrices.Length <= i
                    ? null : v.Rows.PublicPrices[i];
                string clock = v.Rows == null || v.Rows.PublicClocks == null || v.Rows.PublicClocks.Length <= i
                    ? null : v.Rows.PublicClocks[i];
                string held = v.Rows == null || v.Rows.HeldClocks == null ? null : v.Rows.HeldClocks[i];
                if (held != null) clock = held;
                Color color = current ? Color.White : i < v.Count ? ink : muted;
                string label = "0" + (i + 1) + (held != null ? "   复核" : current ? "   当前" : i >= v.Count ? "   未选" : "");
                TextLine(g, label, new Rectangle(22, y, 85, 25), 15, color, current);
                TextLine(g, price.HasValue ? price.Value.ToString("0.#") : "—", new Rectangle(105, y, 85, 25),
                    16, color, current, StringAlignment.Far);
                TextLine(g, String.IsNullOrEmpty(clock) ? "--:--" : clock, new Rectangle(196, y, 80, 25),
                    16, color, current, StringAlignment.Far);
            }
        }
    }
}
