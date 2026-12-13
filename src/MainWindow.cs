using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace FanClock
{
    internal sealed partial class MainWindow : Window
    {
        private readonly Settings settings;
        private readonly Action toggle;
        private readonly Func<bool> save;
        private readonly CaptureWorker worker;
        private readonly GameOverlay overlay;
        private readonly Grid root = new Grid(), bar = new Grid(), dashboard = new Grid();
        private readonly UniformGrid cards = new UniformGrid();
        private readonly StackPanel tabs = Row();
        private Border tabRail;
        private readonly ContentControl body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        private readonly ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly FrameworkElement[] pages;
        private readonly CheckBox topOverlay = Check("覆盖游戏");
        private readonly TextBlock[] rpm = new TextBlock[2], temps = new TextBlock[2], watts = new TextBlock[2], sources = new TextBlock[2];
        private readonly Border[] meters = new Border[2];
        private readonly TextBlock gpuState = Text("—",11,Blue,true), game = Text("",13,Ink,true),
            rate = Text("—",32,Ink,true), low = Text("—",32,Ink,true), fpsLabel = Text("FPS",12,Gold,true), frameNote = Text("",11,Dim);
        private readonly TextBlock notice = Text("", 12, Gold);
        private readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private HardwareSnapshot sample = new HardwareSnapshot();
        private HistoryStore history;
        private int page;
        private bool closed, narrow;
        private string sensorError;

        internal MainWindow(Settings prefs, Action toggleOverlay, Func<bool> persist, Action compact, Action<Button> choose,
            Action minimize, CaptureWorker capture, GameOverlay renderer, Profiles book)
        {
            settings = prefs;
            profiles = book;
            toggle = toggleOverlay;
            save = persist;
            worker = capture;
            overlay = renderer;
            Title = "风扇时钟 FanClock";
            Background = Base;
            root.Background = new LinearGradientBrush(UiTheme.Paint("#111E20").Color, UiTheme.Base.Color, 90);
            root.Resources.MergedDictionaries.Add(UiTheme.Skins);
            UiTheme.TypographyFor(root);
            Foreground = Ink;
            FontFamily = UiTheme.Font;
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
            pages = new[] { MonitorPage(choose), ControlPage(), SettingsPage() };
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
            Layout(Width, Height - 99);
            Navigate(0);
        }

        private void BindToggle(CheckBox box, Action onChange)
        {
            RoutedEventHandler handler = delegate { if (!syncing) onChange(); };
            box.Checked += handler;
            box.Unchecked += handler;
        }

        private void BuildBar(Action compact, Action minimize)
        {
            bar.Margin = new Thickness(20,13,16,6);
            bar.Background = Brushes.Transparent;
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var brand = Row();
            brand.Children.Add(UiTheme.Fan(false));
            brand.Children.Add(Text("风扇时钟",18,Ink,true));
            brand.Children.Add(Text("  FanClock",14,Dim,true));
            brand.Margin = new Thickness(0,0,20,0);
            Place(bar, brand, 0,0);
            string[] names = { "实时监测", "风扇与功耗", "设置" };
            for (int i = 0; i < names.Length; i++)
            {
                int n = i;
                var b = Btn(names[i], () => Navigate(n));
                b.FontSize = 13;
                b.ToolTip = "Ctrl+" + (i+1);
                tabs.Children.Add(b);
            }
            tabRail = Rail(tabs, 16);
            tabRail.HorizontalAlignment = HorizontalAlignment.Left;
            Place(bar, tabRail, 0,1);
            var commands = Row();
            BindToggle(topOverlay, toggle);
            topOverlay.Margin = new Thickness(0,0,16,0);
            commands.Children.Add(topOverlay);
            commands.Children.Add(Btn("小窗化", compact, true));
            var hide = Btn("—", minimize);
            var close = Btn("×", Close);
            hide.Margin = new Thickness(8,0,0,0);
            close.FontSize = 16;
            hide.Background = close.Background = Brushes.Transparent;
            hide.ToolTip = "最小化到托盘";
            close.ToolTip = "关闭";
            AutomationProperties.SetName(hide, "最小化到托盘");
            AutomationProperties.SetName(close, "关闭");
            commands.Children.Add(hide);
            commands.Children.Add(close);
            Place(bar, commands, 0,2);
            bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var strip = ProfileStrip();
            Grid.SetColumnSpan(strip, 3);
            Place(bar, strip, 2, 0);
            bar.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                else DragMove();
            };
            root.Children.Add(bar);
        }

        private void Keys(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key >= Key.D1 && e.Key <= Key.D3)
            {
                Navigate(e.Key - Key.D1);
                e.Handled = true;
            }
            if (page == 0 && e.Key == Key.Escape) { chart.Live(); e.Handled = true; }
            if (page == 1 && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z &&
                !(Keyboard.FocusedElement is TextBoxBase))
            {
                UndoCurve();
                e.Handled = true;
            }
        }

        private void Layout(double width, double height)
        {
            narrow = width < 890;
            Grid.SetRow(tabRail, narrow ? 1 : 0);
            Grid.SetColumn(tabRail, narrow ? 0 : 1);
            Grid.SetColumnSpan(tabRail, narrow ? 3 : 1);
            tabRail.Margin = new Thickness(0,narrow ? 9 : 0,0,0);
            ControlLayout(height);
            foreach (Border card in cards.Children)
                card.Padding = narrow ? new Thickness(12,14,12,14) : new Thickness(20,16,20,16);
            for (int i = 0; i < defaults.Children.Count; i++)
                ((Button)defaults.Children[i]).Content = width < 740 ? Profiles.Names[i].Substring(0,1) : Profiles.Names[i];
            cards.Rows = narrow ? 1 : 3;
            cards.Columns = narrow ? 3 : 1;
            dashboard.ColumnDefinitions[0].Width = narrow ? new GridLength(0) : new GridLength(260);
            dashboard.RowDefinitions[0].Height = narrow ? GridLength.Auto : new GridLength(0);
            Grid.SetRow(cards, narrow ? 0 : 1);
            Grid.SetColumn(cards, narrow ? 1 : 0);
            dashboard.Height = Math.Max(narrow ? 680 : 508, height - 20);
        }

        private void Navigate(int index)
        {
            page = index;
            Highlight(tabs, page);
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
            dashboard.Margin = new Thickness(14,6,14,14);
            dashboard.ColumnDefinitions.Add(new ColumnDefinition());
            dashboard.ColumnDefinitions.Add(new ColumnDefinition());
            dashboard.RowDefinitions.Add(new RowDefinition());
            dashboard.RowDefinitions.Add(new RowDefinition());
            for (int i = 0; i < 2; i++)
            {
                bool cpu = i == 0;
                var ink = cpu ? UiTheme.Forest : Ink;
                var muted = cpu ? UiTheme.Moss : Dim;
                var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var header = Row();
                header.Children.Add(cpu ? (FrameworkElement)UiTheme.Fan(true) : Dot(Blue));
                header.Children.Add(Text(cpu ? "CPU" : "GPU",16,ink,true));
                header.Children.Add(Text(cpu ? "   处理器" : "   独立显卡",12,muted));
                panel.Children.Add(Pair(header,cpu ? (UIElement)Text("风扇转速",11,muted) : Pill(gpuState,UiTheme.Paint("#1D2C30"))));

                var speed = Row();
                rpm[i] = Text("—",41,ink,true);
                speed.Children.Add(rpm[i]);
                speed.Children.Add(Text(" RPM",11,muted,true));
                var stats = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
                stats.Children.Add(temps[i] = Text("—",15,ink,true));
                stats.Children.Add(watts[i] = Text("—",15,ink,true));
                temps[i].HorizontalAlignment = watts[i].HorizontalAlignment = HorizontalAlignment.Right;
                stats.Margin = new Thickness(6,0,0,0);
                var row = Pair(new Viewbox { Child = speed, StretchDirection = StretchDirection.DownOnly,
                    HorizontalAlignment = HorizontalAlignment.Left }, stats);
                row.Margin = new Thickness(0,3,0,8);
                panel.Children.Add(row);
                meters[i] = new Border { CornerRadius = new CornerRadius(3), Background = cpu ? UiTheme.Forest : Blue,
                    HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Child = meters[i],
                    Background = UiTheme.Paint(cpu ? "#B8D2B1" : "#1C2F33"), ToolTip = "转速参考刻度  0 – 7,000 RPM" };
                track.SizeChanged += delegate { UpdateMeters(); };
                panel.Children.Add(track);
                sources[i] = Text("等待采样",12,muted);
                sources[i].Margin = new Thickness(0,9,0,0);
                sources[i].TextWrapping = TextWrapping.NoWrap;
                panel.Children.Add(new Viewbox { Child = sources[i], HorizontalAlignment = HorizontalAlignment.Left,
                    StretchDirection = StretchDirection.DownOnly });
                var card = Card(panel);
                if (cpu) { card.Background = UiTheme.Sage; card.BorderThickness = new Thickness(0); }
                cards.Children.Add(card);
            }
            var play = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = Row();
            title.Children.Add(Dot(Gold));
            title.Children.Add(Text("前台游戏",14,Ink,true));
            Button lockGame = null;
            lockGame = Btn("锁定进程  ▾", () => choose(lockGame));
            lockGame.FontSize = 11;
            lockGame.Padding = new Thickness(8,2,8,2);
            lockGame.MinHeight = 26;
            play.Children.Add(Pair(title,lockGame));
            game.Margin = new Thickness(0,6,0,5);
            game.TextWrapping = TextWrapping.NoWrap;
            game.TextTrimming = TextTrimming.CharacterEllipsis;
            play.Children.Add(game);
            var scores = new UniformGrid { Columns = 2 };
            for (int i = 0; i < 2; i++)
            {
                var metric = new StackPanel();
                metric.Children.Add(i == 0 ? fpsLabel : Text("1% Low",12,Gold,true));
                metric.Children.Add(new Viewbox { Child = i == 0 ? rate : low, HorizontalAlignment = HorizontalAlignment.Left,
                    StretchDirection = StretchDirection.DownOnly });
                scores.Children.Add(new Border { Child = metric, BorderBrush = Rim,
                    BorderThickness = new Thickness(i,0,0,0), Padding = new Thickness(18*i,0,0,0) });
            }
            play.Children.Add(scores);
            frameNote.Margin = new Thickness(0,5,0,0);
            frameNote.TextWrapping = TextWrapping.NoWrap;
            frameNote.TextTrimming = TextTrimming.CharacterEllipsis;
            play.Children.Add(frameNote);
            cards.Children.Add(Card(play));
            Place(dashboard,cards,1,0);
            Place(dashboard,HistoryPanel(),1,1);
            return dashboard;
        }

        private void UpdateMeters()
        {
            for (int i = 0; i < 2; i++)
            {
                double? value = (i == 0 ? sample.CpuFanRpm : sample.GpuFanRpm).Value;
                var track = (Border)meters[i].Parent;
                track.Visibility = value.HasValue ? Visibility.Visible : Visibility.Hidden;
                if (value.HasValue) meters[i].Width = track.ActualWidth * Math.Min(1,value.Value / 7000);
            }
        }

        private void Age(DateTime now)
        {
            double seconds = Math.Max(0, (now - sample.TimestampUtc).TotalSeconds);
            for (int i = 0; i < 2; i++)
            {
                var fan = i == 0 ? sample.CpuFanRpm : sample.GpuFanRpm;
                var power = i == 0 ? sample.CpuPowerW : sample.GpuPowerW;
                var temp = i == 0 ? sample.CpuTempC : sample.GpuTempC;
                sources[i].Text = sample.TimestampUtc == default(DateTime) ? "—" :
                    (fan.Source == SensorSource.AsusDsts ? "ASUS DSTS" : fan.Source == SensorSource.None ? "未检测到转速" : fan.Source.ToString()) +
                    (temp.Source == SensorSource.Nvml ? "  /  NVML" : "") + "   ·   " + seconds.ToString("0.0") + " 秒前";
                sources[i].ToolTip = "转速 " + fan + "\n温度 " + temp + "\n功耗 " + power;
            }
        }

        internal void Update(HardwareSnapshot latest, string target, FrameReadout f, bool active, string reason, string error)
        {
            sensorError = error;
            if (sample != latest)
            {
                sample = latest;
                for (int i = 0; i < 2; i++)
                {
                    var fan = i == 0 ? sample.CpuFanRpm : sample.GpuFanRpm;
                    var temp = i == 0 ? sample.CpuTempC : sample.GpuTempC;
                    var power = i == 0 ? sample.CpuPowerW : sample.GpuPowerW;
                    rpm[i].Text = fan.Value.HasValue ? fan.Value.Value.ToString("N0",CultureInfo.InvariantCulture) : "—";
                    temps[i].Text = temp.Value.HasValue ? temp.Value.Value.ToString("0.#") + " °C" : "—";
                    watts[i].Text = CompactLayout.Watts(power).Replace("W"," W");
                }
                gpuState.Text = sample.GpuState == GpuState.SleepingD3 ? "休眠" : sample.GpuState == GpuState.Active ? "活跃" : "不可用";
                UpdateMeters();
                Age(DateTime.UtcNow);
                if (page == 2) DeviceStatus();
            }
            game.Text = target;
            game.ToolTip = target;
            fpsLabel.Text = f.Label;
            rate.Text = f.Fps.HasValue ? f.Fps.ToString() : "—";
            low.Text = f.Low1Pct.HasValue ? f.Low1Pct.ToString() : "—";
            frameNote.Text = error ?? (reason == PresentMonBridge.Sleeping ? "独显 D3 · 帧采集已暂停" :
                reason != null ? "帧数据不可用 · 详见设置" :
                !active ? "仅统计前台有效时段" : f.Source == FpsSource.Submitted ? "FPS* 为提交帧率" : "PresentMon   ·   显示帧率");
            frameNote.ToolTip = error ?? reason ?? frameNote.Text;
            if (topOverlay.IsChecked != settings.OverlayEnabled || overlayBox.IsChecked != settings.OverlayEnabled)
            {
                bool was = syncing;
                syncing = true;
                topOverlay.IsChecked = overlayBox.IsChecked = settings.OverlayEnabled;
                syncing = was;
            }
        }

        private void Tick(bool force = false)
        {
            if (closed || !IsVisible) return;
            if (page == 1) CheckConflicts(force);
            Age(DateTime.UtcNow);
            if (history == null || clearing) return;
            if (page == 0) LoadChart(force);
        }
    }
}
