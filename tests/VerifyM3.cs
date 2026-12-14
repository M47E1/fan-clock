using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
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

    private static void ClearHistory()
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

    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
    private static extern bool GetKernelObjectSecurity(Microsoft.Win32.SafeHandles.SafeWaitHandle handle,
        int information, byte[] descriptor, int size, out int needed);

    private static void WakeSignal()
    {
        // Never touch a running desktop instance, its foreground rights or its hardware.
        string name = @"Local\FanClockTest-" + Guid.NewGuid().ToString("N");
        int grants = 0;
        Action grant = () => grants++;
        using (var wake = Program.CreateWake(name))
        using (var identity = WindowsIdentity.GetCurrent())
        {
            Check(wake != null, "create isolated wake event");
            var rules = wake.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier));
            var rule = (EventWaitHandleAccessRule)rules[0];
            Check(rules.Count == 1 && rule.IdentityReference.Equals(identity.User) &&
                rule.AccessControlType == AccessControlType.Allow &&
                rule.EventWaitHandleRights == (EventWaitHandleRights.Synchronize | EventWaitHandleRights.Modify),
                "current user only, no full control");
            var descriptor = new byte[256];
            int needed;
            Check(GetKernelObjectSecurity(wake.SafeWaitHandle, 0x10, descriptor, descriptor.Length, out needed),
                "read mandatory integrity label");
            var label = new RawSecurityDescriptor(descriptor, 0).SystemAcl;
            Check(label != null && label.Count == 1 && (int)label[0].AceType == 17, "mandatory label ACE");
            var ace = new byte[label[0].BinaryLength];
            label[0].GetBinaryForm(ace, 0);
            Check(BitConverter.ToInt32(ace, 4) == 1 && new SecurityIdentifier(ace, 8).Value == "S-1-16-8192",
                "medium integrity, no write up");
            using (var duplicate = Program.CreateWake(name))
                Check(duplicate == null, "never subscribe to a pre-existing event");
            Program.SignalWake(name, true, grant);
            Check(!wake.WaitOne(0) && grants == 0, "duplicate --startup stays silent");
            Program.SignalWake(name, false, grant);
            Check(wake.WaitOne(0) && !wake.WaitOne(0) && grants == 1, "manual launch wakes once");
            Program.SignalWake(name, false, () => { throw new InvalidOperationException(); });
            Check(wake.WaitOne(0), "restore even if foreground transfer failed");
        }
        EventWaitHandle leftover;
        Check(!EventWaitHandle.TryOpenExisting(name, out leftover), "no leaked wake handles");
    }

    private static void WindowIcons()
    {
        var settings = new Settings();
        var main = Preview.Hidden(settings, Preview.MockProfiles(settings));
        var compact = new CompactWindow(settings, true);
        try
        {
            Check(main.Icon != null && main.Icon.IsFrozen && main.Icon.Width > 0 &&
                ReferenceEquals(main.Icon, compact.Icon), "shared window icon survives native icon disposal");
        }
        finally { compact.Close(); main.Close(); }
    }

    private static void SourceAssets(ZipArchive zip)
    {
        var names = new[] { "CHANGELOG.md", "src/fanclock.ico", "docs/screenshots/icon.png",
            "docs/screenshots/compact.png", "docs/screenshots/monitor.png", "docs/screenshots/control.png",
            "docs/screenshots/settings.png" };
        foreach (string name in names)
        {
            var entry = zip.Entries.Single(e => e.FullName == name);
            using (var stream = entry.Open())
            using (var copy = new MemoryStream())
            {
                stream.CopyTo(copy);
                Check(copy.Length > 0 && copy.ToArray().SequenceEqual(File.ReadAllBytes(Path.Combine(Bin, "..", name))),
                    "source bytes: " + name);
            }
        }
        Check(zip.Entries.Where(e => e.FullName.StartsWith("docs/screenshots/")).All(e => names.Contains(e.FullName)),
            "only reviewed screenshots");
    }

    private static void Packages()
    {
        var exe = new FileInfo(Path.Combine(Bin,"FanClock.exe"));
        string portable = Path.Combine(Bin,"release","FanClock-portable.zip");
        Check(exe.Length < 250000 && new FileInfo(portable).Length < 130000, "release budget");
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
            SourceAssets(zip);
            foreach (var name in new[] { "LICENSE","AGENTS.md","Build.ps1","README.md","CONTRIBUTING.md","THIRD-PARTY-NOTICES.md",
                "src/PawnIoRapl.cs","src/SystemTelemetry.cs","src/Cockpit.cs","src/Meters.cs",
                "src/app.manifest","src/ChartCanvas.cs","src/MainWindow.cs","src/PresentStream.cs",
                "tests/VerifyM3.cs","tests/VerifyControl.cs","src/AsusControl.cs","tests/VerifyReview.cs","docs/PRD-FanClock.md" })
                Check(zip.GetEntry(name) != null, "missing " + name);
            Check(zip.Entries.All(e => !e.FullName.StartsWith("bin/") && !e.FullName.StartsWith(".git/") &&
                !e.FullName.Contains("..") && !new[] { ".exe", ".dll", ".bin", ".csv", ".tmp", ".zip", ".sys", ".bak", ".log", ".json" }
                .Contains(Path.GetExtension(e.Name), StringComparer.OrdinalIgnoreCase)), "clean source");
            Check(zip.GetEntry("src/CsvExporter.cs") == null, "no legacy exporter");
        }
    }

    private static void LiveFields()
    {
        string folder = Path.Combine(root,"rapl");
        var s = Preview.Sample();
        s.TimestampUtc = Start;
        using (var store = new HistoryStore(folder,() => Start.AddSeconds(2))) store.Append(s);
        Check(new FileInfo(Directory.GetFiles(folder,"fc1-h-*.bin").Single()).Length == 600*77,"unchanged hardware slot size");
        using (var store = new HistoryStore(folder,() => Start.AddSeconds(2)))
        {
            var read = store.Hardware(Start,Start.AddSeconds(1)).Single();
            Check(read.CpuPowerW.Source == SensorSource.PawnIo && read.CpuPowerW.Value == 18.4 &&
                !read.CpuLoad.HasValue && !read.CpuMHz.HasValue && !read.BatteryPercent.HasValue && !read.OnAc.HasValue &&
                (byte)SensorSource.Pci == 4 && (byte)SensorSource.LibreHardwareMonitor == 3, "new source only, no live fields serialized");
        }
    }

    private static void OrderedChunks()
    {
        DateTime end = Start.AddHours(1);
        string folder = Path.Combine(root,"ordered");
        using (var store = new HistoryStore(folder,() => end))
        {
            var game = Game();
            for (int segment = 0; segment < 2; segment++)
            {
                DateTime first = Start.AddMinutes(30*segment);
                store.BeginSegment(game,FpsSource.Displayed,first);
                for (int i = 0; i < 1800; i++) store.AddFrame(first.AddSeconds(i));
                store.EndSegment(first.AddMinutes(30));
            }
        }
        using (var store = new HistoryStore(folder,() => end))
        {
            DateTime from, to;
            var blocks = store.Frames(Start.AddSeconds(10),end.AddSeconds(-10),out from,out to);
            Check(blocks.Count == 12 && blocks.Select((b,i) => b.Origin == Start.AddMinutes(5*i).Ticks).All(x => x),
                "parallel reads preserve chronological order");
            var row = Selection.Compute(blocks).Single();
            Check(row.FrameCount == 3580 && row.IntervalCount == 3578 && row.ValidSeconds == 3580 &&
                row.AverageFps == 1 && row.Low1Pct == 1, "clipped edges and no cross-segment interval");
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
            foreach (Action test in new Action[] { Peaks24h,Gaps,DragAndEvent,Playback6h,ClearHistory,LiveFields,OrderedChunks,WakeSignal,WindowIcons })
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
