using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FanClock
{
    public sealed class GameOverlay : NativeWindow, IDisposable
    {
        internal static readonly Color[] Ink = { Color.FromArgb(236,203,142), Color.FromArgb(200,250,142), Color.FromArgb(154,209,232) };
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError=true)]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);

        internal static int Styles(bool fallback, bool smoke)
        {
            // LAYERED + TRANSPARENT is the cross-process input rule, not HTTRANSPARENT alone.
            const int layered = 0x80000, transparent = 0x20, noActivate = 0x08000000, tool = 0x80;
            return layered | transparent | noActivate | tool | (smoke ? 0 : 8) | (fallback ? 0 : 0x200000);
        }

        private CompositionText composition;
        private Rectangle last;
        private string content, backendError;
        private bool visible, failed;
        public string BackendName { get; private set; }
        public string LastError { get; private set; }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; } // HTTRANSPARENT
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; } // MA_NOACTIVATE
            base.WndProc(ref m);
        }

        private void Create(bool layered, bool smoke)
        {
            CreateHandle(new CreateParams { Style = unchecked((int)0x80000000),
                ExStyle = Styles(layered, smoke),
                X = -10000, Y = -10000, Width = 1, Height = 1 });
            if (!layered)
            {
                composition = new CompositionText();
                // The fallback gets a fresh HWND; never mix this call with UpdateLayeredWindow.
                if (!SetLayeredWindowAttributes(Handle, 0, 255, 2)) throw new Win32Exception();
                composition.Initialize(Handle);
            }
            BackendName = layered ? "UpdateLayeredWindow" : "DirectComposition";
        }

        // Keep three independently coloured runs; both backends share the two baselines.
        internal static Point RunOrigin(int i, Size box)
        {
            return new Point(i == 2 ? box.Width / 2 + 3 : 3, i == 0 ? 3 : box.Height / 2);
        }

        internal static string[] Runs(string[] lines)
        {
            return new[] { lines[0],
                string.Join(" ",lines[1].Split(new[] { ' ' },StringSplitOptions.RemoveEmptyEntries)),
                string.Join(" ",lines[2].Split(new[] { ' ' },StringSplitOptions.RemoveEmptyEntries)) };
        }

        internal static Rectangle Position(Rectangle client, int font, OverlayCorner corner)
        {
            int w = 16 * font + 8, h = 2 * (int)Math.Ceiling(font * 1.38) + 6;
            if (client.Width < w || client.Height < h) return Rectangle.Empty;
            int margin = Math.Max(0, Math.Min(font, Math.Min(client.Width - w, client.Height - h) / 2));
            bool right = corner == OverlayCorner.TopRight || corner == OverlayCorner.BottomRight;
            bool bottom = corner == OverlayCorner.BottomLeft || corner == OverlayCorner.BottomRight;
            return new Rectangle(right ? client.Right - margin - w : client.Left + margin,
                bottom ? client.Bottom - margin - h : client.Top + margin, w, h);
        }

        internal bool Render(IntPtr game, Rectangle client, Settings settings, string[] lines, bool smoke = false, bool layered = false)
        {
            if (failed) return false;
            int dpi = smoke ? 96 : (int)GetDpiForWindow(game);
            int font = (int)Math.Round(settings.OverlayFontSize * Math.Max(96, dpi) / 96.0);
            var box = Position(client, font, settings.OverlayCorner);
            if (box.IsEmpty)
            {
                Hide();
                LastError = "游戏窗口太小，无法显示覆盖";
                return false;
            }
            if (smoke) box.Location = new Point(-10000, -10000);
            string key = string.Join("\n", lines);
            try
            {
                if (Handle == IntPtr.Zero) { LastError = null; Create(layered, smoke); }
                if (box.Size != last.Size || key != content)
                {
                    lines = Runs(lines);
                    if (composition != null) composition.Draw(box.Size, font, lines);
                    else Layered(box, font, lines);
                    content = key;
                }
                if (!smoke && game != ForegroundTracker.GetForegroundWindow()) { Hide(); return false; }
                if (last != box || !visible)
                {
                    if (!SetWindowPos(Handle, smoke ? IntPtr.Zero : new IntPtr(-1), box.X, box.Y, box.Width, box.Height,
                        smoke ? 0x14u : 0x50u)) throw new Win32Exception();
                    last = box;
                    visible = !smoke;
                }
                LastError = backendError;
                return true;
            }
            catch (Exception e)
            {
                string reason = e.Message + " (0x" + e.HResult.ToString("X8") + ")";
                bool retry = !layered && (composition != null || Handle == IntPtr.Zero);
                Dispose();
                if (retry)
                {
                    bool ok = Render(game, client, settings, lines, smoke, true);
                    LastError = backendError = "DirectComposition: " + reason + (ok ? "" : "; " + LastError);
                    return ok;
                }
                LastError = "UpdateLayeredWindow: " + reason;
                BackendName = "Unavailable";
                failed = true;
                return false;
            }
        }

        public void Hide()
        {
            if (visible) ShowWindow(Handle, 0);
            visible = failed = false;
        }

        public void Dispose()
        {
            Hide();
            if (composition != null) composition.Dispose();
            composition = null;
            if (Handle != IntPtr.Zero) DestroyHandle();
            last = Rectangle.Empty;
            content = backendError = LastError = null;
        }

        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll", SetLastError=true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref Point at, ref Size size,
            IntPtr src, ref Point origin, uint key, ref uint blend, uint flags);

        private void Layered(Rectangle box, int font, string[] lines)
        {
            using (var image = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(image))
                using (var family = new FontFamily("Consolas"))
                using (var format = StringFormat.GenericTypographic)
                using (var outline = new Pen(Color.Black, Math.Max(2, font / 10)) { LineJoin = LineJoin.Round })
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    for (int i = 0; i < 3; i++)
                    using (var path = new GraphicsPath())
                    using (var brush = new SolidBrush(Ink[i]))
                    {
                        var at = RunOrigin(i,box.Size);
                        path.AddString(lines[i].Replace("休眠", "—"), family, (int)FontStyle.Bold, font, at, format);
                        g.DrawPath(outline, path);
                        g.FillPath(brush, path);
                    }
                }
                IntPtr bmp = image.GetHbitmap(Color.FromArgb(0)), dc = IntPtr.Zero, old = IntPtr.Zero;
                try
                {
                    dc = CreateCompatibleDC(IntPtr.Zero);
                    old = SelectObject(dc, bmp);
                    Point target = box.Location, zero = Point.Empty;
                    Size size = box.Size;
                    uint blend = 0x01ff0000; // AC_SRC_OVER, constant alpha 255, AC_SRC_ALPHA
                    if (old == IntPtr.Zero || !UpdateLayeredWindow(Handle, IntPtr.Zero, ref target, ref size,
                        dc, ref zero, 0, ref blend, 2)) throw new Win32Exception();
                }
                finally
                {
                    if (old != IntPtr.Zero) SelectObject(dc, old);
                    if (dc != IntPtr.Zero) DeleteDC(dc);
                    DeleteObject(bmp);
                }
            }
        }
    }
}
