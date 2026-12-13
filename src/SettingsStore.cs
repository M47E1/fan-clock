using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Runtime.InteropServices;

namespace FanClock
{
    public enum OverlayCorner { TopLeft, TopRight, BottomLeft, BottomRight }
    public enum TrayMode { FanRpm, CpuTemp }
    public enum SnapEdge { None, Left, Right, Top, Bottom }

    [DataContract]
    public sealed class CompactAnchor
    {
        [DataMember] public string MonitorId;
        [DataMember] public int Left, Top, Width, Height;
        [DataMember] public int X, Y, Offset;
        public SnapEdge Edge;
        [DataMember(Name = "Edge")]
        private string EdgeName { get { return Edge.ToString(); } set { Edge = SettingsStore.Parse<SnapEdge>(value); } }
    }

    [DataContract]
    public sealed class Settings
    {
        [DataMember] public bool OverlayEnabled;
        [DataMember] internal bool ControlEnabled, StartupEnabled;
        [DataMember] internal int StartupDefaultIndex = 2;
        [DataMember] internal string ControlModel;
        [DataMember] internal ProfileConfig[] Profiles;
        [DataMember] public bool CloseToTray = true;
        [DataMember] public CompactAnchor CompactAnchor;
        private int font = 14;
        [DataMember]
        public int OverlayFontSize { get { return font; } set { font = Math.Max(11, Math.Min(24, value)); } }
        public OverlayCorner OverlayCorner;
        public TrayMode TrayMode;
        [DataMember(Name = "OverlayCorner")]
        private string CornerName { get { return OverlayCorner.ToString(); } set { OverlayCorner = SettingsStore.Parse<OverlayCorner>(value); } }
        [DataMember(Name = "TrayMode")]
        private string ModeName { get { return TrayMode.ToString(); } set { TrayMode = SettingsStore.Parse<TrayMode>(value); } }

        [OnDeserializing]
        private void Defaults(StreamingContext context) { font = 14; CloseToTray = true; StartupDefaultIndex = 2; }
    }

    public sealed class SettingsStore
    {
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FanClock");
        private readonly string file;
        private readonly DataContractJsonSerializer json = new DataContractJsonSerializer(typeof(Settings));
        public SettingsStore(string path = null) { file = Path.GetFullPath(path ?? Path.Combine(Folder, "settings.json")); }

        internal static T Parse<T>(string value) where T : struct
        {
            T result;
            return Enum.TryParse(value, out result) && Enum.IsDefined(typeof(T), result) ? result : default(T);
        }

        public Settings Load()
        {
            try
            {
                if (File.Exists(file) && new FileInfo(file).Length <= 16384)
                    using (var input = File.OpenRead(file)) return (Settings)json.ReadObject(input) ?? new Settings();
            }
            catch (SerializationException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Xml.XmlException) { }
            return new Settings();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string source, string destination, uint flags);

        public void Save(Settings settings)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + ".tmp";
            using (var output = File.Create(temp)) json.WriteObject(output, settings);
            if (!MoveFileEx(temp, file, 1 | 8)) throw new IOException("Settings: Win32=" + Marshal.GetLastWin32Error());
        }
    }
}
