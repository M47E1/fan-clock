using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace FanClock
{
    // One executor, owned and closed by the sampling thread. SIZE_T counts
    // bytes for load, but 64-bit cells (not bytes) for execute.
    internal sealed class PawnIoRapl : IDisposable
    {
        private delegate int Open(out IntPtr handle);
        private delegate int Load(IntPtr handle, byte[] module, UIntPtr size);
        private delegate int Execute(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string name,
            ref ulong input, UIntPtr inputs, out ulong output, UIntPtr outputs, out UIntPtr count);
        private delegate int Close(IntPtr handle);
        private NativeModule library;
        private Execute execute;
        private Close close;
        private IntPtr handle;
        private uint previous;
        private double unit;
        private long last;
        private bool initialized;
        internal string Driver = "等待检测", Module = "等待检测";

        internal static double EnergyUnit(ulong reg) { return Math.Pow(.5, (int)(reg >> 8 & 31)); }
        internal static double? Watts(uint before, uint after, double joules, double seconds)
        {
            if (!(seconds > 0 && seconds <= 3 && joules > 0)) return null;
            double value = unchecked(after - before) * joules / seconds;
            return value >= 0 && value <= 300 ? (double?)value : null;
        }

        private static void Check(int hr, string step)
        {
            if (hr != 0) throw new InvalidOperationException(hr == unchecked((int)0x80070005) || hr == 5 ?
                "需管理员权限 (Win32=5)" : step + " 0x" + hr.ToString("X8"));
        }

        private ulong ReadMsr(ulong address)
        {
            if (address != 0x606 && address != 0x611) throw new ArgumentOutOfRangeException("address");
            ulong result;
            UIntPtr count;
            Check(execute(handle,"ioctl_read_msr",ref address,(UIntPtr)1,out result,(UIntPtr)1,out count),"读取失败");
            if (count.ToUInt64() != 1) throw new InvalidDataException("RAPL 返回长度错误");
            return result;
        }

        // The signed AMX payload has no authenticated filename. Other modules
        // use the same RSA key and ioctl_read_msr, so pin the reviewed payload.
        private const int Payload = 4 + 512;
        private const string IntelDigest = "54A3B56091CF5E5AD1D2DDA6C4276D48CF3524B3AC5C062767D70BFBD027E81D";

        internal static bool Signed(byte[] blob)
        {
            return ModuleError(blob) == null;
        }

        internal static string ModuleError(byte[] blob)
        {
            if (blob == null || blob.Length <= Payload || BitConverter.ToUInt32(blob,0) != 512)
                return "模块头无效";
            var signature = new byte[512];
            Buffer.BlockCopy(blob,4,signature,0,512);
            // PawnIO's public trust anchor (namazso 2023, RSA-4096), NOT a module.
            // https://github.com/namazso/PawnIO/blob/master/PawnIO/src/vm.cpp
            const string key = "UlNBMQAQAAADAAAAAAIAAAAAAAAAAAAAAQABtUW4FfAq68rJNY9UFYMSLMPzXh7n+9PhaHM7NsBcb9O69NCpm26cZkMvybKC3yRt" +
                "j19FrwLdau8EAXRpwyBw2z8Fl57mAWueKFMDWQKYTEGrslZf1iSY0bP5+EbHIUvf/fKIKs7cdTZAwl4LJhd6PdY010fWYeEz13oA" +
                "fp/rkjNSZY74fEnUIrgivVlWvNUbZEyRUKsfZ5+E3YtP/CgmUjZJZw1spKGq7CuwBQkIIDiCrke5PK5Qv5NplLWYfKguqY57wrIS" +
                "ubFiRjztJJyJ4LhGJhpaCNbwKqMotnNgrsMtTFok8VhMUdJm6dlhmE3elNhEH2L2TvlzRKR6LC3B209Y1nCybujZUAE1TzlJLgl2" +
                "R5w8fnIzyhPXKYL7FK1Ow6bGTBiEtYN68Jm6HVbSot8UNAFvg424oBYsNpAPli07gFhc550NczjK7kP3wDek6t12zKLzVMhFyb4/" +
                "zqqYL0yXh1YAgWp6QVL3+Q3uXbYFH0Cf3nWX1Y8oBNpXonZSSTWsVPMJpmjshLiH2b4m7f11fSobVRgxp6BExUoF0lVEcB015GED" +
                "XYI8SEBfWGRO/6ahJHqs8Pg/npvgUwRVse3cwMmeXjFGCYNRQb1Bc8DYNiOuC9+JZyrHVjao4na4y3Wh8HysTc1Wu2oDynqJ0gbp" +
                "AkgXL8+8wbb3v4rBp5s=";
            using (var anchor = CngKey.Import(Convert.FromBase64String(key),CngKeyBlobFormat.GenericPublicBlob))
            using (var rsa = new RSACng(anchor))
                if (!rsa.VerifyData(blob,Payload,blob.Length-Payload,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                    return "模块签名无效";
            return IntelPayload(blob) ? null : "非受信 IntelMSR 版本";
        }

        internal static bool IntelPayload(byte[] blob)
        {
            if (blob == null || blob.Length <= Payload) return false;
            using (var sha = SHA256.Create())
            {
                var digest = sha.ComputeHash(blob,Payload,blob.Length-Payload);
                return BitConverter.ToString(digest).Replace("-","") == IntelDigest;
            }
        }

        private static byte[] ReadModule(string path)
        {
            using (var input = new BinaryReader(File.OpenRead(path)))
            {
                long length = input.BaseStream.Length;
                if (length <= 0 || length > 1024 * 1024) throw new InvalidDataException("模块长度异常");
                byte[] blob = input.ReadBytes((int)length);
                if (blob.Length != length) throw new InvalidDataException("模块读取不完整");
                string error = ModuleError(blob);
                if (error != null) throw new InvalidDataException(error);
                return blob;
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TrustFile
        {
            internal int Size;
            internal string Path;
            internal IntPtr Handle, Subject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            internal int Size;
            internal IntPtr Policy, Sip;
            internal int Ui, Revocation, Choice;
            internal IntPtr File;
            internal int Action;
            internal IntPtr State, Url;
            internal int Flags, Context;
            internal IntPtr SignatureSettings;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll",ExactSpelling = true)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);

        internal static int Authenticode(FileStream input)
        {
            var policy = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // GENERIC_VERIFY_V2
            var file = new TrustFile { Size = Marshal.SizeOf(typeof(TrustFile)), Path = input.Name,
                Handle = input.SafeFileHandle.DangerousGetHandle() };
            // WTD_UI_NONE, WTD_CHOICE_FILE, WTD_STATEACTION_IGNORE (no retained state).
            // No network retrieval, no MD2/MD4.
            var data = new TrustData { Size = Marshal.SizeOf(typeof(TrustData)), Ui = 2, Choice = 1,
                Flags = 0x1000 | 0x2000, File = Marshal.AllocHGlobal(file.Size) };
            try
            {
                Marshal.StructureToPtr(file,data.File,false);
                try { return WinVerifyTrust(new IntPtr(-1),ref policy,ref data); }
                finally { Marshal.DestroyStructure(data.File,typeof(TrustFile)); }
            }
            finally { Marshal.FreeHGlobal(data.File); GC.KeepAlive(input); }
        }

        private static NativeModule OpenLibrary(string installed)
        {
            string path = Path.Combine(installed,"PawnIOLib.dll");
            if (!File.Exists(path)) throw new IOException("未安装 PawnIOLib.dll");
            // Windows DotLocal redirection can override even an absolute DLL path.
            string local = typeof(PawnIoRapl).Assembly.Location + ".local";
            if (File.Exists(local) || Directory.Exists(local) ||
                ((File.GetAttributes(installed) | File.GetAttributes(path)) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("拒绝 DLL 路径重定向");
            // Keep write/delete sharing disabled through verification and LoadLibraryEx.
            using (var input = File.OpenRead(path))
            {
                int code = Authenticode(input);
                if (code != 0) throw new InvalidDataException("DLL 签名验证失败 0x" + code.ToString("X8"));
                using (var cert = X509Certificate.CreateFromSignedFile(path))
                using (var signer = new X509Certificate2(cert))
                    if (signer.GetNameInfo(X509NameType.SimpleName,false) != "namazso.eu" ||
                        !string.Equals(FileVersionInfo.GetVersionInfo(path).OriginalFilename,"PawnIOLib.dll",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("DLL 发布者或身份不匹配");
                return new NativeModule(path);
            }
        }

        private void Start()
        {
            initialized = true;
            string app = AppDomain.CurrentDomain.BaseDirectory;
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (string.IsNullOrEmpty(root) || !Path.IsPathRooted(root)) { Driver = "无法定位 Program Files"; return; }
            string installed = Path.Combine(root,"PawnIO");
            string path = Array.Find(new[] { Path.Combine(app,"IntelMSR.bin"), Path.Combine(SettingsStore.Folder,"IntelMSR.bin"),
                Path.Combine(installed,"IntelMSR.bin") }, File.Exists);
            WithVerifiedModule(path,blob => Connect(installed,blob));
        }

        // The only path to native initialization passes the very bytes we authenticated.
        internal void WithVerifiedModule(string path, Action<byte[]> connect)
        {
            Driver = "未加载 · 模块不可用";
            if (path == null) { Module = "缺少 IntelMSR.bin"; return; }
            byte[] blob;
            try { blob = ReadModule(path); }
            catch (Exception e) { Module = e.Message; return; }
            Module = "已验签 · 未加载";
            connect(blob);
        }

        private void Connect(string installed, byte[] blob)
        {
            if ((string)Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                "VendorIdentifier", "") != "GenuineIntel") { Driver = "不适用 · 非 Intel"; return; }
            library = OpenLibrary(installed);
            close = library.Bind<Close>("pawnio_close");
            execute = library.Bind<Execute>("pawnio_execute");
            var load = library.Bind<Load>("pawnio_load");
            IntPtr opened;
            Check(library.Bind<Open>("pawnio_open")(out opened),"驱动不可用");
            if (opened == IntPtr.Zero || opened == new IntPtr(-1)) throw new IOException("驱动句柄无效");
            handle = opened;
            Driver = "已连接";
            // Only the official signature-enforcing PawnIO driver is supported.
            // Never execute after a rejected load; no raw IOCTL fallback.
            Check(load(handle,blob,(UIntPtr)blob.Length),"模块加载失败");
            unit = EnergyUnit(ReadMsr(0x606));
        }

        internal double? Read()
        {
            try
            {
                if (!initialized) Start();
                if (handle == IntPtr.Zero) return null;
                uint current = unchecked((uint)ReadMsr(0x611));
                long now = Stopwatch.GetTimestamp();
                double? watts = last == 0 ? null : Watts(previous,current,unit,(now-last)/(double)Stopwatch.Frequency);
                Module = last != 0 && !watts.HasValue ? "RAPL 采样无效" : "已就绪 (RAPL)";
                last = now;
                previous = current;
                return watts;
            }
            catch (Exception e)
            {
                if (handle == IntPtr.Zero) Driver = e.Message;
                else Module = e.Message;
                Dispose();
                return null;
            }
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) close(handle);
            handle = IntPtr.Zero;
            if (library != null) library.Dispose();
            library = null;
        }
    }
}
