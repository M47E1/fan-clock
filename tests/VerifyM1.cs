using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using FanClock;

internal static class VerifyM1
{
    private static readonly DateTime Epoch = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const long Second = TimeSpan.TicksPerSecond, Ms = TimeSpan.TicksPerMillisecond;
    private const SensorSource Board = SensorSource.AsusDsts;
    private static string root;
    private static DateTime now;
    private static string Dir(string name) { return Path.Combine(root, name); }
    private static HistoryStore Open(string name) { return new HistoryStore(Dir(name), () => now); }
    private static void Check(bool passed, string label) { if (!passed) throw new Exception(label); }
    private static GameSession Game() { return new GameSession("RealGame.exe", 1234, Epoch); }
    private static string[] Csv(string folder, string name) { return File.ReadAllLines(Path.Combine(Dir(folder), name + ".csv")); }
    private static HardwareSnapshot Sample(int index)
    {
        return new HardwareSnapshot { TimestampUtc = Epoch.AddMilliseconds(500 * index), MonoMs = 500 * index,
            CpuTempC = Reading.Temperature(index == 610 || index == 611 ? 99 : 70, Board),
            CpuPowerW = Reading.CpuPower(18, SensorSource.LibreHardwareMonitor), CpuFanRpm = Reading.Fan(4600, Board),
            GpuTempC = Reading.Temperature(68, SensorSource.Nvml), GpuPowerW = Reading.GpuPower(35, 40),
            GpuFanRpm = Reading.Fan(4700, Board), GpuState = GpuState.Active };
    }

    private static void A10()
    {
        var end = Epoch.AddSeconds(600);
        using (var store = Open("hardware"))
        {
            for (int i = 0; i < 1200; i++)
            {
                now = Epoch.AddMilliseconds(500 * i);
                store.Append(Sample(i));
                if (i == 610) store.Log(now, EventKind.SessionSwitch);
            }
            now = end;
            var series = store.Hardware(Epoch, end).ToArray();
            Check(series.Length == 1200 && series.Count(s => s.CpuTempC.Value == 99) == 2, "1 s spike");
            Check(series.Select((s, i) => s.MonoMs == 500 * i && s.TimestampUtc == Epoch.AddMilliseconds(500 * i) &&
                s.Metrics().All(r => r.Quality == SampleQuality.Valid)).All(x => x), "snapshot round trip");
            Check(store.Events(Epoch, end).Single().TimestampUtc == series[610].TimestampUtc, "event time");
            CsvExporter.Export(store, Dir("export"), Epoch, end, false);
            var csv = Csv("export", "hardware");
            Check(csv.Length == 1201 && csv[611].Contains(",99,AsusDsts,Valid") &&
                Csv("export", "events")[1].EndsWith(",SessionSwitch"), "hardware CSV");
        }
        now = Epoch.AddHours(25);
        using (var store = Open("hardware")) Check(!store.Hardware(Epoch, end).Any() &&
            Directory.GetFiles(Dir("hardware")).Length == 0, "24h startup purge");
    }

    private static void A11()
    {
        var s = Sample(0);
        Check(s.TrayReadout() == "4.7" && s.TrayReadout(true) == "70", "tray mode");
        s.GpuFanRpm = Reading.Fan(null, Board);
        Check(s.TrayReadout() == "4.6", "single fan");
        s.CpuFanRpm = Reading.Fan(0, Board);
        Check(s.TrayReadout() == "0", "stopped");
        s.CpuFanRpm = Reading.Fan(-1, Board);
        Check(s.TrayReadout() == "—", "no valid fans");
    }

    private sealed class Feed : IFrameEventSource, IFrameDelivery
    {
        // This deterministic feed emits every event strictly before Until.
        public long? UntilExclusive { get { return Until; } }
        public ulong? SwapChain { get { return null; } }
        internal long Until, Index;
        internal bool Available = true;
        internal FpsSource Mode = FpsSource.Submitted;
        public string UnavailableReason { get { return null; } }
        public bool TryStart(GameSession game) { return true; }
        public bool Drain(Action<long, FpsSource> emit)
        {
            if (!Available) return false;
            while (Index * Second / 120 < Until) emit(Index++ * Second / 120, Mode);
            return true;
        }
        public void Stop() { }
        public void Dispose() { }
    }

