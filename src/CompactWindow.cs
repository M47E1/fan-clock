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
    internal sealed class CompactWindow : Window
    {
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Bounds r);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(PointPx p, int flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr z, int x, int y, int w, int h, uint flags);
        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { internal int L, T, R, B; }

        private readonly Settings settings;
        private readonly TextBlock[,] cells = new TextBlock[3,3];
        private readonly string[] last = new string[3];
        private readonly Border fpsRow = new Border { BorderBrush = UiTheme.Paint("#1B2D30"),
            BorderThickness = new Thickness(0,0,0,1), Visibility = Visibility.Collapsed };
        private Point? down;
        private bool game;
        private RectPx placed;
        internal bool Dragging { get; private set; }
        internal RectPx Box { get; private set; }
        internal event Action Moved, OpenMain;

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
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 130 };
            for (int i = 0; i < 3; i++)
            {
                var row = new Grid { Height = 19 };
                for (int j = 0; j < (i == 0 ? 2 : 3); j++)
                {
                    var cell = new TextBlock { FontSize = i == 0 ? 12 : 13, Foreground = UiTheme.Ink, FontWeight = FontWeights.SemiBold };
                    cells[i,j] = cell;
                    if (j == 0 && i != 0)
                    {
                        cell.Text = i == 1 ? "CPU" : "GPU";
                        cell.Foreground = i == 1 ? UiTheme.Green : UiTheme.Blue;
                    }
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(i == 0 ? (j == 0 ? 55 : 75) : (j == 1 ? 50 : 40)) });
                    var fit = new Viewbox { Child = cell, StretchDirection = StretchDirection.DownOnly,
                        HorizontalAlignment = j == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right };
                    Grid.SetColumn(fit,j);
                    row.Children.Add(fit);
                }
                if (i == 0) { fpsRow.Child = row; stack.Children.Add(fpsRow); }
                else stack.Children.Add(row);
            }
            Content = new Border { Background = UiTheme.Well, BorderBrush = UiTheme.Paint("#243B3F"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Child = stack };
            UiTheme.TypographyFor((Border)Content);
            Resources.MergedDictionaries.Add(UiTheme.Skins);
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
            fpsRow.Visibility = game ? Visibility.Visible : Visibility.Collapsed;
            Height = CompactLayout.Height(game);
            for (int i = 0; i < 3; i++)
            {
                if (lines[i] == last[i]) continue;
                last[i] = lines[i];
                if (i == 0)
                {
                    if (!game) continue;
                    int split = lines[i].IndexOf("  ",StringComparison.Ordinal);
                    cells[i,0].Text = lines[i].Substring(0,split);
                    cells[i,1].Text = lines[i].Substring(split+2);
                }
                else
                {
                    var fields = lines[i].Split(new[] { ' ' },StringSplitOptions.RemoveEmptyEntries);
                    cells[i,1].Text = fields[1];
                    cells[i,2].Text = fields.Length > 2 ? fields[2] : "";
                }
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
            if (root.ActualWidth != Width || root.ActualHeight != Height || cells[1,0].ActualWidth <= 0)
                throw new InvalidOperationException("Compact layout failed");
        }
    }
}
