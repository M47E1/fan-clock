using System;
using System.Drawing;
using System.Globalization;

namespace FanClock
{
    public enum DesktopMode { Main, Compact, Tray }

    // Desired desktop mode is never overwritten by a temporary foreground transition.
    public struct OverlayCoordinator
    {
        public bool ShowOverlay, ShowCompact, ShowMain, HasGame;
        public static OverlayCoordinator Decide(DesktopMode desktop, bool enabled, bool hasGame,
            Rectangle foregroundGame, Rectangle compact, bool backendAvailable)
        {
            bool active = hasGame && foregroundGame.Width > 0 && foregroundGame.Height > 0;
            bool overlay = enabled && active && backendAvailable;
            return new OverlayCoordinator {
                HasGame = hasGame, ShowOverlay = overlay, ShowMain = desktop == DesktopMode.Main,
                ShowCompact = desktop == DesktopMode.Compact && !overlay &&
                    (!active || !foregroundGame.IntersectsWith(compact))
            };
        }
    }

    public static class CompactLayout
    {
        public const int Width = 152;
        public static int Height(bool game) { return game ? 60 : 40; }
        public static Size Pixels(bool game, double scale)
        {
            return new Size((int)Math.Round(Width * scale), (int)Math.Round(Height(game) * scale));
        }

        public static CompactAnchor Snap(Rectangle box, string monitor, Rectangle work, double scale)
        {
            int[] distances = { Math.Abs(box.Left - work.Left), Math.Abs(box.Right - work.Right),
                Math.Abs(box.Top - work.Top), Math.Abs(box.Bottom - work.Bottom) };
            var edge = SnapEdge.None;
            double best = 12 * scale;
            for (int i = 0; i < distances.Length; i++)
                if (distances[i] <= best) { best = distances[i]; edge = (SnapEdge)(i + 1); }
            return new CompactAnchor { MonitorId = monitor, Left = work.X, Top = work.Y, Width = work.Width,
                Height = work.Height, Edge = edge, X = box.X, Y = box.Y,
                Offset = edge == SnapEdge.Left || edge == SnapEdge.Right ? box.Y - work.Y : box.X - work.X };
        }

        public static Rectangle Place(CompactAnchor a, Rectangle work, Size size)
        {
            int x = work.Right - size.Width - 20, y = work.Top + 20;
            if (a != null)
            {
                x = work.X + (a.X - a.Left);
                y = work.Y + (a.Y - a.Top);
                switch (a.Edge)
                {
                    case SnapEdge.Left: x = work.Left; y = work.Top + a.Offset; break;
                    case SnapEdge.Right: x = work.Right - size.Width; y = work.Top + a.Offset; break;
                    case SnapEdge.Top: y = work.Top; x = work.Left + a.Offset; break;
                    case SnapEdge.Bottom: y = work.Bottom - size.Height; x = work.Left + a.Offset; break;
                }
            }
            return new Rectangle(Math.Max(work.Left, Math.Min(x, work.Right - size.Width)),
                Math.Max(work.Top, Math.Min(y, work.Bottom - size.Height)), size.Width, size.Height);
        }

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public static string Watts(Reading r)
        {
            return r.Value.HasValue ? r.Value.Value.ToString(r.Value < 10 ? "0.0" : "0", Inv) + "W" : "—";
        }
        private static string Degrees(Reading r)
        {
            return r.Value.HasValue ? r.Value.Value.ToString("0", Inv) + "°" : "—";
        }
        private static string Digits(int? n) { return n.HasValue ? n.Value.ToString(Inv) : "—"; }

        public static string[] Lines(HardwareSnapshot s, FrameReadout f, bool game)
        {
            string low = f.Fps >= 1000 || f.Low1Pct >= 1000 || f.Source == FpsSource.Submitted ? "1%L" : "1% Low";
            return new[] {
                game ? f.Label + " " + Digits(f.Fps) + "  " + low + " " + Digits(f.Low1Pct) : "",
                "CPU  " + Watts(s.CpuPowerW).PadLeft(6) + "  " + Degrees(s.CpuTempC).PadLeft(4),
                s.GpuState == GpuState.SleepingD3 ? "GPU     休眠" :
                "GPU  " + Watts(s.GpuPowerW).PadLeft(6) + "  " + Degrees(s.GpuTempC).PadLeft(4)
            };
        }

        public static string Detail(HardwareSnapshot s, FrameReadout f, string reason)
        {
            return string.Format(Inv, "CPU   {0} RPM\n          {1} °C   {2} W\nGPU   {3} RPM\n          {4} °C   {5} W\n{6}   ·   {7}",
                s.CpuFanRpm, s.CpuTempC, s.CpuPowerW, s.GpuFanRpm, s.GpuTempC, s.GpuPowerW,
                s.GpuState, string.IsNullOrEmpty(reason) ? f.Label + " / " + f.Source : reason);
        }
    }
}
