using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace FanClock
{
    internal sealed partial class MainWindow
    {
        private readonly UniformGrid switches = new UniformGrid { Columns = 2 };
        private readonly TextBlock mode = Text("",11,Dim), cpuMeta = Text("",11,UiTheme.Moss,true),
            gpuState = Text("",11,Blue,true), sleep = Text("",12,Dim), walls = Text("",10.5,UiTheme.Moss,true),
            game = Text("",12,Gold,true), rate = Text("",25,Ink,true), low = Text("",13,Gold,true),
            fpsLabel = Text("",11,Dim,true), supply = Text("",11.5,Ink,true), drain = Text("",11.5,Gold,true);
        private readonly TextBlock[] wallLabels = new TextBlock[4], hero = new TextBlock[2], units = new TextBlock[2],
            upper = new TextBlock[2], lower = new TextBlock[2];
        private readonly Ellipse[] markers = new Ellipse[4];
        private readonly RotateTransform rotor = new RotateTransform(0,12,12);
        private double speed;
        private readonly PowerRail cpuRail = new PowerRail();
        private readonly LiveMeter gpuBar = new LiveMeter(Blue) { Height = 6 };
        private Border gameCard, fallback, gpuTag;
        private FrameworkElement gpuStats;
        private TextBlock powerIcon;

        private void Spin()
        {
            double rpm = VisibleNow ? sample.CpuFanRpm.Value ?? 0 : 0;
            if (rpm == speed) return;
            speed = rpm;
            double angle = rotor.Angle % 360;
            rotor.BeginAnimation(RotateTransform.AngleProperty,null);
            rotor.Angle = angle;
            if (rpm <= 0) return;
            var turn = new DoubleAnimation(angle,angle+360,TimeSpan.FromSeconds(10500/rpm)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(turn,30);
            rotor.BeginAnimation(RotateTransform.AngleProperty,turn);
        }

        private static Border Tile(UIElement body)
        {
            var tile = Card(body);
            tile.Padding = new Thickness(14,12,14,12);
            tile.Margin = new Thickness(0,12,0,0);
            return tile;
        }
        private static Viewbox Fit(UIElement child)
        {
            return new Viewbox { Child = child, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left };
        }
        private FrameworkElement Cockpit(Action<Button> choose)
        {
            var content = new StackPanel();
            var brand = Row();
            var fan = UiTheme.Fan(false);
            fan.Child.RenderTransform = rotor;
            brand.Children.Add(fan);
            var title = new StackPanel();
            title.Children.Add(Text("风扇时钟",16,Ink,true));
            string model = profiles.Caps.Product.Split('_')[0];
            var device = Text(model.Length == 0 ? "FanClock" : model,11,Dim);
            device.ToolTip = profiles.Caps.Product;
            title.Children.Add(device);
            brand.Children.Add(Fit(title));
            var header = Pair(Fit(brand),Text("v2.0",11,Dim,true));
            header.Background = Brushes.Transparent;
            header.MouseLeftButtonDown += DragTitle;
            content.Children.Add(header);
            var section = Pair(Text("性能模式",11,Dim),mode);
            section.Margin = new Thickness(2,13,2,3);
            content.Children.Add(section);

            switches.Margin = new Thickness(-4,0,-4,-4);
            for (int i = 0; i < 4; i++)
            {
                int index = i;
                var b = Btn("",() => SwitchProfile(index));
                b.Margin = new Thickness(4);
                b.Padding = new Thickness(0);
                b.Height = 55;
                var name = new TextBlock { Text = Profiles.Names[i], FontSize = 13 };
                markers[i] = Dot(Gold);
                markers[i].Margin = new Thickness(0);
                var panel = new StackPanel { Width = 94 };
                panel.Children.Add(Pair(name,markers[i]));
                wallLabels[i] = new TextBlock { Opacity = .78, FontSize = 11, Margin = new Thickness(0,1,0,0) };
                panel.Children.Add(wallLabels[i]);
                b.Content = panel;
                AutomationProperties.SetName(b,Profiles.Names[i]);
                switches.Children.Add(b);
            }
            content.Children.Add(switches);

            for (int i = 0; i < 2; i++)
            {
                bool cpu = i == 0;
                var ink = cpu ? UiTheme.Forest : Ink;
                var muted = cpu ? UiTheme.Moss : Dim;
                var panel = new StackPanel();
                var chip = Row();
                chip.Children.Add(Dot(cpu ? ink : Blue));
                chip.Children.Add(Text(cpu ? "CPU  处理器" : "GPU  独显",12,ink,true));
                panel.Children.Add(Pair(chip,cpu ? (UIElement)cpuMeta : (gpuTag = Pill(gpuState,UiTheme.Active))));
                var main = Row();
                main.Children.Add(hero[i] = Text("—",cpu ? 36 : 32,cpu ? ink : Blue,true));
                hero[i].FontWeight = FontWeights.Bold;
                main.Children.Add(units[i] = Text("",15,cpu ? muted : Blue,true));
                units[i].Margin = new Thickness(4,12,0,0);
                var stats = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                stats.Children.Add(upper[i] = Text("",13,ink,true));
                stats.Children.Add(lower[i] = Text("",12,muted,true));
                upper[i].TextAlignment = lower[i].TextAlignment = TextAlignment.Right;
                var row = Pair(Fit(main),stats);
                row.Margin = new Thickness(0,4,0,6);
                panel.Children.Add(row);
                var card = Tile(panel);
                if (cpu)
                {
                    panel.Children.Add(cpuRail);
                    fallback = Pill(Pair(Text("需 PawnIO 读实时瓦数",10.5,muted),walls),UiTheme.Paint("#C3DABB"));
                    fallback.Padding = new Thickness(7,6,7,6);
                    panel.Children.Add(fallback);
                    card.BorderThickness = new Thickness(0);
                    card.Background = UiTheme.Sage;
                }
                else
                {
                    gpuStats = row;
                    panel.Children.Add(gpuBar);
                    sleep.Margin = new Thickness(0,7,0,0);
                    panel.Children.Add(sleep);
                }
                content.Children.Add(card);
            }

            var play = new StackPanel();
            var pick = Picker(choose);
            game.TextWrapping = TextWrapping.NoWrap;
            game.TextTrimming = TextTrimming.CharacterEllipsis;
            play.Children.Add(Pair(game,pick));
            var scores = Row();
            scores.Children.Add(rate);
            fpsLabel.Margin = new Thickness(5,7,0,0);
            scores.Children.Add(fpsLabel);
            play.Children.Add(Pair(scores,low));
            gameCard = Tile(play);
            gameCard.BorderBrush = UiTheme.Paint("#61543C");
            gameCard.Background = new LinearGradientBrush(UiTheme.Paint("#2A2920").Color,UiTheme.Surface.Color,20);
            gameCard.Padding = new Thickness(12,9,12,8);
            gameCard.Visibility = Visibility.Collapsed;
            content.Children.Add(gameCard);

            var left = Row();
            powerIcon = Text("",14,Green);
            powerIcon.FontFamily = new FontFamily("Segoe UI Symbol");
            left.Children.Add(powerIcon);
            left.Children.Add(supply);
            var footer = Tile(Pair(Fit(left),drain));
            footer.CornerRadius = new CornerRadius(11);
            footer.Padding = new Thickness(11,8,11,8);
            footer.Background = UiTheme.Well;
            var column = new DockPanel { Margin = new Thickness(14,14,14,14) };
            DockPanel.SetDock(footer,Dock.Bottom);
            column.Children.Add(footer);
            column.Children.Add(content);
            var viewer = new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            return new Border { Background = new LinearGradientBrush(UiTheme.Well.Color,UiTheme.Base.Color,90),
                BorderBrush = Rim, BorderThickness = new Thickness(0,0,1,0), Child = viewer };
        }

        private static Button Picker(Action<Button> choose)
        {
            Button button = null;
            button = Btn("锁定进程 ▾",() => choose(button));
            button.ClickMode = ClickMode.Press;
            button.Padding = new Thickness(7,2,7,2);
            button.FontSize = 11;
            button.MinHeight = 24;
            return button;
        }

        private void ShowActive()
        {
            int index = profiles.EditingIndex;
            bool any = false;
            for (int i = 0; i < 4; i++)
            {
                bool selected = i == index, startup = profiles.StartupDefaultIndex == i, dirty = profiles.Dirty(i);
                any |= dirty;
                var b = (Button)switches.Children[i];
                b.Foreground = selected ? UiTheme.Forest : Ink;
                b.Background = selected ? Green : Surface;
                b.BorderBrush = selected ? Green : Rim;
                markers[i].Fill = selected ? UiTheme.Forest : Gold;
                markers[i].Visibility = dirty ? Visibility.Visible : Visibility.Hidden;
                bool pending = profiles.RunningProfileIndex == i && profiles.RunningUnsaved;
                wallLabels[i].Text = (pending ? profiles.DisplayProfile : settings.Profiles[i]).Wall + (startup ? "   默认" : "");
                b.ToolTip = (startup ? "开机默认档 · " : "") + (profiles.Enabled ? "切换到已保存值，保留草稿" : "查看此档，不写设备");
                if (pending) b.ToolTip += "\n运行值未保存 · 本机保存值 " + settings.Profiles[i].Wall;
                AutomationProperties.SetItemStatus(b,(selected ? "已选中 " : "") + (dirty ? "有草稿 " : "") + (startup ? "启动默认" : ""));
            }
            navDot.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ReadCards()
        {
            var p = profiles.DisplayProfile;
            bool power = sample.CpuPowerW.Value.HasValue;
            hero[0].Text = power ? Readout.Value(sample.CpuPowerW.Value,"0.0","") : Readout.Value(sample.CpuTempC.Value,"0","");
            units[0].Text = power ? "W" : sample.CpuTempC.Value.HasValue ? "°C" : "";
            cpuMeta.Text = Readout.Cpu(sample,false);
            string rpm = Readout.Value(sample.CpuFanRpm.Value,"N0"," RPM");
            upper[0].Text = power ? Readout.Value(sample.CpuTempC.Value,"0"," °C") : rpm;
            lower[0].Text = power ? rpm : "功耗 —";
            cpuRail.Visibility = power ? Visibility.Visible : Visibility.Collapsed;
            fallback.Visibility = power ? Visibility.Collapsed : Visibility.Visible;
            walls.Text = (p.UseCustomPower ? "限功 " : "") + p.Wall;
            cpuRail.Show(p,sample.CpuPowerW.Value ?? 0,profiles.Caps.MaxWatts,VisibleNow && power);
            bool active = sample.GpuState == GpuState.Active, asleep = sample.GpuState == GpuState.SleepingD3;
            gpuState.Text = asleep ? "已休眠省电" : !active ? "未检测到 D0" :
                p.UseCustomPower && p.GpuBoostW > 0 && profiles.Caps.Boost ? "活跃 · Boost +" + p.GpuBoostW + "W" : "独显活跃";
            gpuState.Foreground = active ? Blue : Dim;
            gpuTag.Background = active ? UiTheme.Paint("#21373F") : Rim;
            gpuStats.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            sleep.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            lower[1].Text = Readout.Value(sample.GpuFanRpm.Value,"N0"," RPM");
            sleep.Text = lower[1].Text + (asleep ? "  ·  不唤醒独显" : "  ·  功耗 —");
            hero[1].Text = Readout.Value(sample.GpuPowerW.Value,"0.0","");
            units[1].Text = sample.GpuPowerW.Value.HasValue ? "W" : "";
            upper[1].Text = Readout.Value(sample.GpuTempC.Value,"0"," °C");
            gpuBar.Visibility = active && sample.GpuPowerW.Value.HasValue ? Visibility.Visible : Visibility.Collapsed;
            gpuBar.Set((sample.GpuPowerW.Value ?? 0)/45,2,VisibleNow && active);
            gpuBar.ToolTip = "功耗参考刻度 0–45 W";
            powerIcon.Text = sample.OnAc == true ? "⚡ " : sample.OnAc == false ? "🔋 " : "";
            supply.Text = Readout.Supply(sample);
            drain.Text = Readout.Drain(sample,false);
            drain.Foreground = sample.BatteryW < 0 ? Gold : Dim;
            Spin();
        }

        internal void Update(HardwareSnapshot latest, string target, FrameReadout f, bool active, string reason, string error)
        {
            sensorError = error;
            if (sample != latest)
            {
                sample = latest;
                ReadCards();
                hero[0].ToolTip = sample.CpuPowerW + "\n" + sample.CpuTempC + "\n" + sample.CpuFanRpm;
                hero[1].ToolTip = sample.GpuPowerW + "\n" + sample.GpuTempC + "\n" + sample.GpuFanRpm;
                if (page == 2) DeviceStatus();
            }
            if (active && gameCard.Visibility != Visibility.Visible)
            {
                gameCard.Visibility = Visibility.Visible;
                if (VisibleNow) gameCard.BeginAnimation(OpacityProperty,UiTheme.Ease(0,1,160));
            }
            if (!active) gameCard.Visibility = Visibility.Collapsed;
            game.Text = target;
            game.ToolTip = error ?? reason ?? target;
            fpsLabel.Text = f.Label;
            rate.Text = f.Fps.HasValue ? f.Fps.ToString() : "—";
            low.Text = "1% Low   " + (f.Low1Pct.HasValue ? f.Low1Pct.ToString() : "—");
            fpsLabel.ToolTip = f.Source == FpsSource.Submitted ? "FPS* 为提交帧率" : "PresentMon · 显示帧率";
        }
    }
}
