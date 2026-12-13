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

    [STAThread]
    private static int Main()
    {
        try
        {
            foreach (Action test in new Action[] { C01, C02, C03, C04, C05, C06, C07, C08 })
            {
                test();
                Console.WriteLine("PASS " + test.Method.Name);
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
