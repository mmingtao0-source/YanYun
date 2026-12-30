using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace YanYun
{
    internal sealed class StatusOverlay : Form
    {
        private readonly Label status, row, elapsed, result;
        private readonly Panel indicator;

        // Keep only this narrow grip interactive. The entire readout stays click-through.
        private sealed class Grip : Form
        {
            internal Grip()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                ClientSize = new Size(25, 80);
                Cursor = Cursors.SizeAll;
                BackColor = Color.FromArgb(56, 61, 69);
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

            protected override void OnPaint(PaintEventArgs e)
            {
                for (int i = 0; i < 6; i++)
                    e.Graphics.FillEllipse(Brushes.WhiteSmoke, 8 + (i % 2) * 6, 31 + (i / 2) * 7, 3, 3);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // MA_NOACTIVATE
                base.WndProc(ref m);
            }
        }

        private readonly Grip grip = new Grip();
        private readonly string positionFile;
        private readonly Action<string> report;
        private Point? custom;
        private Point anchor;
        private bool dragging;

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
            grip.MouseDown += (s, e) => {
                if (e.Button != MouseButtons.Left) return;
                anchor = e.Location;
                dragging = true;
                grip.Capture = true;
            };
            grip.MouseMove += (s, e) => {
                if (!dragging || !grip.Capture) return;
                var point = Cursor.Position;
                custom = new Point(point.X - anchor.X + grip.Width, point.Y - anchor.Y);
                Place(custom.Value);
            };
            grip.MouseUp += (s, e) => {
                if (!dragging) return;
                dragging = false;
                grip.Capture = false;
                custom = Location;
                SavePosition();
            };
            grip.MouseCaptureChanged += delegate { if (!grip.Capture) dragging = false; };
            VisibleChanged += delegate { if (!Visible && !grip.IsDisposed) grip.Hide(); };
            Disposed += delegate { grip.Dispose(); };
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Opacity = 0.94;
            ClientSize = new Size(460, 80);
            BackColor = Color.FromArgb(26, 29, 35);
            indicator = new Panel { Bounds = new Rectangle(0, 0, 4, Height) };
            Controls.Add(indicator);
            var muted = Color.FromArgb(225, 230, 237);
            status = Caption(17, 7, 248, 18, Color.White);
            status.Font = new Font(status.Font, FontStyle.Bold);
            row = Caption(17, 41, 248, 16, muted);
            elapsed = Caption(281, 7, 172, 18, Color.FromArgb(218, 236, 255));
            result = Caption(281, 41, 172, 16, muted);
            Controls.Add(new Panel { Bounds = new Rectangle(267, 14, 1, 52),
                BackColor = Color.FromArgb(86, 91, 99) });
        }

        private void Place(Point point)
        {
            Rectangle area = Screen.FromPoint(point).WorkingArea;
            int x = Math.Max(area.Left + grip.Width, Math.Min(area.Right - Width, point.X));
            int y = Math.Max(area.Top, Math.Min(area.Bottom - Height, point.Y));
            Location = new Point(x, y);
            grip.Location = new Point(x - grip.Width, y);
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

        private Label Caption(int x, int y, int width, int size, Color color)
        {
            var label = new Label { Bounds = new Rectangle(x, y, width, 31),
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = color, AutoEllipsis = true,
                Font = new Font("Microsoft YaHei UI", size, FontStyle.Regular, GraphicsUnit.Pixel) };
            Controls.Add(label);
            return label;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                // Keep the layered window click-through, out of Alt+Tab and unable to take focus.
                const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
                p.ExStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return p;
            }
        }

        public void UpdateStatus(Rectangle game, string state, Cycle cycle, bool running)
        {
            const int margin = 18;
            if (game.Width < Width + margin || game.Height < Height + margin)
            {
                if (Visible) Hide();
                return;
            }
            if (!dragging) Place(custom ?? new Point(game.Right - Width - margin, game.Top + margin));
            indicator.BackColor = running ? Color.FromArgb(251, 222, 165) : Color.Gray;
            status.Text = state;
            string first = cycle == null ? null : cycle.FirstRow;
            bool triggerRow = cycle != null && (cycle.Buying || cycle.Finished);
            string source = triggerRow ? "触发时" : running ? "公示首行" : "停止时";
            row.Text = first == null ? "公示首行    —    --:--" : source + "    " + first;
            result.Text = "最近结果    " + (cycle == null ? "暂无" : cycle.LastResult);
            if (cycle == null || cycle.Rounds == 0) elapsed.Text = "本轮用时    --:--.-";
            else
            {
                TimeSpan t = TimeSpan.FromMilliseconds(cycle.RoundMilliseconds);
                elapsed.Text = String.Format("第 {0} 轮    {1:00}:{2:00}.{3}", cycle.Rounds,
                    (long)t.TotalMinutes, t.Seconds, t.Milliseconds / 100);
            }
            if (!Visible) Show();
            if (!grip.Visible) grip.Show();
        }
    }
}
