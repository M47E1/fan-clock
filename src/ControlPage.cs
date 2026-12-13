using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shapes;

namespace FanClock
{
    internal sealed partial class MainWindow
    {
        private readonly Profiles profiles;
        private readonly StackPanel switches = Row(), editors = Row(), fans = Row();
        private readonly Grid tuning = new Grid();
        private readonly TextBlock deviceName = Text("",12,Dim);
        private readonly Ellipse[] markers = new Ellipse[4];
        private readonly TextBlock status = Text("",12,Green,true), conflicts = Text("",12,Gold), hint = Text("",12,Dim);
        private readonly CheckBox enabled = Check("启用硬件控制"), customFans = Check("自定义风扇曲线"),
            customPower = Check("自定义功耗");
        private readonly StackPanel control = new StackPanel { Margin = new Thickness(14,6,14,14) };
        private readonly FanCurveCanvas curve = new FanCurveCanvas();
        private readonly TextBox temp = NumberBox("温度","°C"), duty = NumberBox("占空比","%"),
            pl1 = NumberBox("CPU PL1","W"), pl2 = NumberBox("CPU PL2","W"), boost = NumberBox("GPU Boost","W");
        private Button commit, smooth, erase, straight, undo, pointLock;
        private bool gpu, syncing;
        private DateTime nextConflictCheck;
        private string outcome;
        private CurveEdit Edit { get { return gpu ? profiles.Draft.Gpu : profiles.Draft.Cpu; } }
        internal bool ProfilesEnabled { get { return profiles.Enabled; } }
        internal bool Applying { get; private set; }
        internal event Action<string> ApplyWarning;

        private void CheckConflicts(bool force)
        {
            if (worker == null || !IsVisible || (!force && DateTime.UtcNow < nextConflictCheck)) return;
            string text = AsusControl.Conflicts();
            conflicts.Text = text;
            conflicts.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            nextConflictCheck = DateTime.UtcNow.AddSeconds(5);
        }

        private static int Parse(TextBox box)
        {
            int n;
            return int.TryParse(box.Text, out n) ? n : -1;
        }

        private FrameworkElement ProfileStrip()
        {
            for (int i = 0; i < 4; i++)
            {
                int index = i;
                var b = Btn(Profiles.Names[i], () => SwitchProfile(index));
                var label = Row();
                label.Children.Add(new TextBlock { Text = Profiles.Names[i] });
                markers[i] = Dot(Gold);
                markers[i].Margin = new Thickness(6,0,0,0);
                label.Children.Add(markers[i]);
                b.Content = label;
                System.Windows.Automation.AutomationProperties.SetName(b,Profiles.Names[i]);
                ToolTipService.SetShowOnDisabled(b,true);
                switches.Children.Add(b);
            }
            deviceName.Text = profiles.Caps.Product.Split('_')[0];
            deviceName.TextTrimming = TextTrimming.CharacterEllipsis;
            deviceName.TextWrapping = TextWrapping.NoWrap;
            deviceName.Margin = new Thickness(0,0,20,0);
            deviceName.HorizontalAlignment = HorizontalAlignment.Right;
            var strip = new DockPanel { Margin = new Thickness(0,10,4,0) };
            strip.Children.Add(Rail(switches,19));
            var state = Pill(status,UiTheme.Active);
            DockPanel.SetDock(state,Dock.Right);
            strip.Children.Add(state);
            deviceName.TextAlignment = TextAlignment.Right;
            strip.Children.Add(deviceName);
            return strip;
        }

        private void RefreshProfiles()
        {
            int active = profiles.RunningProfileIndex;
            switches.IsEnabled = profiles.Enabled && !Applying;
            control.IsEnabled = !Applying;
            ShowActive(active);
            bool was = syncing;
            syncing = true;
            enabled.IsChecked = settings.ControlEnabled && profiles.Caps.Supported;
            syncing = was;
            status.Text = !profiles.Enabled ? "只读监测" : Applying ? "正在应用…" :
                (active < 0 ? outcome ?? "尚未应用档位" : "当前: " + Profiles.Names[active] + " · " + outcome);
            status.Foreground = profiles.Enabled && active < 0 ? Gold : Green;
            commit.Content = active == profiles.EditingIndex ? "应用到当前档" : "保存";
            commit.IsEnabled = active != profiles.EditingIndex || profiles.Enabled;
        }

