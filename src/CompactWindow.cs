using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Screen = System.Windows.Forms.Screen;
using RectPx = System.Drawing.Rectangle;
using PointPx = System.Drawing.Point;

namespace FanClock
{
    internal static class CompactCardLayout
    {
        internal const int Width = 196, Height = 224;
        internal static System.Drawing.Size Pixels(double scale)
        {
            return new System.Drawing.Size((int)Math.Round(Width*scale),(int)Math.Round(Height*scale));
        }
    }

    internal sealed class CompactWindow : Window
    {
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Bounds r);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(PointPx p, int flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr z, int x, int y, int w, int h, uint flags);
        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { internal int L, T, R, B; }

        private readonly Settings settings;
        private readonly LiveMeter dial = new LiveMeter(UiTheme.Green,true);
        private readonly TextBlock value = MainWindow.Text("",27,UiTheme.Ink,true), unit = MainWindow.Text("",13,UiTheme.Green,true),
            secondary = MainWindow.Text("",10.5,UiTheme.Dim,true);
        private readonly TextBlock[] cells = new TextBlock[6];
        private readonly Button profile;
        private Point? down;
        private RectPx placed;
        internal bool Dragging { get; private set; }
        internal RectPx Box { get; private set; }
        internal event Action Moved, OpenMain, NextProfile;

