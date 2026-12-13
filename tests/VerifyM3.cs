using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FanClock;

internal static class VerifyM3
{
    private static readonly DateTime Start = new DateTime(2026,1,2,0,0,0,DateTimeKind.Utc);
    private static readonly string Bin = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
    private static string root;
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static HardwareSnapshot Sample(double seconds, double? c)
    {
        return new HardwareSnapshot { TimestampUtc = Start.AddSeconds(seconds),
            CpuTempC = Reading.Temperature(c,SensorSource.AsusDsts), CpuFanRpm = Reading.Fan(0,SensorSource.AsusDsts) };
    }

    private static void Peaks24h()
    {
        var samples = new HardwareSnapshot[172800];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = Sample(i * .5, i == 87111 || i == 87112 ? 99 : i == 87110 ? 30 : 60);
        var frame = ChartFrame.Build(new TimeRange(Start,Start.AddDays(1)),800,samples,new HistoryEvent[0],new FpsBin[0]);
        var line = frame.Lines[0];
        Check(line.Length == 800 && line.Count(x => x.Break) == 1, "per-pixel output");
        var spike = line.Single(x => x.Max == 99);
        Check(spike.Min == 30 && spike.First == 60 && spike.Last == 60, "one-second spike at 24h");
        Check(frame.SampleAt(Start.AddSeconds(87111*.5)).CpuTempC.Value == 99, "raw cursor");
    }

    private static void Gaps()
    {
        var samples = new[] { Sample(0,44), Sample(.5,null), Sample(1,55), Sample(1.5,220),
            Sample(2,63), Sample(2.5,62), Sample(3,60), Sample(4,49) };
        var hw = new HardwareTelemetry(() => GpuState.SleepingD3,null,null);
        samples[1].GpuTempC = hw.Read(Start,0).GpuTempC;
        samples[0].GpuTempC = samples[2].GpuTempC = Reading.Temperature(68,SensorSource.Nvml);
        var markers = new[] { new HistoryEvent { Kind = EventKind.Sleep, TimestampUtc = Start.AddSeconds(2.2) },
            new HistoryEvent { Kind = EventKind.Gap, TimestampUtc = Start.AddSeconds(2.8) } };
        var frame = ChartFrame.Build(new TimeRange(Start,Start.AddSeconds(6)),1,samples,markers,new FpsBin[0]);
        Check(frame.Lines[0].Length == 6 && frame.Lines[0].All(x => x.Break && x.Min >= 44 && x.Max <= 63), "missing, anomaly, time and event gaps");
        Check(frame.Lines[1].Length == 2 && frame.Lines[1].All(x => x.Break && x.Min == 68), "sleeping channel");
        Check(frame.Lines[2].Length > 0 && frame.Lines[2].All(x => x.Max == 0), "valid zero");
        Check(frame.Lines[4].Length == 0 && frame.SampleAt(Start.AddSeconds(2.4)) == null &&
            frame.SampleAt(Start.AddSeconds(3.9)) == null, "no gap fill");
    }

    private static void DragAndEvent()
    {
        var axis = new TimeRange(Start,Start.AddSeconds(100));
        var none = new TimeRange();
        Check(!TimeRange.Drag(axis,1000,10,12,none).Valid, "click != drag");
        var band = TimeRange.Drag(axis,1000,800,200,none);
        Check(band.Start == Start.AddSeconds(20) && band.End == Start.AddSeconds(80), "reverse selection");
        band = TimeRange.Drag(axis,1000,202,300,band);
        Check(band.Start == Start.AddSeconds(30) && band.End == Start.AddSeconds(80), "left handle");
        band = TimeRange.Drag(axis,1000,798,1200,band);
        Check(band.Start == Start.AddSeconds(30) && band.End == axis.End, "right handle clamp");
        var shifted = new TimeRange(Start.AddSeconds(-5),Start.AddSeconds(65));
        band = TimeRange.Drag(axis,1000,0,180,shifted);
        Check(band.Start == Start.AddSeconds(18) && band.End == shifted.End, "visible handle after time advances");
        var marker = new HistoryEvent { TimestampUtc = Start.AddSeconds(35.75), Kind = EventKind.Wake };
        var chart = new ChartCanvas();
        chart.SetFrame(ChartFrame.Build(axis,500,new HardwareSnapshot[0],new[] { marker },new FpsBin[0]));
        chart.FocusTimestamp(marker.TimestampUtc);
        Check(chart.Frozen == marker.TimestampUtc && axis.At(axis.Fraction(marker.TimestampUtc)) == marker.TimestampUtc, "event focus");
        chart.FocusTimestamp(Start.AddHours(-1));
        Check(chart.Frozen == Start, "event clamp");
        chart.Live();
        Check(!chart.Frozen.HasValue, "return to live");
    }

