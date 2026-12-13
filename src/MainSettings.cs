using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace FanClock
{
    internal sealed partial class MainWindow
    {
        private readonly CheckBox overlayBox = Check("覆盖游戏"), privateBox = Check("导出 CSV 默认匿名");
        private readonly WrapPanel corners = new WrapPanel(), trayModes = new WrapPanel(), closeModes = new WrapPanel();
        private readonly TextBlock fontLabel = Text("",14,Ink,true);
        private readonly TextBlock[] diagnostics = new TextBlock[7];
        private bool probing;

        private static void Setting(StackPanel panel, string title, UIElement field)
        {
            var t = Text(title,12,Dim);
            t.Margin = new Thickness(4,14,0,5);
            panel.Children.Add(t);
            panel.Children.Add(field);
        }

        private void Options(WrapPanel panel, string[] labels, Action<int> set)
        {
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                panel.Children.Add(Btn(labels[i], delegate { set(index); save(); }));
            }
        }
        private static void Highlight(Panel panel, int index)
        {
            for (int i = 0; i < panel.Children.Count; i++) Mark((Button)panel.Children[i], index == i);
        }

        internal void SyncSettings()
        {
            topOverlay.IsChecked = overlayBox.IsChecked = settings.OverlayEnabled;
            anonymous.IsChecked = selectionAnonymous.IsChecked = privateBox.IsChecked = settings.AnonymizeCsvByDefault;
            Highlight(corners, (int)settings.OverlayCorner);
            Highlight(trayModes, (int)settings.TrayMode);
            Highlight(closeModes, settings.CloseToTray ? 0 : 1);
            fontLabel.Text = "  " + settings.OverlayFontSize + "  ";
        }

        private FrameworkElement SettingsPage()
        {
            var panel = new Grid { Margin = new Thickness(11) };
            panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(310) });
            panel.ColumnDefinitions.Add(new ColumnDefinition());
            var controls = new StackPanel();
            controls.Children.Add(Text("显示与偏好",18,Ink,true));
            Note(controls,"更改后立即保存在当前用户的电脑上。");
            overlayBox.Click += delegate { toggle(); };
            controls.Children.Add(overlayBox);
            Options(corners,new[] { "左上", "右上", "左下", "右下" }, i => settings.OverlayCorner = (OverlayCorner)i);
            Setting(controls,"覆盖位置",corners);
            var size = Row();
            size.Children.Add(Btn("−",delegate { settings.OverlayFontSize--; save(); }));
            size.Children.Add(fontLabel);
            size.Children.Add(Btn("+",delegate { settings.OverlayFontSize++; save(); }));
            size.Children.Add(Text("    11 – 24",12,Dim));
            Setting(controls,"覆盖字号",size);
            Options(trayModes,new[] { "最高风扇转速", "CPU 温度" },i => settings.TrayMode = (TrayMode)i);
            Setting(controls,"托盘读数",trayModes);
            Options(closeModes,new[] { "最小化到托盘", "退出程序" },i => settings.CloseToTray = i == 0);
            Setting(controls,"点击关闭按钮时",closeModes);
            privateBox.Click += delegate { SetAnonymous(privateBox); };
            Setting(controls,"隐私",privateBox);
            Place(panel,Card(controls),0,0);

            var status = new StackPanel();
            var header = new DockPanel();
            var refresh = Btn("刷新诊断", RefreshDiagnostics);
            DockPanel.SetDock(refresh,Dock.Right);
            header.Children.Add(refresh);
            header.Children.Add(Text("只读诊断",18,Ink,true));
            status.Children.Add(header);
            string[] names = { "ATKACPI 只读", "NVIDIA PCI D-State / NVML", "PawnIO 驱动", "LibreHardwareMonitorLib",
                "PresentMon 服务与 API", "Performance Log Users 组", "游戏覆盖渲染后端" };
            for (int i = 0; i < names.Length; i++)
            {
                var row = new WrapPanel();
                var name = Text(names[i],12,Dim);
                name.Width = 201;
                row.Children.Add(name);
                diagnostics[i] = Text("等待检测",12,Ink);
                row.Children.Add(diagnostics[i]);
                status.Children.Add(new Border { Child = row, BorderBrush = Rim, BorderThickness = new Thickness(0,0,0,1),
                    Padding = new Thickness(0,10,0,10) });
            }
            var links = new WrapPanel { Margin = new Thickness(0,16,0,2) };
            links.Children.Add(Link("PawnIO ↗","https://pawnio.eu/"));
            links.Children.Add(Link("Intel PresentMon ↗","https://github.com/GameTechDev/PresentMon/releases"));
            links.Children.Add(Link("G-Helper ↗","https://github.com/seerge/g-helper"));
            status.Children.Add(links);
            Note(status,"FanClock 仅读取数据。风扇曲线、四档模式和 CPU / GPU 功耗控制由 G-Helper 管理。以上链接仅在点击后打开，不自动安装任何组件。");
            Note(status,"未签名程序、反作弊限制、HDR 或独占全屏可能使覆盖不可见或颜色异常。优先使用无边框窗口。不会注入游戏或绕过限制。");
            Place(panel,Card(status),0,1);
            SyncSettings();
            return panel;
        }

        private Button Link(string label, string url)
        {
            var b = Btn(label, delegate {
                try { using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { } }
                catch (Exception e) { ShowNotice("无法打开链接：" + e.Message); }
            });
            b.ToolTip = url;
            b.Foreground = Blue;
            return b;
        }

        private void DeviceStatus()
        {
            var hw = worker == null ? null : worker.Telemetry;
            diagnostics[0].Text = sensorError ?? (hw == null || hw.AsusStatus == null ? "等待采样" :
                hw.AsusStatus.StartsWith("read") ? "只读句柄 · 仅 DSTS" : hw.AsusStatus);
            diagnostics[1].Text = sample.GpuState + "  ·  " + (hw == null ? "—" : hw.NvmlStatus) +
                (sample.GpuState == GpuState.SleepingD3 ? "\n" + PresentMonBridge.Sleeping : "");
            diagnostics[6].Text = overlay == null || !settings.OverlayEnabled ? "已关闭" :
                (overlay.BackendName ?? "等待前台游戏") + (overlay.LastError == null ? "" : " · " + overlay.LastError);
        }

        private async void RefreshDiagnostics()
        {
            DeviceStatus();
            if (probing) return;
            probing = true;
            try
            {
                string[] statuses = await Task.Run(() => new[] {
                    HardwareTelemetry.ProbePawnIO(), LibreCpu.Probe(),
                    PresentMonBridge.ServiceStatus() + "\nShared: " + PresentMonBridge.ServiceStatus("PresentMonSharedService") +
                        "\nLoader " + (PresentMonBridge.LoaderPath == null ? "未找到" : "可用") +
                        " · API2 " + (PresentMonBridge.ApiPath == null ? "未找到" : "可用"),
                    Program.LogUsers() });
                if (closed) return;
                for (int i = 0; i < statuses.Length; i++) diagnostics[2+i].Text = statuses[i];
            }
            catch (Exception e) { ShowNotice("诊断失败：" + e.Message); }
            finally { probing = false; }
        }
    }
}
