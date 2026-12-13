using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FanClock
{
    internal sealed partial class MainWindow
    {
        private readonly ChartCanvas chart = new ChartCanvas { MinHeight = 310 };
        private readonly CheckBox fpsTrack = Check("始终显示帧率"), anonymous = Check("匿名导出（隐藏程序名）"),
            selectionAnonymous = Check("匿名导出");
        private readonly WrapPanel windows = new WrapPanel();
        private readonly int[] minutes = { 10, 60, 360, 1440 };
        private readonly TextBlock interval = Text("", 12, Ink, true), result = Text("", 12, Dim);
        private readonly Playback.Reader reader = new Playback.Reader();
        private readonly List<Button> needSelection = new List<Button>();
        private readonly Grid eventsPage = new Grid();
        private readonly ListBox log = new ListBox();
        private readonly TextBlock logCount = Text("", 12, Dim);
        private static readonly string[] Kinds = { "会话切换", "来源变化", "异常读数", "系统休眠", "系统唤醒", "切到后台", "采集中断", "回到前台" };
        private ChartFrame current;
        private DateTime nextLoad, nextEvents, nextPlayback;
        private DateTime? jump;
        private int range, version, filter = -1, eventVersion;
        private bool loading, loadingEvents, clearing, exporting;
        private CsvExporter.Job exportJob;

        internal bool StopExport()
        {
            return exportJob == null || exportJob.Stop();
        }

        private FrameworkElement HistoryPanel()
        {
            var box = new DockPanel();
            var toolbar = new WrapPanel();
            string[] labels = { "10 分钟", "1 小时", "6 小时", "24 小时" };
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                var b = Btn(labels[i], () => SetRange(index));
                Mark(b, i == range);
                windows.Children.Add(b);
            }
            toolbar.Children.Add(windows);
            toolbar.Children.Add(fpsTrack);
            fpsTrack.ToolTip = "有帧历史时自动显示；勾选后即使没有帧也保留轨道";
            fpsTrack.Click += delegate { chart.ShowFrames(fpsTrack.IsChecked == true); };
            DockPanel.SetDock(toolbar, Dock.Top);
            box.Children.Add(toolbar);
            var footer = new StackPanel();
            var actions = new WrapPanel();
            var clear = Btn("清除选区", chart.ClearSelection);
            var export = Btn("导出选区 CSV", () => Export(CsvSeries.All, chart.Selection));
            needSelection.Add(clear);
            needSelection.Add(export);
            actions.Children.Add(clear);
            actions.Children.Add(export);
            actions.Children.Add(selectionAnonymous);
            selectionAnonymous.Click += delegate { SetAnonymous(selectionAnonymous); };
            interval.Margin = new Thickness(2,8,0,5);
            footer.Children.Add(interval);
            var details = new ScrollViewer { Content = result, Height = 58, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(2,0,0,6), Focusable = true };
            footer.Children.Add(details);
            footer.Children.Add(actions);
            DockPanel.SetDock(footer, Dock.Bottom);
            box.Children.Add(footer);
            chart.Margin = new Thickness(0,10,0,0);
            chart.SelectionChanged += SelectionChanged;
            chart.Released += delegate { Tick(true); };
            box.Children.Add(chart);
            SelectionChanged();
            var panel = Card(box);
            panel.Background = CompactWindow.Paint("#0B1916");
            return panel;
        }

        private void SetRange(int index)
        {
            range = index;
            for (int i = 0; i < windows.Children.Count; i++) Mark((Button)windows.Children[i], i == index);
            DropView();
            Tick(true);
        }

        private void DropView()
        {
            version++;
            eventVersion++;
            current = null;
            jump = null;
            reader.Cancel();
            chart.Live();
            chart.SetFrame(null);
            log.ItemsSource = null;
            nextLoad = nextEvents = DateTime.MinValue;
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
                if (jump.HasValue) { chart.FocusTimestamp(jump.Value); jump = null; chart.Focus(); }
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
            foreach (var b in needSelection) b.IsEnabled = band.Valid;
            if (!band.Valid)
            {
                interval.Text = "选区回放";
                result.Text = "移动查看读数，单击冻结，再次单击或 Esc 返回实时。拖动框选，两端可调整。";
                return;
            }
            interval.Text = "选区时长  " + Seconds((band.End - band.Start).TotalSeconds) + "     " +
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
                result.Text = clip + (playback.Rows.Count == 0 ? "选区内无有效帧记录" :
                    string.Join("\n", playback.Rows.Select(Summary)));
            }
            catch (Exception e)
            {
                if (chart.Selection.Start == band.Start && chart.Selection.End == band.End)
                    result.Text = "选区读取失败：" + e.Message;
            }
        }

        internal static string Summary(Selection row)
        {
            return row.Session.ProcessName + "   ·   " + row.Source + "   ·   " + row.Session.ProcessStartUtc.ToLocalTime().ToString("HH:mm:ss") +
                "\n有效前台 " + Seconds(row.ValidSeconds) + "     有效帧数 " + row.FrameCount +
                "     平均 FPS " + row.AverageFps.ToString("0.##") + "     区间 1% Low " + (row.Low1Pct.HasValue ? row.Low1Pct.ToString() : "—");
        }

        private sealed class EventRow
        {
            internal HistoryEvent Item;
            public override string ToString()
            {
                return Item.TimestampUtc.ToLocalTime().ToString("MM-dd   HH:mm:ss.fff") + "       " + Kinds[(int)Item.Kind];
            }
        }

        private FrameworkElement EventsPage()
        {
            eventsPage.Margin = new Thickness(11);
            eventsPage.ColumnDefinitions.Add(new ColumnDefinition());
            eventsPage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(272) });
            var column = new DockPanel();
            var head = new StackPanel();
            head.Children.Add(Text("事件时间线", 18, Ink, true));
            head.Children.Add(logCount);
            var filters = new WrapPanel { Margin = new Thickness(0,9,0,10) };
            for (int i = -1; i < Kinds.Length; i++)
            {
                int index = i;
                var button = Btn(i == -1 ? "全部" : Kinds[i], delegate {
                    filter = index;
                    foreach (Button b in filters.Children) Mark(b, filters.Children.IndexOf(b) == filter + 1);
                    eventVersion++;
                    nextEvents = DateTime.MinValue;
                    Tick(true);
                });
                Mark(button, i == filter);
                filters.Children.Add(button);
            }
            head.Children.Add(filters);
            DockPanel.SetDock(head,Dock.Top);
            column.Children.Add(head);
            log.Background = Base;
            log.Foreground = Ink;
            log.BorderThickness = new Thickness(0);
            log.Padding = new Thickness(8);
            log.FontSize = 14;
            VirtualizingPanel.SetVirtualizationMode(log, VirtualizationMode.Recycling);
            ScrollViewer.SetHorizontalScrollBarVisibility(log, ScrollBarVisibility.Disabled);
            log.PreviewMouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) {
                var item = ItemsControl.ContainerFromElement(log, e.OriginalSource as DependencyObject) as ListBoxItem;
                if (item != null) Jump((EventRow)item.Content);
            };
            log.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter && log.SelectedItem != null) { Jump((EventRow)log.SelectedItem); e.Handled = true; }
            };
            column.Children.Add(log);
            Place(eventsPage,Card(column),0,0);
            var side = new StackPanel();
            side.Children.Add(Text("导出 CSV", 18, Ink, true));
            Note(side, "硬件和事件保留 24 小时，帧保留 6 小时。时间戳按 UTC 导出。");
            anonymous.Click += delegate { SetAnonymous(anonymous); };
            side.Children.Add(anonymous);
            Note(side, "不勾选时会导出真实进程名、PID、会话 ID 和启动时间。");
            side.Children.Add(Btn("导出硬件 CSV", () => Export(CsvSeries.Hardware, Day())));
            side.Children.Add(Btn("导出帧与事件 CSV", () => Export(CsvSeries.FramesAndEvents, Day())));
            var summary = Btn("导出选区汇总 CSV", () => Export(CsvSeries.Summary, chart.Selection));
            summary.IsEnabled = false;
            needSelection.Add(summary);
            side.Children.Add(summary);
            Note(side, "请先在实时监测页框选时间段，再导出汇总。");
            var erase = Btn("清除历史数据", ClearHistory);
            erase.Foreground = Gold;
            side.Children.Add(erase);
            Place(eventsPage, Card(side),0,1);
            return eventsPage;
        }

        private static TimeRange Day()
        {
            DateTime now = DateTime.UtcNow;
            return new TimeRange(now.AddDays(-1), now);
        }

        private async void LoadEvents(bool force)
        {
            if (loadingEvents || (!force && nextEvents > DateTime.UtcNow)) return;
            loadingEvents = true;
            var day = Day();
            int selected = filter, ticket = eventVersion;
            try
            {
                var entries = await Task.Run(() => history.Events(day.Start, day.End)
                    .Where(e => selected < 0 || (int)e.Kind == selected).OrderBy(e => e.TimestampUtc)
                    .Select(e => new EventRow { Item = e }).ToArray());
                if (closed || ticket != eventVersion) return;
                var old = log.ItemsSource as EventRow[];
                if (old == null || old.Length != entries.Length || entries.Length != 0 &&
                    (old[0].Item.TimestampUtc != entries[0].Item.TimestampUtc || old[0].Item.Kind != entries[0].Item.Kind))
                    log.ItemsSource = entries;
                logCount.Text = "最近 24 小时    ·    " + entries.Length + " 条记录    ·    单击或按 Enter 定位";
                nextEvents = DateTime.UtcNow.AddSeconds(4);
            }
            catch (Exception e) { ShowNotice("事件读取失败：" + e.Message); }
            finally { loadingEvents = false; if (ticket != eventVersion && page == 1) Tick(true); }
        }

        private void Jump(EventRow row)
        {
            DateTime utc = row.Item.TimestampUtc;
            int index = Array.FindIndex(minutes, n => utc >= DateTime.UtcNow.AddMinutes(-n));
            if (index < 0) { ShowNotice("该记录已过期。"); return; }
            if (index > range) SetRange(index);
            jump = utc;
            Navigate(0);
            if (current != null && current.Axis.Start <= utc && current.Axis.End >= utc) chart.FocusTimestamp(utc);
        }

        private void SetAnonymous(CheckBox box)
        {
            settings.AnonymizeCsvByDefault = box.IsChecked == true;
            save();
        }

        private async void Export(CsvSeries series, TimeRange rangeToWrite)
        {
            if (history == null || !rangeToWrite.Valid || clearing || exporting) return;
            if (!StopExport()) { ShowNotice("上次导出的临时文件仍被占用，请稍后重试。"); return; }
            bool anon = settings.AnonymizeCsvByDefault;
            using (var chooser = new System.Windows.Forms.FolderBrowserDialog {
                Description = "选择导出目录（自动新建子文件夹）" + (series == CsvSeries.Hardware ? "" : anon ? " · 已匿名" : " · 保留真实进程名") })
            {
                if (chooser.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                string folder = Path.Combine(chooser.SelectedPath, "FanClock-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                if (Directory.Exists(folder)) { ShowNotice("同名文件夹已存在，请重新选择。"); return; }
                exporting = true;
                ShowNotice("正在导出，退出将取消未完成的导出…");
                try
                {
                    var job = new CsvExporter.Job(folder);
                    var task = job.Start(history, rangeToWrite.Start, rangeToWrite.End, anon, series);
                    exportJob = job;
                    await task;
                    ShowNotice("已导出至 " + folder);
                }
                catch (OperationCanceledException) { }
                catch (Exception e) { ShowNotice("导出失败：" + e.Message); }
                finally
                {
                    exporting = false;
                    // A locked file may have prevented finally cleanup. Retain its
                    // owner for a retry before another export or a normal exit.
                    if (exportJob != null && !exportJob.CleanupPending) exportJob = null;
                }
            }
        }

        private async void ClearHistory()
        {
            if (history == null || exporting || clearing) return;
            if (MessageBox.Show(this, "清除全部本地硬件、事件和帧记录？无法撤销，已导出的文件不受影响。",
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
