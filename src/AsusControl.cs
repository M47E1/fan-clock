using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FanClock
{
    internal sealed class ControlCapabilities
    {
        internal string Product = "";
        internal bool Asus, Mode, Fans, Pl1, Pl2, Boost;
        internal bool Supported { get { return Asus && Mode; } }
        internal bool Tuned { get { return Product.IndexOf("GZ301", StringComparison.OrdinalIgnoreCase) >= 0; } }
        internal int MaxWatts { get { return Tuned ? 75 : 150; } }
        internal string Summary
        {
            get
            {
                return (Supported ? "Mode=yes" : "read-only") + " | Fans=" + Fans + " PL1=" + Pl1 +
                    " PL2=" + Pl2 + " Boost=" + Boost + " | PPT max=" + MaxWatts + "W";
            }
        }
    }

    internal struct ApplyResult
    {
        internal readonly bool Success;
        internal readonly string Message;
        internal ApplyResult(bool ok, string text) { Success = ok; Message = text; }
    }

    internal interface IHardwareControl
    {
        ControlCapabilities ProbeControlCapabilities();
        ApplyResult ApplyProfile(ProfileConfig profile);
    }

    internal sealed class AsusControl : IHardwareControl
    {
        internal const uint Mode = 0x120075, Cpu = 0x110024, Gpu = 0x110025,
            Pl1 = 0x1200A3, Pl2 = 0x1200A0, Boost = 0x1200C0;
        private const string Device = @"\\.\ATKACPI";
        private static readonly object Gate = new object();
        private readonly Func<uint,byte[],int> send;
        private readonly Action<int> delay;
        private ControlCapabilities caps;
        internal static int WriteAttempts { get; private set; }

        // The real transport is constructed only by the normal application host.
        internal AsusControl() { send = Write; delay = Thread.Sleep; }
        internal AsusControl(ControlCapabilities simulated, Func<uint,byte[],int> writer, Action<int> wait)
        {
            caps = simulated;
            send = writer;
            delay = wait;
        }

        internal static ControlCapabilities Probe()
        {
            var c = new ControlCapabilities();
            try
            {
                using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                {
                    if (bios == null) return c;
                    c.Product = Convert.ToString(bios.GetValue("SystemProductName", ""));
                    c.Asus = Convert.ToString(bios.GetValue("SystemManufacturer", ""))
                        .StartsWith("ASUS", StringComparison.OrdinalIgnoreCase);
                }
                if (!c.Asus) return c;
                using (var handle = HardwareTelemetry.OpenRead(Device))
                {
                    if (handle.IsInvalid) return c;
                    c.Mode = Present(handle, Mode);
                    c.Pl1 = Present(handle, Pl1);
                    c.Pl2 = Present(handle, Pl2);
                    c.Boost = Present(handle, Boost);
                    // Curve setters need not expose a DSTS getter. Only the verified
                    // GZ301ZE has that exception; other models need both endpoints.
                    bool verified = c.Product.IndexOf("GZ301ZE", StringComparison.OrdinalIgnoreCase) >= 0;
                    c.Fans = c.Mode && (verified || Present(handle, Cpu) && Present(handle, Gpu));
                }
            }
            catch (SystemException) { c.Mode = false; }
            return c;
        }

        private static bool Present(SafeFileHandle handle, uint id)
        {
            uint bytes;
            uint[] reply = new uint[4];
            return HardwareTelemetry.DeviceIoControl(handle, 0x22240C, new uint[] { 0x53545344, 8, id, 0 },
                16, reply, 16, out bytes, IntPtr.Zero) && bytes >= 4 && (int)reply[0] >= 0 &&
                (reply[0] & 0x10000) != 0;
        }
        public ControlCapabilities ProbeControlCapabilities() { return caps ?? (caps = Probe()); }

        internal static string Conflicts()
        {
            var names = new List<string>();
            foreach (string name in new[] { "GHelper", "FanLink", "ThrottleStop" })
            {
                try
                {
                    var running = Process.GetProcessesByName(name);
                    if (running.Length != 0) names.Add(name);
                    foreach (var p in running) p.Dispose();
                }
                catch (SystemException) { return "无法检测其他控制器，请勿同时调节。"; }
            }
            return names.Count == 0 ? "" : "检测到 " + string.Join("、", names) + "，同时控制可能互相覆盖。";
        }

        internal static uint[] Packet(uint id, byte[] payload)
        {
            var request = new uint[3 + payload.Length / 4];
            request[0] = 0x53564544;
            request[1] = (uint)payload.Length + 4;
            request[2] = id;
            Buffer.BlockCopy(payload, 0, request, 12, payload.Length);
            return request;
        }
        private static int Write(uint id, byte[] payload)
        {
            WriteAttempts++;
            if (!Program.ApplicationMode) throw new InvalidOperationException("非应用模式禁止写入设备");
            using (var handle = HardwareTelemetry.CreateFile(Device, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                var request = Packet(id, payload);
                uint bytes;
                var reply = new uint[4];
                if (handle.IsInvalid || !HardwareTelemetry.DeviceIoControl(handle, 0x22240C, request,
                    (uint)request.Length * 4, reply, 16, out bytes, IntPtr.Zero)) return -Marshal.GetLastWin32Error();
                return bytes >= 4 ? (int)reply[0] : 0;
            }
        }

        public ApplyResult ApplyProfile(ProfileConfig p)
        {
            if (caps == null || !caps.Supported) return new ApplyResult(false, "只读监测");
            if (p == null || !p.Valid(caps.MaxWatts) || (p.UseCustomFans && !caps.Fans))
                return new ApplyResult(false, "参数无效或不支持自定义风扇");
            try
            {
                lock (Gate)
                using (var mutex = new Mutex(false, @"Local\FanClockAcpiApply"))
                {
                    try { if (!mutex.WaitOne(3000)) return new ApplyResult(false, "另一应用操作尚未完成"); }
                    catch (AbandonedMutexException) { } // ownership has transferred
                    try { return Execute(p); }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            catch (SystemException e) { return new ApplyResult(false, e.Message); }
        }

        private void Send(string step, uint id, byte[] payload)
        {
            int code = send(id, payload);
            if (code != 1) throw new IOException(step + " 返回 " + code);
        }
        private ApplyResult Execute(ProfileConfig p)
        {
            byte[] mode = BitConverter.GetBytes(p.BaseMode);
            bool started = false;
            try
            {
                Send("模式", Mode, mode);
                started = true;
                if (p.UseCustomFans)
                {
                    delay(600);
                    Send("CPU 风扇", Cpu, Array.ConvertAll(p.Cpu, v => (byte)v));
                    Send("GPU 风扇", Gpu, Array.ConvertAll(p.Gpu, v => (byte)v));
                }
                if (p.UseCustomPower && (caps.Pl1 || caps.Pl2 || (p.GpuBoostW > 0 && caps.Boost)))
                {
                    delay(500);
                    if (caps.Pl1) Send("PL1", Pl1, BitConverter.GetBytes(p.Pl1));
                    if (caps.Pl2) Send("PL2", Pl2, BitConverter.GetBytes(p.Pl2));
                    if (p.GpuBoostW >= 5 && caps.Boost) Send("GPU Boost", Boost, BitConverter.GetBytes(p.GpuBoostW));
                }
                bool skipped = p.UseCustomPower && (!caps.Pl1 || !caps.Pl2 || p.GpuBoostW > 0 && !caps.Boost);
                return new ApplyResult(true, skipped ? "已应用 · 不支持项已跳过" : "已应用");
            }
            catch (Exception e)
            {
                string message = "应用失败：" + e.Message;
                if (started)
                {
                    try { Send("模式", Mode, mode); message += " · 已回发原厂模式"; }
                    catch (Exception rollback) { message += " · 回退失败：" + rollback.Message; }
                }
                return new ApplyResult(false, message);
            }
        }
    }
}
