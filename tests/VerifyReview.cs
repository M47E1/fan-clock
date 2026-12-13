using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FanClock;

internal static class VerifyReview
{
    private const long Ms = TimeSpan.TicksPerMillisecond;
    private static readonly DateTime Epoch = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime End = Epoch.AddHours(1);
    private static readonly GameSession Game = new GameSession("Racer.exe", 321, Epoch.AddMinutes(-1));
    private static string root;
    private static string Dir(string name) { return Path.Combine(root, name); }
    private static void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); }

    private sealed class Feed : IFrameEventSource, IFrameDelivery
    {
        internal int Starts, Stops, Polls;
        internal readonly PresentStream Stream = new PresentStream();
        internal Func<GameSession,bool> Start = g => g.Equals(Game);
        internal Func<Action<long,FpsSource>,bool> Poll = emit => true;
        internal Action Closed = delegate { };
        public long? UntilExclusive { get; set; }
        public ulong? SwapChain { get { return Stream.Primary; } }
        public string UnavailableReason { get { return "test outage"; } }
        public bool TryStart(GameSession game) { Starts++; return Start(game); }
        public bool Drain(Action<long,FpsSource> emit) { Polls++; return Poll(emit); }
        public void Stop() { Stops++; Stream.Reset(); }
        public void Dispose() { Closed(); }
    }

    private sealed class Rig : IDisposable
    {
        internal readonly Feed Feed = new Feed();
        internal readonly HistoryStore Store;
        internal readonly CaptureEngine Engine;
        internal GpuState Power = GpuState.Active;
        internal long Mono;
        internal FrameReadout Last;
        internal Rig(string folder)
        {
            Store = new HistoryStore(Dir(folder), () => End);
            Engine = new CaptureEngine(Hardware(null), Feed, Store, () => Mono, () => Epoch.AddTicks(Mono), () => Power);
            Engine.FramesUpdated += f => Last = f;
        }
        internal void Attach() { Check(Engine.Focus(Game, Epoch, 0), "attach"); }
        internal void Tick(int ms)
        {
            Mono = ms * Ms;
            Engine.Tick(Epoch.AddTicks(Mono), Mono);
        }
        internal void Batch(int start, int end, bool confirmed = true)
        {
            Feed.UntilExclusive = confirmed ? (long?)(end * Ms) : null;
            Feed.Poll = emit => {
                for (int i = start; i < end; i += 10) emit(i * Ms, FpsSource.Displayed);
                return true;
            };
        }
        internal Selection Row { get { return Store.Select(Epoch, End).Single(); } }
        internal bool Logged(EventKind kind) { return Store.Events(Epoch, End).Any(e => e.Kind == kind); }
        public void Dispose() { Store.Dispose(); Feed.Dispose(); }
    }

    private static HardwareTelemetry Hardware(Action<HardwareSnapshot> read)
    {
        return new HardwareTelemetry(() => GpuState.Unavailable, null, read);
    }

    private static void SoftwareOnly()
    {
        AppHost.ConfigureRendering();
        Check(System.Windows.Media.RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly, "WPF mode");
    }

    private static void D3Gate()
    {
        using (var bridge = new PresentMonBridge(() => GpuState.SleepingD3))
            Check(!bridge.TryStart(Game) && bridge.UnavailableReason == PresentMonBridge.Sleeping, "D3 before service lookup");
        using (var r = new Rig("power"))
        {
            r.Power = GpuState.SleepingD3;
            Check(!r.Engine.Focus(Game, Epoch, 0) && r.Feed.Starts == 0, "no D3 start");
            r.Power = GpuState.Active;
            r.Tick(2000);
            Check(r.Engine.Tracking && r.Feed.Starts == 1, "D0 start");
            r.Batch(2000, 2200);
            r.Tick(2200);
            r.Power = GpuState.SleepingD3;
            r.Tick(2400);
            Check(!r.Engine.Tracking && r.Feed.Stops == 1 && r.Feed.Polls == 2 && r.Row.FrameCount == 20 &&
                r.Engine.UnavailableReason == PresentMonBridge.Sleeping && r.Logged(EventKind.Gap), "stop before D3 poll");
            r.Power = GpuState.Unavailable;
            r.Tick(4400);
            Check(r.Engine.Tracking && r.Feed.Starts == 2, "no NVIDIA still permitted");
        }
    }

    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    private static void OverlayInput()
    {
        const int passive = 0x80000 | 0x20 | 0x08000000 | 0x80;
        Check(GameOverlay.Styles(false, false) == (passive | 8 | 0x200000), "DComp topmost flags");
        foreach (bool fallback in new[] { false, true })
        using (var overlay = new GameOverlay())
        {
            Check(overlay.Render(IntPtr.Zero, new System.Drawing.Rectangle(-10000,-10000,800,600),
                new Settings(), new[] { "FPS 100", "CPU 7W", "GPU 18W" }, true, fallback), overlay.LastError);
            IntPtr hwnd = overlay.Handle;
            int ex = GetWindowLongW(hwnd, -20);
            Check((ex & passive) == passive && (ex & 8) == 0, "hidden HWND input flags");
            bool direct = overlay.BackendName == "DirectComposition";
            Check((ex & 0x200000) == (direct ? 0x200000 : 0) && (!fallback || !direct), "backend HWND styles");
            Check(SendMessageW(hwnd, 0x84, IntPtr.Zero, IntPtr.Zero).ToInt32() == -1, "HTTRANSPARENT");
            Check(SendMessageW(hwnd, 0x21, IntPtr.Zero, IntPtr.Zero).ToInt32() == 3, "MA_NOACTIVATE");
            Console.WriteLine("R03: {0} hidden ExStyle=0x{1:X8}, HTTRANSPARENT, MA_NOACTIVATE", overlay.BackendName, ex);
        }
    }

    private static void PositiveGame()
    {
        foreach (string name in new[] { "Notepad.exe", "EXCEL", "Code", "devenv", "WINWORD", "powerpnt", "Discord", "chrome" })
            Check(!GameSession.ConfirmGame(name, true, true) && !GameSession.ConfirmGame(name, null, true), name);
        Check(!GameSession.ConfirmGame("Editor", GameSession.HasGraphics(new[] { "user32.dll" }), true), "no 3D evidence");
        Check(!GameSession.HasGraphics(new[] { "d3d11.dll", "chrome_elf.dll" }) &&
            !GameSession.HasGraphics(new[] { "wpfgfx_v0400.dll", "d3d9.dll" }), "desktop compositor only");
        Check(!GameSession.ConfirmGame("Editor", null, false) && GameSession.ConfirmGame("Racer", null, true), "access denied");
        foreach (string dll in new[] { "D3D11.DLL", "d3d12.dll", "d3d9.dll", "vulkan-1.dll", "opengl32.dll" })
            Check(GameSession.ConfirmGame("Racer", GameSession.HasGraphics(new[] { dll }), false), dll);
        using (var r = new Rig("lock"))
        {
            var editor = new GameSession("Code.exe", 44, Epoch);
            r.Feed.Start = g => g == editor;
            Check(!r.Engine.Focus(editor, Epoch, 0) && r.Feed.Starts == 0 &&
                r.Engine.Focus(editor, Epoch, 0, true), "manual override only");
        }
    }

    private static void SwapChain()
    {
        using (var r = new Rig("swap"))
        {
            r.Attach();
            int time = 0;
            Action<int[],int> push = (chains, ms) => {
                bool sent = false;
                r.Feed.Poll = emit => r.Feed.Stream.Drain(rows => {
                    if (sent) return 0;
                    sent = true;
                    foreach (int c in chains)
                        rows.Add(new PresentRow { Chain = (ulong)c, Time = time++ * 10 * Ms, Delay = 0 });
                    return chains.Length;
                }, emit);
                r.Tick(ms);
            };
            push(new[] { 1, 1, 2, 2 }, 200); // splash + new game in a single drain
            Check(r.Row.FrameCount == 4 && r.Row.IntervalCount == 2, "disjoint switch");
            push(new[] { 2, 3, 2, 3, 3, 3 }, 400);
            Check(r.Feed.SwapChain == 3 && r.Row.FrameCount == 8 && r.Row.IntervalCount == 5, "active primary wins");
            push(new[] { 4, 4 }, 600);
            Check(r.Feed.SwapChain == 4 && r.Row.FrameCount == 10 && r.Row.IntervalCount == 6 &&
                r.Logged(EventKind.SourceChange), "retire stale primary without bridging");
        }
    }

    private static void ShortBatch()
    {
        var stream = new PresentStream();
        var batches = new Queue<int>(new[] { 255, 255, 1, 0 });
        int time = 0, frames = 0;
        Check(stream.Drain(rows => {
            int n = batches.Dequeue();
            for (int i = 0; i < n; i++) rows.Add(new PresentRow { Chain = 5, Time = time++, Delay = -1 });
            return n;
        }, (t, f) => Check(f == FpsSource.Submitted && t == frames++, "backlog order")) &&
            batches.Count == 0 && frames == 511, "Batch - 1 must not terminate drain");
        int calls = 0;
        stream.Drain(rows => { calls++; return 1; }, delegate { });
        Check(calls == 64, "bounded drain");
        calls = 0;
        Check(!stream.Drain(rows => {
            if (calls++ > 0) return -1;
            rows.Add(new PresentRow { Chain = 5, Time = time, Delay = -1 });
            return 1;
        }, delegate { frames++; }) && frames == 512, "retain good batch before error");
    }

    private static void Watermark()
    {
        using (var r = new Rig("lag"))
        {
            r.Attach();
            r.Batch(0, 1200, false);
            r.Tick(1400);
            double end = r.Row.ValidSeconds;
            Check(r.Last.Fps == 100 && end > 1.19 && end < 1.191, "late delivery window");
            r.Batch(0, 0, false);
            r.Tick(1800);
            Check(r.Last.Fps == 100 && r.Row.ValidSeconds == end, "successful empty poll is not proof");
            r.Tick(2400);
            Check(!r.Last.Fps.HasValue && r.Row.ValidSeconds == end, "stale not zero");
            r.Batch(1200, 2400, false);
            r.Tick(2600);
            Check(r.Last.Fps == 100 && r.Row.IntervalCount == 239, "late frames admitted");
            r.Batch(3600, 3600);
            r.Tick(3600);
            Check(r.Last.Fps == 0 && r.Row.ValidSeconds == 3.6, "explicit zero-frame watermark");
        }
        using (var r = new Rig("empty-tail"))
        {
            r.Attach();
            r.Batch(0, 1200, false);
            r.Tick(1400);
            r.Batch(0, 0, false);
            r.Engine.Pause(Epoch.AddSeconds(5), 5000 * Ms, EventKind.Background);
            Check(r.Row.FrameCount == 120 && r.Row.ValidSeconds == (1190 * Ms + 1) / (double)TimeSpan.TicksPerSecond,
                "empty pre-stop drain must not bill undelivered time");
        }
    }

    private static void Monotonic()
    {
        foreach (int jump in new[] { -3, 3 })
        using (var r = new Rig("clock" + jump))
        {
            r.Feed.Start = g => { r.Mono = 2000 * Ms; return true; };
            r.Attach();
            r.Batch(0, 2800);
            r.Tick(2800);
            r.Batch(2800, 3200);
            r.Engine.Pause(Epoch.AddHours(jump), 3000 * Ms, EventKind.Background);
            Check(r.Row.ValidSeconds == 1 && r.Row.FrameCount == 100 && r.Row.AverageFps == 100 &&
                !r.Store.Select(Epoch, Epoch.AddSeconds(2)).Any(), "exclude start latency and UTC jump");
            Check(r.Store.Events(Epoch, End).Single(e => e.Kind == EventKind.Background).TimestampUtc == Epoch.AddSeconds(3),
                "monotonic pause projection");
        }
    }

    private static void Reconnect()
    {
        using (var r = new Rig("retry"))
        {
            r.Attach();
            r.Batch(0, 1000);
            r.Tick(1000);
            r.Feed.Poll = emit => false;
            r.Tick(1200);
            Check(r.Engine.HasTarget && !r.Engine.Tracking && r.Logged(EventKind.Gap), "transient failure");
            r.Tick(3000);
            Check(r.Feed.Starts == 1, "backoff");
            var recycled = new GameSession(Game.ProcessName, Game.Pid, Epoch);
            r.Feed.Start = g => TargetSelection.Matches(g, recycled);
            r.Tick(3200);
            Check(!r.Engine.Tracking && r.Feed.Starts == 2, "reject recycled PID");
            r.Feed.Start = g => g == Game;
            r.Batch(1000, 5200);
            r.Tick(5200);
            Check(r.Engine.Tracking && r.Feed.Starts == 3, "reconnect original target");
            r.Batch(5200, 6200);
            r.Tick(6200);
            Check(r.Row.ValidSeconds == 2 && r.Row.FrameCount == 200 && r.Row.IntervalCount == 198, "no gap backfill");
            r.Feed.Poll = emit => false;
            r.Tick(6400);
            r.Engine.Pause(Epoch.AddSeconds(7), 7000 * Ms, EventKind.Background);
            r.Tick(9000);
            Check(!r.Engine.HasTarget && r.Feed.Starts == 3, "alt-tab cancels retry");
        }
    }

    private static void BoundedWorker()
    {
        using (var release = new ManualResetEventSlim())
        using (var done = new ManualResetEventSlim())
        {
            var timer = Stopwatch.StartNew();
            try
            {
                Check(LibreCpu.QueryTimeout.TotalMilliseconds == 500 && LibreCpu.BoundedQuery(delegate {
                    release.Wait(6000);
                    done.Set();
                    return new HardwareSnapshot();
                }) == null && timer.ElapsedMilliseconds < 3000, "WMI bounded wait");
                Check(LibreCpu.BoundedQuery(() => new HardwareSnapshot()) == null, "no queued duplicate query");
            }
            finally { release.Set(); Check(done.Wait(3000), "provider released"); }
        }
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        using (var closed = new ManualResetEventSlim())
        {
            bool background = false;
            var worker = new CaptureWorker(Dir("hang"), Hardware(s => {
                background = Thread.CurrentThread.IsBackground;
                entered.Set();
                release.Wait(8000);
            }), new Feed { Closed = closed.Set });
            worker.Start();
            try
            {
                Check(entered.Wait(3000) && background, "background sampler");
                Task queued = worker.ClearHistory();
                var timer = Stopwatch.StartNew();
                worker.Dispose();
                Check(timer.ElapsedMilliseconds < 4000 && !closed.IsSet, "bounded shutdown");
                Rejected(queued, typeof(ObjectDisposedException));
                Rejected(worker.ClearHistory(), typeof(ObjectDisposedException));
            }
            finally { release.Set(); Check(closed.Wait(3000), "worker owns queue until exit"); }
        }
    }

    private static void Rejected(Task task, Type type)
    {
        try { task.Wait(3000); }
        catch (AggregateException) { }
        Check(task.IsFaulted && task.Exception.InnerException.GetType() == type, "explicit clear rejection");
    }

    private static void ClearFailure()
    {
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        using (var worker = new CaptureWorker(Dir("fault"), Hardware(s => {
            entered.Set();
            release.Wait(5000);
            throw new IOException("broken sensor");
        }), new Feed()))
        {
            worker.Start();
            Check(entered.Wait(3000), "worker reached sensor");
            Task first = worker.ClearHistory(), second = worker.ClearHistory();
            release.Set();
            Rejected(first, typeof(InvalidOperationException));
            Rejected(second, typeof(InvalidOperationException));
            Rejected(worker.ClearHistory(), typeof(InvalidOperationException));
            Check(first.Exception.InnerException.InnerException is IOException, "failure preserved");
        }
        var unstarted = new CaptureWorker(Dir("idle"), Hardware(null), new Feed());
        Task pending = unstarted.ClearHistory();
        unstarted.Dispose();
        Rejected(pending, typeof(ObjectDisposedException));
    }

    private static void Block(HistoryStore store, int second)
    {
        DateTime t = Epoch.AddSeconds(second);
        store.BeginSegment(Game, FpsSource.Displayed, t);
        store.AddFrame(t);
        store.AddFrame(t.AddMilliseconds(10));
        store.EndSegment(t.AddMilliseconds(20));
    }

    private static void AtomicCsv()
    {
        int reads = -1;
        string target = Dir("result");
        using (var cancel = new CancellationTokenSource())
        using (var store = new HistoryStore(Dir("csv"), () => {
            if (reads > 0 && --reads == 0)
            {
                Check(!Directory.Exists(target) && Directory.GetDirectories(root, ".FanClock-*.partial").Length == 1,
                    "only staging is visible mid-export");
                cancel.Cancel();
            }
            return End;
        }))
        {
            Block(store, 1);
            reads = 3; // hardware, events, then the frame snapshot
            try { CsvExporter.Publish(store, target, Epoch, End, true, CsvSeries.All, cancel.Token); }
            catch (OperationCanceledException) { }
            Check(cancel.IsCancellationRequested && !Directory.Exists(target) &&
                !Directory.GetDirectories(root, ".FanClock-*.partial").Any(), "cancel leaves no published set");
            CsvExporter.Publish(store, target, Epoch, End, true, CsvSeries.All, CancellationToken.None);
            Check(Directory.GetFiles(target).Length == 4 && File.ReadAllLines(Path.Combine(target, "frames.csv")).Length == 3 &&
                File.ReadAllText(Path.Combine(target, "summary.csv")).Contains("session_01"), "complete set");
            bool collision = false;
            try { CsvExporter.Publish(store, target, Epoch, End, false, CsvSeries.All, CancellationToken.None); }
            catch (IOException) { collision = true; }
            Check(collision && !File.ReadAllText(Path.Combine(target, "frames.csv")).Contains(Game.ProcessName) &&
                !Directory.GetDirectories(root, ".FanClock-*.partial").Any(), "never replace existing output");
        }
    }

    private static void TimerJitter()
    {
        int n = 0;
        var board = Hardware(s => {
            s.CpuFanRpm = Reading.Fan(n == 610 || n == 611 ? 5100 : 1700, SensorSource.AsusDsts);
            n++;
        });
        string path = Dir("jitter");
        // 601 samples land in the first chunk. Reopen in the middle of the second.
        for (int start = 0; start < 1200; start += 800)
        using (var store = new HistoryStore(path, () => End))
        {
            var engine = new CaptureEngine(board, new Feed(), store);
            for (int i = start; i < Math.Min(start + 800, 1200); i++)
            {
                long ms = i * 500 + (i == 600 || i % 2 == 1 ? -12 : 12);
                engine.Tick(Epoch.AddMilliseconds(ms), ms * Ms);
            }
        }
        using (var store = new HistoryStore(path, () => End))
        {
            var samples = store.Hardware(Epoch, End).ToArray();
            Check(n == 1200 && samples.Length == n && samples.Select(s => s.TimestampUtc).Distinct().Count() == n,
                "600 seconds without collisions");
            Check(samples.Count(s => s.CpuFanRpm.Value == 5100) == 2 && samples[610].CpuFanRpm.Value == 5100 &&
                samples[611].CpuFanRpm.Value == 5100, "one-second peak");
        }
    }

    private static void TornTail()
    {
        string path = Dir("recovery");
        using (var store = new HistoryStore(path, () => End)) { Block(store, 0); Block(store, 1); }
        string file = Directory.GetFiles(path, "fc1-f-*.bin").Single();
        long size = new FileInfo(file).Length;
        using (var f = File.OpenWrite(file)) f.SetLength(size - 2);
        using (var store = new HistoryStore(path, () => End))
        {
            Block(store, 2);
            Check(new FileInfo(file).Length == size, "truncate incomplete payload");
            using (var f = File.Open(file, FileMode.Append)) f.Write(new byte[9], 0, 9);
            Block(store, 3); // length mismatch invalidates the cached end as well
        }
        using (var store = new HistoryStore(path, () => End))
        {
            var row = store.Select(Epoch, End).Single();
            Check(row.FrameCount == 6 && row.IntervalCount == 3 && new FileInfo(file).Length == size / 2 * 3,
                "old and new complete blocks survive");
            foreach (int i in new[] { 0, 2, 3 })
                Check(store.Select(Epoch.AddSeconds(i), Epoch.AddSeconds(i + 1)).Single().FrameCount == 2, "segment " + i);
            Check(!store.Select(Epoch.AddSeconds(1), Epoch.AddSeconds(2)).Any(), "torn block excluded");
        }
    }

    private static void LoaderAndTip()
    {
        using (var bridge = new PresentMonBridge(() => GpuState.Unavailable))
        {
            string dll = Path.Combine(Environment.SystemDirectory, "kernel32.dll");
            var module = bridge.Loader(dll);
            bridge.Stop();
            Check(ReferenceEquals(module, bridge.Loader(dll)), "one module across stops");
        }
        var sample = new HardwareSnapshot { CpuFanRpm = Reading.Fan(20000, SensorSource.AsusDsts),
            GpuFanRpm = Reading.Fan(19999, SensorSource.AsusDsts), CpuTempC = Reading.Temperature(130, SensorSource.AsusDsts),
            CpuPowerW = Reading.CpuPower(500, SensorSource.LibreHardwareMonitor), GpuPowerW = Reading.GpuPower(600, 80),
            GpuTempC = Reading.Temperature(129, SensorSource.Nvml), GpuState = GpuState.Active };
        string tip = TrayController.Tip(sample);
        Check(tip.Length <= 63 && tip.Contains("DSTS"), "compact source hint");
        sample.GpuPowerW = Reading.GpuPower(749.67, 80);
        tip = TrayController.Tip(sample);
        Check(tip.Length <= 63 && tip.Contains("异常") && !tip.Contains("749"), "anomaly hint");
    }

    private static void StickyPrimary()
    {
        using (var r = new Rig("sticky"))
        {
            r.Attach();
            Action<int,ulong[]> poll = (ms, chains) => {
                bool sent = false;
                r.Feed.Poll = emit => r.Feed.Stream.Drain(rows => {
                    if (sent) return 0;
                    sent = true;
                    for (int i = 0; i < chains.Length; i++)
                        rows.Add(new PresentRow { Chain = chains[i], Time = (ms - 50 + i * 10) * Ms });
                    return chains.Length;
                }, emit);
                r.Tick(ms);
            };
            for (int i = 1; i <= 6; i++)
            {
                poll(i * 200, new ulong[] { 1, 1, 1, 2 });
                Check(r.Feed.SwapChain == 1 && r.Row.FrameCount == i * 3 &&
                    r.Row.IntervalCount == i * 3 - 1 && !r.Logged(EventKind.SourceChange), "ignore trailing auxiliary");
            }
            poll(1400, new ulong[] { 2 });
            poll(1600, new ulong[] { 2, 2 });
            Check(r.Feed.SwapChain == 1 && r.Row.FrameCount == 18, "primary grace period");
            poll(1800, new ulong[] { 2, 2, 2 });
            Check(r.Feed.SwapChain == 2 && r.Row.FrameCount == 21 && r.Row.IntervalCount == 19 &&
                r.Store.Events(Epoch, End).Count(e => e.Kind == EventKind.SourceChange) == 1, "one stale takeover");
        }
    }

    private static void FirstConsumeAnchor()
    {
        using (var r = new Rig("cursor"))
        {
            r.Attach();
            r.Tick(200);
            r.Batch(500, 1510, false);
            r.Tick(1600);
            Check(!r.Store.Select(Epoch, Epoch.AddMilliseconds(500)).Any() && r.Last.Fps == 100 &&
                r.Row.FrameCount == 101 && r.Row.ValidSeconds == 1.0000001, "skip initial cursor prefix");
            r.Feed.Poll = emit => false;
            r.Tick(1800);
            r.Batch(0, 0, false);
            r.Tick(3800);
            r.Batch(4300, 4510, false);
            r.Tick(4600);
            Check(!r.Store.Select(Epoch.AddMilliseconds(3800), Epoch.AddMilliseconds(4300)).Any() &&
                r.Row.FrameCount == 122, "skip reconnect prefix");
        }
        using (var r = new Rig("covered"))
        {
            r.Attach();
            r.Batch(500, 500);
            r.Tick(500);
            r.Batch(500, 1000);
            r.Tick(1000);
            Check(r.Row.ValidSeconds == 1 && r.Row.AverageFps == 50, "explicitly covered zero-frame prefix counts");
        }
    }

    private static void FocusTimestamp()
    {
        long loss = ForegroundTracker.EventTicks(unchecked((uint)-100), 300, 1200 * Ms);
        Check(loss == 800 * Ms && ForegroundTracker.EventTicks(0, 7000, 9000 * Ms) == 4000 * Ms,
            "wrap-safe, bounded WinEvent age");
        using (var r = new Rig("focus"))
        {
            r.Attach();
            r.Batch(0, 1200);
            r.Tick(1200);
            r.Batch(1200, 1400);
            r.Engine.Pause(Epoch.AddMilliseconds(1400), loss, EventKind.Background);
            Check(r.Row.FrameCount == 80 && r.Row.ValidSeconds == 0.8 &&
                !r.Store.Select(Epoch.AddTicks(loss), End).Any(), "discard already polled post-loss frames");
        }

        // Publish a loss while the worker is blocked inside its first drain.
        string path = Dir("queued");
        using (var entered = new ManualResetEventSlim())
        using (var resume = new ManualResetEventSlim())
        using (var done = new ManualResetEventSlim())
        {
            var feed = new Feed { Closed = done.Set };
            long t = 0;
            feed.Poll = emit => {
                if (feed.Polls > 1) return true;
                t = FrameMetrics.NowTicks();
                entered.Set();
                resume.Wait(5000);
                emit(t, FpsSource.Displayed);
                emit(t + Ms, FpsSource.Displayed);
                emit(t + 2 * Ms, FpsSource.Submitted);
                return true;
            };
            using (var worker = new CaptureWorker(path, Hardware(null), feed))
            {
                worker.Change(Game, false, EventKind.Background);
                worker.Start();
                Check(entered.Wait(3000), "entered drain");
                Check(SpinWait.SpinUntil(() => FrameMetrics.NowTicks() > t + 3 * Ms, 2000), "delayed UI callback");
                worker.Change(null, false, EventKind.Background, t + Ms);
                resume.Set();
                Check(SpinWait.SpinUntil(() => Volatile.Read(ref feed.Stops) == 1, 3000), "pause reached worker");
            }
            Check(done.IsSet, "worker closed");
        }
        DateTime now = DateTime.UtcNow.AddMinutes(1);
        using (var store = new HistoryStore(path, () => now))
            Check(store.Select(now.AddMinutes(-2), now).Single().FrameCount == 1 &&
                !store.Events(now.AddMinutes(-2), now).Any(e => e.Kind == EventKind.SourceChange), "queued cutoff before mode change");
    }

    private static void PauseBeforeSegment()
    {
        using (var r = new Rig("early-pause"))
        {
            r.Attach();
            r.Batch(800, 1000, false);
            r.Tick(1000);
            r.Engine.Pause(Epoch.AddSeconds(1), 600 * Ms, EventKind.Background);
            Check(!r.Store.Select(Epoch, End).Any() && !r.Engine.Tracking, "early pause discards entire late segment");
            r.Attach();
            r.Batch(1200, 1300, false);
            r.Tick(1400);
            r.Engine.Pause(Epoch.AddSeconds(2), 1200 * Ms, EventKind.Sleep);
            Check(!r.Store.Select(Epoch, End).Any(), "equal start is empty");
            r.Attach();
            r.Batch(1500, 1700, false);
            r.Tick(1800);
            Check(r.Row.FrameCount == 20 && r.Row.IntervalCount == 19, "reuse without pending tail");
        }
    }

    private static void SilentServiceCrash()
    {
        bool running = true;
        int checks = 0;
        using (var r = new Rig("silent"))
        using (var bridge = new PresentMonBridge(() => GpuState.Active, () => r.Mono, () => { checks++; return running; }))
        {
            r.Feed.Start = g => running && g == Game;
            r.Feed.Poll = emit => bridge.DrainRows(rows => 0, emit);
            r.Attach();
            for (int ms = 0; ms < 2000; ms += 200) r.Tick(ms);
            Check(checks == 0, "no early service probes");
            r.Tick(2000);
            r.Tick(2200);
            Check(checks == 1 && r.Engine.Tracking, "quiet but healthy");
            bool sent = false;
            r.Feed.Poll = emit => bridge.DrainRows(rows => {
                if (sent) return 0;
                sent = true;
                rows.Add(new PresentRow { Chain = 1, Time = 2300 * Ms });
                return 1;
            }, emit);
            r.Tick(2400);
            running = false;
            for (int ms = 2600; ms < 4600; ms += 200) r.Tick(ms);
            Check(checks == 1 && r.Engine.Tracking, "real batch restarted idle timer");
            r.Tick(4600);
            Check(checks == 2 && !r.Engine.Tracking && r.Engine.HasTarget && r.Logged(EventKind.Gap) &&
                bridge.UnavailableReason.Contains("PresentMon"), "silent service loss");
            running = true;
            r.Tick(6400);
            Check(r.Feed.Starts == 1, "backoff after silent loss");
            r.Tick(6600);
            Check(r.Engine.Tracking && r.Feed.Starts == 2 && checks == 2, "service recovery");
        }
    }

    private static void ErrorClearsStale()
    {
        var live = new AppHost.LiveReadings {
            Sample = new HardwareSnapshot { CpuTempC = Reading.Temperature(78, SensorSource.AsusDsts),
                CpuFanRpm = Reading.Fan(4700, SensorSource.AsusDsts), GpuState = GpuState.Active,
                GpuPowerW = Reading.GpuPower(58, 80) },
            Fps = new FrameReadout { Fps = 118, Low1Pct = 84 }
        };
        bool visible = true, refreshed = false;
        string badge = live.Sample.TrayReadout();
        live.Fail("fatal", () => visible = false, sample => badge = sample.TrayReadout(), () => {
            refreshed = !visible && badge == "—" && live.Error == "fatal" && live.Sample.GpuState == GpuState.Unavailable &&
                live.Sample.Metrics().All(m => !m.Value.HasValue && m.Quality == SampleQuality.Missing) &&
                !live.Fps.Fps.HasValue && !live.Fps.Low1Pct.HasValue;
        });
        Check(refreshed && live.Sample.TrayReadout(true) == "—" &&
            CompactLayout.Lines(live.Sample, live.Fps, true).All(line => line.Contains("—")), "clear before repaint");
    }

    private static void ExportCancelCleanup()
    {
        foreach (string scenario in new[] { "cancel", "timeout", "locked" })
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            bool stall = scenario != "cancel";
            string target = Dir("output-" + scenario);
            var job = new CsvExporter.Job(target);
            int reads = -1;
            using (var store = new HistoryStore(Dir("slow-" + scenario), () => {
                if (reads > 0 && --reads == 0)
                {
                    entered.Set();
                    if (stall) release.Wait(6000);
                    else SpinWait.SpinUntil(() => job.Token.IsCancellationRequested, 6000);
                }
                return End;
            }))
            {
                Block(store, 0);
                Block(store, 301);
                // Stall in the history read between batches, after output has begun.
                reads = stall ? 3 : 2;
                Task task = job.Start(store, Epoch, End, false, CsvSeries.All);
                try
                {
                    Check(entered.Wait(3000) && Directory.GetDirectories(root, ".FanClock-*.partial").Length == 1,
                        "staging in progress");
                    if (scenario == "locked")
                    {
                        string stage = Directory.GetDirectories(root, ".FanClock-*.partial").Single();
                        using (File.OpenRead(Path.Combine(stage, "events.csv")))
                        {
                            Check(!job.Stop(10), "locked output must block normal exit");
                            release.Set();
                            Check(SpinWait.SpinUntil(() => task.IsCompleted, 3000) && task.IsFaulted &&
                                job.CleanupPending, "retain failed cleanup for retry");
                        }
                        Check(job.Stop() && !job.CleanupPending && !Directory.Exists(stage) &&
                            !Directory.Exists(target), "retry cleanup after unlock");
                        continue;
                    }
                    var timer = Stopwatch.StartNew();
                    Check(job.Stop(stall ? 10 : 3000) && timer.ElapsedMilliseconds < 2000, "bounded export stop");
                    Check(task.IsCompleted != stall && !Directory.Exists(target) &&
                        !Directory.GetDirectories(root, ".FanClock-*.partial").Any(), "cleanup before exit including timeout");
                }
                finally { release.Set(); }
                Check(SpinWait.SpinUntil(() => task.IsCompleted, 3000) && task.IsCanceled &&
                    !Directory.GetDirectories(root, ".FanClock-*.partial").Any(), "late worker cannot republish");
            }
        }
    }

    [STAThread]
    private static int Main()
    {
        string bin = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
        root = Path.GetFullPath(Path.Combine(bin, "review-" + Guid.NewGuid().ToString("N")));
        if (!root.StartsWith(bin + "review-", StringComparison.OrdinalIgnoreCase) || Directory.Exists(root)) return 2;
        Directory.CreateDirectory(root);
        try
        {
            int i = 0;
            foreach (Action test in new Action[] { SoftwareOnly, D3Gate, OverlayInput, PositiveGame, SwapChain,
                ShortBatch, Watermark, Monotonic, Reconnect, BoundedWorker, ClearFailure, AtomicCsv, TimerJitter,
                TornTail, LoaderAndTip, StickyPrimary, FirstConsumeAnchor, FocusTimestamp, PauseBeforeSegment,
                SilentServiceCrash, ErrorClearsStale, ExportCancelCleanup })
            {
                test();
                Console.WriteLine("PASS R{0:D2} {1}", ++i, test.Method.Name);
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { Directory.Delete(root, true); }
    }
}