    private static GameSession Game() { return new GameSession("ClockRacer.exe",1234,Start); }
    private static void Playback6h()
    {
        DateTime now = Start.AddHours(6).AddSeconds(1);
        using (var store = new HistoryStore(Path.Combine(root,"frames"),() => now))
        {
            var game = Game();
            store.BeginSegment(game,FpsSource.Displayed, Start);
            for (int i = 0; i < 400; i++)
            {
                if (i == 275) store.FlushThrough(Start.AddMilliseconds(i*5));
                store.AddFrame(Start.AddMilliseconds(i*5));
            }
            store.Log(Start.AddSeconds(2),EventKind.Background);
            store.BeginSegment(game,FpsSource.Submitted,Start.AddSeconds(3));
            for (int i = 0; i < 50; i++) store.AddFrame(Start.AddSeconds(3).AddMilliseconds(20*i));
            store.EndSegment(Start.AddSeconds(4));
            var band = new TimeRange(Start,Start.AddSeconds(4));
            var reader = new Playback.Reader();
            var stale = reader.Read(store, new TimeRange(Start,Start.AddSeconds(1)));
            var recent = reader.Read(store,band);
            Check(stale.GetAwaiter().GetResult() == null, "superseded debounce");
            var result = recent.GetAwaiter().GetResult();
            Check(result.Clipped && result.Effective.Start == Start.AddSeconds(1) && result.Effective.End == band.End, "6h clip");
            var direct = store.Select(band.Start,band.End);
            Check(direct.Count == 2 && result.Rows.Select(MainWindow.Summary).SequenceEqual(direct.Select(MainWindow.Summary)), "selection parity");
            Check(result.Rows[0].AverageFps == 200 && result.Rows[0].Low1Pct == 200 && result.Rows[0].IntervalCount == 199, "complete intervals");
            Check(result.Rows[1].AverageFps == 50 && !result.Rows[1].Low1Pct.HasValue &&
                MainWindow.Summary(result.Rows[1]).Contains("区间 1% Low —"), "short low but valid avg");
            var frame = ChartFrame.Load(store,band,100,null);
            Check(frame.Fps.Length == 2 && frame.Lines[6].All(x => x.Break) && frame.Fps[0].Count == 200 &&
                frame.FpsAt(Start.AddSeconds(2.5)) == "—" && frame.FpsAt(Start.AddSeconds(3.2)).Contains("FPS*"), "FPS bins");
            var extended = ChartFrame.Load(store,new TimeRange(Start,Start.AddSeconds(6)),100,frame);
            Check(extended.Fps.Length == 2 && extended.Fps[1].Rate == 50, "incremental history");
            reader.Cancel();
        }
    }