        private void ShowActive(int active)
        {
            Highlight(switches,active,true);
            for (int i = 0; i < 4; i++)
            {
                bool startup = profiles.StartupDefaultIndex == i;
                markers[i].Visibility = startup ? Visibility.Visible : Visibility.Collapsed;
                markers[i].Fill = i == active ? UiTheme.Forest : Gold;
                ((Button)switches.Children[i]).ToolTip = (startup ? "开机默认档 · " : "") +
                    (profiles.Enabled ? "切换到已保存的档位" : profiles.Caps.Supported ? "请先在风扇与功耗页启用硬件控制" : "只读监测");
            }
        }

        internal void SwitchProfile(int index) { Apply(index, false); }

        private async void Apply(int index, bool saveDraft)
        {
            if (Applying || closed || !profiles.Enabled) return;
            Applying = true;
            RefreshProfiles();
            try
            {
                outcome = await profiles.Apply(index, saveDraft);
                if (profiles.RunningProfileIndex < 0)
                {
                    if (!IsVisible && ApplyWarning != null) ApplyWarning(outcome);
                }
                else if (saveDraft) { save(); SelectFan(gpu); }
            }
            catch (Exception e) { outcome = "应用失败：" + e.GetBaseException().Message; }
            finally { Applying = false; RefreshProfiles(); UpdateInputs(); }
        }

        private void Commit()
        {
            if (!profiles.Draft.Config.Valid(profiles.Caps.MaxWatts))
            {
                ShowNotice("请检查曲线或功耗：5 ≤ PL1 ≤ PL2 ≤ " + profiles.Caps.MaxWatts + "，Boost 为 0 或 5–25 W。");
                return;
            }
            ShowNotice(null);
            if (profiles.EditingIndex == profiles.RunningProfileIndex) Apply(profiles.EditingIndex, true);
            else
            {
                var previous = profiles.Saved.Copy();
                profiles.SaveInactive();
                if (!save())
                {
                    settings.Profiles[profiles.EditingIndex] = previous;
                    SelectFan(gpu);
                    ShowNotice(Profiles.Names[profiles.EditingIndex] + " 写入磁盘失败，已保留草稿且未更新已保存配置。");
                }
                else
                {
                    SelectFan(gpu);
                    ShowNotice(Profiles.Names[profiles.EditingIndex] + " 已保存 · 未应用到设备");
                }
            }
        }

