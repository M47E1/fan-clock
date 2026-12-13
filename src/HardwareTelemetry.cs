using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace FanClock
{
    public enum GpuState : byte { Unavailable, Active, SleepingD3 }
    public enum SensorSource : byte { None, AsusDsts, Nvml, LibreHardwareMonitor, Pci, PawnIo }
    public enum SampleQuality : byte { Missing, Valid, Anomaly, Sleeping }

    public struct Reading
    {
        public readonly double? Value;
        public readonly SensorSource Source;
        public readonly SampleQuality Quality;

        internal Reading(double? value, SensorSource source, SampleQuality quality)
        {
            Value = quality == SampleQuality.Valid ? value : null;
            Source = source;
            Quality = quality;
        }

        private static Reading Check(double? x, SensorSource source, double min, double max)
        {
            return new Reading(x, source, !x.HasValue ? SampleQuality.Missing :
                !double.IsInfinity(x.Value) && x >= min && x <= max ? SampleQuality.Valid : SampleQuality.Anomaly);
        }

        public static Reading Temperature(double? c, SensorSource source) { return Check(c, source, -10, 130); }
        public static Reading Fan(double? rpm, SensorSource source) { return Check(rpm, source, 0, 20000); }
        public static Reading CpuPower(double? w, SensorSource source) { return Check(w, source, 0, 500); }
        public static Reading GpuPower(double? w, double defaultLimitW)
        {
            double limit = defaultLimitW > 0 && defaultLimitW < double.PositiveInfinity ? defaultLimitW : 0;
            return Check(w, SensorSource.Nvml, 0, Math.Max(600, 2.5 * limit));
        }
        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} [{1}/{2}]",
                Value.HasValue ? Value.Value.ToString("0.##", CultureInfo.InvariantCulture) : "—", Source, Quality);
        }
    }

    public sealed class HardwareSnapshot
    {
        public DateTime TimestampUtc;
        public long MonoMs;
        public GpuState GpuState;
        public Reading CpuTempC, CpuPowerW, CpuFanRpm, GpuTempC, GpuPowerW, GpuFanRpm;

        // Live only: the six serialized readings and their order stay unchanged.
        internal double? CpuLoad, CpuMHz, BatteryW;
        internal int? BatteryPercent;
        internal bool? OnAc;

        public Reading[] Metrics()
        {
            return new[] { CpuTempC, CpuPowerW, CpuFanRpm, GpuTempC, GpuPowerW, GpuFanRpm };
        }

        public string TrayReadout(bool cpuTemperature = false)
        {
            if (cpuTemperature) return CpuTempC.Value.HasValue ?
                Math.Round(CpuTempC.Value.Value, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture) : "—";
            double rpm = Math.Max(CpuFanRpm.Value ?? -1, GpuFanRpm.Value ?? -1);
            return rpm < 0 ? "—" : rpm == 0 ? "0" : (rpm / 1000).ToString("0.0", CultureInfo.InvariantCulture);
        }
    }

    public interface ISensorProvider
    {
        HardwareSnapshot Read(DateTime utc, long monoMs);
    }

    public struct GpuSample
    {
        public double? TempC, PowerW;
        public double DefaultLimitW;
        public string Status;
    }

    public sealed class HardwareTelemetry : ISensorProvider, IDisposable
    {
        private readonly SystemTelemetry system = new SystemTelemetry();
        internal readonly PawnIoRapl Rapl = new PawnIoRapl();
        public void Dispose() { Rapl.Dispose(); }
        private readonly Func<GpuState> pci;
        private readonly Func<GpuSample> nvml;
        private readonly Action<HardwareSnapshot> board;
        public string NvmlStatus { get; private set; }
        public string AsusStatus { get; private set; }
        internal GpuState PowerState() { return pci(); }

        public HardwareTelemetry() : this(Nvidia.PowerState, Nvidia.Query, null)
        {
            board = ReadBoard;
        }

        public HardwareTelemetry(Func<GpuState> pci, Func<GpuSample> nvml, Action<HardwareSnapshot> board)
        {
            this.pci = pci;
            this.nvml = nvml;
            this.board = board;
        }

        public HardwareSnapshot Read(DateTime utc, long monoMs)
        {
            var s = new HardwareSnapshot { TimestampUtc = utc, MonoMs = monoMs };
            if (board != null) board(s);
            s.GpuState = pci();
            // Even DLL loading, initialization and shutdown are inside the D0 gate.
            if (s.GpuState != GpuState.Active)
            {
                bool d3 = s.GpuState == GpuState.SleepingD3;
                NvmlStatus = d3 ? "skipped (PCI D3)" : "skipped (no unambiguous PCI D0)";
                s.GpuPowerW = s.GpuTempC = new Reading(null, SensorSource.Pci,
                    d3 ? SampleQuality.Sleeping : SampleQuality.Missing);
            }
            else
            {
                GpuSample g = nvml();
                NvmlStatus = g.Status;
                s.GpuTempC = Reading.Temperature(g.TempC, SensorSource.Nvml);
                s.GpuPowerW = Reading.GpuPower(g.PowerW, g.DefaultLimitW);
            }
            return s;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
            uint mode, uint attributes, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool DeviceIoControl(SafeFileHandle handle, uint code, uint[] request, uint size,
            [Out] uint[] reply, uint replySize, out uint bytes, IntPtr overlapped);

        internal static SafeFileHandle OpenRead(string path)
        {
            return CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        }

        private enum AsusId : uint { CpuTemp = 0x120094, CpuFan = 0x110013, GpuFan = 0x110014 }
        private static double? Dsts(SafeFileHandle h, AsusId id)
        {
            uint bytes;
            uint[] reply = new uint[4];
            uint[] request = { 0x53545344, 8, (uint)id, 0 };
            if (h.IsInvalid || !DeviceIoControl(h, 0x22240C, request, 16, reply, 16, out bytes, IntPtr.Zero)
                || bytes < 4 || (reply[0] & 0x10000) == 0) return null;
            return reply[0] & 0xffff;
        }

        private void ReadBoard(HardwareSnapshot s)
        {
            using (var h = OpenRead(@"\\.\ATKACPI"))
            {
                AsusStatus = h.IsInvalid ? "unavailable, Win32=" + Marshal.GetLastWin32Error() : "read handle, DSTS only";
                s.CpuTempC = Reading.Temperature(Dsts(h, AsusId.CpuTemp), SensorSource.AsusDsts);
                s.CpuFanRpm = Reading.Fan(100 * Dsts(h, AsusId.CpuFan), SensorSource.AsusDsts);
                s.GpuFanRpm = Reading.Fan(100 * Dsts(h, AsusId.GpuFan), SensorSource.AsusDsts);
            }
            system.Read(s);
            double? watts = Rapl.Read();
            if (!watts.HasValue || s.CpuTempC.Quality == SampleQuality.Missing) LibreCpu.ReadPublished(s);
            if (watts.HasValue) s.CpuPowerW = Reading.CpuPower(watts,SensorSource.PawnIo);
        }
    }

    internal static class LibreCpu
    {
        // Reflection-only: Computer.Open can initialize drivers. Never execute an adjacent assembly.
        internal static string Probe()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LibreHardwareMonitorLib.dll");
            if (!File.Exists(path)) return "absent";
            try
            {
                var a = Assembly.ReflectionOnlyLoadFrom(path);
                return a.GetType("LibreHardwareMonitor.Hardware.Computer") == null ? "incompatible" :
                    "metadata only, version " + a.GetName().Version;
            }
            catch (Exception e) { return "unavailable: " + e.GetType().Name; }
        }

        private static long nextCheck;
        private static bool published;
        private static Task<HardwareSnapshot> pending;
        internal static readonly TimeSpan QueryTimeout = TimeSpan.FromMilliseconds(500);
        internal static void ReadPublished(HardwareSnapshot s)
        {
            s.CpuPowerW = Reading.CpuPower(null, SensorSource.LibreHardwareMonitor);
            // Cache only publisher presence, never the sensor values. Do not start a provider.
            try
            {
                long now = Stopwatch.GetTimestamp();
                if (now >= nextCheck)
                {
                    var processes = Process.GetProcessesByName("LibreHardwareMonitor");
                    published = processes.Length != 0;
                    foreach (var p in processes) p.Dispose();
                    nextCheck = now + 10 * Stopwatch.Frequency;
                }
                if (!published) return;
                // EnumerationOptions does not bound connection setup. Allow only one
                // outstanding query; never publish a late result into a newer snapshot.
                var result = BoundedQuery(QueryCpu);
                if (result == null) return;
                s.CpuPowerW = result.CpuPowerW;
                if (s.CpuTempC.Quality == SampleQuality.Missing && result.CpuTempC.Source != SensorSource.None)
                    s.CpuTempC = result.CpuTempC;
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static HardwareSnapshot BoundedQuery(Func<HardwareSnapshot> query)
        {
            if (pending != null && !pending.IsCompleted) return null;
            pending = Task.Run<HardwareSnapshot>(query);
            return pending.Wait(QueryTimeout) ? pending.Result : null;
        }

        private static HardwareSnapshot QueryCpu()
        {
            var result = new HardwareSnapshot { CpuPowerW = Reading.CpuPower(null, SensorSource.LibreHardwareMonitor) };
            try
            {
                using (var query = new ManagementObjectSearcher(@"root\LibreHardwareMonitor",
                    "SELECT SensorType, Value FROM Sensor WHERE Name='CPU Package'",
                    new EnumerationOptions { Timeout = QueryTimeout, ReturnImmediately = true }))
                using (var rows = query.Get())
                foreach (ManagementObject row in rows)
                using (row)
                {
                    if (row["Value"] == null) continue;
                    double x = Convert.ToDouble(row["Value"], CultureInfo.InvariantCulture);
                    if ((string)row["SensorType"] == "Power") result.CpuPowerW = Reading.CpuPower(x, SensorSource.LibreHardwareMonitor);
                    if ((string)row["SensorType"] == "Temperature") result.CpuTempC = Reading.Temperature(x, SensorSource.LibreHardwareMonitor);
                }
            }
            catch (SystemException) { } // optional WMI provider disconnected or inaccessible
            return result;
        }
    }
}