    private static void CsvAndClear()
    {
        string data = Path.Combine(root,"data");
        DateTime end = Start.AddSeconds(10);
        using (var store = new HistoryStore(data,()=>end))
        {
            store.Append(Sample(0,75));
            store.BeginSegment(Game(),FpsSource.Displayed,Start);
            store.AddFrame(Start);
            store.FlushThrough(Start.AddSeconds(1));
            store.AddFrame(Start.AddSeconds(2));
            string named = Path.Combine(root,"named"), anon = Path.Combine(root,"anon"), all = Path.Combine(root,"all");
            CsvExporter.Export(store,named,Start,end,false,CsvSeries.FramesAndEvents);
            CsvExporter.Export(store,anon,Start,end,true,CsvSeries.Summary);
            CsvExporter.Export(store,all,Start,end,true,CsvSeries.All);
            Check(Directory.GetFiles(named).Length == 2 && File.ReadAllText(Path.Combine(named,"frames.csv")).Contains("ClockRacer.exe"), "names");
            Check(Directory.GetFiles(anon).Length == 1 && File.ReadAllText(Path.Combine(anon,"summary.csv")).Contains("session_01"), "anonymous summary");
            Check(Directory.GetFiles(all).Length == 4 && Directory.GetFiles(all).All(f => !File.ReadAllText(f).Contains("ClockRacer")), "anonymous selection");
            string hw = Path.Combine(root,"hw");
            CsvExporter.Export(store,hw,Start,end,false,CsvSeries.Hardware);
            Check(Directory.GetFiles(hw).Single().EndsWith("hardware.csv"), "hardware only");
            string keep = Path.Combine(data,"fc1-h-other.bin");
            File.WriteAllText(keep,"unrelated");
            store.Clear();
            Check(Directory.GetFiles(data).Single() == keep && !store.Hardware(Start,end).Any() &&
                !store.Events(Start,end).Any() && !store.Select(Start,end).Any(), "safe clear including open tail");
            store.Append(Sample(3,49));
        }
        using (var reopened = new HistoryStore(data,()=>end))
            Check(!reopened.Select(Start,end).Any() && reopened.Hardware(Start,end).Single().CpuTempC.Value == 49, "no resurrection");
    }

    private static void Packages()
    {
        var exe = new FileInfo(Path.Combine(Bin,"FanClock.exe"));
        string portable = Path.Combine(Bin,"release","FanClock-portable.zip");
        Check(exe.Length < 250000 && new FileInfo(portable).Length < 150000, "release budget");
        using (var zip = ZipFile.OpenRead(portable))
        {
            var names = new[] { "FanClock.exe", "LICENSE", "THIRD-PARTY-NOTICES.md", "README.md" };
            Check(zip.Entries.Count == names.Length && names.All(n => zip.GetEntry(n).Length > 0), "portable manifest");
            using (var stream = zip.GetEntry("FanClock.exe").Open())
            using (var copy = new MemoryStream())
            {
                stream.CopyTo(copy);
                Check(copy.ToArray().SequenceEqual(File.ReadAllBytes(exe.FullName)), "current portable binary");
            }
        }
        using (var zip = ZipFile.OpenRead(Path.Combine(Bin,"release","FanClock-source.zip")))
        {
            foreach (var name in new[] { "LICENSE","AGENTS.md","Build.ps1","README.md","CONTRIBUTING.md","THIRD-PARTY-NOTICES.md",
                "src/app.manifest","src/ChartCanvas.cs","src/MainWindow.cs","src/PresentStream.cs",
                "tests/VerifyM3.cs","tests/VerifyReview.cs","docs/PRD-FanClock.md" })
                Check(zip.GetEntry(name) != null, "missing " + name);
            Check(zip.Entries.All(e => !e.FullName.StartsWith("bin/") && !e.FullName.StartsWith(".git/") &&
                !e.FullName.Contains("..") && !new[] { ".exe", ".dll", ".bin", ".csv", ".tmp", ".zip" }.Contains(Path.GetExtension(e.Name))), "clean source");
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        root = Path.GetFullPath(Path.Combine(Bin,"m3-" + Guid.NewGuid().ToString("N")));
        if (!root.StartsWith(Bin+"m3-",StringComparison.OrdinalIgnoreCase) || Directory.Exists(root)) return 2;
        Directory.CreateDirectory(root);
        try
        {
            foreach (Action test in new Action[] { Peaks24h,Gaps,DragAndEvent,Playback6h,CsvAndClear })
            {
                test();
                Console.WriteLine("PASS " + test.Method.Name);
            }
            if (args.Contains("--packages")) { Packages(); Console.WriteLine("PASS Packages"); }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { Directory.Delete(root,true); }
    }
}