        internal CompactWindow(Settings preferences, bool smoke = false)
        {
            settings = preferences;
            Icon = UiTheme.AppIcon;
            Title = "FanClock";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = ShowActivated = false;
            Topmost = !smoke;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Top = -10000;
            Width = CompactCardLayout.Width;
            Height = CompactCardLayout.Height;
            var stack = new DockPanel();
            profile = MainWindow.Btn("",delegate { if (NextProfile != null) NextProfile(); });
            profile.Foreground = UiTheme.Green;
            profile.Background = UiTheme.Active;
            profile.HorizontalAlignment = HorizontalAlignment.Left;
            profile.MinHeight = 26;
            profile.Padding = new Thickness(9,2,9,2);
            var header = MainWindow.Pair(profile,UiTheme.Arrows(true,Expand));
            header.Margin = new Thickness(2,0,0,0);
            DockPanel.SetDock(header,Dock.Top);
            stack.Children.Add(header);
            var twin = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            for (int j = 0; j < 2; j++)
            {
                var group = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                for (int i = 0; i < 3; i++)
                {
                    var label = cells[3*j+i] = MainWindow.Text("",i == 1 ? 16 : 10.5,i == 1 ? UiTheme.Forest : UiTheme.Moss,i != 2);
                    label.TextWrapping = TextWrapping.NoWrap;
                    group.Children.Add(new Viewbox { Child = label, StretchDirection = StretchDirection.DownOnly });
                }
                twin.Children.Add(new Border { BorderBrush = UiTheme.Paint("#ADC8AD"), BorderThickness = new Thickness(j,0,0,0),
                    Padding = new Thickness(4,0,4,0), Child = group });
            }
            var footer = new Border { Background = UiTheme.Sage, CornerRadius = new CornerRadius(12),
                Height = 63, Padding = new Thickness(0,5,0,5), Child = twin };
            DockPanel.SetDock(footer,Dock.Bottom);
            stack.Children.Add(footer);
            var center = new Grid();
            center.Children.Add(dial);
            var number = new StackPanel { Orientation = Orientation.Horizontal };
            value.FontWeight = FontWeights.Bold;
            unit.Margin = new Thickness(3,8,0,0);
            number.Children.Add(value);
            number.Children.Add(unit);
            center.Children.Add(new Viewbox { Child = number, Width = 73, Margin = new Thickness(0,8,0,0),
                StretchDirection = StretchDirection.DownOnly });
            // Below the last tick pair, inside the open arc even with five-digit RPM.
            secondary.TextWrapping = TextWrapping.NoWrap;
            center.Children.Add(new Viewbox { Child = secondary, Width = 56, Height = 14,
                StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0,0,0,7) });
            stack.Children.Add(center);
            Content = new Border { Background = UiTheme.Paint("#101A1C"), BorderBrush = UiTheme.Paint("#263C40"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18), Padding = new Thickness(8,7,8,8), Child = stack };
            UiTheme.TypographyFor((Border)Content);
            Resources.MergedDictionaries.Add(UiTheme.Skins);
            ToolTipService.SetShowDuration(this, 30000);
            MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                if (e.ClickCount == 2) { down = null; Expand(); }
                else down = e.GetPosition(this);
            };
            MouseLeftButtonUp += delegate { down = null; };
            MouseMove += Drag;
            StateChanged += delegate { if (WindowState == WindowState.Minimized) dial.Stop(); };
        }

        private void Drag(object sender, MouseEventArgs e)
        {
            if (!down.HasValue || e.LeftButton != MouseButtonState.Pressed ||
                (e.GetPosition(this) - down.Value).Length < 3) return;
            down = null;
            Dragging = true;
            try { DragMove(); }
            finally { Dragging = false; }
            Bounds r;
            if (!GetWindowRect(new WindowInteropHelper(this).Handle, out r)) return;
            var box = RectPx.FromLTRB(r.L, r.T, r.R, r.B);
            var monitor = Screen.FromRectangle(box);
            settings.CompactAnchor = CompactLayout.Snap(box, monitor.DeviceName, monitor.WorkingArea, Scale(monitor));
            if (Moved != null) Moved();
        }

        private static double Scale(Screen monitor)
        {
            uint x, y;
            return GetDpiForMonitor(MonitorFromPoint(monitor.Bounds.Location, 2), 0, out x, out y) == 0 ? x / 96.0 : 1;
        }

        private void Expand() { if (OpenMain != null) OpenMain(); }

        internal void Data(HardwareSnapshot s, Profiles profiles, string detail, bool busy = false)
        {
            int index = profiles.SelectorIndex;
            var p = profiles.DisplayProfile;
            profile.Content = "●  " + Profiles.Names[index] + "  ▾";
            profile.Foreground = profiles.RunningUnsaved ? UiTheme.Gold : UiTheme.Green;
            profile.IsEnabled = !busy;
            profile.ToolTip = profiles.Enabled ? "切换到下一档 · 应用已保存值" : "只读 · 查看下一档";
            if (profiles.RunningUnsaved) profile.ToolTip = Profiles.Names[profiles.RunningProfileIndex] + " 运行值未保存 · " + profile.ToolTip;
            bool power = s.CpuPowerW.Value.HasValue;
            value.Text = power ? Readout.Value(s.CpuPowerW.Value,"0.0","") : Readout.Value(s.CpuTempC.Value,"0","");
            unit.Text = power ? "W" : s.CpuTempC.Value.HasValue ? "°C" : "";
            string rpm = Readout.Value(s.CpuFanRpm.Value,"0","转");
            secondary.Text = power ? Readout.Value(s.CpuTempC.Value,"0","°") + " · " + rpm : rpm;
            double max = p.UseCustomPower ? p.Pl2 : profiles.Caps.MaxWatts;
            double ratio = power ? s.CpuPowerW.Value.Value/max : ((s.CpuTempC.Value ?? 30)-30)/65;
            dial.Set(ratio,power && p.UseCustomPower ? p.Pl1/max : 2,WindowState != WindowState.Minimized);
            cells[0].Text = profiles.RunningUnsaved ? Profiles.Names[profiles.RunningProfileIndex][0] + " 运行功耗墙" : "CPU 功耗墙";
            cells[1].Text = p.Wall;
            cells[2].Text = Readout.Cpu(s,true);
            if (s.GpuState == GpuState.Active)
            {
                cells[3].Text = "GPU 活跃";
                cells[4].Text = Readout.Value(s.GpuPowerW.Value,"0.0"," W");
                cells[5].Text = Readout.Value(s.GpuTempC.Value,"0","°") + " · " + Readout.Value(s.GpuFanRpm.Value,"0","转");
            }
            else if (s.OnAc == false)
            {
                cells[3].Text = "电池续航";
                cells[4].Text = Readout.Value(s.BatteryPercent,"0","%");
                cells[5].Text = Readout.Drain(s,true);
            }
            else
            {
                cells[3].Text = "GPU 独显";
                cells[4].Text = s.GpuState == GpuState.SleepingD3 ? "已休眠省电" : "—";
                cells[5].Text = s.GpuFanRpm.Value.HasValue ? Readout.Value(s.GpuFanRpm.Value,"0","转") : "不唤醒独显";
            }
            if ((string)ToolTip != detail) ToolTip = detail;
        }

        internal void Locate(bool force = false)
        {
            if (Dragging || (!force && !Box.IsEmpty)) return;
            var a = settings.CompactAnchor;
            var monitor = a == null ? Screen.PrimaryScreen :
                Screen.AllScreens.FirstOrDefault(s => s.DeviceName == a.MonitorId) ??
                Screen.FromRectangle(new RectPx(a.Left, a.Top, a.Width, a.Height));
            Box = CompactLayout.Place(a, monitor.WorkingArea, CompactCardLayout.Pixels(Scale(monitor)));
            placed = RectPx.Empty;
        }

        internal void Present(bool show)
        {
            if (Dragging) return;
            if (!show) { if (IsVisible) Hide(); return; }
            if (IsVisible && placed == Box) return;
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            if (SetWindowPos(hwnd, IntPtr.Zero, Box.X, Box.Y, Box.Width, Box.Height, 0x14)) placed = Box;
            if (!IsVisible) Show();
        }

        internal void MeasureHidden()
        {
            var root = (FrameworkElement)Content;
            VisualTreeHelper.SetRootDpi(root,new DpiScale(1,1));
            root.Measure(new Size(Width, Height));
            root.Arrange(new Rect(0, 0, Width, Height));
            if (root.ActualWidth != Width || root.ActualHeight != Height || cells[1].ActualWidth <= 0 || dial.ActualHeight < 110)
                throw new InvalidOperationException("Compact layout: " + root.RenderSize + ", dial " + dial.RenderSize +
                    ", footer " + cells[1].RenderSize);
        }
    }
}