    private static void A19()
    {
        using (var store = Open("ticks"))
        using (var feed = new Feed())
        {
            ISensorProvider hw = new HardwareTelemetry(() => GpuState.Unavailable, null, null);
            var engine = new CaptureEngine(hw, feed, store, () => (now - Epoch).Ticks, () => now);
            int samples = 0, reads = 0;
            FrameReadout last = new FrameReadout();
            engine.HardwareUpdated += s => samples++;
            engine.FramesUpdated += r => { reads++; last = r; };
            Check(engine.Focus(Game(), Epoch, 0), "attach");
            for (int i = 0; i < 110; i++)
            {
                if (i == 10) samples = reads = 0;
                feed.Until = i * 100 * Ms;
                now = Epoch.AddTicks(feed.Until);
                engine.Tick(now, feed.Until);
                if (i == 10)
                {
                    Check(last.Fps == 120 && last.Label == "FPS*", "rolling 1 second");
                    Check(store.Select(Epoch, now).Single().AverageFps == 120 &&
                        !Directory.GetFiles(Dir("ticks"), "fc1-f-*.bin").Any(), "live selection without forced flush");
                }
            }
            Check(reads == 50 && samples == 20 && last.Low1Pct == 120, "50 frame ticks / 20 hardware ticks");
            feed.Mode = FpsSource.Displayed;
            feed.Until = 11 * Second;
            now = Epoch.AddSeconds(11);
            engine.Tick(now, feed.Until);
            Check(last.Label == "FPS" && !last.Low1Pct.HasValue, "new source resets intervals");
            feed.Until = 11200 * Ms;
            now = Epoch.AddMilliseconds(11100);
            engine.Pause(now, (now - Epoch).Ticks, EventKind.Sleep);
            Check(store.Select(Epoch.AddSeconds(11), Epoch.AddSeconds(12)).Single().FrameCount == 12,
                "drain partial tick up to, not including, sleep");
            store.Log(now.AddSeconds(1), EventKind.Wake);
            now = now.AddSeconds(2);
            engine.Tick(now, 13 * Second);
            Check(!last.Fps.HasValue && samples == 22, "sleep and no backfill");
            Check(store.Select(Epoch, now).Count == 2 && store.Events(Epoch, now).Any(e => e.Kind == EventKind.SourceChange), "split sources");
            var live = new FrameMetrics();
            live.Begin(0, FpsSource.Displayed);
            for (int i = 0; i < 120; i++) live.Add(i * Second / 120);
            for (int i = 0; i <= 12; i++) live.Add(Second + i * Second / 60);
            Check(live.Read(Second + 200 * Ms).Fps == 108, "not last-tick FPS or inclusive endpoint");
        }
        now = Epoch;
        using (var store = Open("gap"))
        using (var feed = new Feed { Until = Second })
        {
            var engine = new CaptureEngine(new HardwareTelemetry(() => GpuState.Unavailable, null, null), feed, store,
                () => (now - Epoch).Ticks, () => now);
            Check(engine.Focus(Game(), now, 0), "attach before gap");
            engine.Tick(now = Epoch.AddSeconds(1), Second);
            feed.Available = false;
            engine.Tick(now = Epoch.AddSeconds(2), 2 * Second);
            Check(store.Select(Epoch, now).Single().ValidSeconds == 1 && store.Events(Epoch, now).Any(e =>
                e.Kind == EventKind.Gap && e.TimestampUtc == Epoch.AddSeconds(1)), "cut at last good poll");
        }
    }

