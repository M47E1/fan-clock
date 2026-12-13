using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Screen = System.Windows.Forms.Screen;
using RectPx = System.Drawing.Rectangle;
using PointPx = System.Drawing.Point;

namespace FanClock
{
    internal sealed class CompactWindow : Window
    {
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Bounds r);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(PointPx p, int flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr z, int x, int y, int w, int h, uint flags);
        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { internal int L, T, R, B; }

        private readonly Settings settings;
        private readonly TextBlock[] rows = new TextBlock[3];
        private readonly Run[] values = new Run[3];
        private Point? down;
        private bool game;
        private RectPx placed;
        internal bool Dragging { get; private set; }
        internal RectPx Box { get; private set; }
        internal event Action Moved, OpenMain;

        internal static SolidColorBrush Paint(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        internal CompactWindow(Settings preferences, bool smoke = false)
        {
            settings = preferences;
            Title = "FanClock";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = ShowActivated = false;
            Topmost = !smoke;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Top = -10000;
            Width = CompactLayout.Width;
            Height = CompactLayout.Height(false);
            UseLayoutRounding = true;
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            string[] labels = { "", "CPU", "GPU" };
            for (int i = 0; i < 3; i++)
            {
                var row = new TextBlock { FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                    FontSize = 13, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold,
                    TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                row.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
                if (i > 0) row.Inlines.Add(new Run(labels[i]) { Foreground = Paint(i == 1 ? "#9FE870" : "#7CD4FD") });
                row.Inlines.Add(values[i] = new Run());
                rows[i] = row;
                stack.Children.Add(new Viewbox { Child = row, Width = 138, Height = 19, StretchDirection = StretchDirection.DownOnly });
            }
            ((Viewbox)rows[0].Parent).Visibility = Visibility.Collapsed;
            Content = new Border { Background = Paint("#0B1614"), BorderBrush = Paint("#1D3831"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Child = stack };
            ToolTipService.SetShowDuration(this, 30000);
            MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                if (e.ClickCount == 2) { down = null; if (OpenMain != null) OpenMain(); }
                else down = e.GetPosition(this);
            };
            MouseLeftButtonUp += delegate { down = null; };
            MouseMove += Drag;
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

        internal void Data(string[] lines, string detail)
        {
            if (game != (lines[0].Length > 0)) Box = RectPx.Empty;
            game = lines[0].Length > 0;
            ((Viewbox)rows[0].Parent).Visibility = game ? Visibility.Visible : Visibility.Collapsed;
            Height = CompactLayout.Height(game);
            for (int i = 0; i < 3; i++)
            {
                string text = i == 0 ? lines[i] : lines[i].Substring(3);
                if (values[i].Text != text) values[i].Text = text;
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
            Box = CompactLayout.Place(a, monitor.WorkingArea, CompactLayout.Pixels(game, Scale(monitor)));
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
            root.Measure(new Size(Width, Height));
            root.Arrange(new Rect(0, 0, Width, Height));
            if (root.ActualWidth != Width || root.ActualHeight != Height || rows[1].ActualWidth <= 0)
                throw new InvalidOperationException("Compact layout failed");
        }
    }
}
