using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FanClock;

internal static class VerifyM2
{
    private static string root;
    private static readonly DateTime Start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static void Check(bool ok, string label) { if (!ok) throw new Exception(label); }

    private static void Concurrency()
    {
        const int batches = 80, batch = 2000;
        var end = Start.AddSeconds(800);
        var game = new GameSession("Game.exe", 73, Start);
        using (var store = new HistoryStore(root, () => end))
        using (var ready = new Barrier(3))
        {
            store.BeginSegment(game, FpsSource.Displayed, Start);
            Action sync = () => Check(ready.SignalAndWait(5000), "worker timeout");
            var writer = Task.Run(delegate {
                for (int b = 0; b < batches; b++)
                {
                    sync();
                    int first = b * batch;
                    for (int i = first; i < first + batch; i++)
                        store.AddFrame(Start.AddTicks(i * 50000L));
                    var t = Start.AddSeconds(b * 10);
                    store.Append(new HardwareSnapshot { TimestampUtc = t, MonoMs = b * 10000, CpuTempC = Reading.Temperature(55, SensorSource.AsusDsts) });
                    store.Log(t, EventKind.SourceChange);
                    store.FlushThrough(t.AddSeconds(10));
                    if (b % 8 == 0) store.Rotate();
                }
                store.EndSegment(end);
            });
            Action read = delegate {
                int last = 0;
                for (int b = 0; b < batches; b++)
                {
                    sync();
                    var list = store.Select(Start, end);
                    if (list.Count > 0)
                    {
                        var r = list.Single();
                        Check(r.FrameCount >= last && r.FrameCount >= b * batch && r.FrameCount <= (b+1) * batch, "torn count");
                        last = r.FrameCount;
                        Check(r.IntervalCount == last - 1 && r.Session.Equals(game), "torn intervals");
                        if (r.IntervalCount >= 100) Check(r.SlowMeanMs == 5 && r.Low1Pct == 200, "torn offsets");
                    }
                    else Check(b == 0, "lost frames");
                    Check(store.Hardware(Start,end).Select((s,i) => s.MonoMs == i * 10000 && s.CpuTempC.Value == 55).All(x => x), "hardware snapshot");
                    Check(store.Events(Start,end).Count(e => e.Kind == EventKind.SourceChange) >= b, "event snapshot");
                }
            };
            Task.WaitAll(writer, Task.Run(read), Task.Run(read));
            var full = store.Select(Start,end).Single();
            Check(full.FrameCount == batches * batch && full.AverageFps == 200 && full.Low1Pct == 200, "final count");
        }
        using (var store = new HistoryStore(root, () => end))
            Check(store.Select(Start,end).Single().FrameCount == batches * batch && store.Hardware(Start,end).Count() == batches, "reopen");
    }

    private static void A15()
    {
        var s = new HardwareSnapshot { CpuPowerW = Reading.CpuPower(7.9, SensorSource.LibreHardwareMonitor),
            GpuPowerW = Reading.GpuPower(18, 40), CpuTempC = Reading.Temperature(74, SensorSource.AsusDsts),
            GpuTempC = Reading.Temperature(68, SensorSource.Nvml), GpuState = GpuState.Active };
        var fps = new FrameReadout { Fps = 118, Low1Pct = 84 };
        var rows = CompactLayout.Lines(s, fps, true);
        Check(rows[0] == "FPS 118  1% Low 84" && rows[1].Contains("7.9W") && rows[1].Contains("74°") &&
            rows[2].Contains("18W") && rows[2].Contains("68°"), "values");
        fps.Fps = 1250;
        Check(CompactLayout.Lines(s,fps,true)[0] == "FPS 1250  1%L 84", "4 digits");
        fps.Source = FpsSource.Submitted;
        fps.Fps = 123;
        Check(CompactLayout.Lines(s,fps,true)[0] == "FPS* 123  1%L 84", "fallback");
        s.GpuState = GpuState.SleepingD3;
        s.CpuPowerW = Reading.CpuPower(10, SensorSource.LibreHardwareMonitor);
        rows = CompactLayout.Lines(s,fps,false);
        Check(rows[0] == "" && rows[1].Contains("10W") && rows[2].Contains("休眠") && !rows[2].Contains("18W"), "sleep");
        s.GpuState = GpuState.Active;
        s.GpuPowerW = Reading.GpuPower(749.67,40);
        s.GpuTempC = Reading.Temperature(null, SensorSource.Nvml);
        rows = CompactLayout.Lines(s, new FrameReadout(), true);
        Check(rows[2].Count(c => c == '—') == 2 && !rows[2].Contains("0") && rows[0].Contains("—"), "missing/anomaly");
        Check(CompactLayout.Detail(s,fps,null).Contains("Anomaly") && CompactLayout.Detail(s,fps,null).Contains("Submitted"), "detail");
        Check(CompactLayout.Pixels(true,1) == new Size(152,60) && CompactLayout.Pixels(false,1) == new Size(152,40), "geometry");
    }

