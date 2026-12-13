using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace FanClock
{
    internal sealed class ChartCanvas : FrameworkElement
    {
        private readonly DrawingVisual traces = new DrawingVisual(), cursor = new DrawingVisual();
        private static readonly SolidColorBrush Green = UiTheme.Green, Blue = UiTheme.Blue, Dim = UiTheme.Dim, Gold = UiTheme.Gold,
            Band = UiTheme.Paint("#1EC8FA8E"), Expired = UiTheme.Paint("#80627573");
        private static readonly Typeface Face = new Typeface("Segoe UI, Microsoft YaHei UI");
        private static readonly string[] Titles = { "温度  °C", "转速  RPM", "功耗  W", "帧率  FPS" };
        private static readonly int[] Order = { 2,0,1,3 };
        private const double Left = 131, Top = 28;
        private ChartFrame data;
        private bool forceFps, dragging;
        private double down;
        private DateTime? hover, frozen, keyboardStart;
        private TimeRange prior;
        internal TimeRange Selection { get; private set; }
        internal event Action SelectionChanged;
        internal event Action Released;
        internal bool Busy { get { return IsMouseCaptured; } }
        internal DateTime? Frozen { get { return frozen; } }
        internal double PlotWidth { get { return Math.Max(1, ActualWidth - Left - 12); } }
        internal int PixelWidth { get { return (int)Math.Ceiling(PlotWidth * VisualTreeHelper.GetDpi(this).DpiScaleX); } }
        private int Tracks { get { return forceFps || data.Fps.Length > 0 ? 4 : 3; } }
        private double TrackHeight { get { return (ActualHeight - Top - 26) / Tracks; } }

        internal ChartCanvas()
        {
            Focusable = ClipToBounds = true;
            Cursor = Cursors.Cross;
            AutomationProperties.SetName(this, "历史曲线。方向键移动光标，Shift 加方向键框选，Esc 返回实时，Delete 清除选区");
            AddVisualChild(traces);
            AddVisualChild(cursor);
            SizeChanged += delegate { Redraw(); };
        }
        protected override int VisualChildrenCount { get { return 2; } }
        protected override Visual GetVisualChild(int index) { return index == 0 ? traces : cursor; }

        internal void SetFrame(ChartFrame frame)
        {
            data = frame;
            if (data == null || frozen < frame.Axis.Start) frozen = null;
            if (data == null || Selection.Valid && Selection.End <= data.Axis.Start) ClearSelection();
            Redraw();
        }
        internal void ShowFrames(bool show) { forceFps = show; Redraw(); }
        internal void Select(TimeRange band)
        {
            Selection = band;
            Changed();
        }
        internal void ClearSelection()
        {
            keyboardStart = null;
            Select(new TimeRange());
        }
        internal void Live() { frozen = hover = keyboardStart = null; DrawCursor(); }
        internal void FocusTimestamp(DateTime utc)
        {
            if (data == null) return;
            frozen = utc < data.Axis.Start ? data.Axis.Start : utc > data.Axis.End ? data.Axis.End : utc;
            DrawCursor();
        }
        private void Label(DrawingContext dc, string text, double x, double y, Brush ink, double size = 11, double align = 0)
        {
            var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face,
                size, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(formatted, new Point(Math.Round(x - align * formatted.Width), Math.Round(y)));
        }
        private double X(DateTime t) { return Left + data.Axis.Fraction(t) * PlotWidth; }
        private DateTime At(double x) { return data.Axis.At((x - Left) / PlotWidth); }

        private void Redraw()
        {
            using (var dc = traces.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
                if (data != null && ActualHeight > 100 && PlotWidth > 40)
                {
                    for (int i = 0; i < Tracks; i++) Track(dc, i);
                    int ticks = Math.Max(2, (int)(PlotWidth / 104));
                    for (int i = 0; i <= ticks; i++)
                    {
                        double f = (double)i / ticks;
                        Label(dc, data.Axis.At(f).ToLocalTime().ToString("HH:mm:ss"), Left + f * PlotWidth,
                            ActualHeight - 20, Dim, 11, i == ticks ? 1 : i == 0 ? 0 : .5);
                    }
                }
            }
            DrawCursor();
        }

        private void Track(DrawingContext dc, int track)
        {
            double y = Top + track * TrackHeight, upper = y + 8, lower = y + TrackHeight - 11;
            int first = Order[track] * 2, count = track == 3 ? 1 : 2;
            double min = double.MaxValue, max = double.MinValue;
            bool empty = true;
            for (int i = first; i < first + count; i++)
                foreach (var col in data.Lines[i])
                {
                    empty = false;
                    min = Math.Min(min, col.Min);
                    max = Math.Max(max, col.Max);
                }
            if (empty) { min = 0; max = 1; }
            double unit = Order[track] == 1 ? 500 : max - min > 100 ? 25 : 5;
            max = Math.Ceiling((max + unit*.25) / unit) * unit;
            min = Math.Floor((min - unit*.25) / unit) * unit;
            if (min < 0 && Order[track] != 0) min = 0;
            Label(dc, Titles[Order[track]], 2, y + TrackHeight/2 - 31, UiTheme.Ink, 13);
            dc.DrawRoundedRectangle(UiTheme.Well,new Pen(UiTheme.Rim,1),new Rect(Left-4,upper-4,PlotWidth+8,lower-upper+8),9,9);
            var grid = new Pen(UiTheme.Rim, 1) { DashStyle = DashStyles.Dash };
            for (int i = 0; i <= 2; i++)
            {
                double row = Math.Round(upper + (lower - upper) * i / 2) + .5;
                dc.DrawLine(grid, new Point(Left, row), new Point(Left + PlotWidth, row));
                if (!empty) Label(dc, (max - (max - min) * i / 2).ToString("0.#"), Left - 8, row - 8, Dim, 10, 1);
            }
            int ticks = Math.Max(2, (int)(PlotWidth / 104));
            for (int i = 0; i <= ticks; i++)
            {
                double x = Math.Round(Left + i * PlotWidth / ticks) + .5;
                dc.DrawLine(grid, new Point(x, upper), new Point(x, lower));
            }
            double expired = track == 3 ? Math.Max(0, X(data.Axis.End.AddHours(-6)) - Left) : 0;
            if (expired > 0)
            {
                dc.DrawRectangle(Expired, null, new Rect(Left, upper, expired, lower - upper));
                Label(dc, "帧率已过期 (>6h)", Left + expired / 2, (upper + lower) / 2 - 9, Brushes.White, 12, .5);
            }
            if (empty && expired == 0) Label(dc, track == 3 ? "暂无前台帧数据" : "暂无有效样本",
                Left + PlotWidth / 2, (upper + lower) / 2 - 8, Dim, 11, .5);
            Func<double,double> scale = v => lower - (v - min) / (max - min) * (lower - upper);
            for (int i = first; i < first + count; i++)
            {
                var path = new StreamGeometry();
                using (var ctx = path.Open())
                {
                    double last = -1;
                    foreach (var col in data.Lines[i])
                    {
                        double x = Left + (col.Pixel + .5) / data.Pixels * PlotWidth;
                        var p = new Point(x, scale(col.First));
                        // Close each fill to the baseline without stroking through gaps.
                        if (col.Break)
                        {
                            if (last >= 0) ctx.LineTo(new Point(last,lower),false,false);
                            ctx.BeginFigure(new Point(x,lower),true,false);
                        }
                        ctx.LineTo(p,!col.Break,false);
                        last = x;
                        if (col.Max != col.Min)
                        {
                            ctx.LineTo(new Point(x, scale(col.Max)), true, false);
                            ctx.LineTo(new Point(x, scale(col.Min)), true, false);
                            ctx.LineTo(new Point(x, scale(col.Last)), true, false);
                        }
                        else if (col.Break) ctx.LineTo(new Point(x + 1, p.Y), true, false);
                    }
                    if (last >= 0) ctx.LineTo(new Point(last,lower),false,false);
                }
                path.Freeze();
                var ink = track == 3 ? Gold : i % 2 == 0 ? Green : Blue;
                var pen = new Pen(ink, 2) { LineJoin = PenLineJoin.Round };
                if (i % 2 == 1) pen.DashStyle = DashStyles.Dash;
                dc.DrawGeometry(UiTheme.Fade(ink,(byte)(i % 2 == 0 ? 46 : 36)),pen,path);
            }
        }

        private static string Value(HardwareSnapshot s, int line)
        {
            if (s == null) return "—";
            var r = ChartFrame.Metric(s, line);
            return r.Value.HasValue ? r.Value.Value.ToString(line >= 4 ? "0.##" : "0.#") : "—";
        }

        private void DrawCursor()
        {
            using (var dc = cursor.RenderOpen())
            {
                if (data == null || ActualHeight < 100) return;
                double bottom = ActualHeight - 28;
                if (Selection.Valid)
                {
                    double a = Math.Max(Left, X(Selection.Start)), b = Math.Min(Left + PlotWidth, X(Selection.End));
                    if (a < b)
                    {
                        dc.DrawRectangle(Band, null, new Rect(a, Top, b-a, bottom-Top));
                        foreach (var x in new[] { a, b })
                        {
                            double u = Math.Round(x) + .5, v = (bottom+Top)/2;
                            dc.DrawLine(new Pen(Green,1),new Point(u,Top),new Point(u,bottom));
                            dc.DrawRoundedRectangle(Green,null,new Rect(u-3.5,v-12,7,24),3,3);
                            dc.DrawLine(new Pen(UiTheme.Forest,1),new Point(u,v-5),new Point(u,v+5));
                        }
                    }
                }
                DateTime t = frozen ?? hover ?? data.Axis.End;
                if (t < data.Axis.Start || t > data.Axis.End) t = data.Axis.End;
                string state = frozen.HasValue ? "已冻结" : hover.HasValue ? "光标" : "实时";
                bool pointed = frozen.HasValue || hover.HasValue;
                double position = Math.Round(X(t)) + .5;
                double center = Math.Max(Left+84, Math.Min(ActualWidth-96,position));
                var ink = frozen.HasValue ? Gold : UiTheme.Ink;
                if (pointed)
                    dc.DrawLine(new Pen(UiTheme.Ink,1),new Point(position,Top),new Point(position,bottom));
                dc.DrawRoundedRectangle(UiTheme.Well,new Pen(UiTheme.Rim,1),new Rect(center-86,1,172,23),11,11);
                Label(dc, state + "   " + t.ToLocalTime().ToString("MM-dd  HH:mm:ss.fff"),center,5,ink,11,.5);
                var s = data.SampleAt(t);
                for (int i = 0; i < 3; i++)
                {
                    double y = Top + (i+.5) * TrackHeight - 9;
                    Label(dc, "CPU   " + Value(s,Order[i]*2), 2, y, Green, 12);
                    Label(dc, "GPU   " + Value(s,Order[i]*2+1), 2, y+17, Blue, 12);
                }
                if (Tracks == 4) Label(dc, data.FpsAt(t == data.Axis.End ? t.AddTicks(-1) : t), 2, Top + 3.5 * TrackHeight - 7, Gold, 13);
            }
        }

        private void Changed()
        {
            DrawCursor();
            if (SelectionChanged != null) SelectionChanged();
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (data == null) return;
            Focus();
            down = e.GetPosition(this).X - Left;
            prior = Selection;
            dragging = false;
            CaptureMouse();
            e.Handled = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (data == null) return;
            double x = e.GetPosition(this).X;
            if (IsMouseCaptured)
            {
                if (!dragging && Math.Abs(x - Left - down) < 4) return;
                dragging = true;
                Select(TimeRange.Drag(data.Axis, PlotWidth, down, x - Left, prior));
            }
            else
            {
                Cursor = Selection.Valid && Math.Min(Math.Abs(x-Math.Max(Left,X(Selection.Start))), Math.Abs(x-X(Selection.End))) <= 7
                    ? Cursors.SizeWE : Cursors.Cross;
                if (!frozen.HasValue) { hover = At(x); DrawCursor(); }
            }
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!IsMouseCaptured) return;
            if (!dragging && data != null)
            {
                if (frozen.HasValue) Live(); else FocusTimestamp(At(e.GetPosition(this).X));
            }
            ReleaseMouseCapture();
        }
        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            dragging = false;
            if (Released != null) Released();
        }
        protected override void OnMouseLeave(MouseEventArgs e) { hover = null; DrawCursor(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (data == null) return;
            if (e.Key == Key.Escape) Live();
            else if (e.Key == Key.Delete) ClearSelection();
            else if (e.Key == Key.Right || e.Key == Key.Left)
            {
                DateTime start = frozen ?? data.Axis.End;
                double step = (e.Key == Key.Left ? -1 : 1) / PlotWidth;
                FocusTimestamp(data.Axis.At(data.Axis.Fraction(start) + step));
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                {
                    DateTime a = keyboardStart ?? start, b = frozen.Value;
                    keyboardStart = a;
                    Select(a < b ? new TimeRange(a,b) : new TimeRange(b,a));
                }
                else keyboardStart = null;
            }
            else return;
            e.Handled = true;
        }
    }
}
