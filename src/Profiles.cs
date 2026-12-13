using System;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading.Tasks;

namespace FanClock
{
    [DataContract]
    internal sealed class ProfileConfig
    {
        [DataMember] internal int BaseMode, Pl1, Pl2, GpuBoostW;
        [DataMember] internal bool UseCustomFans, UseCustomPower;
        [DataMember] internal int[] Cpu, Gpu;

        internal ProfileConfig Copy()
        {
            var p = (ProfileConfig)MemberwiseClone();
            p.Cpu = (int[])Cpu.Clone();
            p.Gpu = (int[])Gpu.Clone();
            return p;
        }
        internal string Wall { get { return UseCustomPower ? Pl1 + "·" + Pl2 + "W" : "跟随原厂"; } }
        internal bool SameAs(ProfileConfig other)
        {
            return BaseMode == other.BaseMode && UseCustomFans == other.UseCustomFans && UseCustomPower == other.UseCustomPower &&
                Pl1 == other.Pl1 && Pl2 == other.Pl2 && GpuBoostW == other.GpuBoostW &&
                Cpu.SequenceEqual(other.Cpu) && Gpu.SequenceEqual(other.Gpu);
        }
        internal bool Valid(int max)
        {
            return BaseMode >= 0 && BaseMode <= 2 && Pl1 >= 5 && Pl1 <= Pl2 && Pl2 <= max &&
                (GpuBoostW == 0 || GpuBoostW >= 5 && GpuBoostW <= 25) &&
                CurveMath.Valid(Cpu) && CurveMath.Valid(Gpu);
        }

        internal static int ModeFor(int i) { return i < 2 ? 1 : i == 3 ? 2 : 0; }

        internal static ProfileConfig Preset(int i, bool tuned)
        {
            bool quiet = i == 3;
            return new ProfileConfig {
                BaseMode = ModeFor(i),
                UseCustomFans = tuned && i >= 2, UseCustomPower = tuned,
                Pl1 = new[] {60,40,20,8}[i], Pl2 = new[] {75,55,25,16}[i], GpuBoostW = i < 2 ? 5 : 0,
                Cpu = quiet ? new[] {45,55,65,75,80,85,90,95, 10,16,24,34,45,60,75,100} :
                    new[] {45,55,65,75,80,85,90,95, 10,20,29,39,50,65,80,100},
                Gpu = quiet ? new[] {40,50,60,65,70,75,80,85, 10,15,22,27,35,50,80,100} :
                    new[] {40,50,60,65,70,75,80,85, 10,18,26,32,40,55,80,100}
            };
        }
    }

    internal sealed class ProfileDraft
    {
        internal readonly ProfileConfig Config;
        internal readonly CurveEdit Cpu, Gpu;
        internal ProfileDraft(ProfileConfig saved)
        {
            Config = saved.Copy();
            Cpu = new CurveEdit(Config.Cpu);
            Gpu = new CurveEdit(Config.Gpu);
        }
    }

    internal sealed class Profiles
    {
        internal static readonly string[] Names = { "① 游戏", "② 性能", "③ 均衡", "④ 超静音" };
        internal readonly ControlCapabilities Caps;
        private readonly IHardwareControl device;
        private readonly Settings settings;
        private readonly ProfileDraft[] drafts = new ProfileDraft[4];
        // Last accepted request, never a reference to editable or persisted arrays.
        private ProfileConfig applied;
        internal int RunningProfileIndex { get; private set; }
        internal bool Partial { get; private set; }
        internal int EditingIndex = 2;
        internal int StartupDefaultIndex
        {
            get { return settings.StartupDefaultIndex; }
            set { if (value >= 0 && value < 4) settings.StartupDefaultIndex = value; }
        }
        internal bool Enabled { get { return Caps.Supported && settings.ControlEnabled; } }
        internal ProfileDraft Draft { get { return drafts[EditingIndex]; } }
        internal ProfileConfig Saved { get { return settings.Profiles[EditingIndex]; } }

