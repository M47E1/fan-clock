using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace FanClock
{
    public enum FpsSource : byte { Displayed, Submitted }

    public sealed class GameSession : IEquatable<GameSession>
    {
        public readonly Guid SessionId;
        public readonly string ProcessName;
        public readonly int Pid;
        public readonly DateTime ProcessStartUtc;

        public GameSession(string name, int pid, DateTime startUtc) : this(Guid.NewGuid(), name, pid, startUtc) { }
        internal GameSession(Guid id, string name, int pid, DateTime startUtc)
        {
            if (startUtc.Kind != DateTimeKind.Utc) throw new ArgumentException("Expected UTC process start");
            if (string.IsNullOrWhiteSpace(name) || pid <= 0) throw new ArgumentException("Invalid process identity");
            SessionId = id;
            ProcessName = Path.GetFileName(name);
            Pid = pid;
            ProcessStartUtc = startUtc;
        }

        public bool Equals(GameSession other)
        {
            return other != null && SessionId == other.SessionId && Pid == other.Pid &&
                ProcessStartUtc == other.ProcessStartUtc && ProcessName == other.ProcessName;
        }
        public override bool Equals(object other) { return Equals(other as GameSession); }
        public override int GetHashCode() { return SessionId.GetHashCode(); }

        private static readonly HashSet<string> Excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "dwm", "explorer", "FanClock", "ApplicationFrameHost", "ShellExperienceHost", "GameBar",
            "notepad", "notepad++", "excel", "winword", "powerpnt", "outlook", "onenote", "msaccess", "wps",
            "code", "code - insiders", "vscode", "vs code", "devenv", "cursor", "windsurf", "idea64", "rider64", "pycharm64", "electron",
            "windowsterminal", "powershell", "pwsh", "cmd", "conhost", "taskmgr", "systemsettings", "mspaint",
            "msedge", "msedgewebview2", "chrome", "firefox", "opera", "brave", "vivaldi", "arc", "iexplore",
            "discord", "discordptb", "discordcanary", "slack", "teams", "ms-teams", "wechat", "weixin", "qq", "telegram", "whatsapp",
            "chatgpt", "codex", "signal", "line", "zoom", "feishu", "dingtalk", "tencentmeeting", "wxwork",
            "steam", "steamwebhelper", "epicgameslauncher", "battle.net", "eadesktop", "origin", "ubisoftconnect",
            "galaxyclient", "riotclientservices", "riotclientux", "xboxpcapp", "g-helper"
        };

        private static readonly HashSet<string> Runtimes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "d3d11.dll", "d3d12.dll", "d3d9.dll", "vulkan-1.dll", "opengl32.dll"
        };
        // Chromium/Electron and WPF shells can load Direct3D just to draw desktop UI.
        internal static bool HasGraphics(IEnumerable<string> modules)
        {
            bool graphics = false;
            foreach (string dll in modules)
            {
                if (string.IsNullOrEmpty(dll)) continue;
                if (dll.Equals("chrome_elf.dll", StringComparison.OrdinalIgnoreCase) ||
                    dll.StartsWith("wpfgfx_", StringComparison.OrdinalIgnoreCase)) return false;
                graphics |= Runtimes.Contains(dll);
            }
            return graphics;
        }
        internal static bool ConfirmGame(string name, bool? graphics, bool fullscreen)
        {
            return CanAutoTarget(name) && (graphics ?? fullscreen);
        }

        // Name eligibility alone is not evidence of a game. ForegroundTracker confirms it.
        public static bool CanAutoTarget(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            name = Path.GetFileName(name);
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            return name.Length > 0 && !Excluded.Contains(name) && name.IndexOf("launcher", StringComparison.OrdinalIgnoreCase) < 0;
        }
    }

    public struct FrameReadout
    {
        public FpsSource Source;
        public int? Fps, Low1Pct;
        public string Label { get { return Source == FpsSource.Displayed ? "FPS" : "FPS*"; } }
    }

    // All frame timestamps and durations use 100 ns ticks. Live time is monotonic, not wall time.
    public sealed class FrameMetrics
    {
        private const long Second = TimeSpan.TicksPerSecond;
        private readonly Queue<long> times = new Queue<long>();
        private long[] scratch = new long[256];
        private long start, latest;
        private FpsSource source;

        public static long NowTicks()
        {
            return (long)(Stopwatch.GetTimestamp() * ((double)Second / Stopwatch.Frequency));
        }

        public void Begin(long monoTicks, FpsSource fpsSource)
        {
            start = monoTicks;
            latest = start - 1;
            source = fpsSource;
            times.Clear();
        }

        private void Expire(long now)
        {
            while (times.Count != 0 && times.Peek() < now - 10 * Second) times.Dequeue();
        }

        public void Add(long monoTicks)
        {
            if (monoTicks <= latest) return;
            Expire(monoTicks);
            times.Enqueue(monoTicks);
            latest = monoTicks;
        }

        public FrameReadout Read(long now)
        {
            Expire(now);
            if (scratch.Length < times.Count) scratch = new long[times.Count * 2];
            int frames = 0, n = 0;
            long previous = -1;
            foreach (long t in times)
            {
                if (t >= now) break;
                if (t >= now - Second) frames++;
                if (previous >= 0) scratch[n++] = t - previous;
                previous = t;
            }
            double? mean = SlowMeanMs(scratch, n);
            return new FrameReadout { Source = source, Fps = now - start >= Second ? (int?)frames : null,
                Low1Pct = Low(mean) };
        }

        internal static int? Low(double? meanMs)
        {
            return meanMs.HasValue ? (int?)Math.Round(1000 / meanMs.Value, MidpointRounding.AwayFromZero) : null;
        }

        internal static double? SlowMeanMs(long[] gaps, int count)
        {
            return SlowMeanMs(gaps, count, count);
        }

        internal static double? SlowMeanMs(long[] gaps, int count, int retained)
        {
            if (count < 100) return null;
            int k = 1 + (count - 1) / 100;
            QuickSelect(gaps, 0, retained, k - 1, 5L * retained);
            long total = 0;
            for (int i = 0; i < k; i++) total += gaps[i];
            return total / (double)k / TimeSpan.TicksPerMillisecond;
        }

        // Descending, three-way partition. Bound the fast path's total work; on bad pivots
        // use median-of-medians (groups of five) to retain a linear worst-case bound.
        internal static long QuickSelect(long[] a, int lo, int hi, int rank, long budget)
        {
            while (hi - lo > 1)
            {
                long pivot;
                budget -= hi - lo;
                if (budget >= 0) pivot = a[lo + (hi - lo) / 2];
                else
                {
                    int m = lo;
                    for (int group = lo; group < hi; group += 5)
                    {
                        int end = Math.Min(group + 5, hi);
                        for (int i = group + 1; i < end; i++)
                            for (int j = i; j > group && a[j] < a[j - 1]; j--) Swap(a, j, j - 1);
                        Swap(a, m++, group + (end - group) / 2);
                    }
                    pivot = QuickSelect(a, lo, m, lo + (m - lo) / 2, 0);
                }
                int left = lo, right = hi, p = lo;
                while (p < right)
                {
                    long x = a[p];
                    if (x > pivot) { a[p++] = a[left]; a[left++] = x; }
                    else if (x < pivot) { a[p] = a[--right]; a[right] = x; }
                    else p++;
                }
                if (rank < left) hi = left;
                else if (rank >= right) lo = right;
                else return pivot;
            }
            return a[lo];
        }
        private static void Swap(long[] a, int i, int j) { long x = a[i]; a[i] = a[j]; a[j] = x; }
    }

    public sealed class Selection
    {
        public GameSession Session;
        public FpsSource Source;
        public int FrameCount, IntervalCount;
        public double ValidSeconds, AverageFps;
        public double? SlowMeanMs;
        public int? Low1Pct { get { return FrameMetrics.Low(SlowMeanMs); } }

        internal static List<Selection> Compute(IEnumerable<FrameBlock> blocks)
        {
            var result = new List<Selection>();
            foreach (var group in blocks.GroupBy(b => new { b.Session, b.Source }))
            {
                int count = group.Sum(b => b.Offsets.Length);
                // Complete intervals never outnumber frames. Keep a conservative
                // top 1% in batches instead of allocating 40 MB for 5M gaps.
                int keep = (count + 99) / 100;
                var gaps = new long[Math.Min(count, 4 * keep + HistoryStore.Capacity)];
                long threshold = -1;
                int retained = 0;
                long valid = 0, previous = -1, end = -1;
                Guid segment = Guid.Empty;
                int n = 0;
                foreach (var b in group)
                {
                    valid += b.End - b.Start;
                    // A chunk or flush boundary is not a foreground break.
                    if (segment != b.Segment || end != b.Start) previous = -1;
                    segment = b.Segment;
                    end = b.End;
                    uint[] offsets = b.Offsets;
                    if (retained + offsets.Length > gaps.Length)
                    {
                        threshold = FrameMetrics.QuickSelect(gaps, 0, retained, keep - 1, 5L * retained);
                        retained = keep;
                    }
                    long origin = b.Origin;
                    for (int i = 0; i < offsets.Length; i++)
                    {
                        long t = origin + offsets[i];
                        if (previous >= 0)
                        {
                            long gap = t - previous;
                            n++;
                            if (gap > threshold) gaps[retained++] = gap;
                        }
                        previous = t;
                    }
                }
                double seconds = valid / (double)TimeSpan.TicksPerSecond;
                result.Add(new Selection { Session = group.Key.Session, Source = group.Key.Source,
                    FrameCount = count, IntervalCount = n, ValidSeconds = seconds, AverageFps = count / seconds,
                    SlowMeanMs = FrameMetrics.SlowMeanMs(gaps, n, retained) });
            }
            return result;
        }
    }
}
