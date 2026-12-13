using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace FanClock
{
    internal sealed class FanCurveCanvas : FrameworkElement
    {
        private readonly DrawingVisual visual = new DrawingVisual();
        private static readonly Brush Dim = UiTheme.Dim, Dark = UiTheme.Base, Saved = UiTheme.Paint("#5A7672");
        private static readonly Typeface Face = new Typeface("Segoe UI");
        private const double Left = 44, Top = 24;
        private double W { get { return ActualWidth - Left - 30; } }
        private double H { get { return ActualHeight - Top - 31; } }
        private CurveEdit edit;
        private int[] saved;
        private bool gpu, moved;
        private int anchor;
        internal int Index { get; private set; }
        internal int Selected { get; private set; }
        internal bool Drawn { get { return !visual.ContentBounds.IsEmpty; } }
        internal event Action Changed;

        internal FanCurveCanvas()
        {
            Height = 244;
            Focusable = ClipToBounds = true;
            Cursor = Cursors.Cross;
            AddVisualChild(visual);
            SizeChanged += delegate { Draw(); };
            AutomationProperties.SetName(this, "风扇曲线。Tab 聚焦，方向键微调，空格锁定，数字 1 至 8 选点。");
        }

        protected override int VisualChildrenCount { get { return 1; } }
        protected override Visual GetVisualChild(int i) { return visual; }

        internal void Bind(CurveEdit draft, int[] baseline, bool isGpu)
        {
            if (edit != draft) { Index = anchor = 0; Selected = 1; }
            edit = draft;
            saved = baseline;
            gpu = isGpu;
            Refresh();
        }

        internal void Refresh()
        {
            Draw();
            if (Changed != null) Changed();
        }

        private Point At(int[] p, int i)
        {
            return new Point(Left + W*(p[i]-20)/80, Top + H*(100-p[i+8])/100);
        }

        private void Label(DrawingContext dc, string label, double x, double y, Brush ink)
        {
            var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                Face, 11, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(x - text.Width/2, y));
        }

        private void Draw()
        {
            if (edit == null || W <= 0 || H <= 0) return;
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRoundedRectangle(UiTheme.Well,new Pen(UiTheme.Edge,1),new Rect(.5,.5,ActualWidth-1,ActualHeight-1),12,12);
                var grid = new Pen(UiTheme.Rim, 1) { DashStyle = DashStyles.Dash };
                for (int i = 0; i <= 5; i++)
                {
                    double y = Top + H*i/5;
                    dc.DrawLine(grid, new Point(Left,y), new Point(Left+W,y));
                    Label(dc, (100-i*20) + "%", 20,y-8,Dim);
                }
                for (int i = 0; i <= 8; i++)
                {
                    double x = Left + W*i/8;
                    dc.DrawLine(grid, new Point(x,Top), new Point(x,Top+H));
                    Label(dc, (20+i*10) + "°", x,Top+H+7,Dim);
                }
                var color = gpu ? UiTheme.Blue : UiTheme.Green;
                var dashed = new Pen(Saved, 1.5) { DashStyle = DashStyles.Dash };
                var solid = new Pen(color,2) { LineJoin = PenLineJoin.Round };
                var p = edit.Points;
                var path = new StreamGeometry();
                using (var ctx = path.Open())
                {
                    ctx.BeginFigure(new Point(At(p,0).X,Top+H),true,false);
                    for (int i = 0; i < 8; i++) ctx.LineTo(At(p,i),i != 0,false);
                    ctx.LineTo(new Point(At(p,7).X,Top+H),false,false);
                }
                for (int i = 1; i < 8; i++) dc.DrawLine(dashed,At(saved,i-1),At(saved,i));
                dc.DrawGeometry(UiTheme.Fade(color,64),solid,path);
                var halo = new SolidColorBrush(color.Color) { Opacity = .14 };
                var lockPen = new Pen(UiTheme.Gold,2);
                for (int i = 0; i < 8; i++)
                {
                    Point pt = At(p,i);
                    bool on = (Selected & (1 << i)) != 0;
                    var pen = edit.Locked(i) ? lockPen : solid;
                    double radius = on ? 13 : 9;
                    dc.DrawEllipse(halo,null,pt,radius,radius);
                    if (on) dc.DrawEllipse(null,new Pen(pen.Brush,1),pt,10,10);
                    if (edit.Locked(i)) dc.DrawRoundedRectangle(Dark,lockPen,new Rect(pt.X-5,pt.Y-5,10,10),2,2);
                    else dc.DrawEllipse(Dark,solid,pt,5,5);
                    if (on) dc.DrawEllipse(pen.Brush,null,pt,2,2);
                }
                var point = At(p,Index);
                double cx = Math.Max(52, Math.Min(ActualWidth-52,point.X));
                double cy = point.Y < 47 ? point.Y+31 : point.Y-31;
                var callout = edit.Locked(Index) ? UiTheme.Gold : color;
                dc.DrawRoundedRectangle(callout,null,new Rect(cx-46,cy-12,92,24),12,12);
                Label(dc,p[Index] + "°C  ·  " + p[Index+8] + "%",cx,cy-8,UiTheme.Forest);
            }
        }

        internal void Select(int i, ModifierKeys modifiers)
        {
            Index = i;
            if ((modifiers & ModifierKeys.Shift) != 0)
                Selected = ((1 << (Math.Abs(i-anchor)+1))-1) << Math.Min(i,anchor);
            else
            {
                anchor = i;
                if ((modifiers & ModifierKeys.Control) != 0) Selected ^= 1 << i;
                else Selected = 1 << i;
            }
            Refresh();
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            Point pos = e.GetPosition(this);
            int hit = -1;
            double distance = 15;
            for (int i = 0; i < 8; i++)
            {
                double d = (pos - At(edit.Points,i)).Length;
                if (d < distance) { distance = d; hit = i; }
            }
            if (hit < 0) return;
            Select(hit,Keyboard.Modifiers);
            moved = false;
            if (!edit.Locked(hit) && Keyboard.Modifiers == ModifierKeys.None) CaptureMouse();
            e.Handled = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            Point pos = e.GetPosition(this);
            if (edit.Move(Index, (int)Math.Round(20 + 80*(pos.X-Left)/W),
                (int)Math.Round(100 - 100*(pos.Y-Top)/H), !moved)) { moved = true; Refresh(); }
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key >= Key.D1 && e.Key <= Key.D8) Select(e.Key-Key.D1,Keyboard.Modifiers);
            else if (e.Key == Key.Space) { edit.ToggleLock(Index); Refresh(); }
            else
            {
                int dx = e.Key == Key.Right ? 1 : e.Key == Key.Left ? -1 : 0;
                int dy = e.Key == Key.Up ? 1 : e.Key == Key.Down ? -1 : 0;
                if (dx == 0 && dy == 0) return;
                if (edit.Move(Index, edit.Points[Index]+dx, edit.Points[Index+8]+dy, true)) Refresh();
            }
            e.Handled = true;
        }
    }
}
