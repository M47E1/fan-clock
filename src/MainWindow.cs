using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace FanClock
{
    internal sealed partial class MainWindow : Window
    {
        private static readonly Brush Base = CompactWindow.Paint("#0B1614"), Surface = CompactWindow.Paint("#10211E"),
            Rim = CompactWindow.Paint("#1D3831"), Dim = CompactWindow.Paint("#A0B8B0"), Green = CompactWindow.Paint("#9FE870"),
            Blue = CompactWindow.Paint("#7CD4FD"), Ink = CompactWindow.Paint("#F1FAF5"), Gold = CompactWindow.Paint("#FFCF86");
        private static readonly ControlTemplate ButtonSkin = MakeButton();
        private readonly Settings settings;
        private readonly Action toggle, save;
        private readonly CaptureWorker worker;
        private readonly GameOverlay overlay;
        private readonly Grid root = new Grid(), bar = new Grid(), dashboard = new Grid();
        private readonly UniformGrid cards = new UniformGrid();
        private readonly StackPanel tabs = Row();
        private readonly ContentControl body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        private readonly ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly FrameworkElement[] pages;
        private readonly CheckBox topOverlay = Check("覆盖游戏");
        private readonly TextBlock[] rpm = new TextBlock[2], values = new TextBlock[2], sources = new TextBlock[2];
        private readonly TextBlock game = Text("", 14, Ink, true), score = Text("", 17, Gold, true), frameNote = Text("", 11, Dim);
        private readonly TextBlock notice = Text("", 12, Gold);
        private readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private HardwareSnapshot sample = new HardwareSnapshot();
        private HistoryStore history;
        private int page;
        private bool closed, narrow;
        private string sensorError;

        internal MainWindow(Settings prefs, Action toggleOverlay, Action persist, Action compact, Action<Button> choose,
            Action minimize, CaptureWorker capture, GameOverlay renderer)
        {
            settings = prefs;
            toggle = toggleOverlay;
            save = persist;
            worker = capture;
            overlay = renderer;
            Title = "风扇时钟 FanClock";
            Background = Base;
            root.Background = Base;
            Foreground = Ink;
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
            FontSize = 13;
            UseLayoutRounding = true;
            WindowStyle = WindowStyle.None;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = new Thickness(6), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            MinWidth = 640;
            MinHeight = 440;
            Width = Math.Min(1160, SystemParameters.WorkArea.Width * .94);
            Height = Math.Min(762, SystemParameters.WorkArea.Height * .92);
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Content = root;
            BuildBar(compact, minimize);
            scroll.Content = body;
            Place(root, scroll, 1, 0);
            notice.Visibility = Visibility.Collapsed;
            notice.Margin = new Thickness(22,0,22,10);
            Place(root, notice, 2, 0);
            pages = new[] { MonitorPage(choose), EventsPage(), SettingsPage() };
            scroll.SizeChanged += delegate { Layout(scroll.ActualWidth, scroll.ActualHeight); };
            chart.SizeChanged += delegate { nextLoad = DateTime.MinValue; };
            clock.Tick += delegate { Tick(); };
            IsVisibleChanged += delegate {
                if (IsVisible) { clock.Start(); Tick(true); }
                else { clock.Stop(); DropView(); }
            };
            Closed += delegate { closed = true; clock.Stop(); DropView(); };
            PreviewKeyDown += Keys;
            if (worker != null) worker.Ready += store => { history = store; Tick(true); };
            Layout(Width, Height - 66);
            Navigate(0);
        }

        private static ControlTemplate MakeButton()
        {
            var skin = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "Outline";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
            var label = new FrameworkElementFactory(typeof(ContentPresenter));
            label.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            label.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(label);
            skin.VisualTree = border;
            foreach (var property in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
            {
                var trigger = new Trigger { Property = property, Value = true };
                trigger.Setters.Add(new Setter(Border.BorderBrushProperty, Ink, "Outline"));
                skin.Triggers.Add(trigger);
            }
            var off = new Trigger { Property = IsEnabledProperty, Value = false };
            off.Setters.Add(new Setter(OpacityProperty, .45));
            skin.Triggers.Add(off);
            return skin;
        }

        private static TextBlock Text(string text, double size, Brush color, bool bold = false)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        }
        private static Button Btn(string label, Action run, bool accent = false)
        {
            var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(11,5,11,5), MinHeight = 31,
                VerticalAlignment = VerticalAlignment.Center, Template = ButtonSkin, Margin = new Thickness(2,2,2,2),
                Cursor = Cursors.Hand, Background = accent ? Green : Rim, Foreground = accent ? Base : Ink };
            b.Click += delegate { run(); };
            return b;
        }
        private static void Mark(Button b, bool selected)
        {
            b.Background = selected ? Rim : Brushes.Transparent;
            b.Foreground = selected ? Green : Dim;
            b.FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(b, selected ? "已选中" : "");
        }
        private static CheckBox Check(string text)
        {
            return new CheckBox { Content = text, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6,5,10,5), Cursor = Cursors.Hand };
        }
        private static StackPanel Row() { return new StackPanel { Orientation = Orientation.Horizontal }; }
        private static Border Card(UIElement content, double pad = 16)
        {
            return new Border { Background = Surface, BorderBrush = Rim, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Margin = new Thickness(5), Padding = new Thickness(pad), Child = content };
        }
        private static void Place(Grid panel, UIElement child, int row, int column)
        {
            Grid.SetRow(child, row);
            Grid.SetColumn(child, column);
            panel.Children.Add(child);
        }
        private static void Note(Panel panel, string text)
        {
            var t = Text(text, 12, Dim);
            t.Margin = new Thickness(0,7,0,10);
            panel.Children.Add(t);
        }

        private void BuildBar(Action compact, Action minimize)
        {
            bar.Margin = new Thickness(16,10,12,9);
            bar.Background = Brushes.Transparent;
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var brand = Row();
            var fan = new Canvas { Width = 30, Height = 30, Margin = new Thickness(0,0,9,0) };
            for (int i = 0; i < 5; i++)
                fan.Children.Add(new System.Windows.Shapes.Path { Fill = Green, Data = Geometry.Parse("M 14,11 C 6,8 16,-3 23,4 Q 17,5 17,11 Z"),
                    RenderTransform = new RotateTransform(72*i,15,15) });
            fan.Children.Add(new System.Windows.Shapes.Ellipse { Width = 5, Height = 5, Margin = new Thickness(12.5,12.5,0,0), Fill = Green });
            brand.Children.Add(fan);
            brand.Children.Add(Text("风扇时钟", 17, Ink, true));
            brand.Children.Add(Text("  FanClock", 14, Green, true));
            brand.Margin = new Thickness(4,0,16,0);
            Place(bar, brand, 0,0);
            string[] names = { "实时监测", "事件与导出", "设置与诊断" };
            for (int i = 0; i < names.Length; i++)
            {
                int n = i;
                var b = Btn(names[i], () => Navigate(n));
                b.FontSize = 13;
                b.ToolTip = "Ctrl+" + (i+1);
                tabs.Children.Add(b);
            }
            Place(bar, tabs, 0,1);
            var commands = Row();
            topOverlay.Click += delegate { toggle(); };
            commands.Children.Add(topOverlay);
            commands.Children.Add(Btn("小窗化", compact, true));
            var hide = Btn("—", minimize);
            var close = Btn("×", Close);
            close.FontSize = 16;
            hide.Background = close.Background = Brushes.Transparent;
            hide.ToolTip = "最小化到托盘";
            close.ToolTip = "关闭";
            AutomationProperties.SetName(hide, "最小化到托盘");
            AutomationProperties.SetName(close, "关闭");
            commands.Children.Add(hide);
            commands.Children.Add(close);
            Place(bar, commands, 0,2);
            bar.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                else DragMove();
            };
            root.Children.Add(new Border { Child = bar, BorderThickness = new Thickness(0,0,0,1), BorderBrush = Rim });
        }

        private void Keys(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key >= Key.D1 && e.Key <= Key.D3)
            {
                Navigate(e.Key - Key.D1);
                e.Handled = true;
            }
            if (page == 0 && e.Key == Key.Escape) { chart.Live(); e.Handled = true; }
        }

        private void Layout(double width, double height)
        {
            narrow = width < 932;
            Grid.SetRow(tabs, narrow ? 1 : 0);
            Grid.SetColumn(tabs, narrow ? 0 : 1);
            Grid.SetColumnSpan(tabs, narrow ? 3 : 1);
            cards.Rows = narrow ? 1 : 3;
            cards.Columns = narrow ? 3 : 1;
            dashboard.ColumnDefinitions[0].Width = narrow ? new GridLength(0) : new GridLength(258);
            dashboard.RowDefinitions[0].Height = narrow ? GridLength.Auto : new GridLength(0);
            Grid.SetRow(cards, narrow ? 0 : 1);
            Grid.SetColumn(cards, narrow ? 1 : 0);
            dashboard.Height = Math.Max(narrow ? 803 : 604, height - 22);
            eventsPage.Height = Math.Max(500, height - 22);
        }

        private void Navigate(int index)
        {
            page = index;
            for (int i = 0; i < tabs.Children.Count; i++) Mark((Button)tabs.Children[i], i == page);
            body.Content = pages[page];
            scroll.ScrollToTop();
            if (page == 2 && IsVisible) RefreshDiagnostics();
            Tick(true);
        }

        private void ShowNotice(string text)
        {
            notice.Text = text ?? "";
            notice.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private FrameworkElement MonitorPage(Action<Button> choose)
        {
            dashboard.Margin = new Thickness(11);
            dashboard.ColumnDefinitions.Add(new ColumnDefinition());
            dashboard.ColumnDefinitions.Add(new ColumnDefinition());
            dashboard.RowDefinitions.Add(new RowDefinition());
            dashboard.RowDefinitions.Add(new RowDefinition());
            for (int i = 0; i < 2; i++)
            {
                var color = i == 0 ? Green : Blue;
                var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                panel.Children.Add(Text(i == 0 ? "CPU    /    处理器" : "GPU    /    独立显卡", 13, color, true));
                var speed = Row();
                speed.Margin = new Thickness(0,4,0,3);
                rpm[i] = Text("—", 35, Ink, true);
                rpm[i].FontFamily = new FontFamily("Segoe UI");
                rpm[i].Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
                speed.Children.Add(rpm[i]);
                speed.Children.Add(Text("  RPM", 12, Dim, true));
                panel.Children.Add(speed);
                panel.Children.Add(values[i] = Text("—",16,color,true));
                sources[i] = Text("等待采样",11,Dim);
                sources[i].Margin = new Thickness(0,10,0,0);
                panel.Children.Add(sources[i]);
                cards.Children.Add(Card(panel));
            }
            var play = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            play.Children.Add(Text("游戏    /    前台帧率", 13, Gold, true));
            game.Margin = new Thickness(0,8,0,6);
            game.TextWrapping = TextWrapping.NoWrap;
            game.TextTrimming = TextTrimming.CharacterEllipsis;
            play.Children.Add(game);
            score.TextWrapping = TextWrapping.NoWrap;
            play.Children.Add(new Viewbox { StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left, Child = score });
            frameNote.Margin = new Thickness(0,5,0,6);
            frameNote.MaxHeight = 32;
            frameNote.TextTrimming = TextTrimming.CharacterEllipsis;
            play.Children.Add(frameNote);
            Button lockGame = null;
            lockGame = Btn("锁定进程  ▾", () => choose(lockGame));
            lockGame.HorizontalAlignment = HorizontalAlignment.Left;
            play.Children.Add(lockGame);
            cards.Children.Add(Card(play));
            Place(dashboard,cards,1,0);
            Place(dashboard,HistoryPanel(),1,1);
            return dashboard;
        }

        private static string Number(Reading reading, string unit)
        {
            return reading.Value.HasValue ? reading.Value.Value.ToString("0.#") + unit : "—";
        }
        private void Age()
        {
            if (sample.TimestampUtc == default(DateTime))
            {
                foreach (var label in sources) { label.Text = "—"; label.ToolTip = null; }
                return;
            }
            double seconds = Math.Max(0, (DateTime.UtcNow - sample.TimestampUtc).TotalSeconds);
            string age = seconds.ToString("0.0") + " 秒前";
            for (int i = 0; i < 2; i++)
            {
                var fan = i == 0 ? sample.CpuFanRpm : sample.GpuFanRpm;
                var power = i == 0 ? sample.CpuPowerW : sample.GpuPowerW;
                var temp = i == 0 ? sample.CpuTempC : sample.GpuTempC;
                sources[i].Text = fan.Source + "   ·   " + age + "\n温度 " + temp.Source + "   功耗 " +
                    (power.Source == SensorSource.LibreHardwareMonitor ? "LHM" : power.Source.ToString());
                sources[i].ToolTip = "转速 " + fan + "\n温度 " + temp + "\n功耗 " + power;
            }
        }

        internal void Update(HardwareSnapshot latest, string target, FrameReadout f, bool active, string reason, string error)
        {
            sensorError = error;
            if (sample != latest)
            {
                sample = latest;
                rpm[0].Text = Number(sample.CpuFanRpm, "");
                rpm[1].Text = Number(sample.GpuFanRpm, "");
                values[0].Text = Number(sample.CpuTempC, " °C") + "    " + CompactLayout.Watts(sample.CpuPowerW);
                values[1].Text = sample.GpuState == GpuState.SleepingD3 ? "独显休眠" :
                    Number(sample.GpuTempC, " °C") + "    " + CompactLayout.Watts(sample.GpuPowerW);
                Age();
                if (page == 2) DeviceStatus();
            }
            game.Text = target;
            game.ToolTip = target;
            score.Text = f.Label + "  " + (f.Fps.HasValue ? f.Fps.ToString() : "—") +
                "    1% Low  " + (f.Low1Pct.HasValue ? f.Low1Pct.ToString() : "—");
            frameNote.Text = error ?? (reason == PresentMonBridge.Sleeping ? "独显 D3 · 帧采集已暂停" :
                reason != null ? "帧数据不可用 · 详见设置与诊断" :
                !active ? "仅统计前台有效时段" : f.Source == FpsSource.Submitted ? "FPS* 为提交帧率" : "显示帧率");
            frameNote.ToolTip = error ?? reason ?? frameNote.Text;
            if (topOverlay.IsChecked != settings.OverlayEnabled || overlayBox.IsChecked != settings.OverlayEnabled)
                topOverlay.IsChecked = overlayBox.IsChecked = settings.OverlayEnabled;
        }

        // No Show(), native handle, real capture, settings writes or desktop interaction.
        internal void MeasureHidden()
        {
            var end = DateTime.UtcNow;
            var time = new TimeRange(end.AddMinutes(-10),end);
            var points = new HardwareSnapshot[1200];
            var rates = new FpsBin[600];
            for (int i = 0; i < points.Length; i++)
            {
                double level = Math.Sin(i / 80.0) + .3*Math.Cos(i / 11.0);
                points[i] = new HardwareSnapshot { TimestampUtc = time.Start.AddMilliseconds(500*i), GpuState = GpuState.Active,
                    CpuFanRpm = Reading.Fan(4600 + Math.Round(level*4)*100, SensorSource.AsusDsts),
                    GpuFanRpm = Reading.Fan(4700 + Math.Round(level*3)*100, SensorSource.AsusDsts),
                    CpuTempC = Reading.Temperature(74 + level*9, SensorSource.AsusDsts),
                    GpuTempC = Reading.Temperature(68 + level*5, SensorSource.Nvml),
                    CpuPowerW = Reading.CpuPower(18 + level*6, SensorSource.LibreHardwareMonitor),
                    GpuPowerW = Reading.GpuPower(35 + level*7, 40) };
                if (i % 2 == 0) rates[i/2] = new FpsBin { Start = points[i].TimestampUtc.Ticks,
                    End = points[i].TimestampUtc.AddSeconds(1).Ticks, Count = (int)(118 - level*12) };
            }
            Update(points.Last(), "Example.exe", new FrameReadout { Fps = 118, Low1Pct = 84 }, true, null, null);
            var marker = new HistoryEvent { TimestampUtc = end.AddMinutes(-3), Kind = EventKind.Foreground };
            log.ItemsSource = new[] { new EventRow { Item = marker } };
            chart.SetFrame(ChartFrame.Build(time,900,points,new[] { marker },rates));
            chart.FocusTimestamp(marker.TimestampUtc);
            foreach (int width in new[] { 1160, 640 })
            for (int i = 0; i < pages.Length; i++)
            {
                Navigate(i);
                Layout(width, width == 640 ? 830 : 676);
                int height = width == 640 ? 950 : 762;
                root.Measure(new Size(width,height));
                root.Arrange(new Rect(0,0,width,height));
                root.UpdateLayout();
                if (pages[i].ActualWidth < 100 || (i == 0 && chart.ActualHeight < 300))
                    throw new InvalidOperationException("Dashboard layout: " + i);
                var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
                bitmap.Render(root);
            }
        }

        private void Tick(bool force = false)
        {
            if (closed || !IsVisible) return;
            Age();
            if (history == null || clearing) return;
            if (page == 0) LoadChart(force);
            if (page == 1) LoadEvents(force);
        }
    }
}
