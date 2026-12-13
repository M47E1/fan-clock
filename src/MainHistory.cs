using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace FanClock
{
    internal sealed partial class MainWindow
    {
        private readonly ChartCanvas chart = new ChartCanvas { MinHeight = 310 };
        private readonly CheckBox fpsTrack = Check("常显帧率");
        private readonly WrapPanel windows = new WrapPanel();
        private readonly int[] minutes = { 10, 60, 360, 1440 };
        private readonly StackPanel playbackRows = new StackPanel();
        private readonly TextBlock interval = Text("", 12, Ink, true), result = Text("", 12, Dim);
        private readonly Playback.Reader reader = new Playback.Reader();
        private ChartFrame current;
        private DateTime nextLoad, nextPlayback;
        private int range, version;
        private bool loading, clearing;
        private Button clearSelection;
        private FrameworkElement historyTitle;

        private FrameworkElement HistoryPanel()
        {
            var box = new DockPanel();
            var toolbar = new DockPanel();
            string[] labels = { "10 分钟", "1 小时", "6 小时", "24 小时" };
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                var b = Btn(labels[i], () => SetRange(index));
                windows.Children.Add(b);
            }
            Highlight(windows,range);
            DockPanel.SetDock(fpsTrack,Dock.Right);
            toolbar.Children.Add(fpsTrack);
            var title = historyTitle = Heading("历史曲线","M1,11 H5 L8,3 L12,17 L15,8 L17,11 H19",Green);
            title.Margin = new Thickness(0,0,18,0);
            toolbar.Children.Add(title);
            var rail = Rail(windows);
            rail.HorizontalAlignment = HorizontalAlignment.Left;
            toolbar.Children.Add(rail);
            fpsTrack.IsChecked = true;
            chart.ShowFrames(true);
            fpsTrack.ToolTip = "有帧历史时自动显示；勾选后即使没有帧也保留轨道";
            BindToggle(fpsTrack, delegate { chart.ShowFrames(fpsTrack.IsChecked == true); });
            DockPanel.SetDock(toolbar, Dock.Top);
            box.Children.Add(toolbar);
            var footer = new StackPanel();
            clearSelection = Btn("清除选区", chart.ClearSelection);
            clearSelection.FontSize = 11;
            clearSelection.MinHeight = 24;
            clearSelection.Padding = new Thickness(9,1,9,1);
            footer.Children.Add(Pair(interval,clearSelection));
            playbackRows.Children.Add(result);
            var details = new ScrollViewer { Content = playbackRows, Height = 44, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(0,5,0,0), Focusable = true };
            footer.Children.Add(details);
            var well = new Border { Child = footer, Background = UiTheme.Well, BorderBrush = UiTheme.Edge,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14,9,14,9) };
            DockPanel.SetDock(well, Dock.Bottom);
            box.Children.Add(well);
            chart.Margin = new Thickness(0,8,0,9);
            chart.SelectionChanged += SelectionChanged;
            chart.Released += delegate { Tick(true); };
            box.Children.Add(chart);
            SelectionChanged();
            var card = Card(box);
            card.Margin = new Thickness(16,14,16,14);
            return card;
        }

        private void SetRange(int index)
        {
            range = index;
            Highlight(windows,index);
            DropView();
            Tick(true);
        }

        private void DropView()
        {
            version++;
            current = null;
            reader.Cancel();
            chart.Live();
            chart.SetFrame(null);
            nextLoad = DateTime.MinValue;
        }

        private async void LoadChart(bool force)
        {
            DateTime end = DateTime.UtcNow;
            if (chart.Busy || loading || (!force && end < nextLoad)) return;
            if (chart.PixelWidth < 8) { nextLoad = DateTime.MinValue; return; }
            if (chart.Selection.Valid && end >= nextPlayback && chart.Selection.Start < end.AddHours(-6)) SelectionChanged();
            var axis = new TimeRange(end.AddMinutes(-minutes[range]),end);
            var previous = current;
            int width = chart.PixelWidth, ticket = version;
            loading = true;
            try
            {
                var frame = await Task.Run(() => ChartFrame.Load(history, axis, width, previous));
                if (closed || ticket != version || chart.Busy) return;
                current = frame;
                chart.SetFrame(frame);
                nextLoad = end.AddSeconds(Math.Max(1, Math.Min(15, minutes[range] * 10.0 / width)));
            }
            catch (Exception e) { ShowNotice("历史读取失败：" + e.Message); }
            finally
            {
                loading = false;
                if (ticket != version && !closed && page == 0) Tick(true);
            }
        }

        private static string Seconds(double value) { return value.ToString("0.###",CultureInfo.InvariantCulture) + " 秒"; }

        private async void SelectionChanged()
        {
            var band = chart.Selection;
            reader.Cancel();
            clearSelection.IsEnabled = band.Valid;
            playbackRows.Children.RemoveRange(1,playbackRows.Children.Count-1);
            result.Visibility = Visibility.Visible;
            if (!band.Valid)
            {
                interval.Text = "选区回放";
                result.Text = "移动查看读数，单击冻结，再次单击或 Esc 返回实时。拖动框选，两端可调整。";
                return;
            }
            interval.Text = "选区回放    ·    " + Seconds((band.End - band.Start).TotalSeconds) + "     " +
                band.Start.ToLocalTime().ToString("MM-dd HH:mm:ss.fff") + "  →  " + band.End.ToLocalTime().ToString("MM-dd HH:mm:ss.fff");
            if (history == null) return;
            nextPlayback = DateTime.UtcNow.AddSeconds(2);
            result.Text = "正在重算选区…";
            try
            {
                var playback = await reader.Read(history, band);
                if (playback == null || closed || chart.Selection.Start != band.Start || chart.Selection.End != band.End) return;
                string clip = !playback.Clipped ? "" : !playback.Effective.Valid ? "帧率已过期（>6h）。" :
                    "已裁掉 6 小时前的帧，从 " + playback.Effective.Start.ToLocalTime().ToString("HH:mm:ss") + " 开始统计。\n";
                if (playback.Rows.Count == 0) result.Text = clip + "选区内无有效帧记录";
                else
                {
                    result.Text = clip.Trim();
                    if (!playback.Clipped) result.Visibility = Visibility.Collapsed;
                    foreach (var row in playback.Rows) AddPlayback(row);
                }
            }
            catch (Exception e)
            {
                if (chart.Selection.Start == band.Start && chart.Selection.End == band.End)
                    result.Text = "选区读取失败：" + e.Message;
            }
        }

        private void AddPlayback(Selection row)
        {
            var session = new StackPanel();
            string process = row.Session.ProcessName + "   ·   " + row.Source + "   ·   " + row.Session.ProcessStartUtc.ToLocalTime().ToString("HH:mm:ss");
            var name = Text(process,12,Ink,true);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            session.Children.Add(name);
            session.Children.Add(Text("有效前台 " + Seconds(row.ValidSeconds) + "    ·    " + row.FrameCount.ToString("N0") + " 帧",12,Dim));
            var stats = Row();
            stats.Children.Add(Text("平均 FPS  ",12,Dim));
            stats.Children.Add(Text(row.AverageFps.ToString("0.##"),20,Green,true));
            stats.Children.Add(Text("      1% Low  ",12,Dim));
            stats.Children.Add(Text(row.Low1Pct.HasValue ? row.Low1Pct.ToString() : "—",20,Gold,true));
            var line = Pair(session,stats);
            line.ToolTip = Summary(row);
            line.MinHeight = 44;
            playbackRows.Children.Add(line);
        }

        internal static string Summary(Selection row)
        {
            return row.Session.ProcessName + "   ·   " + row.Source + "   ·   " + row.Session.ProcessStartUtc.ToLocalTime().ToString("HH:mm:ss") +
                "\n有效前台 " + Seconds(row.ValidSeconds) + "     有效帧数 " + row.FrameCount +
                "     平均 FPS " + row.AverageFps.ToString("0.##") + "     区间 1% Low " + (row.Low1Pct.HasValue ? row.Low1Pct.ToString() : "—");
        }

        private async void ClearHistory()
        {
            if (history == null || clearing) return;
            if (MessageBox.Show(this, "清除全部本地硬件和帧记录？此操作无法撤销。",
                "清除历史数据", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            clearing = true;
            try
            {
                DropView();
                await worker.ClearHistory();
                ShowNotice("历史已清除，新的采样将继续记录。");
            }
            catch (Exception e) { ShowNotice("未能完整清除：" + e.Message); }
            finally { clearing = false; if (!closed) Tick(true); }
        }
    }
}
