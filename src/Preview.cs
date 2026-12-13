using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FanClock
{
    // Detached visuals only: no Application, HWND, host, telemetry or settings store.
    internal static class Preview
    {
        internal static Profiles MockProfiles(Settings prefs)
        {
            var mock = new AsusControl(new ControlCapabilities { Product = "ROG Flow Z13 GZ301ZE", Asus = true, Mode = true,
                Fans = true, Pl1 = true, Pl2 = true, Boost = true }, delegate { throw new InvalidOperationException("preview write"); }, null);
            return new Profiles(prefs,mock);
        }

        internal static MainWindow Hidden(Settings prefs, Profiles profiles)
        {
            Action idle = delegate { };
            return new MainWindow(prefs,idle,() => true,idle,delegate { },idle,null,null,profiles) {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, ShowActivated = false, Topmost = false
            };
        }

        internal static void Render(FrameworkElement root, int width, int height, string path, int scale = 1)
        {
            VisualTreeHelper.SetRootDpi(root,new DpiScale(scale,scale));
            root.Measure(new Size(width,height));
            root.Arrange(new Rect(0,0,width,height));
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width*scale,height*scale,96*scale,96*scale,PixelFormats.Pbgra32);
            bitmap.Render(root);
            if (path == null) return;
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = File.Create(path)) encoder.Save(output);
            Console.WriteLine("{0}: {1}x{2} | {3} bytes",path,bitmap.PixelWidth,bitmap.PixelHeight,new FileInfo(path).Length);
        }

        internal static int Export(string directory)
        {
            AppHost.ConfigureRendering();
            directory = Directory.CreateDirectory(directory).FullName;
            var prefs = new Settings { OverlayEnabled = true };
            var profiles = MockProfiles(prefs);
            prefs.ControlEnabled = true;
            var shell = Hidden(prefs,profiles);
            try { shell.MeasureHidden(directory); }
            finally { shell.Close(); }
            var widget = new CompactWindow(prefs,true);
            try
            {
                widget.Data(Sample(),profiles,"");
                // Rasterize glyphs at the export resolution, not a doubled display bitmap.
                TextOptions.SetTextFormattingMode((FrameworkElement)widget.Content,TextFormattingMode.Ideal);
                Render((FrameworkElement)widget.Content,CompactCardLayout.Width,CompactCardLayout.Height,Path.Combine(directory,"compact.png"),2);
            }
            finally { widget.Close(); }
            if (Program.ApplicationMode || AsusControl.WriteAttempts != 0) throw new InvalidOperationException("Unexpected control access");
            Console.WriteLine("Preview OK | offscreen | simulated data | DEVS attempts=0");
            return 0;
        }

        internal static HardwareSnapshot Sample()
        {
            return new HardwareSnapshot { GpuState = GpuState.Active, CpuMHz = 3420, CpuLoad = 28, OnAc = true, BatteryPercent = 94,
                CpuFanRpm = Reading.Fan(3200,SensorSource.AsusDsts), GpuFanRpm = Reading.Fan(4100,SensorSource.AsusDsts),
                CpuTempC = Reading.Temperature(68,SensorSource.AsusDsts), GpuTempC = Reading.Temperature(62,SensorSource.Nvml),
                CpuPowerW = Reading.CpuPower(18.4,SensorSource.PawnIo), GpuPowerW = Reading.GpuPower(28.6,40) };
        }

        internal static ChartFrame Demo()
        {
            var end = new DateTime(2026,6,18,20,40,0,DateTimeKind.Local).ToUniversalTime();
            var time = new TimeRange(end.AddMinutes(-10),end);
            var points = new HardwareSnapshot[1200];
            var rates = new FpsBin[600];
            var noise = new Random(301);
            double fans = 0, heat = 0;
            for (int i = 0; i < points.Length; i++)
            {
                double load = Math.Sin(i/49.0) + .6*Math.Sin(i/22.0) + .4*Math.Cos(i/9.0) + noise.NextDouble()*.45;
                heat += (load-heat)*.07;
                fans += (heat-fans)*.032;
                points[i] = new HardwareSnapshot { TimestampUtc = time.Start.AddMilliseconds(500*i), GpuState = GpuState.Active,
                    CpuFanRpm = Reading.Fan(3200 + Math.Round(fans*5)*100,SensorSource.AsusDsts),
                    GpuFanRpm = Reading.Fan(4100 + Math.Round((fans+.3*Math.Sin(i/43.0))*4)*100,SensorSource.AsusDsts),
                    CpuTempC = Reading.Temperature(Math.Round(68+heat*6),SensorSource.AsusDsts),
                    GpuTempC = Reading.Temperature(Math.Round(62+heat*4+Math.Cos(i/17.0)),SensorSource.Nvml),
                    CpuPowerW = Reading.CpuPower(Math.Round(18+load*4,1),SensorSource.LibreHardwareMonitor),
                    GpuPowerW = Reading.GpuPower(Math.Round(28+load*3+Math.Cos(i/19.0)*3,1),40) };
                if (i % 2 == 0) rates[i/2] = new FpsBin { Start = points[i].TimestampUtc.Ticks,
                    End = points[i].TimestampUtc.AddSeconds(1).Ticks, Count = (int)(119-load*6+noise.Next(-3,4)) };
            }
            points[1199] = Sample();
            points[1199].TimestampUtc = end.AddMilliseconds(-500);
            rates[599].Count = 118;
            return ChartFrame.Build(time,600,points,new HistoryEvent[0],rates);
        }
    }

    internal sealed partial class MainWindow
    {
        internal void MeasureHidden(string directory)
        {
            var frame = Preview.Demo();
            var f = new FrameReadout { Fps = 118, Low1Pct = 84 };
            Update(frame.Samples.Last(),"ForzaHorizon5.exe",f,true,null,null);
            chart.SetFrame(frame);
            var start = frame.Axis.Start.AddSeconds(258);
            chart.Select(new TimeRange(start,start.AddSeconds(150)));
            chart.FocusTimestamp(start.AddSeconds(90));
            int count = frame.Fps.Skip(258).Take(150).Sum(bin => bin.Count);
            result.Visibility = Visibility.Collapsed;
            AddPlayback(new Selection { Session = new GameSession(game.Text,301,frame.Axis.Start.AddMinutes(-5)),
                FrameCount = count, ValidSeconds = 150, AverageFps = count/150.0, SlowMeanMs = 11.9 });
            if (directory != null)
            {
                mode.Text = "③ 均衡 · 已生效";
            }
            string[] files = { "monitor.png","control.png","settings.png" };
            foreach (int width in directory == null ? new[] { 1160,640 } : new[] { 1060 })
            for (int i = 0; i < pages.Length; i++)
            {
                Navigate(i);
                if (i == 1)
                {
                    SelectFan(width == 640);
                    if (directory != null)
                    {
                        var burst = Preview.Sample();
                        burst.CpuPowerW = Reading.CpuPower(23.6,SensorSource.PawnIo);
                        Update(burst,game.Text,f,true,null,null);
                        Edit.Move(2,65,30,true);
                        Edit.Move(3,75,47,true);
                        Edit.Move(4,80,58,true);
                        curve.Select(4,ModifierKeys.None);
                        curve.Select(2,ModifierKeys.Control);
                        pl1.Text = "24";
                        pl2.Text = "36";
                        RefreshDraft(true);
                        glow.Opacity = .36;
                    }
                }
                if (i == 2 && directory != null)
                {
                    var mobile = new HardwareSnapshot { OnAc = false, BatteryPercent = 74, BatteryW = -13.8,
                        CpuMHz = 2380, CpuLoad = 16, CpuTempC = Reading.Temperature(56,SensorSource.AsusDsts),
                        CpuFanRpm = Reading.Fan(2100,SensorSource.AsusDsts), GpuState = GpuState.SleepingD3,
                        GpuTempC = new Reading(null,SensorSource.Pci,SampleQuality.Sleeping),
                        GpuPowerW = new Reading(null,SensorSource.Pci,SampleQuality.Sleeping) };
                    Update(mobile,"",new FrameReadout(),false,null,null);
                    var report = new[] { "支持控制  ·  75 W", "D3  ·  独显休眠", "需管理员权限", "未找到", "运行中  ·  API 2",
                        "已加入", "DirectComposition", "已验签 · 未加载" };
                    for (int j = 0; j < report.Length; j++) Diagnostic(j,report[j]);
                }
                int height = width == 640 ? 950 : width == 1060 ? 680 : 762;
                Layout(width-274,height-56);
                Preview.Render(root,width,height,directory == null ? null : Path.Combine(directory,files[i]));
                if (pages[i].ActualWidth < 100 || (i == 0 && chart.ActualHeight < 300) ||
                    (i == 1 && (curve.ActualWidth < 300 || !curve.Drawn)))
                    throw new InvalidOperationException("Dashboard layout: " + i + " at " + width + ", curve " + curve.ActualWidth +
                        " x " + curve.ActualHeight + ", chart " + chart.ActualHeight);
            }
        }
    }
}