    private static void A20()
    {
        var game = Game();
        now = Epoch.AddSeconds(120);
        using (var store = Open("segments"))
        {
            store.BeginSegment(game, FpsSource.Displayed, Epoch);
            const long slow = 119000;
            for (int i = 0; i < 7200; i++)
            {
                long t = i <= 118 ? i * slow : 118 * slow + (i - 118) * (60 * Second - 118 * slow) / (7200 - 118);
                store.AddFrame(Epoch.AddTicks(t));
            }
            store.Log(Epoch.AddSeconds(60), EventKind.Background);
            store.BeginSegment(game, FpsSource.Displayed, Epoch.AddSeconds(80));
            for (int i = 0; i < 4600; i++) store.AddFrame(Epoch.AddTicks(80 * Second + i * 40 * Second / 4600));
            store.EndSegment(now);
            Selection r = store.Select(Epoch, now).Single();
            Check(r.FrameCount == 11800 && r.IntervalCount == 11798 && r.ValidSeconds == 100 && r.AverageFps == 118 &&
                r.SlowMeanMs == 11.9 && r.Low1Pct == 84, "118 FPS / 84 Low, 118 slow gaps");
            Check(!store.Select(Epoch.AddSeconds(60), Epoch.AddSeconds(80)).Any(), "all background");
            var clipped = store.Select(Epoch.AddSeconds(59), Epoch.AddSeconds(81)).Single();
            Check(clipped.ValidSeconds == 2 && clipped.IntervalCount == clipped.FrameCount - 2, "partial segments");
            CsvExporter.Export(store, Dir("export"), Epoch, now, false);
            Check(Csv("export", "summary")[1].EndsWith(",100,11800,11798,118,84") && Csv("export", "frames").Length == 11801, "selection CSV");
            var other = new GameSession("OtherGame.exe", game.Pid, now);
            store.BeginSegment(other, FpsSource.Displayed, now);
            for (int i = 0; i <= 100; i++) store.AddFrame(now.AddMilliseconds(i * 5 + (i == 100 ? 500 : 0)));
            now = now.AddSeconds(2);
            store.EndSegment(now);
            var all = store.Select(Epoch, now);
            Check(all.Count == 2 && all[0].Low1Pct == 84 && all[1].Session.Equals(other) && all[1].SlowMeanMs == 505, "PID reuse and true stutter");
            DateTime frozen = now;
            store.BeginSegment(other, FpsSource.Displayed, frozen);
            now = now.AddSeconds(1);
            store.AddFrame(now);
            store.EndSegment(now);
            var zero = store.Select(frozen, now).Single();
            Check(zero.ValidSeconds == 1 && zero.AverageFps == 0 && !zero.Low1Pct.HasValue, "valid zero vs no data");
        }
    }

