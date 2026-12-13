using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace FanClock
{
    public interface IFrameEventSource : IDisposable
    {
        string UnavailableReason { get; }
        bool TryStart(GameSession game);
        // Ordered, monotonic timestamps in TimeSpan ticks, using the Stopwatch/QPC epoch.
        bool Drain(Action<long, FpsSource> emit);
        void Stop();
    }

    public sealed class PresentMonBridge : IFrameEventSource, IFrameDelivery
    {
        internal const string Sleeping = "NVIDIA 独显处于 D3，已暂停 PresentMon";
        private readonly Func<GpuState> power;
        private readonly PresentStream stream = new PresentStream();
        private readonly Func<long> clock;
        private readonly Func<bool> serviceRunning;
        private long checkAt;
        public PresentMonBridge(Func<GpuState> gpuState = null, Func<long> monotonic = null, Func<bool> running = null)
        {
            power = gpuState ?? Nvidia.PowerState;
            clock = monotonic ?? FrameMetrics.NowTicks;
            serviceRunning = running ?? (() => ServiceStatus() == "Running" || ServiceStatus("PresentMonSharedService") == "Running");
        }
        public long? UntilExclusive { get { return null; } }
        public ulong? SwapChain { get { return stream.Primary; } }

        public static string ServiceStatus(string name = "PresentMonService")
        {
            try { using (var service = new ServiceController(name)) return service.Status.ToString(); }
            catch (InvalidOperationException e)
            {
                var error = e.InnerException as Win32Exception;
                return error == null ? "unavailable" : "unavailable, Win32=" + error.NativeErrorCode;
            }
            catch (Win32Exception e) { return "unavailable, Win32=" + e.NativeErrorCode; }
        }

        private static string Find(string file)
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Intel\PresentMon");
            foreach (string dir in new[] { AppDomain.CurrentDomain.BaseDirectory, root,
                Path.Combine(root, "Service"), Path.Combine(root, "SDK") })
            {
                string path = Path.Combine(dir, file);
                if (File.Exists(path)) return path;
            }
            return null;
        }
        public static string LoaderPath { get { return Find("PresentMonAPI2Loader.dll"); } }
        public static string ApiPath { get { return Find("PresentMonAPI2.dll"); } }

        // PresentMon v2.3.1, IntelPresentMon/PresentMonAPI2/PresentMonAPI.h (C ABI major 3).
        [StructLayout(LayoutKind.Sequential)]
        private struct Element
        {
            public int Metric, Stat;
            public uint Device, Index;
            public ulong Offset, Size;
        }
        private delegate int Version([Out] byte[] version);
        private delegate int Open(out IntPtr session);
        private delegate int Track(IntPtr session, uint pid);
        private delegate int Register(IntPtr session, out IntPtr query, [In, Out] Element[] fields, ulong count, out uint size);
        private delegate int Consume(IntPtr query, uint pid, [Out] byte[] data, ref uint count);
        private delegate int Release(IntPtr handle);

        private NativeModule module;
        private IntPtr session, query;
        private Process process;
        private DateTime processStart;
        private uint pid;
        private Track stop;
        private Release free, close;
        private Consume consume;
        private const int Batch = 256;
        private int stride, chainOffset, presentOffset, lagOffset, durationOffset;
        private byte[] data;
        public string UnavailableReason { get; private set; }

        internal NativeModule Loader(string path)
        {
            // One library reference per bridge, not one per foreground transition.
            return module ?? (module = new NativeModule(path));
        }

        private bool Fail(string reason)
        {
            UnavailableReason = reason;
            Stop();
            return false;
        }

        public bool TryStart(GameSession game)
        {
            Stop();
            if (power() == GpuState.SleepingD3) return Fail(Sleeping);
            string status = ServiceStatus();
            if (status != "Running")
            {
                string shared = ServiceStatus("PresentMonSharedService");
                if (shared != "Running") return Fail("PresentMonService: " + status + "; PresentMonSharedService: " + shared);
            }
            string path = LoaderPath ?? ApiPath;
            if (path == null) return Fail("PresentMon API2 not found");
            try
            {
                process = Process.GetProcessById(game.Pid);
                processStart = game.ProcessStartUtc;
                if (process.StartTime.ToUniversalTime() != processStart) return Fail("Process identity changed");
                var version = new byte[40];
                int code = Loader(path).Bind<Version>("pmGetApiVersion")(version);
                if (code != 0 || BitConverter.ToUInt16(version, 0) != 3) return Fail("Incompatible PresentMon C API, status=" + code);
                close = module.Bind<Release>("pmCloseSession");
                stop = module.Bind<Track>("pmStopTrackingProcess");
                free = module.Bind<Release>("pmFreeFrameQuery");
                consume = module.Bind<Consume>("pmConsumeFrames");
                if (power() == GpuState.SleepingD3) return Fail(Sleeping);
                code = module.Bind<Open>("pmOpenSession")(out session);
                if (code != 0) return Fail("PresentMon service connection denied or unavailable, status=" + code);
                if (process.HasExited) return Fail("Process exited during connection");
                if (power() == GpuState.SleepingD3) return Fail(Sleeping);
                code = module.Bind<Track>("pmStartTrackingProcess")(session, (uint)game.Pid);
                if (code != 0) return Fail("Process tracking denied or unavailable, status=" + code);
                pid = (uint)game.Pid;
                // SwapChainAddress, PresentStartQPC, UntilDisplayed (ms), DisplayedTime (ms).
                var fields = new[] { new Element { Metric = 1 }, new Element { Metric = 77 },
                    new Element { Metric = 81 }, new Element { Metric = 17 } };
                var register = module.Bind<Register>("pmRegisterFrameQuery");
                uint bytes;
                code = register(session, out query, fields, 4, out bytes);
                if (code != 0)
                {
                    Array.Resize(ref fields, 2); // Submitted only
                    code = register(session, out query, fields, 2, out bytes);
                }
                if (code != 0) return Fail("Frame query unavailable, status=" + code);
                if (bytes < 8 || bytes > 4096) return Fail("Unexpected frame size");
                foreach (var f in fields)
                    if (f.Size != 8 || f.Offset > bytes - 8) return Fail("Unsupported frame layout");
                stride = (int)bytes;
                data = new byte[stride * Batch];
                chainOffset = (int)fields[0].Offset;
                presentOffset = (int)fields[1].Offset;
                lagOffset = fields.Length == 4 ? (int)fields[2].Offset : -1;
                durationOffset = fields.Length == 4 ? (int)fields[3].Offset : -1;
                UnavailableReason = null;
                return true;
            }
            catch (EntryPointNotFoundException e) { return Fail("Missing API: " + e.Message); }
            catch (DllNotFoundException e) { return Fail(e.Message); }
            catch (Win32Exception e) { return Fail("Process access, Win32=" + e.NativeErrorCode); }
            catch (ArgumentException) { return Fail("Unknown process"); }
            catch (InvalidOperationException) { return Fail("Process exited"); }
        }

        private long DisplayDelay(int row)
        {
            if (lagOffset < 0) return -1;
            double ms = BitConverter.ToDouble(data, row + lagOffset);
            double duration = BitConverter.ToDouble(data, row + durationOffset);
            return duration > 0 && ms >= 0 && ms < long.MaxValue / TimeSpan.TicksPerMillisecond ?
                (long)Math.Round(ms * TimeSpan.TicksPerMillisecond) : -1;
        }

        private int ReadBatch(List<PresentRow> rows)
        {
            uint count = Batch;
            int code = consume(query, pid, data, ref count);
            if (code != 0 || count > Batch)
            {
                UnavailableReason = "Frame stream unavailable, status=" + code;
                return -1;
            }
            double scale = (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency;
            for (int i = 0; i < count * stride; i += stride)
            {
                long qpc = BitConverter.ToInt64(data, i + presentOffset);
                if (qpc > 0) rows.Add(new PresentRow { Chain = BitConverter.ToUInt64(data, i + chainOffset),
                    Time = (long)(qpc * scale), Delay = DisplayDelay(i) });
            }
            return (int)count;
        }

        public bool Drain(Action<long, FpsSource> emit)
        {
            if (query == IntPtr.Zero) return false;
            if (power() == GpuState.SleepingD3) return Fail(Sleeping);
            try
            {
                if (process.HasExited || process.StartTime.ToUniversalTime() != processStart) return Fail("Process exited or changed");
            }
            catch (Win32Exception e) { return Fail("Process access, Win32=" + e.NativeErrorCode); }
            catch (InvalidOperationException) { return Fail("Process exited"); }
            return DrainRows(ReadBatch, emit);
        }

        internal bool DrainRows(Func<List<PresentRow>,int> read, Action<long,FpsSource> emit)
        {
            if (!stream.Drain(read, emit)) { Stop(); return false; }
            // Test raw batches, not emitted frames: filtering a secondary chain
            // does not mean the service has stopped producing events.
            if (stream.Received) { checkAt = 0; return true; }
            long now = clock();
            if (now < checkAt) return true;
            if (checkAt != 0 && !serviceRunning()) return Fail("PresentMon 服务已停止，等待重新连接");
            checkAt = now + 2 * TimeSpan.TicksPerSecond;
            return true;
        }

        public void Stop()
        {
            if (query != IntPtr.Zero) free(query);
            if (pid != 0) stop(session, pid);
            if (session != IntPtr.Zero) close(session);
            if (process != null) process.Dispose();
            query = session = IntPtr.Zero;
            process = null;
            pid = 0;
            checkAt = 0;
            stream.Reset();
        }
        public void Dispose()
        {
            Stop();
            if (module != null) module.Dispose();
            module = null;
        }
    }
}
