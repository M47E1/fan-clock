using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace FanClock
{
    internal sealed partial class MainWindow
    {
        private readonly CheckBox overlayBox = Check("覆盖游戏"), startupBox = Check("开机自启");
        private readonly UniformGrid corners = new UniformGrid { Rows = 1 }, trayModes = new UniformGrid { Rows = 1 }, closeModes = new UniformGrid { Rows = 1 };
        private readonly TextBox fontLabel = NumberBox("覆盖字号","px");
        private readonly TextBlock[] diagnostics = new TextBlock[8];
        private readonly UniformGrid defaults = new UniformGrid { Rows = 1 };
        private bool probing;

        private static void Setting(StackPanel panel, string title, FrameworkElement field)
        {
            var t = Text(title,12,Dim);
            t.Margin = new Thickness(0,16,0,6);
            panel.Children.Add(t);
            var options = field as UniformGrid;
            panel.Children.Add(options == null ? field : Rail(options,4));
        }

        private void Options(UniformGrid panel, string[] labels, Action<int> set)
        {
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                panel.Children.Add(Btn(labels[i], delegate { set(index); save(); }));
            }
        }
        internal void SyncSettings()
        {
            bool was = syncing;
            syncing = true;
            overlayBox.IsChecked = settings.OverlayEnabled;
            startupBox.IsChecked = settings.StartupEnabled;
            syncing = was;
            Highlight(defaults, profiles.StartupDefaultIndex);
            RefreshProfiles();
            Highlight(corners, (int)settings.OverlayCorner);
            Highlight(trayModes, (int)settings.TrayMode);
            Highlight(closeModes, settings.CloseToTray ? 0 : 1);
            fontLabel.Text = settings.OverlayFontSize.ToString();
        }

        private readonly Grid settingsPanel = new Grid { Margin = new Thickness(10) };
        private void SettingsLayout(double width)
        {
            bool stack = width < 660;
            settingsPanel.ColumnDefinitions[1].Width = stack ? new GridLength(0) : new GridLength(1.12,GridUnitType.Star);
            var right = settingsPanel.Children[1];
            Grid.SetColumn(right,stack ? 0 : 1);
            Grid.SetRow(right,stack ? 1 : 0);
            for (int i = 0; i < defaults.Children.Count; i++)
                ((Button)defaults.Children[i]).Content = width < 760 ? Profiles.Names[i].Substring(2) : Profiles.Names[i];
        }
        private FrameworkElement SettingsPage(Action<Button> choose)
        {
            var panel = settingsPanel;
            panel.ColumnDefinitions.Add(new ColumnDefinition());
            panel.ColumnDefinitions.Add(new ColumnDefinition());
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var left = new StackPanel();
            var right = new StackPanel();
            Place(panel,left,0,0);
            Place(panel,right,0,1);
            var controls = new StackPanel();
            controls.Children.Add(Pair(Heading("游戏覆盖","M3,3 H17 Q19,3 19,5 V13 Q19,15 17,15 H3 Q1,15 1,13 V5 Q1,3 3,3 M6,18 H14 M10,15 V18 M5,10 H8 L10,6 L12,11 L14,8 H16",Green),overlayBox));
            BindToggle(overlayBox, toggle);
            Options(corners,new[] { "左上", "右上", "左下", "右下" }, i => settings.OverlayCorner = (OverlayCorner)i);
            Setting(controls,"覆盖位置",corners);
            var slider = ScaleFor(fontLabel,11,24,Gold);
            slider.Margin = new Thickness(0,0,15,0);
            fontLabel.IsReadOnly = true;
            fontLabel.Focusable = false;
            slider.ValueChanged += delegate {
                int size = (int)slider.Value;
                if (settings.OverlayFontSize != size) { settings.OverlayFontSize = size; save(); }
            };
            Setting(controls,"覆盖字号",Pair(slider,fontLabel));
            var note = Text("反作弊、HDR 或独占全屏可能阻止覆盖显示。",12,Dim);
            note.Margin = new Thickness(0,15,0,3);
            controls.Children.Add(note);
            var picker = Pair(Text("前台帧率来源",12,Dim),Picker(choose));
            picker.Margin = new Thickness(0,12,0,0);
            controls.Children.Add(picker);
            left.Children.Add(Card(controls));
            var desktop = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            desktop.Children.Add(Heading("桌面与托盘","M2,3 H18 V16 H2 Z M2,12 H18 M14,14 H16",Blue));
            Options(trayModes,new[] { "最高转速", "CPU 温度" },i => settings.TrayMode = (TrayMode)i);
            Setting(desktop,"托盘显示",trayModes);
            Options(closeModes,new[] { "留托盘", "退出" },i => settings.CloseToTray = i == 0);
            Setting(desktop,"点击关闭按钮时",closeModes);
            var clear = Btn("清除历史数据",ClearHistory);
            clear.Foreground = Gold;
            clear.HorizontalAlignment = HorizontalAlignment.Stretch;
            clear.Margin = new Thickness(0,20,0,0);
            desktop.Children.Add(clear);
            left.Children.Add(Card(desktop));
            var status = new StackPanel();
            status.Children.Add(Pair(Heading("启动偏好","M10,1 V9 M5.5,4 A8,8 0 1 0 14.5,4",Gold),startupBox));
            Options(defaults, Profiles.Names, i => profiles.StartupDefaultIndex = i);
            for (int i = 0; i < defaults.Children.Count; i++)
            {
                var button = (Button)defaults.Children[i];
                button.ToolTip = Profiles.Names[i];
                System.Windows.Automation.AutomationProperties.SetName(button,Profiles.Names[i]);
            }
            Setting(status,"开机默认档", defaults);
            BindToggle(startupBox, delegate {
                bool enabled = startupBox.IsChecked == true;
                bool previous = settings.StartupEnabled;
                try
                {
                    StartupShortcut.Set(enabled);
                    settings.StartupEnabled = enabled;
                    if (!save())
                    {
                        settings.StartupEnabled = previous;
                        try { StartupShortcut.Set(previous); } catch { }
                        bool was = syncing;
                        syncing = true;
                        startupBox.IsChecked = previous;
                        syncing = was;
                        ShowNotice("自启设置写入磁盘失败，已恢复快捷方式状态。");
                    }
                    else ShowNotice(null);
                }
                catch (Exception ex)
                {
                    bool was = syncing;
                    syncing = true;
                    startupBox.IsChecked = previous;
                    syncing = was;
                    ShowNotice("无法修改启动快捷方式：" + ex.GetBaseException().Message);
                }
            });
            var explanation = Text("登录时启动到托盘。仅在自启和硬件控制均开启时应用默认档。",12,Dim);
            explanation.Margin = new Thickness(0,13,0,2);
            startupBox.ToolTip = "仅管理当前用户的 FanClock 启动快捷方式";
            status.Children.Add(explanation);
            right.Children.Add(Card(status));
            var details = new DockPanel();
            var refresh = Btn("刷新诊断", RefreshDiagnostics);
            var header = Pair(Heading("硬件与组件","M4,4 H16 V16 H4 Z M8,8 H12 V12 H8 Z M8,1 V4 M12,1 V4 M8,16 V19 M12,16 V19 M1,8 H4 M1,12 H4 M16,8 H19 M16,12 H19",Green),refresh);
            header.Margin = new Thickness(0,0,0,8);
            DockPanel.SetDock(header,Dock.Top);
            details.Children.Add(header);
            var components = new UniformGrid { Columns = 1 };
            details.Children.Add(components);
            string[] names = { "ASUS ACPI", "NVIDIA D-State / NVML", "PawnIO 驱动", "LibreHardwareMonitorLib",
                "PresentMon 服务与 API", "Performance Log Users 组", "游戏覆盖渲染后端", "IntelMSR.bin" };
            for (int i = 0; i < names.Length; i++)
            {
                var name = Text(names[i],12,Dim);
                name.Width = 139;
                var row = new DockPanel();
                row.Children.Add(name);
                diagnostics[i] = Text("等待检测",12,Ink);
                diagnostics[i].TextAlignment = TextAlignment.Right;
                diagnostics[i].TextWrapping = TextWrapping.NoWrap;
                diagnostics[i].TextTrimming = TextTrimming.CharacterEllipsis;
                row.Children.Add(diagnostics[i]);
                components.Children.Insert(i == 7 ? 3 : i,new Border { Child = row, BorderBrush = Rim, BorderThickness = new Thickness(0,0,0,i == 6 ? 0 : 1),
                    Padding = new Thickness(0,9,0,9) });
            }
            right.Children.Add(Card(details));
            SyncSettings();
            return panel;
        }

        private void Diagnostic(int i, string text, string detail = null)
        {
            diagnostics[i].Foreground = text.Contains("未") || text.Contains("缺少") || text.Contains("需") ||
                text.Contains("失败") || text.Contains("不可用") || text.Contains("无效") || text.Contains("非受信") ||
                text.Contains("拒绝") || text.Contains("不匹配") ? Gold : Green;
            diagnostics[i].Text = text;
            diagnostics[i].ToolTip = detail ?? text;
        }

        private void DeviceStatus()
        {
            var hw = worker == null ? null : worker.Telemetry;
            var caps = profiles.Caps;
            Diagnostic(0,sensorError ?? (caps.Supported ? "支持控制  ·  " + caps.MaxWatts + " W" : "只读监测"),
                sensorError ?? (caps.Product + "\n" + caps.Summary));
            Diagnostic(1,sample.GpuState == GpuState.SleepingD3 ? "D3  ·  独显休眠" :
                sample.GpuState == GpuState.Active ? (hw == null ? "D0" : hw.NvmlStatus == "D0, queried" ?
                    "D0  ·  NVML" : "D0  ·  " + hw.NvmlStatus) : "未知 · 未调用 NVML",
                sample.GpuState == GpuState.SleepingD3 ? PresentMonBridge.Sleeping : null);
            if (hw != null)
            {
                Diagnostic(2,hw.Rapl.Driver);
                Diagnostic(7,hw.Rapl.Module);
            }
            Diagnostic(6,overlay == null || !settings.OverlayEnabled ? "已关闭" :
                (overlay.BackendName ?? "等待前台游戏") + (overlay.LastError == null ? "" : " · " + overlay.LastError));
        }

        // A plain snapshot avoids generating anonymous equality/formatting code in the portable EXE.
        private sealed class ComponentReport
        {
            internal readonly string Lhm = LibreCpu.Probe(), Service = PresentMonBridge.ServiceStatus(),
                Shared = PresentMonBridge.ServiceStatus("PresentMonSharedService"),
                Loader = PresentMonBridge.LoaderPath, Api = PresentMonBridge.ApiPath, Users = Program.LogUsers();
        }

        private async void RefreshDiagnostics()
        {
            DeviceStatus();
            if (probing) return;
            probing = true;
            try
            {
                var report = await Task.Run(() => new ComponentReport());
                if (closed) return;
                Diagnostic(3,report.Lhm.StartsWith("metadata") ? "已检测到" : report.Lhm == "absent" ? "未找到" : "不可用",report.Lhm);
                bool running = report.Service == "Running" || report.Shared == "Running";
                Diagnostic(4,(running ? "运行中" : "未运行或不可用") + (report.Api == null ? "  ·  缺少 API" : "  ·  API 2"),
                    report.Service + "\nShared: " + report.Shared + "\nLoader: " + (report.Loader ?? "未找到") +
                    "\nAPI2: " + (report.Api ?? "未找到"));
                Diagnostic(5,report.Users == "yes" ? "已加入" : report.Users == "no" ? "未加入" : "未知",report.Users);
            }
            catch (Exception e) { ShowNotice("诊断失败：" + e.Message); }
            finally { probing = false; }
        }
    }
}