    private static void A21()
    {
        var live = new FrameMetrics();
        live.Begin(0, FpsSource.Displayed);
        long t = 0;
        using (var store = Open("low"))
        {
            store.BeginSegment(Game(), FpsSource.Displayed, Epoch);
            for (int i = 0; i <= 1000; i++)
            {
                if (i != 0) t += (i <= 10 ? 20 : 8) * Ms;
                live.Add(t);
                store.AddFrame(Epoch.AddTicks(t));
                if (i == 99) Check(!live.Read(t + 1).Low1Pct.HasValue, "99 intervals");
            }
            Check(live.Read(t + 1).Low1Pct == 50, "initial slowest ten");
            DateTime original = Epoch.AddTicks(t + 1);
            for (int i = 0; i < 1251; i++)
            {
                t += 8 * Ms;
                live.Add(t);
                store.AddFrame(Epoch.AddTicks(t));
            }
            now = Epoch.AddTicks(t + 1);
            store.EndSegment(now);
            Check(live.Read(t + 1).Low1Pct == 125 && store.Select(Epoch, original).Single().Low1Pct == 50, "rolling vs playback");
            live.Begin(t, FpsSource.Displayed);
            Check(!live.Read(t + 1).Low1Pct.HasValue, "foreground reset");
            for (int i = 0; i <= 101; i++) live.Add(t + (i * 5 + (i >= 22 ? 10 : 0) + (i >= 36 ? 5 : 0)) * Ms);
            Check(live.Read(t + Second).Low1Pct == 80, "ceil(101/100), slowest 15 and 10 ms");
        }
    }
    private static void A22()
    {
        var game = Game();
        now = Epoch.AddMinutes(3);
        using (var store = Open("retention"))
        {
            store.Append(Sample(0));
            store.Append(Sample(240));
            store.BeginSegment(game, FpsSource.Submitted, Epoch);
            for (int i = 0; i < 120; i++) store.AddFrame(Epoch.AddSeconds(i));
            store.EndSegment(Epoch.AddMinutes(2));
            store.BeginSegment(new GameSession("Next.exe", 1234, Epoch.AddMinutes(2)), FpsSource.Submitted, Epoch.AddMinutes(2));
            store.AddFrame(Epoch.AddMinutes(2));
            store.EndSegment(now);
        }
        now = Epoch.AddHours(5);
        using (var store = Open("retention"))
        {
            Check(store.Hardware(Epoch, now).Count() == 2 && store.Select(Epoch, now)[0].Session.Equals(game), "5h local identity");
            CsvExporter.Export(store, Dir("named"), Epoch, now, false);
            CsvExporter.Export(store, Dir("anon"), Epoch, now, true);
            foreach (string file in new[] { "frames", "summary" })
            {
                Check(Csv("named", file)[1].Contains("RealGame.exe"), "named " + file);
                var data = string.Join("\n", Csv("anon", file));
                Check(data.Contains("session_01") && data.Contains("session_02") && !data.Contains(".exe") &&
                    !data.Contains(game.SessionId.ToString()) && !data.Contains(",1234,"), "anonymous " + file);
            }
        }
        now = Epoch.AddHours(6).AddSeconds(60);
        using (var store = Open("retention"))
        {
            var a = store.Select(Epoch, Epoch.AddSeconds(100)).Single();
            Check(a.FrameCount == 40 && a.IntervalCount == 39 && a.ValidSeconds == 40, "cross-boundary clip");
            now = Epoch.AddHours(6).AddMinutes(2);
            store.Rotate();
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Directory.GetFiles(Dir("retention"), "fc1-f-*.bin").Single())).Contains("RealGame.exe"), "partial file pruned");
        }
        now = Epoch.AddHours(7);
        using (var store = Open("retention"))
        {
            Check(store.Hardware(Epoch, now).Count() == 2 && store.Select(Epoch, now).Count == 0 &&
                Directory.GetFiles(Dir("retention"), "fc1-f-*.bin").Length == 0, "7h retention");
            CsvExporter.Export(store, Dir("named"), Epoch, now, false);
            Check(Csv("named", "frames").Length == 1 && Csv("named", "summary").Length == 1 &&
                !File.ReadAllText(Path.Combine(Dir("named"), "events.csv")).Contains(".exe"), "no leaked names");
        }
        now = Epoch.AddHours(24).AddSeconds(30);
        using (var store = Open("retention"))
        {
            Check(store.Hardware(Epoch, now).Single().MonoMs == 120000 && store.Events(Epoch, now).Count() == 2, "24h partial");
            now = Epoch.AddHours(25);
            store.Rotate();
            Check(!Directory.GetFiles(Dir("retention")).Any(), "25h on rotation");
        }
        using (var store = Open("retention")) Check(!store.Hardware(Epoch, now).Any() && !store.Select(Epoch, now).Any(), "25h on reopen");
    }

    private static void A23()
    {
        var hw = new HardwareTelemetry(() => GpuState.Active,
            () => new GpuSample { PowerW = 749.67, TempC = 68, DefaultLimitW = 40 }, null);
        var s = hw.Read(Epoch, 0);
        foreach (Reading r in new[] { s.GpuPowerW, Reading.GpuPower(-1, 40), Reading.GpuPower(601, 0),
            Reading.GpuPower(double.NaN, 80), Reading.CpuPower(501, Board), Reading.CpuPower(-1, Board),
            Reading.Temperature(-11, Board), Reading.Temperature(131, Board), Reading.Fan(-1, Board), Reading.Fan(20001, Board) })
            Check(!r.Value.HasValue && r.Quality == SampleQuality.Anomaly, "reject outlier");
        Check(Reading.GpuPower(750, 300).Value == 750 && Reading.GpuPower(600, 40).Value == 600 &&
            Reading.CpuPower(500, Board).Value == 500 && Reading.Temperature(-10, Board).Value == -10 &&
            Reading.Fan(20000, Board).Value == 20000, "inclusive bounds");
        using (var store = Open("anomaly"))
        {
            store.Append(s);
            now = now.AddSeconds(1);
            Check(store.Events(Epoch, now).Single().Kind == EventKind.Anomaly &&
                !store.Hardware(Epoch, now).Single().GpuPowerW.Value.HasValue, "anomaly not plotted");
            CsvExporter.Export(store, Dir("export"), Epoch, now, true);
            string line = Csv("export", "hardware")[1];
            Check(line.Contains(",,Nvml,Anomaly") && !line.Contains("749.67"), "no bad watts in CSV");
        }
    }

    private static void A24()
    {
        int calls = 0;
        var state = GpuState.SleepingD3;
        var hw = new HardwareTelemetry(() => state, () => { calls++; return new GpuSample { PowerW = 28 }; }, null);
        var s = hw.Read(Epoch, 0);
        Check(calls == 0 && s.GpuState == GpuState.SleepingD3 && s.GpuTempC.Quality == SampleQuality.Sleeping &&
            !s.GpuPowerW.Value.HasValue, "D3: zero NVML calls");
        state = GpuState.Unavailable;
        Check(hw.Read(Epoch, 1).GpuPowerW.Quality == SampleQuality.Missing && calls == 0, "unknown: fail closed");
        state = GpuState.Active;
        Check(hw.Read(Epoch, 2).GpuPowerW.Value == 28 && calls == 1, "D0 only");
        state = GpuState.SleepingD3;
        Check(hw.Read(Epoch, 3).GpuPowerW.Quality == SampleQuality.Sleeping && calls == 1, "no stale reading");
    }

    private static void A25()
    {
        const int count = 5000000;
        long baseline = GC.GetTotalMemory(true);
        long peak = baseline;
        using (var store = Open("stress"))
        {
            store.BeginSegment(Game(), FpsSource.Displayed, Epoch);
            // Exactly six hours. One slow interval per 100 frames, small deterministic timing jitter elsewhere.
            for (int i = 0; i < count; i++)
            {
                int p = i % 100;
                long ticks = i * 43200L + (p == 0 ? 0 : (100 - p) * 330 + (p == 1 ? 0 : i % 97));
                now = Epoch.AddTicks(ticks);
                store.AddFrame(now);
                if (i % 100000 == 0) peak = Math.Max(peak, GC.GetTotalMemory(false));
            }
            now = Epoch.AddHours(6);
            store.EndSegment(now);
        }
        long bytes = Directory.GetFiles(Dir("stress")).Sum(f => new FileInfo(f).Length);
        Check(Directory.GetFiles(Dir("stress"), "fc1-f-*.bin").Length == 72, "72 chunks");
        using (var store = Open("stress"))
        {
            var sw = Stopwatch.StartNew();
            var r = store.Select(Epoch, now).Single();
            sw.Stop();
            peak = Math.Max(peak, GC.GetTotalMemory(false));
            Console.WriteLine("A25: {0} frames, disk={1} B, managed delta={2} B, full Select={3:F3} ms, Low={4}",
                r.FrameCount, bytes, peak - baseline, sw.Elapsed.TotalMilliseconds, r.Low1Pct);
            Check(r.FrameCount == count && r.IntervalCount == count - 1 && r.ValidSeconds == 21600 &&
                r.SlowMeanMs == 7.587 && r.Low1Pct == 132, "stress selection");
            Check(bytes < 80000000 && peak - baseline < 150000000 && sw.Elapsed.TotalMilliseconds < 150, "A25 budgets");
        }
    }

    private static void A26()
    {
        foreach (string name in new[] { "dwm.exe", "Chrome", "Discord.EXE", "steam", "EpicGamesLauncher", @"C:\app\FanClock.exe" })
            Check(!GameSession.CanAutoTarget(name), "excluded: " + name);
        Check(GameSession.CanAutoTarget("RealGame.exe"), "game candidate");
        var exe = typeof(HistoryStore).Assembly;
        Check(Environment.Is64BitProcess && new FileInfo(exe.Location).Length < 250000 &&
            exe.GetReferencedAssemblies().All(a => a.Name == "mscorlib" || a.Name.StartsWith("System") || new[] { "WindowsBase", "PresentationCore", "PresentationFramework" }.Contains(a.Name)), "standalone core");
    }

    private static int Main()
    {
        string basePath = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
        root = Path.GetFullPath(Path.Combine(basePath, "test-" + Guid.NewGuid().ToString("N")));
        if (!root.StartsWith(basePath + "test-", StringComparison.OrdinalIgnoreCase) || Directory.Exists(root)) return 2;
        Directory.CreateDirectory(root);
        try
        {
            foreach (Action test in new Action[] { A10, A11, A19, A20, A21, A22, A23, A24, A25, A26 })
            {
                now = Epoch;
                test();
                Console.WriteLine("PASS " + test.Method.Name);
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { Directory.Delete(root, true); }
    }
}
