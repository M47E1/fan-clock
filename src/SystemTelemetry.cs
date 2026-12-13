using System;
using System.Runtime.InteropServices;

namespace FanClock
{
    internal sealed class SystemTelemetry
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PowerStatus
        {
            internal byte Ac, Flags, Percent, Saver;
            internal int Life, Full;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Battery
        {
            internal byte Ac, Present, Charging, Discharging;
            internal uint Reserved, Capacity, Remaining;
            internal int Rate;
            internal uint Time, Alert1, Alert2;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Processor
        {
            internal uint Number, MaxMHz, CurrentMHz, Limit, MaxIdle, Idle;
        }
        [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
        [DllImport("powrprof.dll")] private static extern int CallNtPowerInformation(int level, IntPtr input, int length,
            [Out] Processor[] output, int bytes);
        [DllImport("powrprof.dll")] private static extern int CallNtPowerInformation(int level, IntPtr input, int length,
            out Battery output, int bytes);

        private readonly Processor[] processors = new Processor[Environment.ProcessorCount];
        private long oldIdle, oldTotal;
        internal static double? Usage(long idle, long total)
        {
            return total > 0 && idle >= 0 && idle <= total ? (double?)(100.0 * (total-idle) / total) : null;
        }

        internal static double? Rate(int milliwatts, bool charging, bool discharging)
        {
            // SYSTEM_BATTERY_STATE.Rate is a signed LONG. Reject BATTERY_UNKNOWN_RATE and inconsistent flags.
            if (milliwatts == int.MinValue || charging == discharging ||
                (charging ? milliwatts <= 0 : milliwatts >= 0)) return null;
            return milliwatts / 1000.0;
        }

        internal void Read(HardwareSnapshot s)
        {
            long idle, kernel, user;
            if (GetSystemTimes(out idle,out kernel,out user))
            {
                long total = kernel + user; // kernel time includes idle
                if (oldTotal != 0) s.CpuLoad = Usage(idle-oldIdle,total-oldTotal);
                oldIdle = idle;
                oldTotal = total;
            }
            if (CallNtPowerInformation(11,IntPtr.Zero,0,processors,processors.Length * 24) == 0)
            {
                double sum = 0;
                int count = 0;
                foreach (var cpu in processors)
                    if (cpu.CurrentMHz > 0 && cpu.CurrentMHz < 20000) { sum += cpu.CurrentMHz; count++; }
                if (count != 0) s.CpuMHz = sum / count;
            }
            PowerStatus power;
            if (GetSystemPowerStatus(out power))
            {
                if (power.Ac <= 1) s.OnAc = power.Ac == 1;
                if (power.Percent <= 100 && (power.Flags & 128) == 0) s.BatteryPercent = power.Percent;
            }
            Battery state;
            if (CallNtPowerInformation(5,IntPtr.Zero,0,out state,32) == 0 && state.Present != 0)
            {
                if (!s.OnAc.HasValue) s.OnAc = state.Ac != 0;
                s.BatteryW = Rate(state.Rate,state.Charging != 0,state.Discharging != 0);
            }
        }
    }
}