        internal Profiles(Settings prefs, IHardwareControl hardware)
        {
            RunningProfileIndex = -1;
            settings = prefs;
            device = hardware;
            Caps = hardware.ProbeControlCapabilities();
            if (prefs.StartupDefaultIndex < 0 || prefs.StartupDefaultIndex >= 4)
            {
                prefs.StartupDefaultIndex = 2;
                prefs.ControlEnabled = false;
            }
            if (prefs.ControlModel != Caps.Product || prefs.Profiles == null || prefs.Profiles.Length != 4)
            {
                prefs.ControlModel = Caps.Product;
                prefs.Profiles = new ProfileConfig[4];
                prefs.ControlEnabled = false;
            }
            for (int i = 0; i < 4; i++)
            {
                var p = prefs.Profiles[i];
                if (p == null || !p.Valid(Caps.MaxWatts) || p.BaseMode != ProfileConfig.ModeFor(i))
                {
                    prefs.ControlEnabled = false;
                    p = prefs.Profiles[i] = ProfileConfig.Preset(i, Caps.Tuned);
                }
                drafts[i] = new ProfileDraft(p);
            }
        }
        internal bool Dirty(int index) { return !drafts[index].Config.SameAs(settings.Profiles[index]); }
        internal bool RunningUnsaved { get { return applied != null && !applied.SameAs(settings.Profiles[RunningProfileIndex]); } }
        internal bool CanRetrySave { get { return EditingIndex == RunningProfileIndex && RunningUnsaved && applied.SameAs(Draft.Config); } }
        // Read-only browsing may move the selector, but not an unsaved device limit.
        internal int SelectorIndex { get { return Enabled && applied != null ? RunningProfileIndex : EditingIndex; } }
        internal int DisplayIndex { get { return RunningUnsaved ? RunningProfileIndex : SelectorIndex; } }
        internal ProfileConfig DisplayProfile { get { return DisplayIndex == RunningProfileIndex ? applied : settings.Profiles[DisplayIndex]; } }
        internal void Discard() { drafts[EditingIndex] = new ProfileDraft(Saved); }
        internal void SaveInactive()
        {
            if (EditingIndex == RunningProfileIndex || !Draft.Config.Valid(Caps.MaxWatts))
                throw new InvalidOperationException("请检查编辑档及功耗范围");
            settings.Profiles[EditingIndex] = Draft.Config.Copy();
        }
        // Only roll back the local settings on failure. The device has already accepted applied.
        internal void PersistRunning(Func<bool> persist)
        {
            int index = RunningProfileIndex;
            if (index < 0 || index != EditingIndex) throw new InvalidOperationException("当前档已变化");
            var previous = settings.Profiles[index];
            bool saved = false;
            settings.Profiles[index] = applied.Copy();
            try { saved = persist == null || persist(); }
            finally { if (!saved) settings.Profiles[index] = previous; }
        }

        // Snapshot on the dispatcher. Only the ACPI transaction runs on the pool.
        internal async Task<string> Apply(int index, bool commit, Func<bool> persist = null)
        {
            if (!Enabled || index < 0 || index >= 4) return "只读监测";
            if (commit && (index != EditingIndex || index != RunningProfileIndex)) return "当前档已变化";
            var p = (commit ? Draft.Config : settings.Profiles[index]).Copy();
            if (!p.Valid(Caps.MaxWatts)) return "参数无效，请检查曲线和功耗";
            var result = await Task.Run(() => device.ApplyProfile(p));
            if (result.Success)
            {
                RunningProfileIndex = index;
                applied = p.Copy();
                Partial = result.Message.Contains("跳过");
                if (commit) PersistRunning(persist);
            }
            else { RunningProfileIndex = -1; applied = null; Partial = false; }
            return result.Message;
        }
    }
}