        private FrameworkElement ControlPage()
        {
            var caps = profiles.Caps;
            var header = Row();
            header.Children.Add(Text("正在编辑     ",14,Ink,true));
            for (int i = 0; i < 4; i++)
            {
                int index = i;
                editors.Children.Add(Btn(Profiles.Names[i], () => EditProfile(index)));
            }
            header.Children.Add(Rail(editors,12));
            enabled.IsEnabled = caps.Supported;
            BindToggle(enabled, delegate {
                settings.ControlEnabled = enabled.IsChecked == true && caps.Supported;
                if (!save())
                {
                    ShowNotice(settings.ControlEnabled
                        ? "硬件控制授权未能写入磁盘，重启后可能失效，请重试。"
                        : "撤销硬件控制未能写入磁盘，下次登录仍可能自动生效，请检查权限后重试。");
                }
                else ShowNotice(null);
            });
            var intro = Pair(header,enabled);
            intro.Margin = new Thickness(6,4,6,8);
            control.Children.Add(intro);
            control.Children.Add(conflicts);
            conflicts.Visibility = Visibility.Collapsed;
            tuning.ColumnDefinitions.Add(new ColumnDefinition());
            tuning.ColumnDefinitions.Add(new ColumnDefinition());
            tuning.RowDefinitions.Add(new RowDefinition());
            tuning.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            control.Children.Add(tuning);

            var graph = new StackPanel();
            BindToggle(customFans, delegate { profiles.Draft.Config.UseCustomFans = customFans.IsChecked == true; UpdateInputs(); });
            fans.Children.Add(Btn("CPU 风扇", () => SelectFan(false)));
            fans.Children.Add(Btn("GPU 风扇", () => SelectFan(true)));
            var rail = Rail(fans,14);
            rail.HorizontalAlignment = HorizontalAlignment.Left;
            graph.Children.Add(Pair(rail,customFans));
            var legend = Pair(Text("虚线  已保存     /     实线  草稿",12,Dim), Text("Ctrl 多选    Shift 连选",12,Dim));
            legend.Margin = new Thickness(0,9,0,9);
            graph.Children.Add(legend);
            curve.Changed += PointInputs;
            graph.Children.Add(curve);
            var edit = Row();
            edit.Children.Add(Text("温度  ",12,Dim));
            edit.Children.Add(temp);
            edit.Children.Add(Text("     占空比  ",12,Dim));
            edit.Children.Add(duty);
            foreach (var box in new[] { temp, duty })
            {
                box.LostKeyboardFocus += delegate { MovePoint(); };
                box.KeyDown += (s,e) => { if (e.Key == Key.Enter) { MovePoint(); curve.Focus(); e.Handled = true; } };
            }
            edit.Children.Add(pointLock = Btn("锁定", () => { Edit.ToggleLock(curve.Index); curve.Refresh(); }));
            pointLock.Margin = new Thickness(10,0,0,0);
            var tools = Row();
            tools.Children.Add(smooth = Btn("一键平滑", () => { Edit.SmoothSelected(curve.Selected); curve.Refresh(); }));
            tools.Children.Add(erase = Btn("一键擦除", () => {
                var p = ProfileConfig.Preset(profiles.EditingIndex, caps.Tuned);
                Edit.EraseCurve(gpu ? p.Gpu : p.Cpu);
                curve.Refresh();
            }));
            tools.Children.Add(straight = Btn("首尾直线", () => { Edit.EraseCurve(null); curve.Refresh(); }));
            tools.Children.Add(undo = Btn("撤销", UndoCurve));
            foreach (Button b in tools.Children) b.Margin = new Thickness(0,0,8,0);
            edit.Margin = new Thickness(0,12,0,10);
            graph.Children.Add(edit);
            graph.Children.Add(tools);
            Place(tuning,Card(graph),0,0);

            var power = new DockPanel();
            var caption = Pair(Heading("分档功耗","M11.5,1 L3,11 H9 L8,19 L17,8 H11 Z",Green),customPower);
            DockPanel.SetDock(caption,Dock.Top);
            power.Children.Add(caption);
            DockPanel.SetDock(hint,Dock.Bottom);
            power.Children.Add(hint);
            var levels = new UniformGrid { Columns = 1, Margin = new Thickness(0,9,0,9) };
            power.Children.Add(levels);
            BindToggle(customPower, delegate { profiles.Draft.Config.UseCustomPower = customPower.IsChecked == true; UpdateInputs(); });
            foreach (var box in new[] { pl1, pl2, boost })
            {
                string name = System.Windows.Automation.AutomationProperties.GetName(box);
                var row = Pair(Text(name,13,Ink,true),box);
                var level = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,10,0,10) };
                row.Margin = new Thickness(0,0,0,6);
                level.Children.Add(row);
                level.Children.Add(ScaleFor(box, box == boost ? 0 : 5, box == boost ? 25 : caps.MaxWatts, box == boost ? Blue : Green));
                levels.Children.Add(level);
            }
            pl1.TextChanged += delegate { if (!syncing) profiles.Draft.Config.Pl1 = Parse(pl1); };
            pl2.TextChanged += delegate { if (!syncing) profiles.Draft.Config.Pl2 = Parse(pl2); };
            boost.TextChanged += delegate { if (!syncing) profiles.Draft.Config.GpuBoostW = Parse(boost); };
            Place(tuning,Card(power),0,1);

