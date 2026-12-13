using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FanClock;

internal static class VerifyControl
{
    private static void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); }
    private static ControlCapabilities Model()
    {
        return new ControlCapabilities { Product = "ROG Flow Z13 GZ301ZE", Asus = true, Mode = true,
            Fans = true, Pl1 = true, Pl2 = true, Boost = true };
    }

    private sealed class Fake : IHardwareControl
    {
        internal ControlCapabilities Caps = Model();
        internal readonly List<ProfileConfig> Calls = new List<ProfileConfig>();
        public ControlCapabilities ProbeControlCapabilities() { return Caps; }
        public ApplyResult ApplyProfile(ProfileConfig profile)
        {
            Calls.Add(profile);
            return new ApplyResult(true, "mock");
        }
    }

    private static void C01()
    {
        var hw = new Fake();
        var prefs = new Settings();
        var book = new Profiles(prefs, hw);
        Check(!book.Enabled && book.RunningProfileIndex == -1 && book.StartupDefaultIndex == 2, "safe startup");
        Check(prefs.Profiles.Select(p => p.Pl1).SequenceEqual(new[] {60,40,20,8}) &&
            prefs.Profiles.Select(p => p.Pl2).SequenceEqual(new[] {75,55,25,16}) &&
            prefs.Profiles.Select(p => p.GpuBoostW).SequenceEqual(new[] {5,5,0,0}) &&
            prefs.Profiles.Select(p => p.BaseMode).SequenceEqual(new[] {1,1,0,2}) &&
            prefs.Profiles.All(p => p.UseCustomPower) &&
            prefs.Profiles.Select(p => p.UseCustomFans).SequenceEqual(new[] {false,false,true,true}), "four presets");
        book.Apply(0,false).GetAwaiter().GetResult();
        prefs.ControlEnabled = true;
        book.StartupDefaultIndex = 3;
        book.Draft.Config.Pl1 = 18;
        book.Draft.Cpu.Move(2,65,30,true);
        Check(book.Saved.Pl1 == 20 && book.Saved.Cpu[10] == 29, "draft isolated");
        book.SaveInactive();
        Check(hw.Calls.Count == 0 && book.Saved.Pl1 == 18, "no writes on edit/default/save");
        book.Draft.Config.Pl1 = 17;
        book.Apply(2,false).GetAwaiter().GetResult();
        Check(hw.Calls.Single().Pl1 == 18 && book.Draft.Config.Pl1 == 17, "switch uses saved not draft");
        book.EditingIndex = 1;
        book.Draft.Config.Pl1 = 37;
        book.SaveInactive();
        book.StartupDefaultIndex = 0;
        Check(hw.Calls.Count == 1 && book.RunningProfileIndex == 2, "inactive save while running");
        book.Apply(3,false).GetAwaiter().GetResult();
        book.EditingIndex = 2;
        Check(book.Draft.Config.Pl1 == 17 && book.Saved.Pl1 == 18 && book.StartupDefaultIndex == 0, "preserve drafts");
        book.Apply(2,false).GetAwaiter().GetResult();
        book.Apply(2,true).GetAwaiter().GetResult();
        Check(hw.Calls.Count == 4 && book.Saved.Pl1 == 17, "commit running");
        string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new SettingsStore(file);
            store.Save(prefs);
            var loaded = store.Load();
            var again = new Profiles(loaded, hw);
            Check(again.Enabled && again.RunningProfileIndex == -1 && again.StartupDefaultIndex == 0 &&
                again.Saved.Pl1 == 17 && again.Saved.Cpu[10] == 30 && !loaded.StartupEnabled && hw.Calls.Count == 4, "settings round trip");
            hw.Caps.Product = "Other ASUS";
            var generic = new Profiles(loaded, hw);
            Check(!generic.Enabled && generic.Caps.MaxWatts == 150 &&
                loaded.Profiles.All(p => !p.UseCustomPower && !p.UseCustomFans), "no cross-model automatic control");
        }
        finally { File.Delete(file); }
    }

    private static void C02()
    {
        var p = ProfileConfig.Preset(2,true);
        Check(p.Valid(75) && !CurveMath.Valid(null) && !CurveMath.Valid(new int[15]), "point count");
        foreach (var change in new[] { new[] {0,19}, new[] {7,101}, new[] {1,45}, new[] {2,49},
            new[] {8,-1}, new[] {15,101}, new[] {10,19} })
        {
            var c = p.Copy();
            c.Cpu[change[0]] = change[1];
            Check(!c.Valid(75), "invalid point");
        }
        p.Cpu[0] = 20; p.Cpu[7] = 100; p.Cpu[8] = 0; p.Cpu[9] = 0;
        Check(p.Valid(75), "inclusive duty and temp limits");
        p.Pl2 = 76;
        Check(!p.Valid(75) && p.Valid(150), "PPT cap");
        p.Pl1 = 77;
        Check(!p.Valid(150), "long > short");
        p.Pl1 = 4;
        Check(!p.Valid(150), "PPT minimum");
        p.Pl1 = 5;
        foreach (int boost in new[] {-1,1,4,26}) { p.GpuBoostW = boost; Check(!p.Valid(150), "boost"); }
    }

    private static void C03()
    {
        var p = new[] {45,55,65,75,80,85,90,95, 10,20,29,40,50,65,80,100};
        var edit = new CurveEdit(p);
        edit.SmoothSelected(2);
        Check(!edit.CanUndo && p[10] == 29, "one point no op");
        edit.SmoothSelected(10);
        Check(p[10] == 30, "linear 55/20 to 75/40");
        edit.Undo();
        Check(p[10] == 29, "undo linear");

        p = new[] {40,50,55,60,65,70,80,90, 5,20,21,26,30,62,70,100};
        edit = new CurveEdit(p);
        int mask = (1<<1) | (1<<4) | (1<<6);
        edit.SmoothSelected(mask);
        Check(p[9] == 20 && p[12] == 30 && p[14] == 70 && p[10] == 21 && p[13] == 39 &&
            p[8] == 5 && p[15] == 100 && CurveMath.Valid(p), "PCHIP anchors / shape");
        edit.Undo();
        edit.ToggleLock(5);
        edit.SmoothSelected(mask);
        Check(p[13] == 62 && edit.Locked(5) && !edit.Move(5,73,66,true), "locked boundary");
        edit.Undo();
        edit.Undo();
        Check(!edit.Locked(5) && p[13] == 62, "undo smoothing and lock");
        var rng = new Random(7);
        for (int i = 0; i < 1000; i++)
        {
            var v = ProfileConfig.Preset(3,true).Cpu;
            for (int j = 8; j < 16; j++) v[j] = rng.Next(101);
            Array.Sort(v,8,8);
            int selected = rng.Next(256), locked = rng.Next(256);
            var before = (int[])v.Clone();
            CurveMath.SmoothSelected(v,selected,locked);
            Check(CurveMath.Valid(v), "monotonic bounds");
            for (int j = 0; j < 8; j++)
                if (((selected | locked) & (1<<j)) != 0) Check(v[j+8] == before[j+8], "anchor untouched");
        }
    }

    private static void C04()
    {
        var preset = ProfileConfig.Preset(3,true).Gpu;
        var edit = new CurveEdit((int[])preset.Clone());
        edit.Move(2,60,25,true);
        edit.ToggleLock(2);
        var before = (int[])edit.Points.Clone();
        edit.EraseCurve(preset);
        Check(edit.Points.SequenceEqual(preset) && edit.Locks == 0, "preset reset");
        edit.Undo();
        Check(edit.Locked(2) && before.SequenceEqual(edit.Points), "restore preset undo");
        edit.EraseCurve(null);
        Check(edit.Points[10] == 50 && CurveMath.Valid(edit.Points), "straight by temperature");
        edit.Undo();
        Check(edit.Locked(2) && before.SequenceEqual(edit.Points), "straight undo");
    }

    private static void C05()
    {
        var caps = Model();
        var calls = new List<uint>();
        var waits = new List<int>();
        uint[] ids = { AsusControl.Mode, AsusControl.Cpu, AsusControl.Gpu, AsusControl.Pl1, AsusControl.Pl2, AsusControl.Boost };
        var p = ProfileConfig.Preset(2,true);
        p.GpuBoostW = 5;
        int fail = 0;
        IHardwareControl hw = new AsusControl(caps, (id, payload) => {
            calls.Add(id);
            uint[] packet = AsusControl.Packet(id,payload);
            bool fan = id == AsusControl.Cpu || id == AsusControl.Gpu;
            Check(packet.Length == (fan ? 7 : 4) && packet[0] == 0x53564544 &&
                packet[1] == (fan ? 20 : 8) && packet[2] == id, "packet layout");
            if (fan) Check(payload.Select(x => (int)x).SequenceEqual(id == AsusControl.Cpu ? p.Cpu : p.Gpu), "curve payload");
            else Check(BitConverter.ToInt32(payload,0) == (id == AsusControl.Mode ? p.BaseMode :
                id == AsusControl.Pl1 ? p.Pl1 : id == AsusControl.Pl2 ? p.Pl2 : p.GpuBoostW), "scalar payload");
            return calls.Count == fail ? 0 : 1;
        }, waits.Add);
        Check(hw.ApplyProfile(p).Success && calls.SequenceEqual(ids) && waits.SequenceEqual(new[] {600,500}), "exact sequence");
        for (fail = 1; fail <= 6; fail++)
        {
            calls.Clear();
            var result = hw.ApplyProfile(p);
            var expected = ids.Take(fail);
            if (fail > 1) expected = expected.Concat(ids.Take(1));
            Check(!result.Success && calls.SequenceEqual(expected) && result.Message.Contains("返回 0"), "stop and rollback " + fail);
        }
        calls.Clear();
        caps.Asus = false;
        Check(!hw.ApplyProfile(p).Success && calls.Count == 0, "non-ASUS");
        caps.Asus = true;
        caps.Mode = false;
        Check(!hw.ApplyProfile(p).Success && calls.Count == 0, "unsupported");
        caps.Mode = true; p.Pl2 = 100;
        Check(!hw.ApplyProfile(p).Success && calls.Count == 0, "invalid before mode");
        caps.Boost = caps.Pl2 = false;
        p.Pl2 = 25;
        Check(hw.ApplyProfile(p).Success && calls.SequenceEqual(ids.Take(4)), "skip missing endpoints");
        calls.Clear(); waits.Clear();
        p = ProfileConfig.Preset(0,false);
        Check(hw.ApplyProfile(p).Success && calls.SequenceEqual(ids.Take(1)) &&
            waits.Count == 0, "factory mode only");
        int attempts = 0;
        var rollbackFailure = new AsusControl(Model(), (id, bytes) => ++attempts == 1 ? 1 : 0, delegate { });
        var failed = rollbackFailure.ApplyProfile(ProfileConfig.Preset(3,true));
        Check(!failed.Success && attempts == 3 && failed.Message.Contains("回退失败"), "failed rollback isn't success");
    }

    private static void C06()
    {
        Check(!Program.ApplicationMode && AsusControl.WriteAttempts == 0 && Program.Probe() == 0 && Program.Smoke() == 0 &&
            AsusControl.WriteAttempts == 0, "read-only live probe and offscreen smoke");
        Console.WriteLine("C06: live DEVS attempts=0; startup changes disabled");
    }

    private static void C07()
    {
        var hw = new Fake();
        var prefs = new Settings { ControlEnabled = true, ControlModel = hw.Caps.Product };
        var book = new Profiles(prefs, hw);
        bool saveOk = true;
        Action idle = delegate { };
        var win = new MainWindow(prefs, delegate { prefs.OverlayEnabled = !prefs.OverlayEnabled; },
            () => saveOk, idle, delegate { }, idle, null, null, book);
        try
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var enabledBox = (System.Windows.Controls.CheckBox)typeof(MainWindow).GetField("enabled", flags).GetValue(win);
            var customFansBox = (System.Windows.Controls.CheckBox)typeof(MainWindow).GetField("customFans", flags).GetValue(win);
            var eraseBtn = (System.Windows.Controls.Button)typeof(MainWindow).GetField("erase", flags).GetValue(win);
            var straightBtn = (System.Windows.Controls.Button)typeof(MainWindow).GetField("straight", flags).GetValue(win);
            var noticeTxt = (System.Windows.Controls.TextBlock)typeof(MainWindow).GetField("notice", flags).GetValue(win);

            // Simulate WPF keyboard '-' mutation on CheckBox without firing Click
            enabledBox.IsChecked = false;
            Check(!prefs.ControlEnabled && !book.Enabled, "keyboard toggle disables control without Click");
            enabledBox.IsChecked = true;
            Check(prefs.ControlEnabled && book.Enabled, "keyboard toggle enables control without Click");

            // Persistence failure while revoking control must surface explicit warning
            saveOk = false;
            enabledBox.IsChecked = false;
            Check(!prefs.ControlEnabled && noticeTxt.Text.Contains("未能写入磁盘"), "revoke save failure surfaces warning");

            // Inactive save failure preserves previous saved profile
            book.Draft.Config.Pl1 = 15;
            typeof(MainWindow).GetMethod("Commit", flags).Invoke(win, null);
            Check(book.Saved.Pl1 == 20 && noticeTxt.Text.Contains("写入磁盘失败"), "inactive save failure keeps previous saved");

            // Disabling custom fan curve disables erase and straight buttons too
            saveOk = true;
            customFansBox.IsChecked = false;
            Check(!book.Draft.Config.UseCustomFans && !eraseBtn.IsEnabled && !straightBtn.IsEnabled, "erase/straight disabled when custom fans off");
        }
        finally { win.Close(); }
    }

    private static void C08()
    {
        var hw = new Fake();
        var prefs = new Settings { ControlEnabled = true, ControlModel = hw.Caps.Product, StartupDefaultIndex = 99 };
        prefs.Profiles = new[] { ProfileConfig.Preset(0,true), ProfileConfig.Preset(1,true), ProfileConfig.Preset(2,true), ProfileConfig.Preset(3,true) };
        var book = new Profiles(prefs, hw);
        Check(book.StartupDefaultIndex == 2 && !prefs.ControlEnabled && !book.Enabled, "invalid startup default revokes control");

        // Exact 2-point half-integer linear rounding: 55/25 to 85/70 at 80 => 62.5 => 63%
        var p = new[] { 45, 55, 65, 75, 80, 85, 90, 95, 10, 25, 30, 40, 50, 70, 85, 100 };
        CurveMath.SmoothSelected(p, (1 << 1) | (1 << 5), 0);
        Check(p[12] == 63, "exact 2-point linear half-up rounding 62.5 -> 63");
    }

    private static void C09()
    {
        byte[] forged = new byte[600];
        forged[1] = 2;
        Check(!PawnIoRapl.Signed(new byte[2]) && !PawnIoRapl.Signed(forged), "reject truncated or forged module");
        // Synthetic, inert AMX-shaped data only. Correct envelope, directory and RAPL
        // markers, but no program or signature. A digest-only rejection must NOT pass.
        const int payload = 516;
        var lookalike = new byte[payload + 4936];
        lookalike[1] = 2;
        Buffer.BlockCopy(new[] { 4936,0x0B0BF1E1,8 << 16,176,4936,4936,37704,4464,60,76,108,108,108,108,108 },
            0,lookalike,payload,60);
        Buffer.BlockCopy(new[] { 0,110,0,125,0,141,0,147,0,156,0,166 },0,lookalike,payload+60,48);
        lookalike[payload+108] = 31;
        System.Text.Encoding.ASCII.GetBytes("ioctl_read_msr\0ioctl_write_msr\0cpuid\0msr_read\0msr_write\0get_arch\0")
            .CopyTo(lookalike,payload+110);
        BitConverter.GetBytes(0x606L).CopyTo(lookalike,payload+2120);
        BitConverter.GetBytes(0x611L).CopyTo(lookalike,payload+2184);
        Check(!PawnIoRapl.Signed(lookalike) && PawnIoRapl.ModuleError(lookalike) == "模块签名无效",
            "RSA must reject the forged signature before identity checking");
        Check(!PawnIoRapl.IntelPayload(lookalike),"common exports and MSR constants do not prove IntelMSR identity");
        double unit = PawnIoRapl.EnergyUnit(0xFEDC0E12);
        Check(unit == 1.0/16384 && PawnIoRapl.EnergyUnit(0x1f00) == Math.Pow(.5,31), "ESU bits 8-12");
        Check(PawnIoRapl.Watts(15,163855,unit,.5) == 20, "RAPL watts");
        Check(PawnIoRapl.Watts(uint.MaxValue-8191,8192,unit,.25) == 4, "uint32 RAPL wrap");
        Check(PawnIoRapl.Watts(1,1,unit,.5) == 0 && PawnIoRapl.Watts(0,300,1,1) == 300, "inclusive RAPL range");
        foreach (double dt in new[] { 0,-1,4,double.NaN,double.PositiveInfinity })
            Check(!PawnIoRapl.Watts(1,2,unit,dt).HasValue, "invalid or suspended interval");
        Check(!PawnIoRapl.Watts(0,301,1,1).HasValue && !PawnIoRapl.Watts(50,1,unit,.5).HasValue,
            "counter reset or anomalous power");
        Check(SystemTelemetry.Usage(72,100) == 28 && SystemTelemetry.Usage(0,0) == null &&
            SystemTelemetry.Usage(11,10) == null, "system times include idle");
        Check(SystemTelemetry.Rate(-13800,false,true) == -13.8 && SystemTelemetry.Rate(8400,true,false) == 8.4 &&
            SystemTelemetry.Rate(int.MinValue,false,true) == null && SystemTelemetry.Rate(0,false,false) == null &&
            SystemTelemetry.Rate(-13800,true,false) == null, "signed battery mW or missing");
    }

    private static T Field<T>(object win, string name)
    {
        return (T)win.GetType().GetField(name,System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic).GetValue(win);
    }

    private static void Finish(MainWindow win)
    {
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (win.Applying && limit.ElapsedMilliseconds < 3000)
        {
            win.Dispatcher.Invoke(new Action(delegate { }),System.Windows.Threading.DispatcherPriority.Background);
            System.Threading.Thread.Sleep(1);
        }
        Check(!win.Applying,"dispatcher transaction completed");
    }

    private static void C10()
    {
        var hw = new Fake();
        var prefs = new Settings();
        var profiles = new Profiles(prefs,hw);
        var win = Preview.Hidden(prefs,profiles);
        var previous = System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(win.Dispatcher));
        try
        {
            var grid = Field<System.Windows.Controls.Primitives.UniformGrid>(win,"switches");
            var actions = Field<System.Windows.Controls.Grid>(win,"actions");
            var commit = Field<System.Windows.Controls.Button>(win,"commit");
            var first = Field<System.Windows.Controls.TextBox>(win,"pl1");
            var second = Field<System.Windows.Controls.TextBox>(win,"pl2");
            var dots = Field<System.Windows.Shapes.Ellipse[]>(win,"markers");
            var nav = Field<System.Windows.Shapes.Ellipse>(win,"navDot");
            Check(grid.Columns == 2 && grid.Children.Count == 4 && grid.IsEnabled, "single inspectable cockpit grid");
            Action<int> choose = i => ((System.Windows.Controls.Button)grid.Children[i]).RaiseEvent(
                new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            choose(3);
            first.Text = "17";
            Check(first.Text == second.Text && profiles.Draft.Config.Pl2 == 17 && profiles.Dirty(3), "PL1 pushes PL2");
            second.Text = "14";
            Check(first.Text == "14" && profiles.Draft.Config.Pl1 == 14, "PL2 pushes PL1");
            choose(2);
            Check(profiles.EditingIndex == 2 && profiles.RunningProfileIndex == -1 && hw.Calls.Count == 0 &&
                nav.Visibility == System.Windows.Visibility.Visible && dots[3].Visibility == System.Windows.Visibility.Visible &&
                actions.Visibility == System.Windows.Visibility.Collapsed, "read-only inspect with background draft");
            var enabled = Field<System.Windows.Controls.CheckBox>(win,"enabled");
            enabled.IsChecked = true;
            Check(hw.Calls.Count == 0 && profiles.Enabled, "enabling alone cannot apply");
            choose(3);
            Finish(win);
            Check(hw.Calls.Single().Pl1 == 8 && first.Text == "14" && profiles.RunningProfileIndex == 3 &&
                profiles.EditingIndex == 3 && actions.Visibility == System.Windows.Visibility.Visible &&
                commit.Content.ToString().Contains("立即应用到 ④ 超静音"), "switch saved, preserve draft, apply banner");
            choose(2);
            Finish(win);
            var curve = Field<FanCurveCanvas>(win,"curve");
            profiles.Draft.Cpu.Move(2,65,33,true);
            curve.Refresh();
            Check(actions.Visibility == System.Windows.Visibility.Visible && profiles.Dirty(2), "point edit lights banner");
            profiles.Draft.Cpu.Undo();
            curve.Refresh();
            Check(!profiles.Dirty(2) && actions.Visibility == System.Windows.Visibility.Collapsed, "undo clears banner");
            choose(3);
            Finish(win);
            commit.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Finish(win);
            Check(hw.Calls.Count == 4 && hw.Calls.Last().Pl1 == 14 && profiles.Saved.Pl1 == 14 &&
                !profiles.Dirty(3) && nav.Visibility == System.Windows.Visibility.Collapsed &&
                actions.Visibility == System.Windows.Visibility.Collapsed && AsusControl.WriteAttempts == 0, "commit current only and clear dots");
        }
        finally { System.Threading.SynchronizationContext.SetSynchronizationContext(previous); win.Close(); }
    }

    private static void C11()
    {
        var prefs = new Settings();
        var book = Preview.MockProfiles(prefs);
        var win = Preview.Hidden(prefs,book);
        var widget = new CompactWindow(prefs,true);
        try
        {
            var s = Preview.Sample();
            var hero = Field<System.Windows.Controls.TextBlock[]>(win,"hero");
            var units = Field<System.Windows.Controls.TextBlock[]>(win,"units");
            var rail = Field<PowerRail>(win,"cpuRail");
            var fallback = Field<System.Windows.Controls.Border>(win,"fallback");
            var burst = Field<System.Windows.Controls.Border>(rail,"burst");
            var cells = Field<System.Windows.Controls.TextBlock[]>(widget,"cells");
            Check(PowerRail.Ceiling(book.Saved) == 30 && Math.Abs(PowerRail.Ceiling(prefs.Profiles[0])-84) < .001, "adaptive rail");
            s.CpuPowerW = Reading.CpuPower(22.5,SensorSource.PawnIo);
            win.Update(s,"game",new FrameReadout(),true,null,null);
            widget.Data(s,book,"");
            Check(hero[0].Text == "22.5" && units[0].Text == "W" && rail.Visibility == System.Windows.Visibility.Visible &&
                burst.Visibility == System.Windows.Visibility.Visible && fallback.Visibility == System.Windows.Visibility.Collapsed &&
                cells[4].Text == "28.6 W", "real power and burst");
            var missing = new HardwareTelemetry(() => GpuState.SleepingD3,null,null).Read(DateTime.UtcNow,1);
            missing.CpuTempC = s.CpuTempC;
            missing.OnAc = true;
            win.Update(missing,"",new FrameReadout(),false,null,null);
            widget.Data(missing,book,"");
            Check(hero[0].Text == "68" && units[0].Text == "°C" && rail.Visibility == System.Windows.Visibility.Collapsed &&
                fallback.Visibility == System.Windows.Visibility.Visible && Field<System.Windows.Controls.TextBlock>(widget,"unit").Text == "°C" &&
                cells[4].Text == "已休眠省电" && cells[5].Text == "不唤醒独显" && !missing.GpuPowerW.Value.HasValue &&
                Field<System.Windows.Controls.Border>(win,"gameCard").Visibility == System.Windows.Visibility.Collapsed,
                "no W hero, game or synthetic sleeping GPU data");
            missing.OnAc = false;
            missing.BatteryPercent = 74;
            missing.BatteryW = -13.8;
            widget.Data(missing,book,"");
            Check(cells[4].Text == "74%" && cells[5].Text == "整机 -13.8W", "battery takes precedence over sleeping GPU");
            Check(!win.IsVisible && !widget.IsVisible && !Field<System.Windows.Media.RotateTransform>(win,"rotor").HasAnimatedProperties &&
                !Field<LiveMeter>(widget,"dial").HasAnimatedProperties, "detached visuals must not animate");
        }
        finally { widget.Close(); win.Close(); }
    }

    private static void C12()
    {
        var work = new System.Drawing.Rectangle(-1920,-100,1920,1040);
        foreach (double scale in new[] { 1,1.25,1.5,2 })
        {
            var size = CompactCardLayout.Pixels(scale);
            Check(size.Width == 196*scale && size.Height == 224*scale && size != CompactLayout.Pixels(true,scale), "independent geometry");
            var box = new System.Drawing.Rectangle(work.Right-size.Width-8,100,size.Width,size.Height);
            var anchor = CompactLayout.Snap(box,"second",work,scale);
            var reduced = new System.Drawing.Rectangle(0,0,800,600);
            Check(anchor.Edge == SnapEdge.Right && CompactLayout.Place(anchor,work,size).Right == work.Right &&
                reduced.Contains(CompactLayout.Place(anchor,reduced,size)), "widget snap and display removal");
        }
        var rows = CompactLayout.Lines(Preview.Sample(),new FrameReadout { Fps = 118, Low1Pct = 84 },true);
        var runs = GameOverlay.Runs(rows);
        var hud = GameOverlay.Position(work,14,OverlayCorner.TopLeft);
        var cpu = GameOverlay.RunOrigin(1,hud.Size);
        var gpu = GameOverlay.RunOrigin(2,hud.Size);
        Check(rows.Length == 3 && runs[0] == "FPS 118  1% Low 84" && runs[1] == "CPU 18W 68°" && runs[2] == "GPU 29W 62°" &&
            cpu.Y == gpu.Y && cpu.X < gpu.X && cpu.Y > GameOverlay.RunOrigin(0,hud.Size).Y, "two HUD rows, three runs");
        Check(System.Windows.Automation.AutomationProperties.GetName(UiTheme.Arrows(false,delegate {})) == "小窗化" &&
            UiTheme.Arrows(true,delegate {}).Content is System.Windows.Shapes.Path, "vector widget controls");
    }

    private static void C13()
    {
        var hw = new Fake();
        var prefs = new Settings();
        var book = new Profiles(prefs,hw);
        prefs.ControlEnabled = true;
        Action idle = delegate { };
        bool saveOk = false, saveThrows = false;
        var win = new MainWindow(prefs,idle,delegate {
            if (saveThrows) throw new IOException("simulated disk failure");
            return saveOk;
        },idle,delegate { },idle,null,null,book);
        var previous = System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(win.Dispatcher));
        try
        {
            Action<System.Windows.Controls.Button> click = b => {
                b.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Finish(win);
            };
            var commit = Field<System.Windows.Controls.Button>(win,"commit");
            var mode = Field<System.Windows.Controls.TextBlock>(win,"mode");
            var status = Field<System.Windows.Controls.TextBlock>(win,"status");
            var rail = Field<PowerRail>(win,"cpuRail");
            var labels = Field<System.Windows.Controls.TextBlock[]>(rail,"labels");
            var first = Field<System.Windows.Controls.TextBox>(win,"pl1");
            win.Update(Preview.Sample(),"",new FrameReadout(),false,null,null);
            win.SwitchProfile(2);
            Finish(win);
            first.Text = "15";
            book.Draft.Cpu.Move(2,65,33,true);
            click(commit);
            Check(hw.Calls.Count == 2 && book.Saved.Pl1 == 20 && book.RunningProfileIndex == 2 &&
                book.RunningUnsaved && book.CanRetrySave && book.Dirty(2) && book.DisplayProfile.Pl1 == 15 &&
                book.DisplayProfile.Cpu[10] == 33 && labels[0].Text == "15W" &&
                mode.Text.Contains("未保存") && commit.Content.ToString().Contains("重试保存"), "device accepted, disk unchanged");
            saveThrows = true;
            click(commit);
            saveThrows = false;
            Check(hw.Calls.Count == 2 && book.Saved.Pl1 == 20 && book.RunningUnsaved, "exception on saving cannot roll back hardware");
            book.Draft.Cpu.Move(2,65,31,true);
            Check(book.DisplayProfile.Cpu[10] == 33 && !book.CanRetrySave, "applied curve is an independent snapshot");
            var actions = Field<System.Windows.Controls.Grid>(win,"actions");
            var buttons = (System.Windows.Controls.StackPanel)actions.Children[0];
            click((System.Windows.Controls.Button)buttons.Children[0]);
            Check(!book.Dirty(2) && book.Draft.Config.Pl1 == 20 && book.DisplayProfile.Pl1 == 15 &&
                book.RunningUnsaved && labels[0].Text == "15W" && status.Text.Contains("未保存") &&
                !status.Text.Contains("已生效") && hw.Calls.Count == 2, "discard never fakes a device rollback");
            prefs.ControlEnabled = false;
            win.SwitchProfile(3);
            Check(book.SelectorIndex == 3 && book.DisplayIndex == 2 && book.DisplayProfile.Pl1 == 15 &&
                labels[0].Text == "15W" && mode.Text.Contains("未保存") && hw.Calls.Count == 2,
                "read-only browsing cannot hide pending device limits");
            prefs.ControlEnabled = true;
            win.SwitchProfile(2);
            Finish(win);
            Check(hw.Calls.Count == 3 && !book.RunningUnsaved && labels[0].Text == "20W" &&
                status.Text.Contains("已生效"), "explicit reapply restores saved profile");
            first.Text = "16";
            click(commit);
            saveOk = true;
            click(commit);
            Check(hw.Calls.Count == 4 && !book.RunningUnsaved && !book.Dirty(2) &&
                book.DisplayProfile.Pl1 == 16 && book.Saved.Pl1 == 16 && labels[0].Text == "16W" &&
                status.Text.Contains("已生效") && AsusControl.WriteAttempts == 0, "successful retry only saves to disk");
        }
        finally { System.Threading.SynchronizationContext.SetSynchronizationContext(previous); win.Close(); }
    }

    private static void C14()
    {
        // The test executable is a real unsigned PE. Verify it as data; never load it.
        string file = typeof(VerifyControl).Assembly.Location;
        using (var input = File.OpenRead(file))
            Check(PawnIoRapl.Authenticode(input) != 0, "WinVerifyTrust must reject an unsigned PE");
        using (var reader = new PawnIoRapl())
        {
            int connects = 0;
            Action<byte[]> connect = delegate { connects++; };
            reader.WithVerifiedModule(null,connect);
            Check(connects == 0 && reader.Module.Contains("缺少"), "missing module must not start DLL loading");
            reader.WithVerifiedModule(file,connect);
            Check(connects == 0 && reader.Module == "模块头无效", "invalid module must not start DLL loading");
        }
    }

    [STAThread]
    private static int Main()
    {
        try
        {
            foreach (Action test in new Action[] { C01, C02, C03, C04, C05, C06, C07, C08, C09, C10, C11, C12, C13, C14 })
            {
                test();
                Console.WriteLine("PASS " + test.Method.Name);
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
