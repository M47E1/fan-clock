using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
        private readonly Grid root = new Grid(), bar = new Grid();
        private readonly StackPanel tabs = Row();
        private readonly System.Windows.Shapes.Ellipse navDot = Dot(Gold);
        private Button gear;
        private readonly ContentControl body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        private readonly ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly FrameworkElement[] pages;
        private readonly TranslateTransform slide = new TranslateTransform();
        private readonly TextBlock notice = Text("",12,Gold), toastText = Text("",13,UiTheme.Forest,true);
        private Border toast;
        private readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private HardwareSnapshot sample = new HardwareSnapshot();
        private HistoryStore history;
        private int page, prior;
        private bool closed, narrow;
        private string sensorError;
        private bool VisibleNow { get { return !closed && IsVisible && WindowState != WindowState.Minimized; } }

        internal MainWindow(Settings prefs, Action toggleOverlay, Func<bool> persist, Action compact, Action<Button> choose,
            Action minimize, CaptureWorker capture, GameOverlay renderer, Profiles book)
        {
            settings = prefs;
            profiles = book;
            toggle = toggleOverlay;
            save = persist;
            worker = capture;
            overlay = renderer;
            Icon = UiTheme.AppIcon;
            Title = "风扇时钟 FanClock v2.0";
            Background = Base;
            root.Background = Base;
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
            Width = Math.Min(1080, SystemParameters.WorkArea.Width * .94);
            Height = Math.Min(704, SystemParameters.WorkArea.Height * .92);
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(274) });
            root.ColumnDefinitions.Add(new ColumnDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Content = root;
            var side = Cockpit(choose);
            Grid.SetRowSpan(side,3);
            root.Children.Add(side);
            BuildBar(compact,minimize);
            scroll.Content = body;
            body.RenderTransform = slide;
            Place(root,scroll,1,1);
            notice.Visibility = Visibility.Collapsed;
            notice.Margin = new Thickness(20,0,20,10);
            Place(root,notice,2,1);
            toast = Pill(toastText,Green);
            toast.HorizontalAlignment = HorizontalAlignment.Center;
            toast.VerticalAlignment = VerticalAlignment.Bottom;
            toast.Padding = new Thickness(16,8,16,8);
            toast.Margin = new Thickness(0,0,0,24);
            toast.IsHitTestVisible = false;
            toast.Opacity = 0;
            Place(root,toast,1,1);
            pages = new[] { HistoryPanel(), ControlPage(), SettingsPage(choose) };
            scroll.SizeChanged += delegate { Layout(scroll.ActualWidth,scroll.ActualHeight); };
            chart.SizeChanged += delegate { nextLoad = DateTime.MinValue; };
            clock.Tick += delegate { Tick(); };
            IsVisibleChanged += delegate { Activity(); };
            StateChanged += delegate { Activity(); };
            Closed += delegate { closed = true; Activity(); };
            PreviewKeyDown += Keys;
            if (worker != null) worker.Ready += store => { history = store; Tick(true); };
            Layout(Width-274,Height-56);
            Navigate(0);
        }

        private void Activity()
        {
            Spin();
            Pulse();
            if (VisibleNow)
            {
                clock.Start();
                Tick(true);
                if (page == 2) RefreshDiagnostics();
                return;
            }
            clock.Stop();
            DropView();
            body.BeginAnimation(OpacityProperty,null);
            slide.BeginAnimation(TranslateTransform.YProperty,null);
            toast.BeginAnimation(OpacityProperty,null);
            toast.Opacity = 0;
            gameCard.BeginAnimation(OpacityProperty,null);
            cpuRail.Stop();
            gpuBar.Stop();
        }

        private void BindToggle(CheckBox box, Action onChange)
        {
            RoutedEventHandler handler = delegate { if (!syncing) onChange(); };
            box.Checked += handler;
            box.Unchecked += handler;
        }

        private void BuildBar(Action compact, Action minimize)
        {
            bar.Margin = new Thickness(12,0,10,0);
            bar.Background = Brushes.Transparent;
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tabs.Children.Add(Btn("历史走势",() => Navigate(0)));
            var tune = Btn("",() => Navigate(1));
            var label = Row();
            label.Children.Add(new TextBlock { Text = "调校当前档" });
            navDot.Margin = new Thickness(6,0,0,0);
            label.Children.Add(navDot);
            tune.Content = label;
            AutomationProperties.SetName(tune,"调校当前档");
            tabs.Children.Add(tune);
            var rail = Rail(tabs,12);
            rail.HorizontalAlignment = HorizontalAlignment.Left;
            bar.Children.Add(rail);
            var commands = Row();
            gear = Btn("⚙",() => Navigate(page == 2 ? prior : 2));
            gear.FontFamily = new FontFamily("Segoe UI Symbol");
            gear.FontSize = 18;
            var hide = Btn("—",minimize);
            var close = Btn("×",Close);
            close.FontSize = 18;
            hide.Background = close.Background = Brushes.Transparent;
            gear.ToolTip = "设置";
            hide.ToolTip = "最小化到托盘";
            close.ToolTip = "关闭";
            foreach (var b in new[] { gear,UiTheme.Arrows(false,compact),hide,close })
            {
                b.Height = b.Width = 32;
                b.Padding = new Thickness(0);
                b.Margin = new Thickness(4,0,0,0);
                if (b.Content is string) AutomationProperties.SetName(b,(string)b.ToolTip);
                commands.Children.Add(b);
            }
            Place(bar,commands,0,1);
            bar.MouseLeftButtonDown += DragTitle;
            Place(root,new Border { Child = bar, BorderBrush = Rim, BorderThickness = new Thickness(0,0,0,1) },0,1);
        }
        private void DragTitle(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else DragMove();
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
            narrow = width < 682;
            foreach (Button button in tabs.Children)
            {
                button.Padding = new Thickness(width < 420 ? 5 : 13,2,width < 420 ? 5 : 13,2);
                button.FontSize = width < 420 ? 12 : 13;
            }
            ControlLayout(height);
            SettingsLayout(width);
            pages[0].Height = Math.Max(524,height-28);
            historyTitle.Visibility = width < 570 ? Visibility.Collapsed : Visibility.Visible;
            foreach (Button b in windows.Children)
                b.Padding = new Thickness(width < 500 ? 4 : 10,2,width < 500 ? 4 : 10,2);
        }

        private void Navigate(int index)
        {
            if (index != 2) prior = index;
            page = index;
            Highlight(tabs,page);
            gear.Background = page == 2 ? UiTheme.Active : Surface;
            gear.Foreground = page == 2 ? Green : Dim;
            body.Content = pages[page];
            scroll.ScrollToTop();
            Pulse();
            if (VisibleNow)
            {
                body.BeginAnimation(OpacityProperty,UiTheme.Ease(.45,1,160));
                slide.BeginAnimation(TranslateTransform.YProperty,UiTheme.Ease(6,0,160));
                if (page == 2) RefreshDiagnostics();
            }
            Tick(true);
        }

        private void Toast(string message)
        {
            if (!VisibleNow) return;
            toastText.Text = message;
            var fade = UiTheme.Ease(1,0,450);
            fade.BeginTime = TimeSpan.FromSeconds(1.4);
            toast.BeginAnimation(OpacityProperty,null);
            toast.Opacity = 1;
            fade.FillBehavior = FillBehavior.HoldEnd;
            toast.BeginAnimation(OpacityProperty,fade);
        }

        private void ShowNotice(string text)
        {
            notice.Text = text ?? "";
            notice.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Tick(bool force = false)
        {
            if (!VisibleNow) return;
            if (page == 1) CheckConflicts(force);
            if (history != null && !clearing && page == 0) LoadChart(force);
        }
    }
}
