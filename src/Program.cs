using System;
using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Runtime.InteropServices;
using System.IO;
using System.Threading;

[assembly: System.Reflection.AssemblyVersion("2.0.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("VerifyM2")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("VerifyM3")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("VerifyReview")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("VerifyControl")]
namespace FanClock
{
    internal static class Program
    {
        internal static bool ApplicationMode { get; private set; }

        internal static string LogUsers()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(new SecurityIdentifier("S-1-5-32-559")) ? "yes" : "no";
            }
            catch (SystemException e) { return "unknown: " + e.GetType().Name; }
        }

        [DllImport("kernel32.dll")] private static extern bool AttachConsole(uint pid);
        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int id);
        [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr handle);

        private const string WakeName = @"Local\FanClockWakeMain";
        private const EventWaitHandleRights WakeRights = EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize;

        [DllImport("advapi32.dll")]
        private static extern bool SetKernelObjectSecurity(Microsoft.Win32.SafeHandles.SafeWaitHandle handle,
            int information, byte[] descriptor);

        internal static EventWaitHandle CreateWake(string name)
        {
            var acl = new EventWaitHandleSecurity();
            using (var identity = WindowsIdentity.GetCurrent())
                acl.AddAccessRule(new EventWaitHandleAccessRule(identity.User, WakeRights, AccessControlType.Allow));

            // A high-integrity owner must also allow medium-integrity writes to this event only.
            // Framework's managed ACL drops mandatory label ACEs, so apply the raw label separately.
            var label = new RawSecurityDescriptor("S:(ML;;NW;;;ME)");
            var bytes = new byte[label.BinaryLength];
            label.GetBinaryForm(bytes, 0);
            bool created;
            EventWaitHandle wake;
            try { wake = new EventWaitHandle(false, EventResetMode.AutoReset, name, out created, acl); }
            catch (UnauthorizedAccessException) { return null; }
            catch (WaitHandleCannotBeOpenedException) { return null; }
            if (created && SetKernelObjectSecurity(wake.SafeWaitHandle, 0x10, bytes)) return wake;
            wake.Dispose();
            return null;
        }

        internal static void SignalWake(string name, bool startup, Action grantActivation)
        {
            if (startup) return;
            // A simultaneous launch can see the mutex before the event has been initialized.
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    EventWaitHandle wake;
                    if (EventWaitHandle.TryOpenExisting(name, EventWaitHandleRights.Modify, out wake))
                    {
                        using (wake)
                        {
                            // Failure to transfer focus must not suppress restoration.
                            try { grantActivation(); }
                            catch (InvalidOperationException) { }
                            catch (System.ComponentModel.Win32Exception) { }
                            wake.Set();
                        }
                        return;
                    }
                }
                catch (UnauthorizedAccessException) { }
                Thread.Sleep(25);
            }
        }

        private static Mutex ClaimInstance()
        {
            bool created;
            try
            {
                var mutex = new Mutex(false, @"Local\FanClockSingleInstance", out created);
                if (created) return mutex;
                mutex.Dispose();
            }
            catch (UnauthorizedAccessException) { } // A standard launch may not open the elevated mutex.
            return null;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            bool startup = args.Length == 1 && args[0] == "--startup";
            if (args.Length == 0 || startup)
            {
                using (var instance = ClaimInstance())
                {
                    if (instance == null) { SignalWake(WakeName, startup, ForegroundTracker.GrantActivation); return 0; }
                    using (var wake = CreateWake(WakeName))
                    {
                        if (wake == null) return 1;
                        ApplicationMode = true;
                        return AppHost.Run(startup, wake);
                    }
                }
            }
            // Never overwrite an inherited pipe/file handle by attaching to the parent console.
            if (GetFileType(GetStdHandle(-11)) == 0) AttachConsole(uint.MaxValue);
            if (Console.IsOutputRedirected)
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
            try
            {
                if (args.Length == 1 && args[0] == "--probe") return Probe();
                if (args.Length == 1 && args[0] == "--smoke-ui") return Smoke();
                if (args.Length == 2 && (args[0] == "--render-previews" || args[0] == "--preview")) return Preview.Export(args[1]);
                Console.WriteLine("FanClock v2.0 | Usage: FanClock.exe [--probe | --smoke-ui | --preview <dir> | --render-previews <dir>]");
                return 2;
            }
            catch (Exception e) { Console.WriteLine(e); return 1; }
        }

        internal static int Smoke()
        {
            AppHost.ConfigureRendering();
            DateTime launched;
            using (var self = Process.GetCurrentProcess()) launched = self.StartTime.ToUniversalTime();
            var prefs = new Settings();
            var sample = new HardwareSnapshot { CpuFanRpm = Reading.Fan(4700, SensorSource.AsusDsts) };
            var fps = new FrameReadout { Fps = 118, Low1Pct = 84 };
            var lines = CompactLayout.Lines(sample, fps, true);
            using (var icon = TrayController.Badge(sample.TrayReadout(), 32))
                if (icon.Width != 32) throw new InvalidOperationException("Tray rendering");
            Action idle = delegate { };
            var profiles = Preview.MockProfiles(prefs);
            using (var tray = new TrayController(prefs, idle, idle, idle, idle, idle, true))
            {
                tray.AddProfiles(profiles, delegate { throw new InvalidOperationException("smoke switch"); }, idle);
                tray.Update(sample);
                prefs.TrayMode = TrayMode.CpuTemp;
                tray.Update(sample);
            }
            var shell = Preview.Hidden(prefs,profiles);
            try { shell.MeasureHidden(null); Console.WriteLine("Dashboard: Monitor / Fans & Power / Settings | 4 tracks + 8-point curves | wide + narrow (hidden)"); }
            finally { shell.Close(); }
            var widget = new CompactWindow(prefs, true);
            try
            {
                widget.Data(sample,profiles,"");
                widget.MeasureHidden();
                widget.Data(Preview.Sample(),profiles,"");
                widget.MeasureHidden();
            }
            finally { widget.Close(); }
            Console.WriteLine("Tray: 4.7 | Compact: 196x224 DIP | HUD: 2 rows (hidden)");
            var area = new System.Drawing.Rectangle(-10000, -10000, 800, 600);
            using (var overlay = new GameOverlay())
            {
                bool ok = overlay.Render(IntPtr.Zero, area, prefs, lines, true);
                Console.WriteLine("Overlay: " + overlay.BackendName + (overlay.LastError == null ? "" : " | " + overlay.LastError));
                if (!ok) return 1;
                prefs.OverlayFontSize = 24;
                if (!overlay.Render(IntPtr.Zero, area, prefs, lines, true)) return 1;
            }
            using (var fallback = new GameOverlay())
            {
                if (!fallback.Render(IntPtr.Zero, area, prefs, lines, true, true))
                    throw new InvalidOperationException(fallback.LastError);
                Console.WriteLine("Fallback: " + fallback.BackendName + " (hidden)");
            }
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "FanClock v2.0 x64 | smoke OK | cold-start: {0:F1} ms",
                (DateTime.UtcNow - launched).TotalMilliseconds));
            return ReadOnlyCheck();
        }

        private static int ReadOnlyCheck()
        {
            Console.WriteLine("DEVS attempts=" + AsusControl.WriteAttempts);
            return !ApplicationMode && AsusControl.WriteAttempts == 0 ? 0 : 1;
        }

        internal static int Probe()
        {
            var timer = Stopwatch.StartNew();
            using (var sensors = new HardwareTelemetry())
                return Report(sensors,timer);
        }
        private static int Report(HardwareTelemetry sensors, Stopwatch timer)
        {
            sensors.Read(DateTime.UtcNow,FrameMetrics.NowTicks() / TimeSpan.TicksPerMillisecond);
            Thread.Sleep(200); // establish a real load and energy interval
            var s = sensors.Read(DateTime.UtcNow, FrameMetrics.NowTicks() / TimeSpan.TicksPerMillisecond);
            timer.Stop();
            DateTime ready = DateTime.UtcNow;
            DateTime launched;
            using (var self = Process.GetCurrentProcess()) launched = self.StartTime.ToUniversalTime();

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "FanClock v2.0 x64 | read-only | startup to second sample: {0:F1} ms (sampling: {1:F1} ms)",
                (ready - launched).TotalMilliseconds, timer.Elapsed.TotalMilliseconds));
            Console.WriteLine("ATKACPI: " + sensors.AsusStatus);
            var caps = AsusControl.Probe();
            Console.WriteLine("ASUS control (DSTS only): " + caps.Product + " | " + caps.Summary);
            Console.WriteLine("GPU: " + s.GpuState + " | NVML: " + sensors.NvmlStatus);
            Console.WriteLine("CPU: {0} C | {1} W | {2} RPM", s.CpuTempC, s.CpuPowerW, s.CpuFanRpm);
            Console.WriteLine("GPU: {0} C | {1} W | {2} RPM", s.GpuTempC, s.GpuPowerW, s.GpuFanRpm);
            Console.WriteLine("Tray: " + s.TrayReadout());
            Console.WriteLine("CPU MHz: {0} | Load: {1}", Readout.Value(s.CpuMHz,"0",""),Readout.Value(s.CpuLoad,"0.0","%"));
            Console.WriteLine("Battery: " + Readout.Supply(s) + " | Rate: " + Readout.Value(s.BatteryW,"+0.0;-0.0;0.0"," W"));
            Console.WriteLine("PawnIO: " + sensors.Rapl.Driver + " | IntelMSR.bin: " + sensors.Rapl.Module);
            Console.WriteLine("LibreHardwareMonitorLib.dll: " + LibreCpu.Probe());
            Console.WriteLine("PresentMonService: " + PresentMonBridge.ServiceStatus());
            Console.WriteLine("PresentMonSharedService: " + PresentMonBridge.ServiceStatus("PresentMonSharedService"));
            Console.WriteLine("PresentMonAPI2Loader.dll: " + (PresentMonBridge.LoaderPath ?? "not found"));
            Console.WriteLine("PresentMonAPI2.dll: " + (PresentMonBridge.ApiPath ?? "not found"));
            Console.WriteLine("Performance Log Users (S-1-5-32-559): " + LogUsers());
            return ReadOnlyCheck();
        }
    }
}