    private static void A16()
    {
        foreach (double scale in new[] { 1, 1.25, 1.5, 2 })
        {
            Rectangle work = new Rectangle(-1920, -100, 1920, 1040);
            var large = CompactLayout.Pixels(true,scale);
            var small = CompactLayout.Pixels(false,scale);
            int near = (int)(12 * scale);
            foreach (SnapEdge edge in Enum.GetValues(typeof(SnapEdge)))
            {
                var box = new Rectangle(-1000,200,large.Width,large.Height);
                if (edge == SnapEdge.Left) box.X = work.Left + near;
                if (edge == SnapEdge.Right) box.X = work.Right - large.Width - near;
                if (edge == SnapEdge.Top) box.Y = work.Top + near;
                if (edge == SnapEdge.Bottom) box.Y = work.Bottom - large.Height - near;
                var a = CompactLayout.Snap(box, "second", work, scale);
                Check(a.Edge == edge, "edge " + edge);
                var big = CompactLayout.Place(a,work,large);
                var little = CompactLayout.Place(a,work,small);
                Check(big.X == little.X && (edge == SnapEdge.Bottom ? little.Bottom == work.Bottom && big.Bottom == work.Bottom :
                    little.Top == big.Top), "resize " + edge);
                if (edge == SnapEdge.Left) Check(big.Left == work.Left, "left");
                if (edge == SnapEdge.Right) Check(big.Right == work.Right, "right");
                if (edge == SnapEdge.Top) Check(big.Top == work.Top, "top");
                if (edge == SnapEdge.None) Check(big == box, "free");
                var remaining = new Rectangle(0,0,800,600);
                Check(remaining.Contains(CompactLayout.Place(a,remaining,large)), "monitor removal");
            }
        }
    }

    private static void A17()
    {
        var client = new Rectangle(-900, 20, 800, 600);
        foreach (OverlayCorner corner in Enum.GetValues(typeof(OverlayCorner)))
        {
            var box = GameOverlay.Position(client, 14, corner);
            bool right = corner == OverlayCorner.TopRight || corner == OverlayCorner.BottomRight;
            bool bottom = corner == OverlayCorner.BottomLeft || corner == OverlayCorner.BottomRight;
            Check(client.Contains(box) && (right ? box.Right == client.Right - 14 : box.Left == client.Left + 14) &&
                (bottom ? box.Bottom == client.Bottom - 14 : box.Top == client.Top + 14), "overlay " + corner);
            Check(GameOverlay.Position(client, 24, corner).Width > box.Width, "font size");
        }
        Check(GameOverlay.Position(new Rectangle(0,0,25,25), 24, OverlayCorner.TopLeft).IsEmpty, "small client");
        string path = Path.Combine(root,"settings.json");
        var store = new SettingsStore(path);
        var s = store.Load();
        Check(!s.OverlayEnabled && s.OverlayCorner == OverlayCorner.TopLeft && s.OverlayFontSize == 14 &&
            s.TrayMode == TrayMode.FanRpm && s.CloseToTray && !s.AnonymizeCsvByDefault, "defaults");
        s.OverlayEnabled = s.AnonymizeCsvByDefault = true;
        s.OverlayCorner = OverlayCorner.BottomRight;
        s.OverlayFontSize = 100;
        s.CloseToTray = false;
        s.TrayMode = TrayMode.CpuTemp;
        s.CompactAnchor = new CompactAnchor { MonitorId = "test", Edge = SnapEdge.Bottom, Offset = 33, Left = -1000, Width = 1000 };
        store.Save(s);
        var p = new SettingsStore(path).Load();
        Check(p.OverlayEnabled && p.OverlayFontSize == 24 && p.OverlayCorner == OverlayCorner.BottomRight &&
            p.AnonymizeCsvByDefault && !p.CloseToTray && p.TrayMode == TrayMode.CpuTemp && p.CompactAnchor.Edge == SnapEdge.Bottom &&
            p.CompactAnchor.Left == -1000 && p.CompactAnchor.MonitorId == "test" && p.CompactAnchor.Offset == 33, "reload");
        p.OverlayFontSize = 2;
        store.Save(p);
        Check(store.Load().OverlayFontSize == 11, "minimum");
        File.WriteAllText(path, "{\"OverlayCorner\":\"bad\"}");
        Check(store.Load().OverlayCorner == OverlayCorner.TopLeft && store.Load().OverlayFontSize == 14 && store.Load().CloseToTray, "partial");
        File.WriteAllText(path, "{bad");
        Check(!store.Load().OverlayEnabled, "damaged JSON");
    }

