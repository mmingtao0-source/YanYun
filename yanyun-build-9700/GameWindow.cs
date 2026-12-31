using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace YanYun
{
    // A foreground session starts with its own input baseline. Never carry
    // activity from another window into the next public-page confirmation.
    public sealed class ActivityPause
    {
        private uint previous, first, last;
        private bool focused, tracking, paused;

        public void OwnInput(uint stamp) { previous = stamp; }

        public int Update(bool foreground, uint stamp, uint now, bool held, int idleMs)
        {
            if (!foreground || !focused)
            {
                focused = foreground;
                previous = stamp;
                tracking = paused = false;
                return 0;
            }
            if (stamp != previous || held)
            {
                previous = stamp;
                if (!tracking || unchecked(now - last) > 500) first = now;
                tracking = true;
                last = now;
                if (unchecked(now - first) >= 2000) paused = true;
            }
            if (!paused) return 0;
            uint elapsed = unchecked(now - last);
            if (elapsed < idleMs) return idleMs - (int)elapsed;
            tracking = paused = false;
            return 0;
        }
    }

    public enum WindowMode { Automatic, Background, Foreground }

    public sealed class GameWindow
    {
        private readonly IntPtr handle;
        private readonly int processId;
        private readonly ActivityPause activity = new ActivityPause();
        private int idleMs = 3000;
        private bool restoreEnabled;

        private GameWindow(Process game)
        {
            handle = game.MainWindowHandle;
            processId = game.Id;
        }

        public static GameWindow Find(bool optional = false)
        {
            GameWindow found = null;
            foreach (Process process in Process.GetProcessesByName("yysls"))
            using (process)
            {
                if (process.MainWindowTitle != "燕云十六声" || process.MainWindowHandle == IntPtr.Zero)
                    continue;
                if (found != null)
                {
                    if (optional) return null;
                    throw new InvalidOperationException("请只保留一个燕云游戏窗口。");
                }
                found = new GameWindow(process);
            }
            if (found == null && !optional) throw new InvalidOperationException("请先打开《燕云十六声》PC 客户端。");
            return found;
        }

        internal bool Exists
        {
            get
            {
                int owner;
                return GetWindowThreadProcessId(handle, out owner) != 0 && owner == processId;
            }
        }

        internal string Description
        {
            get
            {
                Rect rect;
                return "PID " + processId + (GetClientRect(handle, out rect)
                    ? "     " + rect.Right + " × " + rect.Bottom : "");
            }
        }

        internal WindowMode Mode { get; set; }

        public static bool UseBackground(WindowMode mode, bool focused)
        {
            return mode == WindowMode.Background || (mode == WindowMode.Automatic && !focused);
        }

        internal bool Background
        {
            get { return UseBackground(Mode, GetForegroundWindow() == handle); }
        }

        internal bool Ready
        {
            get
            {
                if (Mode == WindowMode.Foreground) return Foreground;
                if (!Exists || IsIconic(handle))
                    throw new InvalidOperationException("燕云已关闭或最小化，请恢复窗口再启动。");
                return true;
            }
        }

        internal Rectangle NavigationBounds()
        {
            if (Mode == WindowMode.Foreground) return VisibleBounds();
            Rect rect;
            Point origin = Point.Empty;
            if (!Ready || !GetClientRect(handle, out rect) || !ClientToScreen(handle, ref origin))
                return Rectangle.Empty;
            return new Rectangle(origin.X, origin.Y, rect.Right, rect.Bottom);
        }

        internal Rectangle VisibleBounds()
        {
            Rect rect;
            Point origin = Point.Empty;
            if (GetForegroundWindow() != handle || IsIconic(handle) || !GetClientRect(handle, out rect)
                || !ClientToScreen(handle, ref origin)) return Rectangle.Empty;
            return new Rectangle(origin.X, origin.Y, rect.Right, rect.Bottom);
        }

        public bool Foreground
        {
            get
            {
                if (!Exists)
                    throw new InvalidOperationException("游戏窗口已关闭，请重新开始监测。");
                return GetForegroundWindow() == handle && !IsIconic(handle);
            }
        }

        public async Task<bool> ActivateAsync(IntPtr launcher, Func<bool> stopped)
        {
            const int SW_RESTORE = 9;
            // Restoring a minimized game is asynchronous. Never take focus back from another app.
            for (int attempt = 0; attempt < 10 && !stopped(); attempt++)
            {
                if (Foreground) return true;
                IntPtr current = GetForegroundWindow();
                if (current != launcher && current != handle && current != IntPtr.Zero) return false;
                if (IsIconic(handle))
                {
                    if (attempt == 0) ShowWindowAsync(handle, SW_RESTORE);
                }
                else if (attempt % 3 == 0) SetForegroundWindow(handle);
                await Task.Delay(100);
            }
            return !stopped() && Foreground;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput { public uint Size, Time; }
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);

        private static uint LastInputTime()
        {
            var input = new LastInput { Size = (uint)Marshal.SizeOf(typeof(LastInput)) };
            if (!GetLastInputInfo(ref input)) throw new InvalidOperationException("无法检查键鼠空闲时间，已停止。");
            return input.Time;
        }

        internal void EnableIdleReturn(int seconds)
        {
            restoreEnabled = Mode == WindowMode.Foreground;
            idleMs = seconds * 1000;
            OwnInput(); // Ignore the click that started this run.
        }

        // GetLastInputInfo also changes on SendInput. Sample immediately after our own events.
        private void OwnInput()
        {
            activity.OwnInput(LastInputTime());
        }

        private static bool ButtonOrModifierDown()
        {
            return GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 ||
                GetAsyncKeyState(4) < 0 || GetAsyncKeyState(5) < 0 || GetAsyncKeyState(6) < 0 ||
                GetAsyncKeyState(16) < 0 || GetAsyncKeyState(17) < 0 || GetAsyncKeyState(18) < 0;
        }

        internal int IdleRemaining()
        {
            bool focused = Foreground;
            uint now = unchecked((uint)Environment.TickCount);
            if (!focused)
            {
                activity.Update(false, 0, now, false, idleMs);
                if (!restoreEnabled) return 0;
                // Only the opt-in foreground mode may bring the game back. This
                // guard prevents stealing focus while another app is being used.
                uint elapsed = unchecked((uint)Environment.TickCount - LastInputTime());
                if (elapsed < idleMs) return idleMs - (int)elapsed;
                return ButtonOrModifierDown() ? 250 : 0;
            }
            uint stamp = LastInputTime();
            return activity.Update(true, stamp, unchecked((uint)Environment.TickCount), ButtonOrModifierDown(), idleMs);
        }

        internal void RestoreAfterIdle()
        {
            if (!restoreEnabled || Background || IdleRemaining() > 0 || Foreground) return;
            if (IsIconic(handle)) ShowWindowAsync(handle, 9);
            SetForegroundWindow(handle);
        }

        private Size layoutClient;
        private Rectangle viewport;

        internal void SetLayout(Size client, Rectangle view)
        {
            layoutClient = client;
            viewport = view;
        }

        private Rectangle View(Size client)
        {
            if (viewport.IsEmpty) return new Rectangle(Point.Empty, client);
            if (layoutClient != client) throw new InvalidOperationException("游戏窗口尺寸已变化，请重新开始监测。");
            return viewport;
        }

        public Bitmap Capture()
        {
            return Capture(false);
        }

        internal Bitmap Capture(bool waitForLayout)
        {
            Bitmap frame = CaptureClient();
            if (viewport.IsEmpty || (layoutClient == frame.Size && viewport.Size == frame.Size)) return frame;
            using (frame)
            {
                if (waitForLayout && layoutClient != frame.Size) return null;
                return frame.Clone(View(frame.Size), frame.PixelFormat);
            }
        }

        internal Bitmap CaptureClient()
        {
            Rect rect;
            if (!GetClientRect(handle, out rect) || rect.Right < 640 || rect.Bottom < 360 || IsIconic(handle))
                throw new InvalidOperationException("无法读取游戏画面，请恢复游戏窗口。");

            var frame = new Bitmap(rect.Right, rect.Bottom, PixelFormat.Format32bppRgb);
            try
            {
                using (Graphics g = Graphics.FromImage(frame))
                {
                    IntPtr dc = g.GetHdc();
                    try
                    {
                        // PW_CLIENTONLY | PW_RENDERFULLCONTENT. No desktop or file capture.
                        if (!PrintWindow(handle, dc, 3))
                            throw new InvalidOperationException("游戏窗口截图失败，已停止。");
                    }
                    finally { g.ReleaseHdc(dc); }
                }
                return frame;
            }
            catch { frame.Dispose(); throw; }
        }

        // 64-bit Win32 INPUT with a KEYBDINPUT payload.
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct Input
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(8)] public ushort Key;
            [FieldOffset(10)] public ushort Scan;
            [FieldOffset(12)] public uint Flags;
            [FieldOffset(16)] public int WheelDelta;
            [FieldOffset(20)] public uint MouseFlags;
        }

        public void Tap(char key)
        {
            if ("QE \x1b".IndexOf(key) < 0 && Cycle.RefreshKeys.IndexOf(key) < 0)
                throw new ArgumentOutOfRangeException("key");
            SendKeys(key, false);
        }

        internal void TapWithSpace(char key)
        {
            if (Cycle.RefreshKeys.IndexOf(key) < 0) throw new ArgumentOutOfRangeException("key");
            SendKeys(key, true);
        }

        private static Input[] KeySequence(char key, bool withSpace)
        {
            var down = new Input { Type = 1, Key = key, Scan = (ushort)MapVirtualKey(key, 0) };
            var up = down;
            up.Flags = 2; // KEYEVENTF_KEYUP
            if (!withSpace) return new[] { down, up };
            var space = new Input { Type = 1, Key = ' ', Scan = (ushort)MapVirtualKey(' ', 0) };
            var spaceUp = space;
            spaceUp.Flags = 2;
            return new[] { down, space, spaceUp, up };
        }

        private void SendKeys(char key, bool withSpace)
        {
            Input[] sequence = KeySequence(key, withSpace);
            int size = Marshal.SizeOf(typeof(Input));
            // Pick one route for the entire sequence, including key-up on a focus change.
            bool focused = Foreground;
            if (UseBackground(Mode, focused))
            {
                // Post only to the original game window. Never fall back to global input.
                int sentKeys = 0;
                try
                {
                    foreach (Input input in sequence)
                    {
                        bool up = input.Flags == 2;
                        int bits = 1 | (input.Scan << 16);
                        Post(up ? 0x101u : 0x100u, input.Key, up ? bits | unchecked((int)0xC0000000) : bits);
                        sentKeys++;
                    }
                }
                catch
                {
                    if (Exists && sentKeys > 0)
                    {
                        if (withSpace && sentKeys == 2) Release(sequence[2]);
                        Release(sequence[sequence.Length - 1]);
                    }
                    throw;
                }
                return;
            }
            if (!focused) throw new InvalidOperationException("游戏已切出，停止按键。");
            uint sent = SendInput((uint)sequence.Length, sequence, size);
            if (sent != sequence.Length)
            {
                // Release only keys whose down event was accepted.
                if (withSpace && sent == 2) SendInput(1, new[] { sequence[2] }, size);
                if (sent > 0) SendInput(1, new[] { sequence[sequence.Length - 1] }, size);
                throw new InvalidOperationException("Windows 未能发送完整按键，已停止。");
            }
            OwnInput();
        }

        private void Release(Input key)
        {
            PostMessage(handle, 0x101, (IntPtr)key.Key, (IntPtr)(unchecked((int)0xC0000001) | (key.Scan << 16)));
        }

        private void Post(uint message, int key, int data)
        {
            if (!Ready || !PostMessage(handle, message, (IntPtr)key, (IntPtr)data))
                throw new InvalidOperationException("后台消息发送失败，已停键。请检查燕云窗口与权限。");
        }

        internal bool ClaimDaily(Func<bool> stopped)
        {
            if (stopped() || !Ready) return false;
            using (var frame = Capture())
                if (!new Reader().IsDailyClaim(frame)) return false;
            if (stopped() || !Ready) return false;
            Tap(' ');
            return true;
        }

        internal bool CancelPurchaseDialog(Func<bool> stopped, string item)
        {
            if (stopped() || !Ready) return false;
            // Recheck immediately before Escape so a vanished dialog cannot back out of the market.
            using (var frame = Capture())
                if (new Reader(item).SaleRow(frame, true).Overlay != MarketOverlay.PurchaseConfirm)
                    return false;
            if (stopped() || !Ready) return false;
            Tap('\x1b');
            return true;
        }

        public bool SelectTimeOrder(Func<bool> stopped, string item = Reader.DefaultItem)
        {
            return ChangeOrder(stopped, item, ListingOrder.Price);
        }

        internal bool ChangeOrder(Func<bool> stopped, string item, ListingOrder from)
        {
            Rectangle area = NavigationBounds();
            if (area.IsEmpty || !Ready || stopped()) return false;
            using (var frame = Capture())
            {
                var reader = new Reader(item);
                if (frame.Size != View(area.Size).Size || !reader.IsTarget(frame)) return false;
                var row = reader.PublicRow(frame, returning: true);
                if (row.Order != from) return false;
                if (from == ListingOrder.Time && (String.IsNullOrEmpty(row.Clock) ||
                    String.CompareOrdinal(row.Clock, "00:02") <= 0)) return false;
            }
            return Click(area, 748, 319, stopped);
        }

        internal bool Click(Rectangle area, int x, int y, Func<bool> stopped, Func<Bitmap, bool> verify = null)
        {
            return MouseInput(area, x, y, stopped, verify, 0);
        }

        internal bool ScrollMarket(Rectangle area, bool up, Func<bool> stopped, Func<Bitmap, bool> verify)
        {
            // Move inside the scrollable list. The item itself is located by OCR after scrolling.
            return MouseInput(area, 1350, 790, stopped, verify, up ? 120 : -120);
        }

        private bool MouseInput(Rectangle area, int x, int y, Func<bool> stopped, Func<Bitmap, bool> verify, int wheel)
        {
            Rectangle view = View(area.Size);
            var point = new Point(area.Left + view.X + x * view.Width / 2560,
                area.Top + view.Y + y * view.Height / 1440);
            if (Background)
            {
                if (stopped() || NavigationBounds() != area) return false;
                if (verify != null)
                    using (var frame = Capture())
                        if (frame.Size != view.Size || !verify(frame)) return false;
                if (stopped() || NavigationBounds() != area) return false;
                // Wheel messages use screen coordinates. Button messages use client coordinates.
                if (wheel != 0) Post(0x20A, wheel << 16, (point.X & 65535) | (point.Y << 16));
                else
                {
                    int at = (point.X - area.Left) | ((point.Y - area.Top) << 16);
                    Post(0x200, 0, at);
                    Post(0x201, 1, at);
                    Post(0x202, 0, at);
                }
                return true;
            }
            Point previous, current;
            if (stopped() || !Foreground || VisibleBounds() != area || WindowFromPoint(point) != handle ||
                !GetCursorPos(out previous) || GetAsyncKeyState(1) < 0 || !SetCursorPos(point.X, point.Y)) return false;
            OwnInput();
            try
            {
                System.Threading.Thread.Sleep(50);
                if (verify != null)
                {
                    using (var frame = Capture())
                        if (frame.Size != view.Size || !verify(frame)) return false;
                }
                if (stopped() || !Foreground || VisibleBounds() != area || WindowFromPoint(point) != handle ||
                    !GetCursorPos(out current) || current != point || GetAsyncKeyState(1) < 0) return false;
                int size = Marshal.SizeOf(typeof(Input));
                if (wheel != 0)
                {
                    if (ButtonOrModifierDown()) return false;
                    var scroll = new Input { MouseFlags = 0x0800, WheelDelta = wheel };
                    if (SendInput(1, new[] { scroll }, size) != 1)
                        throw new InvalidOperationException("未能滚动商品列表，已停止。");
                    OwnInput();
                    return true;
                }
                var up = new Input { MouseFlags = 4 };
                uint sent = SendInput(2, new[] { new Input { MouseFlags = 2 }, up }, size);
                if (sent == 1) SendInput(1, new[] { up }, size);
                if (sent != 2) throw new InvalidOperationException("点击未完成，已停止。");
                OwnInput();
                return true;
            }
            finally
            {
                if (GetCursorPos(out current) && current == point && GetForegroundWindow() == handle &&
                    SetCursorPos(previous.X, previous.Y)) OwnInput();
            }
        }

        [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
        private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr key, IntPtr data);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
        [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    }

    public sealed class Reader
    {
        public const string DefaultItem = "岁华·碧海流辉";
        public readonly string Item;
        private readonly OcrEngine engine = OcrEngine.TryCreateFromLanguage(new Language("zh-Hans-CN"));
        internal bool OcrReady { get { return engine != null; } }

        public Reader(string item = DefaultItem)
        {
            if (String.IsNullOrWhiteSpace(item)) throw new ArgumentException("请选择或输入商品全名。");
            Item = ResolveItem(item);
        }

        public static string ResolveItem(string item)
        {
            string name = NormalizeName(item);
            return name == "八音" ? "八音窍" : name;
        }

        private static string NormalizeName(string name)
        {
            return Regex.Replace(name.Normalize(NormalizationForm.FormKC), @"\s+", "")
                .Replace('.', '·').Replace('。', '·').Replace('•', '·');
        }

        public bool IsTarget(Bitmap frame)
        {
            // Keep the entire title width even for short names, so a prefix cannot match.
            string title = Region(frame, 1940, 210, 390, 90, 1);
            if (NormalizeName(title) == Item) return true;
            title = Region(frame, 1910, 220, 415, 91, 2).TrimStart('丨', '|');
            if (NormalizeName(title) == Item) return true;
            return frame.Height != 1440 &&
                NormalizeName(Region(frame, 1910, 210, 420, 96, 1).TrimStart('丨', '|')) == Item;
        }

        private OcrResult Recognize(Bitmap image)
        {
            if (engine == null) throw new InvalidOperationException("未找到 Windows 简体中文 OCR。");
            int width = image.Width, height = image.Height;
            var bits = image.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            byte[] pixels;
            try
            {
                pixels = new byte[bits.Stride * height];
                Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length);
            }
            finally { image.UnlockBits(bits); }

            using (var writer = new DataWriter())
            {
                writer.WriteBytes(pixels);
                using (var buffer = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),
                    BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore))
                {
                    var job = engine.RecognizeAsync(buffer);
                    var done = new TaskCompletionSource<bool>();
                    job.Completed = delegate { done.TrySetResult(true); };
                    if (!done.Task.Wait(3000)) { job.Cancel(); throw new TimeoutException("文字识别超时。"); }
                    return job.GetResults();
                }
            }
        }

        private string Text(Bitmap image)
        {
            return Regex.Replace(Recognize(image).Text.Normalize(NormalizationForm.FormKC), @"\s+", "");
        }

        // Coordinates from the 2560 x 1440 PC layout, scaled to the client area.
        internal string Region(Bitmap image, int x, int y, int w, int h, int zoom)
        {
            using (var crop = new Bitmap(w * zoom, h * zoom, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(crop))
                    g.DrawImage(image, new Rectangle(0, 0, crop.Width, crop.Height),
                        x * image.Width / 2560, y * image.Height / 1440,
                        w * image.Width / 2560, h * image.Height / 1440, GraphicsUnit.Pixel);
                return Text(crop);
            }
        }

        // Keep the entire grid in the OCR image. Small crops lose strokes in 八音窍.
        internal Point FindMarketLabel(Bitmap frame, out Point favorites)
        {
            favorites = Point.Empty;
            const int left = 365, top = 300;
            using (var grid = new Bitmap(2030, 960, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(grid))
                    g.DrawImage(frame, new Rectangle(0, 0, grid.Width, grid.Height),
                        left * frame.Width / 2560, top * frame.Height / 1440,
                        grid.Width * frame.Width / 2560, grid.Height * frame.Height / 1440, GraphicsUnit.Pixel);
                var result = Recognize(grid);
                // Windows OCR returns word boxes on the deskewed image. Rotate back about its centre.
                double angle = (result.TextAngle ?? 0) * Math.PI / 180;
                double cos = Math.Cos(angle), sin = Math.Sin(angle);
                foreach (var line in result.Lines)
                {
                    string name = NormalizeName(line.Text);
                    if (line.Words.Count == 0) continue;
                    var first = line.Words[0].BoundingRect;
                    var last = line.Words[line.Words.Count - 1].BoundingRect;
                    double dx = (first.X + last.Right - grid.Width) / 2;
                    double dy = (first.Y + last.Bottom - grid.Height) / 2;
                    int x = left + grid.Width / 2 + (int)Math.Round(dx * cos - dy * sin);
                    int y = top + grid.Height / 2 + (int)Math.Round(dx * sin + dy * cos);
                    int start = x - (int)((last.Right - first.X) / 2);
                    if (y < top + 24 || y > top + grid.Height - 32 || x < left || x >= left + grid.Width) continue;
                    if (name.StartsWith("我的关注") && start < left + 80)
                        favorites = new Point(start + 176, y);
                    if (first.Height > 48 || last.Height > 48) continue;
                    // Background effects can obscure one stroke. Re-read a plausible line in isolation,
                    // but still require the complete name before returning a click position.
                    if (name != Item && Item.Length >= 4 && name.Length == Item.Length &&
                        name.EndsWith(Item.Substring(Item.Length - 3), StringComparison.Ordinal))
                        name = NormalizeName(Region(frame, start - 20, y - 35, 380, 70, 1));
                    if (name == Item)
                        return new Point(x, y);
                }
                return Point.Empty;
            }
        }

        // The artwork can hide a whole line from full-grid OCR. Locate the bright
        // bottom edge shared by the three cards, even partway through a scroll.
        internal Point FindRareTitle(Bitmap frame)
        {
            for (int edge = 1250; edge >= 365; edge--)
            {
                int bright = 0;
                for (int x = 410; x < 2360; x += 55)
                {
                    int px = x * frame.Width / 2560;
                    int green = frame.GetPixel(px, edge * frame.Height / 1440).G;
                    if (green >= 100 && green - frame.GetPixel(px, (edge + 4) * frame.Height / 1440).G > 50)
                        bright++;
                }
                if (bright < 18) continue;
                for (int column = 0; column < 3; column++)
                {
                    int left = 364 + column * 678;
                    string title = Region(frame, left, edge - 55, 400, 58, 1);
                    if (NormalizeName(title) == Item)
                        return new Point(left + 125, edge - 24);
                }
                edge -= 120;
            }
            return Point.Empty;
        }

        private static string ParseClock(string text)
        {
            // A thin 7 may lose its top bar. Only repair the hour, never the trigger minute.
            if (Regex.IsMatch(text, @"^0/[:.,][0-5]\d$")) return "07:" + text.Substring(3);
            // Windows OCR sometimes turns the small colon into a dot or drops it.
            Match m = Regex.Match(text, @"(?<!\d)([0-2][0-9])[:.,]?([0-5][0-9])(?!\d)");
            return m.Success ? m.Groups[1].Value + ":" + m.Groups[2].Value : "";
        }

        // A zero has strokes on both sides and a hollow centre. A slanted 1
        // only has one stroke. Check the three zero positions before trusting OCR.
        private static bool ZeroAt(Bitmap digits, int centre)
        {
            int hollowRows = 0;
            for (int y = 22; y <= 29; y++)
            {
                int left = 0, right = 0;
                for (int x = centre - 8; x <= centre + 8; x++)
                {
                    if (digits.GetPixel(x, y).R == 0) continue;
                    if (x <= centre - 3) left++;
                    if (x >= centre + 3) right++;
                }
                if (left > 0 && right > 0 && digits.GetPixel(centre, y).R == 0) hollowRows++;
            }
            return hollowRows >= 6;
        }

        // Row centres are at 428, 561 and 694 in the reference client.
        private const int RowPitch = 133;

        private string Clock(Bitmap frame, int row = 0)
        {
            string value = ReadClock(frame, row);
            if (row == 0 && value.Length == 0)
            {
                // Gold effects can overwhelm the bright first-row mask. Reuse the lower rows'
                // neutral-grey pass for display only, never to bypass the trigger digit checks.
                string retry = ReadClock(frame, row, true);
                if (retry.Length == 0 && frame.Height == 1440)
                    retry = ReadClock(frame, row, true, true);
                if (retry != "00:00" && retry != "00:01" && retry != "00:02") value = retry;
            }
            if (value.Length == 0)
                value = RecoverClock(frame, row);
            // Fractional window scaling can cut through a digit in the normal
            // mask. Require agreement on the wider crop, never arm a trigger here.
            if (value.Length == 0 && row == 0 && frame.Height != 1440)
            {
                string wide = ParseClock(Region(frame, 687, 400, 102, 52, 2));
                if (String.CompareOrdinal(wide, "00:02") > 0 &&
                    wide == ParseClock(Region(frame, 691, 402, 92, 51, 1))) value = wide;
            }
            if ((value.StartsWith("07:") || value.StartsWith("00:")) && HasOneStem(frame, row, 0))
                return "01" + value.Substring(2);
            if (value == "00:07" && HasOneStem(frame, row, 43) && HasClockZeros(frame, row))
                return "00:01";
            // Invalid 7x seconds can be a second slanted 1 (e.g. 07:76 for 01:16).
            // Only recover non-trigger times when both stems are present.
            if (value.Length == 0 && row == 0 && HasOneStem(frame, row, 0) && HasOneStem(frame, row, 25))
            {
                string retry = Region(frame, 692, 402, 90, 48, 2);
                if (Regex.IsMatch(retry, "^0[17][:.,]7[0-9]$")) return "01:1" + retry[4];
            }
            return value;
        }

        // Read native pixels before resampling. Interpolation mixes the grey
        // strokes with the moving background, especially on windowed clients.
        private string RecoverClock(Bitmap frame, int row)
        {
            int lit = 0;
            using (var mask = new Bitmap(100, 48, PixelFormat.Format32bppRgb))
            {
                for (int y = 11; y <= 39; y++)
                    for (int x = 0; x < 87; x++)
                    {
                        int px = (int)Math.Round((692 + x) * frame.Width / 2560.0);
                        int py = (int)Math.Round((402 + row * RowPitch + y) * frame.Height / 1440.0);
                        Color p = frame.GetPixel(px, py);
                        if (p.R != p.G || p.R != p.B || Math.Abs(p.R - 178) > 1) continue;
                        mask.SetPixel(x, y, Color.White);
                        lit++;
                    }
                if (lit < 80) return "";
                string raw = Text(mask), twice;
                using (var enlarged = new Bitmap(mask, 200, 96)) twice = Text(enlarged);
                string a = ParseClock(raw), b = ParseClock(twice);
                if (a.Length == 0 || a != b)
                {
                    string third;
                    using (var enlarged = new Bitmap(mask, 300, 144)) third = Text(enlarged);
                    string c = ParseClock(third);
                    a = c == a || c == b ? c : "";
                    if (a.Length == 0) a = RecoverEveningHour(raw, twice, third);
                }
                // This fallback must never create a trigger or a near-deadline group.
                return String.CompareOrdinal(a, "00:09") > 0 ? a : "";
            }
        }

        // Windows OCR can read 18:25 as 1&25 and 78:25 at different scales.
        // Require evidence for both digits and matching minutes across the crops.
        public static string RecoverEveningHour(params string[] samples)
        {
            string minutes = null;
            bool one = false, eight = false;
            int matches = 0;
            foreach (string sample in samples)
            {
                Match m = Regex.Match(sample, @"^[17][8&][:.,]?([0-5][0-9])$");
                if (!m.Success) continue;
                if (minutes != null && minutes != m.Groups[1].Value) return "";
                minutes = m.Groups[1].Value;
                one |= sample[0] == '1';
                eight |= sample[1] == '8';
                matches++;
            }
            return matches >= 2 && one && eight ? "18:" + minutes : "";
        }

        private static bool HasOneStem(Bitmap frame, int row, int offset)
        {
            // Sample native pixels. A slanted 1 has a short cap and nearly
            // vertical stem. A 7 has a long bar and travels farther to the left.
            int cap = 0, stem = 0, minRight = 16, maxRight = -1;
            for (int y = 417; y <= 436; y++)
            {
                int left = 16, right = -1;
                for (int x = 0; x < 16; x++)
                {
                    if (!ClockInk(frame, 719 + offset + x, y + row * RowPitch)) continue;
                    if (left == 16) left = x;
                    right = x;
                }
                int width = right - left + 1;
                if (y <= 424) cap = Math.Max(cap, width);
                else if (width >= 1 && width <= 4)
                {
                    stem++;
                    minRight = Math.Min(minRight, right);
                    maxRight = Math.Max(maxRight, right);
                }
            }
            // A 7 drifting off the left edge can look like a clipped upright stroke.
            return cap >= 4 && cap <= 8 && stem >= 11 && minRight >= 3 && maxRight <= 13 &&
                maxRight - minRight <= 4;
        }

        private static bool ClockInk(Bitmap frame, int x, int y)
        {
            var p = frame.GetPixel((2 * x + 1) * frame.Width / 5120, (2 * y + 1) * frame.Height / 2880);
            return p.R >= 110 && p.R <= 215 && Math.Abs(p.R - p.B) <= 24 && Math.Abs(p.G - p.B) <= 24;
        }

        private static bool HasClockZeros(Bitmap frame, int row)
        {
            // Require all three hollow zeros at the same horizontal alignment.
            using (var mask = new Bitmap(100, 48))
            {
                for (int y = 22; y <= 29; y++)
                    for (int x = 5; x <= 70; x++)
                        if (ClockInk(frame, 692 + x, 402 + row * RowPitch + y))
                            mask.SetPixel(x, y, Color.White);
                for (int dx = -2; dx <= 2; dx++)
                    if (ZeroAt(mask, 17 + dx) && ZeroAt(mask, 34 + dx) && ZeroAt(mask, 60 + dx)) return true;
                return false;
            }
        }

        private string ReadClock(Bitmap frame, int row, bool neutralOnly = false, bool widerGrey = false)
        {
            int offset = row * RowPitch;
            bool firstPass = row == 0 && !neutralOnly;
            string raw = firstPass ? ParseClock(Region(frame, 680, 398, 104, 60, 1)) : "";
            if (raw.Length > 0 && !raw.StartsWith("00:0")) return raw;

            // Keep only the pale digits. Animated gold effects overlap the right edge.
            using (var digits = new Bitmap(100, 48, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(digits))
                    g.DrawImage(frame, new Rectangle(0, 0, 100, 48), 692 * frame.Width / 2560,
                        (402 + offset) * frame.Height / 1440, 100 * frame.Width / 2560, 48 * frame.Height / 1440,
                        GraphicsUnit.Pixel);
                int widestTop = 0, widestBase = 0, thinRows = 0, neutral = 0;
                for (int y = 0; y < digits.Height; y++)
                {
                    int width = 0;
                    for (int x = 0; x < digits.Width; x++)
                    {
                        Color p = digits.GetPixel(x, y);
                        // The game draws solid strokes in neutral grey, even on top of the moving gold effect.
                        bool core = Math.Abs(p.R - 178) <= 4 && Math.Abs(p.R - p.B) <= 2 &&
                            Math.Abs(p.G - p.B) <= 2;
                        if (neutralOnly && !widerGrey && frame.Height == 1440)
                            core = Math.Abs(p.R - 178) <= 1 && Math.Abs(p.R - p.B) <= 1 && Math.Abs(p.G - p.B) <= 1;
                        if (core) neutral++;
                        bool lit = x < 87 && y >= 11 && y <= 39 && (firstPass
                            ? p.R > 145 && p.G > 145 && p.B > 145 && Math.Abs(p.R - p.B) < 20
                            : core || (frame.Height != 1440 && p.R >= 145 && p.R <= 180 &&
                                Math.Abs(p.R - p.B) <= 5 && Math.Abs(p.G - p.B) <= 5));
                        digits.SetPixel(x, y, lit ? Color.White : Color.Black);
                        if (lit && x >= 69) width++;
                    }
                    if (y >= 15 && y <= 20) widestTop = Math.Max(widestTop, width);
                    if (y >= 32 && y <= 36) widestBase = Math.Max(widestBase, width);
                    if (y >= 22 && y <= 31 && width >= 1 && width <= 4) thinRows++;
                }
                if (!firstPass)
                {
                    if (neutral >= 80 || frame.Height != 1440)
                    {
                        string value = ParseClock(Text(digits));
                        if (neutralOnly)
                        {
                            // A single scale can confuse the last digit with a moving highlight.
                            string doubled;
                            using (var enlarged = new Bitmap(digits, 200, 96))
                                doubled = ParseClock(Text(enlarged));
                            if (value.Length > 0 && value == doubled) return value;
                            using (var enlarged = new Bitmap(digits, 300, 144))
                            {
                                string third = ParseClock(Text(enlarged));
                                return third == value || third == doubled ? third : "";
                            }
                        }
                        if (value.Length > 0) return value;
                        using (var twice = new Bitmap(digits, 200, 96))
                            value = ParseClock(Text(twice));
                        if (value.Length > 0) return value;
                        using (var triple = new Bitmap(digits, 300, 144))
                            value = ParseClock(Text(triple));
                        if (value.Length > 0) return value;
                        // A second luminance range can separate the slanted 1 from a gold highlight.
                        using (var g = Graphics.FromImage(digits))
                            g.DrawImage(frame, new Rectangle(0, 0, 100, 48), 692 * frame.Width / 2560,
                                (402 + offset) * frame.Height / 1440, 100 * frame.Width / 2560,
                                48 * frame.Height / 1440, GraphicsUnit.Pixel);
                        for (int y = 0; y < digits.Height; y++)
                            for (int x = 0; x < digits.Width; x++)
                            {
                                Color p = digits.GetPixel(x, y);
                                bool lit = x < 87 && y >= 13 && y <= 38 && Math.Abs(p.R - 178) <= 9 &&
                                    Math.Abs(p.R - p.B) <= 2 && Math.Abs(p.G - p.B) <= 2;
                                digits.SetPixel(x, y, lit ? Color.White : Color.Black);
                            }
                        value = ParseClock(Text(digits));
                        if (value.Length > 0) return value;
                        using (var twice = new Bitmap(digits, 200, 96))
                            value = ParseClock(Text(twice));
                        if (value.Length > 0) return value;
                    }
                    if (neutralOnly) return "";
                    string scaled = ParseClock(Region(frame, 680, 398 + offset, 104, 60, 2));
                    if (scaled.Length == 0) scaled = ParseClock(Region(frame, 680, 398 + offset, 104, 60, 1));
                    if (scaled.Length == 0 && frame.Height != 1440)
                        scaled = ParseClock(Region(frame, 684, 405 + offset, 104, 47, 1));
                    return scaled;
                }
                string clean = ParseClock(Text(digits));
                using (var large = new Bitmap(digits, 300, 144))
                {
                    string zoom = ParseClock(Text(large));
                    bool one = raw == "00:01" || clean == "00:01" || zoom == "00:01";
                    bool two = raw == "00:02" || clean == "00:02" || zoom == "00:02";
                    bool zero = raw == "00:00" || clean == "00:00" || zoom == "00:00";
                    // At 1080p enlargement can make the slanted 1 look like 7.
                    // Require two unzoomed crops and all the normal shape checks.
                    bool thinOne = widestTop > 0 && widestTop < 10 && widestBase <= 5 && thinRows >= 8;
                    if (frame.Height < 1440 && thinOne && (raw == "" || raw == "00:07") &&
                        (clean == "" || clean == "00:07") && (zoom == "" || zoom == "00:07"))
                        one = ParseClock(Region(frame, 692, 402, 90, 48, 1)) == "00:01" &&
                            ParseClock(Region(frame, 687, 400, 102, 52, 1)) == "00:01";
                    if (one || two || zero)
                    {
                        if (!ZeroAt(digits, 17) || !ZeroAt(digits, 34) || !ZeroAt(digits, 60))
                            return one && !two && !zero && HasOneStem(frame, row, 43) && HasClockZeros(frame, row)
                                ? "00:01" : "";
                        if (zero && (ZeroAt(digits, 76) || ZeroAt(digits, 77))) return "00:00";
                        // The 2 has a long flat base. The 1 has a thin stem and no top bar like a 7.
                        if (two && widestBase >= 9) return "00:02";
                        if (one && thinOne)
                            return "00:01";
                        return "";
                    }
                    if (raw.Length > 0) return raw;
                    if (clean.Length > 0) return clean;
                    if (zoom.Length > 0) return zoom;
                    // The tighter crop can recover ordinary times obscured by gold effects.
                    // Never let this fallback bypass the trigger digit checks above.
                    string fallback = ParseClock(Region(frame, 692, 402, 90, 48, 2));
                    if (fallback.Length == 0 && frame.Height != 1440)
                        fallback = ParseClock(Region(frame, 686, 402, 102, 48, 3));
                    return fallback == "00:00" || fallback == "00:01" || fallback == "00:02" ? "" : fallback;
                }
            }
        }

        public static decimal? ParsePrice(string text)
        {
            var match = Regex.Match(text, @"^([0-9]{1,5}[.,][0-9])(万|亿)$");
            if (!match.Success) return null;
            decimal price = Decimal.Parse(match.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            if (price <= 0) return null;
            return match.Groups[2].Value == "亿" ? price * 10000 : price;
        }

        // Both OCR scales can report 7,0亿 for the same italic 1. Isolate the
        // first glyph at the blank column before the decimal, not the currency icon.
        private static int LeadingDigit(Bitmap frame, int offset, int brightness = 135)
        {
            int[] widths = new int[48], right = new int[48];
            int left = -1, top = widths.Length, bottom = -1;
            for (int x = 220; x < 272; x++)
            {
                bool ink = false;
                for (int y = 0; y < widths.Length; y++)
                {
                    Color p = frame.GetPixel(x * frame.Width / 2560, (354 + offset + y) * frame.Height / 1440);
                    if (p.R < brightness || Math.Abs(p.R - p.B) > 24 || Math.Abs(p.G - p.B) > 24) continue;
                    if (left < 0) left = x;
                    ink = true;
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                    widths[y]++;
                    right[y] = x;
                }
                if (left >= 0 && !ink) break;
            }
            int height = bottom - top + 1;
            if (height < 16 || height > 26 || top == 0 || bottom == widths.Length - 1) return 0;
            int cap = 0, stem = 0, peak = 0;
            for (int y = top; y <= bottom; y++)
            {
                if (y < top + 6)
                {
                    cap = Math.Max(cap, widths[y]);
                    peak = Math.Max(peak, right[y]);
                }
                else if (widths[y] >= 1 && widths[y] <= 4) stem++;
            }
            int slope = peak - right[bottom - 2];
            if (cap >= 4 && cap <= 8 && peak - left <= 8 && stem >= height - 8 &&
                slope >= 1 && slope <= 5) return 1;
            if (cap >= 9 && slope >= 6) return 7;
            return 0;
        }

        private decimal? RowPrice(Bitmap frame, int row)
        {
            bool conflict;
            return RowPrice(frame, row, out conflict, true);
        }

        private decimal? RowPrice(Bitmap frame, int row, out bool conflict, bool publicRow = false)
        {
            int offset = row * RowPitch;
            bool scaled = frame.Width != 2560 || frame.Height != 1440;
            // Avoid magnifying the decimal point into a box on scaled public lists.
            // Both crops still have to agree. Keep the sale confirmation path intact.
            string first = scaled && publicRow ? Region(frame, 219, 347 + offset, 199, 63, 1) :
                Region(frame, 225, 346 + offset, 190, 64, scaled ? 2 : 3);
            string second = scaled ? Region(frame, 229, 352 + offset, 156, 52, 1) :
                Region(frame, 220, 345 + offset, 200, 68, 1);
            // Retry unreadable crops only. A short crop is safe only when we
            // already saw the unit 亿, never for a long amount ending in 万.
            if (first.Length > 0 || second.Length > 0)
            {
                bool shortAmount = first.EndsWith("亿") || second.EndsWith("亿");
                if (scaled && publicRow && !ParsePrice(first).HasValue)
                    first = Region(frame, 226, 350 + offset, 175, 56, 2);
                if (!ParsePrice(first).HasValue)
                    first = scaled ? Region(frame, 229, 352 + offset, 156, 52, 2) :
                        Region(frame, 225, 346 + offset, 190, 64, 2);
                if (!ParsePrice(second).HasValue)
                    second = Region(frame, 230, 350 + offset, 153, 53, 1);
                if (shortAmount || first.EndsWith("亿") || second.EndsWith("亿"))
                {
                    if (scaled && publicRow && !ParsePrice(first).HasValue)
                        first = Region(frame, 231, 353 + offset, 105, 51, 3);
                    if (publicRow && !ParsePrice(second).HasValue)
                        second = scaled ? Region(frame, 235, 350 + offset, 112, 60, 2) :
                            Region(frame, 226, 350 + offset, 175, 56, 2);
                    if (!ParsePrice(first).HasValue)
                        first = scaled ? Region(frame, 234, 350 + offset, 100, 60, 2) :
                            Region(frame, 231, 353 + offset, 105, 51, 3);
                    if (!ParsePrice(second).HasValue && scaled)
                        second = Region(frame, 232, 351 + offset, 115, 52, 1);
                    if (!ParsePrice(second).HasValue)
                        second = Region(frame, 232, 355 + offset, 102, 47, 1);
                }
            }
            if (Regex.IsMatch(first, @"^[17][.,]\d亿$") && Regex.IsMatch(second, @"^[17][.,]\d亿$") &&
                first[2] == second[2])
            {
                int digit = LeadingDigit(frame, offset);
                // At 900p the thin cap can be antialiased below the normal cutoff.
                // Retry the same shape test only when both full values agree on 1.
                if (digit == 0 && publicRow && frame.Height <= 1080 && first[0] == '1' && second[0] == '1')
                    digit = LeadingDigit(frame, offset, 100);
                conflict = digit == 0 || (digit == 7 && (first[0] != '7' || second[0] != '7'));
                return conflict ? null : ParsePrice(digit + first.Substring(1));
            }
            decimal? price = ParsePrice(first), check = ParsePrice(second);
            conflict = price != check;
            return conflict ? null : price;
        }

        internal static bool IsPublicCaption(string text)
        {
            return text.Contains("公示结束") || (text.Contains("公示") && text.Contains("可以进行购买"));
        }

        internal string ListCaption(Bitmap frame)
        {
            string text = Region(frame, 150, 280, 430, 65, 2);
            if (IsPublicCaption(text) || text.Contains("优先选取最低价") || text.Contains("选取最低价库存"))
                return text;
            text = Region(frame, 145, 280, 445, 70, 1);
            if (frame.Height != 1440 && !IsPublicCaption(text) &&
                !text.Contains("优先选取最低价") && !text.Contains("选取最低价库存"))
                return Region(frame, 150, 280, 430, 65, 3);
            return text;
        }

        public Reading PublicRow(Bitmap frame, bool returning = false)
        {
            // A result can still cover the tabs when the next frame arrives.
            if (returning)
            {
                var layer = ReadOverlay(frame);
                if (!String.IsNullOrEmpty(layer.Result)) return SaleRow(frame, layer, true);
                if (layer.Overlay != MarketOverlay.None) return layer;
            }
            else if (IsDailyClaim(frame)) return new Reading { Overlay = MarketOverlay.DailyClaim };
            string caption = ListCaption(frame);
            if (caption.Contains("优先选取最低价") || caption.Contains("选取最低价库存"))
                return SaleRow(frame);
            decimal? price = RowPrice(frame, 0);
            string clock = Clock(frame);
            ListingOrder order = ListingOrder.Unknown;
            if (IsPublicCaption(caption))
            {
                string sort = Region(frame, 600, 295, 129, 44, 1);
                if (frame.Height != 1440 && sort != "时间排序" && sort != "价格排序")
                    sort = Region(frame, 600, 295, 129, 44, 2);
                if (sort != "时间排序" && sort != "价格排序")
                    sort = Region(frame, 591, 280, 139, 73, 1);
                if (sort != "时间排序" && sort != "价格排序")
                    sort = Region(frame, 590, 295, 139, 44, 2);
                if (sort != "时间排序" && sort != "价格排序")
                    sort = Region(frame, 590, 290, 140, 55, 3);
                if (sort == "时间排序") order = ListingOrder.Time;
                if (sort == "价格排序") order = ListingOrder.Price;
            }
            if (clock.Length == 0 && !price.HasValue && order == ListingOrder.Unknown)
                return new Reading { Diagnostic = IsPublicCaption(caption) ? "未读清排序和首行" : "未读清公示说明和首行" };
            var reading = new Reading { Page = MarketPage.Public, Order = order, Clock = clock, Price = price };
            if (clock.Length > 0 && order != ListingOrder.Price)
            {
                reading.PublicClocks = new[] { clock, Clock(frame, 1), Clock(frame, 2) };
                if (clock == "00:01" || clock == "00:00")
                    reading.PublicPrices = new[] { price, RowPrice(frame, 1), RowPrice(frame, 2) };
            }
            return reading;
        }

        private int? StockCount(Bitmap frame, int row)
        {
            int offset = row * RowPitch;
            // A single italic 1 is often ignored or read as 7 by Windows OCR.
            // Check its narrow stem, short cap, and the empty preceding digit.
            int narrow = 0, cap = 0, prior = 0;
            for (int y = 367; y <= 391; y++)
            {
                int width = 0;
                for (int x = 703; x <= 741; x++)
                {
                    var p = frame.GetPixel(x * frame.Width / 2560, (y + offset) * frame.Height / 1440);
                    if (Math.Abs(p.R - 204) > 5 || Math.Abs(p.R - p.G) > 3 || Math.Abs(p.R - p.B) > 3) continue;
                    if (x < 726) prior++;
                    else width++;
                }
                if (y <= 373) cap = Math.Max(cap, width);
                else if (width >= 1 && width <= 4) narrow++;
            }
            if (prior < 5 && cap >= 3 && cap <= 9 && narrow >= 14) return 1;
            var count = Regex.Match(Region(frame, 658, 350 + offset, 136, 55, 2), @"^([1-9]\d{0,4})个$");
            if (!count.Success || count.Value != Region(frame, 650, 348 + offset, 146, 59, 3)) return null;
            return Int32.Parse(count.Groups[1].Value);
        }

        // Extra rows are sampled separately from the critical Q / sale scans.
        public void FillListings(Bitmap frame, Reading row)
        {
            if (row.Page != MarketPage.Public || row.Order == ListingOrder.Unknown) return;
            var prices = new decimal?[5];
            var clocks = new string[5];
            var stock = new int?[5];
            for (int i = 0; i < 5; i++)
            {
                prices[i] = i == 0 ? row.Price : RowPrice(frame, i);
                clocks[i] = i == 0 ? row.Clock :
                    row.PublicClocks != null && i < row.PublicClocks.Length ? row.PublicClocks[i] : Clock(frame, i);
                if (!prices[i].HasValue && String.IsNullOrEmpty(clocks[i])) continue;
                stock[i] = StockCount(frame, i);
            }
            row.PublicClocks = clocks;
            row.PublicPrices = prices;
            row.Stock = stock;
            row.SampleTime = DateTime.Now.ToString("HH:mm:ss");
        }

        public Reading SaleRow(Bitmap frame, bool readOutcome = false)
        {
            return SaleRow(frame, readOutcome ? ReadOverlay(frame) : new Reading(), readOutcome);
        }

        private Reading SaleRow(Bitmap frame, Reading reading, bool readOutcome)
        {
            if (reading.Overlay == MarketOverlay.Reward || reading.Overlay == MarketOverlay.PurchaseConfirm ||
                reading.Overlay == MarketOverlay.UnverifiedPurchase || reading.Overlay == MarketOverlay.DailyClaim)
                return reading;
            if (reading.Overlay == MarketOverlay.Waiting && String.IsNullOrEmpty(reading.Result))
                return reading;

            string caption = ListCaption(frame);
            if (!caption.Contains("优先选取最低价") && !caption.Contains("选取最低价库存"))
                return new Reading { Overlay = reading.Overlay, UnconfirmedResult = reading.Result,
                    Diagnostic = "未读到在售页标题" };
            bool conflict;
            decimal? price = RowPrice(frame, 0, out conflict);
            if (readOutcome)
            {
                string notice = Region(frame, 890, 215, 780, 125, 1);
                reading.TooFast = notice.Contains("手速有点快") || notice.Contains("操作过快") ||
                    (notice.Contains("手速") && notice.Contains("稍候再试"));
            }
            reading.Page = MarketPage.OnSale;
            reading.Price = price;
            if (readOutcome && !price.HasValue && !conflict)
                reading.EmptySale = Region(frame, 330, 740, 270, 110, 2).Contains("暂无售价");
            if (conflict)
            {
                reading.PriceConflict = true;
                reading.Diagnostic = "两次读价不一致或数字笔画不清";
            }
            return reading;
        }

        internal bool IsDailyClaim(Bitmap frame, string footer = null, string center = null)
        {
            if (footer == null) footer = Region(frame, 850, 1010, 860, 430, 1);
            if (footer.IndexOf("Space", StringComparison.OrdinalIgnoreCase) < 0 && !footer.Contains("空格"))
                return false;
            if (center == null) center = Region(frame, 640, 100, 1280, 1100, 1);
            // The PC monthly screen can have just a Space keycap below the reward.
            // Check the title separately; the small remaining-days line is often illegible.
            string title = Region(frame, 1040, 180, 480, 310, 1);
            string text = center + "|" + footer + "|" + title;
            if (Regex.IsMatch(text, "购买|续费|支付|消耗|兑换|确认|取消|抢购|失之交臂|等待中|重复提交") ||
                IsCompeting(text)) return false;
            if (title.Contains("月度礼金")) return true;
            if (center.Contains("月度礼金") && (title.Contains("月度礼") ||
                Regex.IsMatch(center, "剩余[0-9]+[日天]"))) return true;
            return footer.Contains("领取") && Regex.IsMatch(text, "月度礼金|月卡|每日登录奖励|每日签到奖励|每日奖励");
        }

        private static bool IsCompeting(string text)
        {
            return text.Contains("还有其他少侠也在") || text.Contains("少侠也在出手");
        }

        private Reading ReadOverlay(Bitmap frame)
        {
            // A fullscreen reward hides the sale caption. Require two independent
            // regions in this frame, not a stray 获得 in an item description.
            string footer = Region(frame, 850, 1010, 860, 430, 1);
            string center = Region(frame, 640, 100, 1280, 1100, 1);
            if (IsDailyClaim(frame, footer, center))
                return new Reading { Overlay = MarketOverlay.DailyClaim };
            if ((footer.Contains("继续") || footer.IndexOf("Space", StringComparison.OrdinalIgnoreCase) >= 0)
                && RewardTitle(frame))
                return new Reading { Overlay = MarketOverlay.Reward };

            // Isolate short notices from the character and other labels in the full crop.
            string questions = center;
            if (ResultIn(center).Length == 0)
            {
                string notice = Region(frame, 940, 420, 680, 460, 2);
                center += "|" + notice;
            }
            if (frame.Width < 2560 && ResultIn(center).Length == 0)
            {
                // Upscaling can merge strokes. Retry only the same central area at native resolution.
                using (var native = frame.Clone(new Rectangle(frame.Width / 4, frame.Height * 100 / 1440,
                    frame.Width / 2, frame.Height * 1100 / 1440), PixelFormat.Format32bppRgb))
                {
                    string original = Text(native);
                    center += "|" + original;
                    questions += "|" + original;
                }
            }
            bool waiting = IsCompeting(center) || center.Contains("等待中") || center.Contains("抢购中") ||
                center.Contains("正在抢购") || center.Contains("等待抢购结果") ||
                center.Contains("正在为您抢购") || center.Contains("请耐心等待");
            bool duplicate = center.Contains("重复提交") || center.Contains("重复抢购");
            // The spinner's caption sits below the character, near y=860. Read it separately
            // when the full-frame OCR misses it, including during post-result recovery.
            if (!waiting && !duplicate && ResultIn(center).Length == 0)
                waiting = IsCompeting(Region(frame, 950, 805, 660, 110, 2));
            // A pending order or result takes precedence over a fading confirmation.
            if (!waiting && !duplicate && ResultIn(center).Length == 0 &&
                (center.Contains("是否使用") || (center.Contains("购买") && center.Contains("确认"))))
                return ReadPurchaseDialog(frame, questions, center);
            return new Reading { Result = ResultIn(center),
                Overlay = waiting ? MarketOverlay.Waiting :
                    duplicate ? MarketOverlay.Duplicate : MarketOverlay.None };
        }

        private static bool HasPurchaseControls(string text)
        {
            return text.IndexOf("Esc", StringComparison.OrdinalIgnoreCase) >= 0 &&
                text.IndexOf("Space", StringComparison.OrdinalIgnoreCase) >= 0 && text.Contains("确认");
        }

        private Reading ReadPurchaseDialog(Bitmap frame, string text, string allCrops)
        {
            // OCR can replace the middle dot with a comma on small windows.
            // Keep the complete name and price together within one question.
            string name = Regex.Escape(Item).Replace("·", "[·.。,、]?");
            string question = @"是否使用([^|]{1,24}?)购买" + name + @"(?=[?？|]|$)";
            if (!HasPurchaseControls(text))
                text += "|" + Region(frame, 1080, 790, 410, 100, 2);
            // The enlarged notification crop can merge adjacent digits (9344 -> 93).
            // Read the question at normal scale and ignore clipped product names.
            string line = Region(frame, 840, 618, 670, 84, 1);
            if (line.Contains("?")) text += "|" + line;
            var matches = Regex.Matches(text, question);
            if (!HasPurchaseControls(text) || (matches.Count == 0 && !Regex.IsMatch(allCrops, question)))
                return new Reading { Overlay = MarketOverlay.UnverifiedPurchase, Diagnostic = "未确认弹窗商品或按键" };
            // An enlarged-only title can identify the modal, never its price.
            if (matches.Count == 0) return new Reading { Overlay = MarketOverlay.PurchaseConfirm };

            decimal? price = null;
            int longest = 0, parsedDigits = 0;
            foreach (Match match in matches)
            {
                string raw = match.Groups[1].Value;
                int digits = Regex.Replace(raw, @"\D", "").TrimStart('0').Length;
                longest = Math.Max(longest, digits);
                Match amount = Regex.Match(raw, @"^[.·,、。]*([0-9]{1,5}[.,][0-9][万亿])$");
                if (!amount.Success) continue;
                decimal? value = ParsePrice(amount.Groups[1].Value);
                if (price.HasValue && price != value)
                    return new Reading { Overlay = MarketOverlay.PurchaseConfirm, PriceConflict = true,
                        Diagnostic = "确认弹窗金额冲突" };
                price = value;
                parsedDigits = digits;
            }
            // Even a scan missing its decimal point can expose a dropped digit.
            if (price.HasValue && parsedDigits < longest)
                return new Reading { Overlay = MarketOverlay.PurchaseConfirm, PriceConflict = true,
                    Diagnostic = "确认弹窗金额位数不一致" };
            return new Reading { Overlay = MarketOverlay.PurchaseConfirm, Price = price };
        }

        private bool RewardTitle(Bitmap frame)
        {
            string title = Region(frame, 1100, 100, 360, 260, 2);
            if (title == "获得" || title == "获彳导") return true;
            // Suppress the gold glow using the blue channel. Windows OCR can
            // read the stylized first character as 茯 even after thresholding.
            using (var crop = new Bitmap(180, 130, PixelFormat.Format32bppRgb))
            using (var attr = new ImageAttributes())
            {
                attr.SetColorMatrix(new ColorMatrix { Matrix00 = 0, Matrix11 = 0, Matrix20 = 1, Matrix21 = 1 });
                attr.SetThreshold(0.72f);
                using (var g = Graphics.FromImage(crop))
                    g.DrawImage(frame, new Rectangle(0, 0, 180, 130),
                        1100 * frame.Width / 2560, 100 * frame.Height / 1440,
                        360 * frame.Width / 2560, 260 * frame.Height / 1440, GraphicsUnit.Pixel, attr);
                title = Text(crop);
                return title == "获得" || title == "茯得";
            }
        }

        private static string ResultIn(string text)
        {
            if (text.Contains("抢购成功")) return "抢购成功";
            if (text.Contains("失之交臂")) return "失之交臂";
            return "";
        }
    }

    public enum MarketPage { Unknown, OnSale, Public }
    public enum ListingOrder { Unknown, Price, Time }
    public enum MarketOverlay { None, Waiting, Reward, Duplicate, PurchaseConfirm, DailyClaim, UnverifiedPurchase }

    public sealed class Reading
    {
        public MarketPage Page;
        public ListingOrder Order;
        public MarketOverlay Overlay;
        public string Clock;
        public decimal? Price;
        public string Result;
        public string UnconfirmedResult;
        internal string Diagnostic;
        public bool EmptySale;
        public bool PriceConflict;
        public string[] PublicClocks;
        // Display only. Rejected clocks stay empty in PublicClocks.
        internal string[] HeldClocks;
        internal Reading CopyForClockReview()
        {
            var copy = (Reading)MemberwiseClone();
            if (PublicClocks != null) copy.PublicClocks = (string[])PublicClocks.Clone();
            copy.HeldClocks = new string[5];
            return copy;
        }
        public decimal?[] PublicPrices;
        public int?[] Stock;
        public bool TooFast;
        public string SampleTime;
    }
}
