using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FanClock
{
    internal sealed class TrayController : IDisposable
    {
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int metric, uint dpi);
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly Settings settings;
        private Icon icon;
        private string last;
        private int pixels;

        internal TrayController(Settings prefs, Action main, Action compact, Action toggle, Action save, Action exit, bool smoke = false)
        {
            settings = prefs;
            menu.Items.Add("打开主窗口", null, delegate { main(); });
            menu.Items.Add("小窗化", null, delegate { compact(); });
            var overlay = new ToolStripMenuItem("覆盖游戏", null, delegate { toggle(); });
            menu.Items.Add(overlay);
            var mode = new ToolStripMenuItem("托盘显示");
            var fan = new ToolStripMenuItem("风扇转速", null, delegate { prefs.TrayMode = TrayMode.FanRpm; save(); });
            var temp = new ToolStripMenuItem("CPU 温度", null, delegate { prefs.TrayMode = TrayMode.CpuTemp; save(); });
            mode.DropDownItems.Add(fan);
            mode.DropDownItems.Add(temp);
            menu.Items.Add(mode);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { exit(); });
            menu.Opening += delegate {
                overlay.Checked = prefs.OverlayEnabled;
                fan.Checked = prefs.TrayMode == TrayMode.FanRpm;
                temp.Checked = !fan.Checked;
            };
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) main(); };
            Update(new HardwareSnapshot());
            tray.Visible = !smoke;
        }

        internal void AddProfiles(Profiles profiles, Action<int> apply, Action save)
        {
            var startup = new ToolStripMenuItem("设为启动默认");
            for (int i = 0; i < 4; i++)
            {
                int index = i;
                var active = new ToolStripMenuItem(Profiles.Names[i], null, delegate { apply(index); });
                var choice = new ToolStripMenuItem(Profiles.Names[i], null, delegate {
                    profiles.StartupDefaultIndex = index;
                    save();
                });
                menu.Items.Insert(i, active);
                startup.DropDownItems.Add(choice);
                menu.Opening += delegate {
                    active.Enabled = profiles.Enabled;
                    active.Checked = profiles.RunningProfileIndex == index;
                    choice.Checked = profiles.StartupDefaultIndex == index;
                    active.Text = Profiles.Names[index] + (choice.Checked ? "   · 启动默认" : "");
                };
            }
            menu.Items.Insert(4, startup);
            menu.Items.Insert(5, new ToolStripSeparator());
        }

        internal static Icon Badge(string text, int size)
        {
            using (var image = new Bitmap(size, size, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(image))
            using (var path = new GraphicsPath())
            using (var family = new FontFamily("Segoe UI"))
            using (var format = StringFormat.GenericTypographic)
            using (var transform = new Matrix())
            {
                g.Clear(Color.FromArgb(11,22,20));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                path.AddString(text, family, (int)FontStyle.Bold, 32, Point.Empty, format);
                var bounds = path.GetBounds();
                float sy = Math.Min((size - 3) / bounds.Height, size / 13f);
                float sx = Math.Min(sy, (size - 1) / bounds.Width);
                transform.Translate((size - bounds.Width * sx) / 2, (size - bounds.Height * sy) / 2);
                transform.Scale(sx, sy);
                transform.Translate(-bounds.Left, -bounds.Top);
                path.Transform(transform);
                g.FillPath(Brushes.White, path);
                IntPtr h = image.GetHicon();
                try { using (var borrowed = Icon.FromHandle(h)) return (Icon)borrowed.Clone(); }
                finally { DestroyIcon(h); }
            }
        }

        private static string Value(Reading r)
        {
            return r.Value.HasValue ? r.Value.Value.ToString("0.###", CultureInfo.InvariantCulture) : "—";
        }
        private static string Info(Reading rpm, Reading temp, Reading power)
        {
            return Value(rpm) + "RPM " + Value(temp) + "°C " + Value(power) + "W";
        }
        internal static string Tip(HardwareSnapshot s)
        {
            string state = s.GpuState == GpuState.Active ? "活动" : s.GpuState == GpuState.SleepingD3 ? "休眠" : "不可用";
            string tip = "CPU " + Info(s.CpuFanRpm, s.CpuTempC, s.CpuPowerW) +
                "\nGPU " + state + " " + Info(s.GpuFanRpm, s.GpuTempC, s.GpuPowerW);
            // Framework NotifyIcon.Text still limits the shell tip to 63 characters.
            string hint = s.CpuFanRpm.Source == SensorSource.AsusDsts ? " · DSTS" : "";
            foreach (var value in s.Metrics())
                if (value.Quality == SampleQuality.Anomaly) { hint = " · 异常"; break; }
            if (tip.Length + hint.Length > 63) tip = tip.Replace("RPM ", "转").Replace("°C ", "°");
            return tip.Substring(0, Math.Min(tip.Length, 63 - hint.Length)) + hint;
        }
        internal void Update(HardwareSnapshot sample)
        {
            int size = Math.Max(16, GetSystemMetricsForDpi(49, GetDpiForSystem()));
            string label = sample.TrayReadout(settings.TrayMode == TrayMode.CpuTemp);
            if (last != label || pixels != size)
            {
                var next = Badge(label, size);
                tray.Icon = next;
                if (icon != null) icon.Dispose();
                icon = next;
                last = label;
                pixels = size;
            }
            string tip = Tip(sample);
            if (tray.Text != tip) tray.Text = tip;
        }

        internal void Warn(string message)
        {
            tray.ShowBalloonTip(4000, "FanClock", message, ToolTipIcon.Warning);
        }

        public void Dispose()
        {
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            if (icon != null) icon.Dispose();
        }
    }
}
