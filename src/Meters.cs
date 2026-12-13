using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FanClock
{
    internal static class Readout
    {
        internal static string Value(double? value, string format, string unit)
        {
            return value.HasValue ? value.Value.ToString(format,CultureInfo.InvariantCulture) + unit : "—";
        }
        internal static string Cpu(HardwareSnapshot s, bool small)
        {
            string freq = s.CpuMHz.HasValue ? Value(s.CpuMHz/1000,small ? "0.0" : "0.00",small ? "G" : " GHz") : "";
            return !s.CpuLoad.HasValue ? freq : freq + (freq.Length == 0 ? "" : " · ") + Value(s.CpuLoad,"0","%");
        }
        internal static string Supply(HardwareSnapshot s)
        {
            string pct = s.BatteryPercent.HasValue ? s.BatteryPercent + "%" : "";
            return s.OnAc == true ? "已接电源" + (pct.Length == 0 ? "" : " · " + pct) :
                s.OnAc == false ? "电池 " + pct : "电源 " + (pct.Length == 0 ? "—" : pct);
        }
        internal static string Drain(HardwareSnapshot s, bool small)
        {
            return s.BatteryW.HasValue ? (s.BatteryW > 0 ? "充电 +" : "整机 ") + Value(s.BatteryW,"0.0",small ? "W" : " W") :
                s.OnAc == true ? "AC 供电" : "";
        }
    }

    // Only the fill is redrawn during a transition. No layout timer, even on software WPF.
    internal sealed class LiveMeter : FrameworkElement
    {
        private static readonly DependencyProperty Level = DependencyProperty.Register("Level",typeof(double),typeof(LiveMeter),
            new FrameworkPropertyMetadata(0.0,FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly Brush Amber = UiTheme.Paint("#D99426"), Track = UiTheme.Paint("#203537"),
            SageTrack = UiTheme.Paint("#B4CEAF");
        private readonly bool dial;
        private readonly SolidColorBrush arcInk;
        private readonly Brush color;
        private double threshold = 2, target;
        internal LiveMeter(Brush ink, bool arc = false)
        {
            color = ink;
            dial = arc;
            if (dial) arcInk = UiTheme.Green.Clone();
            IsVisibleChanged += delegate { if (!IsVisible) Stop(); };
        }
        internal void Stop()
        {
            BeginAnimation(Level,null);
            if (dial) arcInk.BeginAnimation(SolidColorBrush.ColorProperty,null);
        }

        internal void Set(double ratio, double limit, bool animate)
        {
            if (threshold != limit) { threshold = limit; InvalidateVisual(); }
            if (dial)
            {
                // Decide before clamping: PL1 == PL2 still has an over-limit state.
                Color next = (limit <= 1 && ratio > limit ? UiTheme.Gold : UiTheme.Green).Color;
                Color previous = arcInk.Color;
                if (next != (Color)arcInk.GetAnimationBaseValue(SolidColorBrush.ColorProperty))
                {
                    arcInk.Color = next;
                    var fade = new ColorAnimation(previous,next,TimeSpan.FromMilliseconds(240)) { FillBehavior = FillBehavior.Stop };
                    Timeline.SetDesiredFrameRate(fade,30);
                    arcInk.BeginAnimation(SolidColorBrush.ColorProperty,animate && IsVisible ? fade : null);
                }
            }
            ratio = Math.Max(0,Math.Min(1,ratio));
            if (target == ratio) return;
            double from = (double)GetValue(Level);
            SetValue(Level,target = ratio);
            BeginAnimation(Level,animate && IsVisible ? UiTheme.Ease(from,ratio,240) : null);
        }
        protected override void OnRender(DrawingContext dc)
        {
            double n = (double)GetValue(Level), w = ActualWidth, h = ActualHeight;
            if (dial)
            {
                Arc(dc,1,Track);
                for (int i = 0; i <= 12; i++)
                    dc.DrawLine(new Pen(i%3 == 0 ? UiTheme.Dim : UiTheme.Moss,1.4),
                        At(i/12.0,i%3 == 0 ? 40 : 42),At(i/12.0,45));
                if (n > 0) Arc(dc,n,arcInk);
                if (threshold <= 1) dc.DrawEllipse(UiTheme.Gold,new Pen(UiTheme.Base,1.7),At(threshold,52),4.2,4.2);
                return;
            }
            dc.DrawRoundedRectangle(color == UiTheme.Forest ? SageTrack : UiTheme.Well,null,
                new Rect(0,0,w,h),h/2,h/2);
            if (n <= 0) return;
            dc.DrawRoundedRectangle(color,null,new Rect(0,0,w*n,h),h/2,h/2);
            if (n > threshold)
            {
                dc.PushClip(new RectangleGeometry(new Rect(w*threshold,0,w*(n-threshold),h)));
                dc.DrawRoundedRectangle(color == UiTheme.Green ? UiTheme.Gold : Amber,null,new Rect(0,0,w*n,h),h/2,h/2);
                dc.Pop();
            }
        }
        private Point At(double n, double r)
        {
            double a = Math.PI * (.75 + 1.5*n);
            return new Point(ActualWidth/2 + r*Math.Cos(a),ActualHeight/2 + 1 + r*Math.Sin(a));
        }
        private void Arc(DrawingContext dc, double n, Brush ink)
        {
            var arc = new StreamGeometry();
            using (var p = arc.Open())
            {
                p.BeginFigure(At(0,52),false,false);
                p.ArcTo(At(n,52),new Size(52,52),0,n > 2.0/3,SweepDirection.Clockwise,true,false);
            }
            dc.DrawGeometry(null,new Pen(ink,7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },arc);
        }
    }

    internal sealed class PowerRail : Canvas
    {
        private readonly LiveMeter fill;
        private readonly Border[] pins = new Border[2];
        private readonly TextBlock[] labels = new TextBlock[2];
        private readonly Border burst;
        private readonly bool preview;
        private double first, second;
        internal static double Ceiling(ProfileConfig p) { return Math.Max(p.Pl2 * 1.12,p.Pl1 + 10); }

        internal PowerRail(bool tuning = false)
        {
            preview = tuning;
            Height = 34;
            fill = new LiveMeter(tuning ? UiTheme.Green : UiTheme.Forest) { Height = 8 };
            SetTop(fill,4);
            Children.Add(fill);
            for (int i = 0; i < 2; i++)
            {
                string tip = i == 0 ? "持续上限 PL1" : "短时爆发 PL2";
                Brush ink = tuning ? (i == 0 ? UiTheme.Green : UiTheme.Gold) :
                    (i == 0 ? UiTheme.Forest : UiTheme.Paint("#985B08"));
                pins[i] = new Border { Width = 2, Height = 16, Background = ink, ToolTip = tip };
                labels[i] = MainWindow.Text("",11,ink,true);
                labels[i].TextAlignment = TextAlignment.Center;
                labels[i].Width = 36;
                labels[i].ToolTip = tip;
                SetTop(labels[i],17);
                Children.Add(pins[i]);
                Children.Add(labels[i]);
            }
            burst = MainWindow.Pill(MainWindow.Text("爆发中",10,UiTheme.Paint("#804805"),true),UiTheme.Paint("#E4D5A9"));
            burst.Padding = new Thickness(6,1,6,1);
            SetTop(burst,17);
            Children.Add(burst);
            SizeChanged += delegate { Position(); };
        }
        internal void Stop() { fill.Stop(); }
        internal void Show(ProfileConfig p, double watts, int max, bool animate)
        {
            bool custom = preview || p.UseCustomPower;
            double min = preview ? 5 : 0;
            double range = (preview || !custom ? max : Ceiling(p)) - min;
            first = custom ? Math.Max(0,Math.Min(1,(p.Pl1-min)/range)) : 2;
            second = Math.Max(first,Math.Min(1,(p.Pl2-min)/range));
            fill.Set(preview ? second : watts/range,first,animate);
            for (int i = 0; i < 2; i++)
            {
                pins[i].Visibility = labels[i].Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
                labels[i].Text = (i == 0 ? p.Pl1 : p.Pl2) + "W";
            }
            burst.Visibility = custom && !preview && watts > p.Pl1 ? Visibility.Visible : Visibility.Collapsed;
            Position();
        }
        private void Position()
        {
            double w = fill.Width = ActualWidth;
            if (w < 80) return;
            SetLeft(pins[0],first*w-1);
            SetLeft(pins[1],second*w-1);
            double b = Math.Min(w-36,Math.Max(36,second*w-18));
            double a = Math.Max(0,Math.Min(b-36,first*w-18));
            SetLeft(labels[0],a);
            SetLeft(labels[1],b);
            SetLeft(burst,a >= 48 ? 0 : b <= w-82 ? w-46 : (a+b)/2-4);
        }
    }
}