    private sealed class Source : IFrameEventSource
    {
        public int Starts;
        public Action Stopped;
        public string UnavailableReason { get { return null; } }
        public bool TryStart(GameSession session) { Starts++; return true; }
        public bool Drain(Action<long,FpsSource> emit) { return true; }
        public void Stop() { if (Stopped != null) Stopped(); }
        public void Dispose() { }
    }

    private static void PowerCycle()
    {
        string folder = Path.Combine(root,"power");
        DateTime from = DateTime.UtcNow.AddSeconds(-1);
        using (var sampled = new AutoResetEvent(false))
        using (var paused = new AutoResetEvent(false))
        {
            var sensors = new HardwareTelemetry(() => GpuState.Unavailable, null, s => sampled.Set());
            var frames = new Source { Stopped = () => paused.Set() };
            using (var worker = new CaptureWorker(folder, sensors, frames))
            {
                worker.Change(new GameSession("Game.exe", 24, Start), false, EventKind.Background);
                worker.Start();
                Check(sampled.WaitOne(3000), "initial poll");
                worker.Change(null, false, EventKind.Sleep);
                Check(paused.WaitOne(3000), "stop on sleep");
                sampled.Reset();
                worker.Change(null, false, EventKind.Wake);
                Check(sampled.WaitOne(3000), "resume polls without a game");
            }
        }
        using (var store = new HistoryStore(folder))
            Check(store.Events(from,DateTime.UtcNow.AddSeconds(1)).Select(e => e.Kind)
                .SequenceEqual(new[] { EventKind.Sleep, EventKind.Wake }), "sleep/wake log");
    }

    private static void A18()
    {
        var game = new GameSession("Game.exe",33,Start);
        var chat = new GameSession("Discord.exe",44,Start);
        var reuse = new GameSession(chat.ProcessName,44,Start.AddSeconds(1));
        var selection = new TargetSelection();
        Check(selection.Observe(game,false) && !selection.Observe(chat,true) && selection.Target == game, "ignore chat");
        selection.Lock(chat);
        Check(selection.Manual && !selection.Observe(game,true) && selection.Observe(new GameSession(chat.ProcessName,44,Start),true), "manual");
        Check(!selection.Observe(reuse,false) && !selection.Manual && selection.Target == null, "PID reuse");
        selection.Lock(game);
        var restarted = new GameSession(game.ProcessName,game.Pid,Start.AddSeconds(5));
        Check(!selection.Observe(restarted,true) && !selection.Manual && selection.Target == null, "stale liveness");
        selection.Observe(game,false);
        Check(!selection.Observe(null,false) && selection.Target == null, "exit");
        using (var store = new HistoryStore(root, () => Start.AddHours(1)))
        using (var source = new Source())
        {
            var engine = new CaptureEngine(null,source,store);
            Check(!engine.Focus(chat,Start,0) && source.Starts == 0, "auto filter");
            Check(engine.Focus(chat,Start,0,true) && source.Starts == 1, "manual bypass");
            engine.Pause(Start.AddSeconds(1), TimeSpan.TicksPerSecond, EventKind.Background);
        }
        var area = new Rectangle(0,0,1280,720);
        var inside = new Rectangle(1279,500,152,60);
        var outside = new Rectangle(1280,500,152,60);
        foreach (DesktopMode mode in Enum.GetValues(typeof(DesktopMode)))
        for (int bits = 0; bits < 32; bits++)
        {
            bool enabled = (bits & 1) != 0, target = (bits & 2) != 0, front = (bits & 4) != 0;
            bool ok = (bits & 8) != 0, overlap = (bits & 16) != 0;
            var v = OverlayCoordinator.Decide(mode, enabled, target, front ? area : Rectangle.Empty, overlap ? inside : outside, ok);
            Check(v.ShowOverlay == (enabled && target && front && ok), "overlay");
            Check(v.ShowCompact == (mode == DesktopMode.Compact && !(target && front && (overlap || (ok && enabled)))), "avoid/restore");
            Check(v.ShowMain == (mode == DesktopMode.Main) && v.HasGame == target && !(v.ShowOverlay && v.ShowCompact), "exclusive");
        }
    }

    private static int Main()
    {
        string bin = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
        root = Path.GetFullPath(Path.Combine(bin,"m2-" + Guid.NewGuid().ToString("N")));
        if (!root.StartsWith(bin + "m2-", StringComparison.OrdinalIgnoreCase) || Directory.Exists(root)) return 2;
        Directory.CreateDirectory(root);
        try
        {
            foreach (Action test in new Action[] { Concurrency, PowerCycle, A15, A16, A17, A18 })
            {
                test();
                Console.WriteLine("PASS " + test.Method.Name);
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { Directory.Delete(root,true); }
    }
}
