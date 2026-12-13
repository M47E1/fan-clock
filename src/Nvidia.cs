using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FanClock
{
    internal sealed class NativeModule : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);
        private IntPtr module;

        internal NativeModule(string path)
        {
            // Only the absolute DLL directory and System32 for dependencies, never CWD/PATH.
            module = LoadLibraryEx(path, IntPtr.Zero, 0x100 | 0x800);
            if (module == IntPtr.Zero) throw new DllNotFoundException(Path.GetFileName(path) + " Win32=" + Marshal.GetLastWin32Error());
        }

        internal T Bind<T>(string name) where T : class
        {
            IntPtr address = GetProcAddress(module, name);
            if (address == IntPtr.Zero) throw new EntryPointNotFoundException(name);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        public void Dispose()
        {
            if (module != IntPtr.Zero) FreeLibrary(module);
            module = IntPtr.Zero;
        }
    }

    internal static class Nvidia
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Device { public int Size; public Guid Class; public uint Node; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Key { public Guid Guid; public uint Id; }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr devices, uint index, ref Device device);
        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devices);
        [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_IDW(uint node, StringBuilder id, int size, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int CM_Get_DevNode_PropertyW(uint node, ref Key key, out uint type,
            [Out] uint[] data, ref uint size, uint flags);

        internal static GpuState PowerState()
        {
            Guid display = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");
            var key = new Key { Guid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 32 };
            IntPtr list = SetupDiGetClassDevs(ref display, "PCI", IntPtr.Zero, 2); // DIGCF_PRESENT
            if (list == new IntPtr(-1)) return GpuState.Unavailable;
            try
            {
                var device = new Device { Size = Marshal.SizeOf(typeof(Device)) };
                int active = 0;
                var id = new StringBuilder(256);
                for (uint i = 0; ; i++)
                {
                    if (!SetupDiEnumDeviceInfo(list, i, ref device))
                        return Marshal.GetLastWin32Error() == 259 && active == 1 ? GpuState.Active : GpuState.Unavailable;
                    if (CM_Get_Device_IDW(device.Node, id, id.Capacity, 0) != 0) return GpuState.Unavailable;
                    if (!id.ToString().StartsWith(@"PCI\VEN_10DE&", StringComparison.OrdinalIgnoreCase)) continue;
                    // DEVPKEY_Device_PowerData -> CM_POWER_DATA: byte size, most recent DEVICE_POWER_STATE.
                    uint type, size = 128;
                    var data = new uint[32];
                    if (CM_Get_DevNode_PropertyW(device.Node, ref key, out type, data, ref size, 0) != 0 ||
                        type != 0x1003 || size < 8 || data[0] < 8 || data[0] > size) return GpuState.Unavailable;
                    if (data[1] == 4) return GpuState.SleepingD3; // Windows reports both D3hot and D3cold as D3.
                    if (data[1] != 1) return GpuState.Unavailable;
                    active++;
                }
            }
            finally { SetupDiDestroyDeviceInfoList(list); }
        }

        private delegate int Lifecycle();
        private delegate int Count(out uint count);
        private delegate int Handle(uint index, out IntPtr device);
        private delegate int Temperature(IntPtr device, uint type, out uint degrees);
        private delegate int Power(IntPtr device, out uint milliwatts);

        private static double? Watts(NativeModule dll, string name, IntPtr device)
        {
            uint mw;
            try { return dll.Bind<Power>(name)(device, out mw) == 0 ? mw / 1000.0 : (double?)null; }
            catch (EntryPointNotFoundException) { return null; }
        }

        internal static GpuSample Query()
        {
            var g = new GpuSample();
            string path = Path.Combine(Environment.SystemDirectory, "nvml.dll");
            if (!File.Exists(path)) path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"NVIDIA Corporation\NVSMI\nvml.dll");
            try
            {
                using (var dll = new NativeModule(path))
                {
                    var shutdown = dll.Bind<Lifecycle>("nvmlShutdown");
                    int status = dll.Bind<Lifecycle>("nvmlInit_v2")();
                    if (status != 0) return new GpuSample { Status = "init status=" + status };
                    try
                    {
                        uint count, c;
                        IntPtr device;
                        if (dll.Bind<Count>("nvmlDeviceGetCount_v2")(out count) != 0 || count != 1)
                            return new GpuSample { Status = "device count unavailable or ambiguous" };
                        status = dll.Bind<Handle>("nvmlDeviceGetHandleByIndex_v2")(0, out device);
                        if (status != 0) return new GpuSample { Status = "device status=" + status };
                        if (dll.Bind<Temperature>("nvmlDeviceGetTemperature")(device, 0, out c) == 0) g.TempC = c;
                        g.DefaultLimitW = Watts(dll, "nvmlDeviceGetPowerManagementDefaultLimit", device) ?? 0;
                        g.PowerW = Watts(dll, "nvmlDeviceGetPowerUsage", device);
                        g.Status = "D0, queried";
                    }
                    finally { shutdown(); }
                }
            }
            catch (DllNotFoundException e) { g.Status = e.Message; }
            catch (EntryPointNotFoundException e) { g.Status = "missing: " + e.Message; }
            return g;
        }
    }
}
