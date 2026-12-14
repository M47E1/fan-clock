using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FanClock
{
    // The identity in a menu item must still match when the user clicks it.
    public sealed class TargetSelection
    {
        public GameSession Target { get; private set; }
        public bool Manual { get; private set; }
        public static bool Matches(GameSession a, GameSession b)
        {
            return a != null && b != null && a.Pid == b.Pid && a.ProcessStartUtc == b.ProcessStartUtc;
        }
        public void Lock(GameSession game) { Target = game; Manual = game != null; }
        public bool Observe(GameSession foreground, bool targetAlive)
        {
            // A recycled PID is an exit boundary, even if a stale liveness result says otherwise.
            if (Target != null && foreground != null && Target.Pid == foreground.Pid && !Matches(Target, foreground))
            {
                Lock(null);
                return false;
            }
            if (!targetAlive) Lock(null);
            if (foreground == null) return false;
            if (Matches(Target, foreground)) return true;
            if (Manual || !GameSession.CanAutoTarget(foreground.ProcessName)) return false;
            Target = foreground;
            return true;
        }
    }

    internal sealed class ForegroundTracker : IDisposable
    {
        private delegate void HookProc(IntPtr hook, uint type, IntPtr hwnd, int obj, int child, uint thread, uint time);
        private delegate bool EnumProc(IntPtr hwnd, IntPtr data);
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr dll, HookProc cb, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr data);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll", EntryPoint="GetWindowLongW")] private static extern int Style(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect r);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point p);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int cloaked, int size);
        [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint timeout);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle handle, out long start, out long end, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle handle, int flags, StringBuilder path, ref int size);

        private readonly TargetSelection selection = new TargetSelection();
        private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        private readonly DispatcherTimer fallback = new DispatcherTimer();
        private readonly HookProc callback;
        private readonly IntPtr hook;
        private readonly int self;
        private SafeProcessHandle live;
        private IntPtr lastWindow;
        private GameSession candidate;
        private bool? graphics;
        private long nextInspection;
        private bool disposed, sleeping;
        internal event Action<long> Changed;
        internal event Action<bool> Power;
        internal IntPtr Foreground { get; private set; }
        internal Rectangle Client { get; private set; }
        internal GameSession Target { get { return selection.Target; } }
        internal bool Manual { get { return selection.Manual; } }
        internal string Status { get; private set; }

        internal static long EventTicks(uint time, uint nowMs, long mono)
        {
            // WinEvent timestamps use the wrapping 32-bit GetTickCount clock.
            uint age = unchecked(nowMs - time);
            return Math.Max(0, mono - Math.Min(age, 5000u) * TimeSpan.TicksPerMillisecond);
        }

        internal ForegroundTracker()
        {
            using (var proc = Process.GetCurrentProcess()) self = proc.Id;
            callback = delegate(IntPtr unused, uint type, IntPtr hwnd, int obj, int child, uint thread, uint time) {
                long mono = EventTicks(time, unchecked((uint)Environment.TickCount), FrameMetrics.NowTicks());
                Post(delegate {
                    if (disposed) return;
                    // A rapid switch out and back may already be over by the time the dispatcher runs.
                    // Still break the segment, without ever attaching to a stale window.
                    if (!Client.IsEmpty && hwnd != Foreground && GetForegroundWindow() == Foreground)
                    {
                        Client = Rectangle.Empty;
                        if (Changed != null) Changed(mono);
                    }
                    Refresh(false, mono);
                });
            };
            hook = SetWinEventHook(3, 3, IntPtr.Zero, callback, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
            fallback.Interval = TimeSpan.FromMilliseconds(200);
            fallback.Tick += Poll;
            fallback.Start();
            SystemEvents.PowerModeChanged += OnPower;
        }

        private void Post(Action action)
        {
            if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(DispatcherPriority.Send, action);
        }

        private void Poll(object sender, EventArgs e) { Refresh(); }

        private void OnPower(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.StatusChange) return;
            Post(delegate {
                if (disposed || sleeping == (e.Mode == PowerModes.Suspend)) return;
                sleeping = e.Mode == PowerModes.Suspend;
                if (Power != null) Power(sleeping);
                Refresh();
            });
        }

        private bool Normal(IntPtr hwnd, out int pid)
        {
            pid = 0;
            int cloaked;
            return hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && GetWindow(hwnd, 4) == IntPtr.Zero &&
                (Style(hwnd, -20) & 0x08000080) == 0 && (Style(hwnd, -16) & 0x40000000) == 0 &&
                (DwmGetWindowAttribute(hwnd, 14, out cloaked, 4) != 0 || cloaked == 0) &&
                GetWindowThreadProcessId(hwnd, out pid) != 0 && pid > 0 && pid != self;
        }

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);

        // Forward the shortcut's activation privilege only to a matching local executable.
        internal static void GrantActivation()
        {
            using (var self = Process.GetCurrentProcess())
            foreach (var other in Process.GetProcessesByName(self.ProcessName))
            using (other)
            {
                if (other.Id == self.Id || other.SessionId != self.SessionId) continue;
                using (var h = OpenProcess(0x1000, false, other.Id))
                    if (string.Equals(ImagePath(h), typeof(Program).Assembly.Location, StringComparison.OrdinalIgnoreCase))
                        AllowSetForegroundWindow(other.Id);
            }
        }

        private static string ImagePath(SafeProcessHandle handle)
        {
            int size = 1024;
            var path = new StringBuilder(size);
            return !handle.IsInvalid && QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString() : null;
        }

        private static GameSession Identify(int pid, SafeProcessHandle handle)
        {
            long start, exit, kernel, user;
            string path = ImagePath(handle);
            if (path == null || !GetProcessTimes(handle, out start, out exit, out kernel, out user)) return null;
            return new GameSession(Path.GetFileName(path), pid, DateTime.FromFileTimeUtc(start));
        }

        private static GameSession Identify(int pid)
        {
            using (var h = OpenProcess(0x1000, false, pid)) return Identify(pid, h);
        }

        private static bool? Inspect(GameSession game)
        {
            try
            {
                using (var process = Process.GetProcessById(game.Pid))
                {
                    if (process.StartTime.ToUniversalTime() != game.ProcessStartUtc) return false;
                    return GameSession.HasGraphics(process.Modules.Cast<ProcessModule>().Select(m => m.ModuleName));
                }
            }
            catch (Win32Exception e) { return e.NativeErrorCode == 5 ? (bool?)null : false; }
            catch (UnauthorizedAccessException) { return null; }
            catch (InvalidOperationException) { return false; }
            catch (ArgumentException) { return false; }
        }

        private bool Confirm(IntPtr hwnd, Rectangle client)
        {
            if (candidate == null) return false;
            if (Manual) return TargetSelection.Matches(Target, candidate);
            if (!GameSession.CanAutoTarget(candidate.ProcessName)) return false;
            long now = Stopwatch.GetTimestamp();
            if (now >= nextInspection)
            {
                graphics = Inspect(candidate);
                nextInspection = graphics == true ? long.MaxValue : now + 3 * Stopwatch.Frequency;
            }
            bool fullscreen = !graphics.HasValue && (Style(hwnd, -16) & 0x00C00000) == 0 &&
                client.Contains(System.Windows.Forms.Screen.FromHandle(hwnd).Bounds);
            return GameSession.ConfirmGame(candidate.ProcessName, graphics, fullscreen);
        }

        internal List<GameSession> Candidates()
        {
            var list = new List<GameSession>();
            var seen = new HashSet<int>();
            EnumWindows(delegate(IntPtr hwnd, IntPtr data) {
                int pid;
                if (Normal(hwnd, out pid) && seen.Add(pid))
                {
                    var game = Identify(pid);
                    if (game != null) list.Add(game);
                }
                return true;
            }, IntPtr.Zero);
            list.Sort((a,b) => string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        private bool Watch(GameSession game)
        {
            if (live != null) live.Dispose();
            live = null;
            if (game == null) return true;
            var h = OpenProcess(0x101000, false, game.Pid); // synchronize + limited query
            if (TargetSelection.Matches(game, Identify(game.Pid, h))) { live = h; return true; }
            h.Dispose();
            return false;
        }

        internal void Lock(GameSession game)
        {
            selection.Lock(Watch(game) ? game : null);
            lastWindow = IntPtr.Zero;
            Refresh(true);
        }

        internal void Refresh() { Refresh(false); }

        private void Refresh(bool force, long? eventTicks = null)
        {
            if (disposed) return;
            long mono = eventTicks ?? FrameMetrics.NowTicks();
            var old = Target;
            bool alive = live != null && WaitForSingleObject(live, 0) == 258;
            var hwnd = sleeping ? IntPtr.Zero : GetForegroundWindow();
            int pid;
            Rect rect = new Rect();
            var point = new Point();
            var box = Rectangle.Empty;
            bool normal = Normal(hwnd, out pid) && !IsIconic(hwnd) && GetClientRect(hwnd, out rect) &&
                rect.Right > 0 && rect.Bottom > 0 && ClientToScreen(hwnd, ref point);
            if (!normal) { candidate = null; lastWindow = IntPtr.Zero; }
            else if (lastWindow != hwnd || (old != null && !alive) || candidate == null || candidate.Pid != pid)
            {
                candidate = alive && old.Pid == pid ? old : Identify(pid);
                nextInspection = 0;
                lastWindow = hwnd;
            }
            string message = normal && candidate == null ? "无法读取前台进程身份或权限不足" : null;
            var client = new Rectangle(point.X, point.Y, rect.Right, rect.Bottom);
            bool active = selection.Observe(Confirm(hwnd, client) ? candidate : null, alive);
            if (old != Target && !Watch(Target))
            {
                selection.Lock(null);
                active = false;
                message = "游戏已退出或权限不足";
                lastWindow = IntPtr.Zero;
            }
            if (active) box = client;
            if (!force && old == Target && Client == box && Foreground == hwnd && Status == message) return;
            Client = box;
            Foreground = hwnd;
            Status = message;
            if (Changed != null) Changed(mono);
        }

        public void Dispose()
        {
            disposed = true;
            SystemEvents.PowerModeChanged -= OnPower;
            fallback.Stop();
            fallback.Tick -= Poll;
            if (hook != IntPtr.Zero) UnhookWinEvent(hook);
            if (live != null) live.Dispose();
        }
    }
}
