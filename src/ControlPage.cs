using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FanClock
{
    internal sealed partial class MainWindow
    {
        private readonly Profiles profiles;
        private readonly StackPanel fans = Row();
        private readonly Grid tuning = new Grid();
        private readonly PowerRail previewRail = new PowerRail(true);
        private readonly TextBlock badge = Text("",13,Green,true), advice = Text("",11,Dim),
            summary = Text("",12,Ink,true), status = Text("",12,Green,true), conflicts = Text("",12,Gold), hint = Text("",12,Dim);
        private readonly CheckBox enabled = Check("启用硬件控制"), customFans = Check("自定义风扇曲线"),
            customPower = Check("自定义功耗");
        private readonly StackPanel control = new StackPanel { Margin = new Thickness(10) };
        private readonly FanCurveCanvas curve = new FanCurveCanvas();
        private readonly TextBox temp = NumberBox("温度","°C"), duty = NumberBox("占空比","%"),
            pl1 = NumberBox("CPU PL1","W"), pl2 = NumberBox("CPU PL2","W"), boost = NumberBox("GPU Boost","W");
        private readonly Border glow = new Border { BorderThickness = new Thickness(2), BorderBrush = Green,
            CornerRadius = new CornerRadius(12), Margin = new Thickness(-3), IsHitTestVisible = false, Opacity = 0 };
        private static readonly Brush DirtyFill = new LinearGradientBrush(UiTheme.Paint("#263B2A").Color,UiTheme.Surface.Color,0);
        private static readonly Brush DirtyEdge = UiTheme.Paint("#789D60");
        private Border banner, clean;
        private Grid bannerGrid, actions, bannerActions;
        private Button commit, smooth, erase, straight, undo, pointLock;
        private bool gpu, syncing;
        private DateTime nextConflictCheck;
        private bool pulsing;
        private CurveEdit Edit { get { return gpu ? profiles.Draft.Gpu : profiles.Draft.Cpu; } }
        internal bool ProfilesEnabled { get { return profiles.Enabled; } }
        internal bool Applying { get; private set; }
        internal event Action<string> ApplyWarning;
        internal event Action ProfileChanged;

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

        private void RefreshProfiles()
        {
            switches.IsEnabled = !Applying;
            control.IsEnabled = !Applying;
            bool was = syncing;
            syncing = true;
            enabled.IsChecked = profiles.Enabled;
            syncing = was;
            mode.Foreground = profiles.RunningUnsaved ? Gold : Dim;
            mode.Text = Applying ? "正在应用…" : profiles.RunningUnsaved ?
                Profiles.Names[profiles.RunningProfileIndex] + " · 运行值未保存" : !profiles.Enabled ? "只读监测" :
                profiles.RunningProfileIndex < 0 ? "选择档位以应用" :
                Profiles.Names[profiles.RunningProfileIndex] + (profiles.Partial ? " · 部分生效" : " · 已生效");
            ReadCards();
            RefreshDraft();
        }

        private void RefreshDraft(bool demo = false)
        {
            ShowActive();
            int i = profiles.EditingIndex;
            bool running = demo || profiles.RunningProfileIndex == i;
            bool unsaved = running && profiles.RunningUnsaved;
            bool dirty = profiles.Dirty(i);
            string name = Profiles.Names[i];
            badge.Text = name;
            status.Foreground = unsaved ? Gold : Green;
            status.Text = "●  " + name + "  ·  " + (Applying ? "应用中" : unsaved ? "运行值未保存" : !profiles.Enabled ? "只读" :
                running ? (profiles.Partial ? "部分生效" : "已生效") : "未应用");
            advice.Text = !profiles.Enabled ? "仅查看或保存到本机，不写设备" : !running ? "点击左侧档位应用已保存值" :
                dirty ? "修改暂存于本档，切档不会丢失" : "拖动曲线点或滑块调校";
            clean.Visibility = dirty ? Visibility.Collapsed : Visibility.Visible;
            actions.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
            commit.Content = profiles.CanRetrySave ? "重试保存运行值" : running ? "✓  立即应用到 " + name : "保存到本机";
            commit.IsEnabled = profiles.CanRetrySave || !running || profiles.Enabled;
            if (unsaved) advice.Text = profiles.CanRetrySave ? "设备已接受，重试只写入本机" :
                "设备仍按未保存值运行，撤销仅影响草稿";
            else if (running && !profiles.Enabled && dirty) advice.Text = "重新启用控制后才能应用当前档";
            banner.Background = dirty ? DirtyFill : Surface;
            banner.BorderBrush = dirty ? DirtyEdge : Rim;
            Pulse();
        }

        private void Pulse()
        {
            bool run = VisibleNow && page == 1 && !Applying && commit.IsEnabled && actions.Visibility == Visibility.Visible;
            if (run == pulsing) return;
            pulsing = run;
            if (!run) { glow.BeginAnimation(OpacityProperty,null); return; }
            var fade = new DoubleAnimation(.15,.65,TimeSpan.FromMilliseconds(950)) {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
            };
            Timeline.SetDesiredFrameRate(fade,20);
            glow.BeginAnimation(OpacityProperty,fade);
        }

        internal void SwitchProfile(int index)
        {
            if (Applying || closed || index < 0 || index > 3) return;
            EditProfile(index);
            if (profiles.Enabled) Apply(index,false);
            else
            {
                Toast(Profiles.Names[index] + "  ·  只读查看");
                if (ProfileChanged != null) ProfileChanged();
            }
        }

        private async void Apply(int index, bool saveDraft)
        {
            bool retry = saveDraft && profiles.CanRetrySave;
            if (Applying || closed || (!profiles.Enabled && !retry)) return;
            Applying = true;
            RefreshProfiles();
            if (ProfileChanged != null) ProfileChanged();
            try
            {
                string outcome;
                if (retry)
                {
                    profiles.PersistRunning(save);
                    outcome = "运行值已保存";
                }
                else outcome = await profiles.Apply(index,saveDraft,save);
                if (profiles.RunningProfileIndex != index)
                {
                    ShowNotice(outcome);
                    if (!VisibleNow && ApplyWarning != null) ApplyWarning(outcome);
                    return;
                }
                if (profiles.RunningUnsaved)
                {
                    ShowNotice("设备已接受修改，但写入磁盘失败。可重试保存；撤销草稿不会回退设备。");
                }
                else
                {
                    if (profiles.Partial) ShowNotice("部分生效 · 不支持项已跳过");
                    Toast(Profiles.Names[index] + "  ·  " + outcome);
                }
                SelectFan(gpu);
            }
            catch (Exception e)
            {
                string message = (saveDraft && profiles.RunningUnsaved ? "运行值未保存：" : "应用失败：") + e.GetBaseException().Message;
                ShowNotice(message);
                if (!VisibleNow && ApplyWarning != null) ApplyWarning(message);
            }
            finally
            {
                Applying = false;
                RefreshProfiles();
                UpdateInputs();
                if (ProfileChanged != null) ProfileChanged();
            }
        }

        private void Commit()
        {
            if (Applying || closed) return;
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
                    Toast(Profiles.Names[profiles.EditingIndex] + " 已保存 · 未应用到设备");
                }
                RefreshProfiles();
            }
        }

        private FrameworkElement ControlPage()
        {
            var caps = profiles.Caps;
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
                RefreshProfiles();
            });
            enabled.ToolTip = "开启不立即写入。关闭控制不会撤销已应用的设置。";
            var intro = new StackPanel();
            var top = Row();
            top.Children.Add(Pill(badge,UiTheme.Active));
            enabled.Margin = new Thickness(13,0,0,0);
            top.Children.Add(enabled);
            intro.Children.Add(top);
            advice.Margin = new Thickness(2,5,0,0);
            intro.Children.Add(advice);
            bannerGrid = new Grid();
            bannerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bannerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bannerGrid.ColumnDefinitions.Add(new ColumnDefinition());
            bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bannerGrid.Children.Add(intro);
            clean = Pill(status,UiTheme.Active);
            actions = new Grid();
            var buttons = Row();
            buttons.Children.Add(Btn("撤销修改",() => { profiles.Discard(); EditProfile(profiles.EditingIndex); }));
            var primary = new Grid { Margin = new Thickness(10,4,4,4) };
            primary.Children.Add(glow);
            primary.Children.Add(commit = Btn("保存",Commit,true));
            commit.Height = 36;
            commit.FontSize = 13;
            commit.FontWeight = FontWeights.Bold;
            buttons.Children.Add(primary);
            actions.Children.Add(buttons);
            bannerActions = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            bannerActions.Children.Add(actions);
            bannerActions.Children.Add(clean);
            Place(bannerGrid,bannerActions,0,1);
            banner = Card(bannerGrid);
            banner.Padding = new Thickness(14,10,14,10);
            control.Children.Add(banner);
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
            var rail = Rail(fans,9);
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
            graph.Children.Add(Fit(edit));
            graph.Children.Add(Fit(tools));
            Place(tuning,Card(graph),0,0);

            var power = new DockPanel();
            var caption = Pair(Heading("分档功耗","M11.5,1 L3,11 H9 L8,19 L17,8 H11 Z",Green),customPower);
            DockPanel.SetDock(caption,Dock.Top);
            power.Children.Add(caption);
            var zone = new StackPanel();
            zone.Children.Add(Pair(Text("功率区间",11,Dim),summary));
            previewRail.Margin = new Thickness(0,10,0,7);
            zone.Children.Add(previewRail);
            var legendRow = Pair(Text("●  持续区",11,Green),Text("●  爆发区",11,Gold));
            zone.Children.Add(legendRow);
            var inset = Pill(zone,UiTheme.Base);
            inset.Padding = new Thickness(12,10,12,10);
            inset.Margin = new Thickness(0,14,0,0);
            DockPanel.SetDock(inset,Dock.Top);
            power.Children.Add(inset);
            DockPanel.SetDock(hint,Dock.Bottom);
            power.Children.Add(hint);
            var levels = new UniformGrid { Columns = 1, Margin = new Thickness(0,9,0,9) };
            power.Children.Add(levels);
            BindToggle(customPower, delegate { profiles.Draft.Config.UseCustomPower = customPower.IsChecked == true; UpdateInputs(); });
            foreach (var box in new[] { pl1, pl2, boost })
            {
                string name = box == pl1 ? "持续上限  (PL1)" : box == pl2 ? "短时爆发  (PL2)" : "显卡动态加速  (Boost)";
                var row = Pair(Text(name,13,Ink,true),box);
                var level = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,10,0,10) };
                row.Margin = new Thickness(0,0,0,6);
                level.Children.Add(row);
                level.Children.Add(ScaleFor(box, box == boost ? 0 : 5, box == boost ? 25 : caps.MaxWatts, box == boost ? Blue : box == pl2 ? Gold : Green));
                levels.Children.Add(level);
            }
            foreach (var box in new[] { pl1,pl2,boost })
            {
                box.TextChanged += delegate { PowerChanged(box,false); };
                box.LostKeyboardFocus += delegate { PowerChanged(box,true); };
                box.KeyDown += (s,e) => { if (e.Key == Key.Enter) { PowerChanged(box,true); e.Handled = true; } };
            }
            Place(tuning,Card(power),0,1);
            EditProfile(profiles.EditingIndex);
            return control;
        }

        private void PowerChanged(TextBox box, bool finish)
        {
            if (syncing) return;
            var p = profiles.Draft.Config;
            int n = Parse(box);
            if (box == pl1) p.Pl1 = n;
            else if (box == pl2) p.Pl2 = n;
            else p.GpuBoostW = n;
            // A partial typed value (e.g. the first 5 of 55) must not move the other limit.
            // Sliders and automation update immediately; typing commits on Enter or blur.
            if ((finish || !box.IsKeyboardFocused) && box != boost && n >= 5 && n <= profiles.Caps.MaxWatts && p.Pl1 > p.Pl2)
            {
                syncing = true;
                if (box == pl1) pl2.Text = (p.Pl2 = n).ToString();
                else pl1.Text = (p.Pl1 = n).ToString();
                syncing = false;
            }
            PreviewPower();
            RefreshDraft();
        }

        private void PreviewPower()
        {
            var p = profiles.Draft.Config;
            bool valid = p.Pl1 >= 5 && p.Pl1 <= p.Pl2 && p.Pl2 <= profiles.Caps.MaxWatts;
            summary.Text = valid ? "持续 " + p.Pl1 + "W  ·  爆发 " + p.Pl2 + "W" : "请检查功耗范围";
            previewRail.Visibility = valid ? Visibility.Visible : Visibility.Hidden;
            if (valid) previewRail.Show(p,0,profiles.Caps.MaxWatts,false);
            previewRail.Opacity = p.UseCustomPower ? 1 : .5;
        }

        private void ControlLayout(double height)
        {
            control.Margin = narrow ? new Thickness(3,10,3,10) : new Thickness(10);
            foreach (Border panel in tuning.Children) panel.Padding = new Thickness(narrow ? 10 : 15);
            Grid.SetRow(bannerActions,narrow ? 1 : 0);
            Grid.SetColumn(bannerActions,narrow ? 0 : 1);
            bannerActions.Margin = new Thickness(0,narrow ? 10 : 0,0,0);
            tuning.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(.77,GridUnitType.Star);
            Grid.SetRow(tuning.Children[1],narrow ? 1 : 0);
            Grid.SetColumn(tuning.Children[1],narrow ? 0 : 1);
            curve.Height = narrow ? 238 : Math.Max(218,height-292);
        }

        private void EditProfile(int index)
        {
            ShowNotice(null);
            profiles.EditingIndex = index;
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
            PreviewPower();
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
            RefreshDraft();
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