            var actions = Row();
            actions.Children.Add(Btn("放弃修改", () => { profiles.Discard(); EditProfile(profiles.EditingIndex); }));
            actions.Children.Add(commit = Btn("保存", Commit, true));
            commit.Margin = new Thickness(9,0,0,0);
            commit.MinWidth = 88;
            var note = Text(caps.Supported ? "切档使用已保存的设置，保留草稿。关闭控制不会撤销已应用的设置。" :
                "未检测到支持的 ASUS 模式接口，仅监测，不会写入设备。",12,Dim);
            var footer = Pair(note,actions);
            footer.Margin = new Thickness(6,7,6,0);
            control.Children.Add(footer);
            EditProfile(2);
            return control;
        }

        private void ControlLayout(double height)
        {
            deviceName.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            tuning.ColumnDefinitions[1].Width = new GridLength(narrow ? 0 : 290);
            Grid.SetRow(tuning.Children[1],narrow ? 1 : 0);
            Grid.SetColumn(tuning.Children[1],narrow ? 0 : 1);
            curve.Height = narrow ? 240 : Math.Max(206, height - 312);
        }

        private void EditProfile(int index)
        {
            ShowNotice(null);
            profiles.EditingIndex = index;
            Highlight(editors, index);
            var p = profiles.Draft.Config;
            syncing = true;
            customFans.IsChecked = p.UseCustomFans;
            customPower.IsChecked = p.UseCustomPower;
            pl1.Text = p.Pl1.ToString();
            pl2.Text = p.Pl2.ToString();
            boost.Text = p.GpuBoostW.ToString();
            syncing = false;
            SelectFan(gpu);
            RefreshProfiles();
        }
        private void SelectFan(bool isGpu)
        {
            gpu = isGpu;
            Highlight(fans, gpu ? 1 : 0);
            curve.Bind(Edit, gpu ? profiles.Saved.Gpu : profiles.Saved.Cpu, gpu);
            UpdateInputs();
        }

        private void UpdateInputs()
        {
            var c = profiles.Caps;
            // Let a user turn off an existing custom setting after an endpoint disappears.
            customFans.IsEnabled = c.Supported && (c.Fans || customFans.IsChecked == true);
            customPower.IsEnabled = c.Supported && (c.Pl1 || c.Pl2 || c.Boost);
            bool power = customPower.IsEnabled && customPower.IsChecked == true;
            pl1.IsEnabled = power && c.Pl1;
            pl2.IsEnabled = power && c.Pl2;
            boost.IsEnabled = power && c.Boost;
            hint.Text = (power ? "" : "功耗跟随原厂   ·   ") + "PL1 ≤ PL2 · 5–" + c.MaxWatts + " W\nBoost 设为 0 跟随设备，或 5–25 W" +
                (c.Fans ? "" : "   · 不支持风扇曲线") + (c.Pl1 ? "" : "   · 不支持 PL1") +
                (c.Pl2 ? "" : "   · 不支持 PL2") + (c.Boost ? "" : "   · 不支持 Boost");
            curve.IsEnabled = c.Fans && customFans.IsEnabled && customFans.IsChecked == true;
            curve.ToolTip = curve.IsEnabled ? "拖动或用方向键微调，方块为锁定点" : "风扇跟随原厂。灰色曲线是编辑模板，不是固件回读。";
            ToolTipService.SetShowOnDisabled(curve, true);
            curve.Opacity = curve.IsEnabled ? 1 : .55;
            PointInputs();
        }

        private void PointInputs()
        {
            int i = curve.Index;
            temp.Text = Edit.Points[i].ToString();
            duty.Text = Edit.Points[i+8].ToString();
            pointLock.Content = Edit.Locked(i) ? "解锁" : "锁定";
            temp.IsEnabled = duty.IsEnabled = curve.IsEnabled && !Edit.Locked(i);
            pointLock.IsEnabled = erase.IsEnabled = straight.IsEnabled = curve.IsEnabled;
            smooth.IsEnabled = curve.IsEnabled && (curve.Selected & (curve.Selected-1)) != 0;
            undo.IsEnabled = curve.IsEnabled && Edit.CanUndo;
        }
        private void MovePoint()
        {
            int x = Parse(temp), y = Parse(duty);
            if (x >= 20 && x <= 100 && y >= 0 && y <= 100) Edit.Move(curve.Index,x,y,true);
            curve.Refresh();
        }
        private void UndoCurve()
        {
            if (curve.IsEnabled && !Applying) { Edit.Undo(); curve.Refresh(); }
        }
    }
}
