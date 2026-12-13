using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FanClock
{
    [Flags]
    internal enum CsvSeries { Hardware = 1, FramesAndEvents = 2, Summary = 4, All = 7 }

    public static class CsvExporter
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static string Time(DateTime utc) { return utc.ToString("O", Inv); }
        private static string Number(double x) { return x.ToString("R", Inv); }
        private static string Name(string text)
        {
            if (text.Length > 0 && "=+-@\t\r\n".IndexOf(text[0]) >= 0) text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        private static StreamWriter Writer(string root, string file)
        {
            return new StreamWriter(Path.Combine(root, file), false, new UTF8Encoding(true));
        }

        public static void Export(HistoryStore store, string directory, DateTime start, DateTime end, bool anonymizeProcessNames)
        {
            Export(store, directory, start, end, anonymizeProcessNames, CsvSeries.All);
        }

        // UI exports always create a new folder. Publish the entire set with one
        // same-parent rename, never expose a partial file at the requested path.
        internal static void Publish(HistoryStore store, string directory, DateTime start, DateTime end,
            bool anonymous, CsvSeries series, CancellationToken stop)
        {
            new Job(directory).Publish(store, start, end, anonymous, series, stop);
        }

        internal sealed class Job
        {
            private readonly string target, stage;
            private CancellationTokenSource cancel;
            internal CancellationToken Token { get { return cancel.Token; } }
            private Task completion;
            internal bool CleanupPending { get; private set; }

            internal Job(string directory)
            {
                target = Path.GetFullPath(directory);
                stage = Path.Combine(Path.GetDirectoryName(target), ".FanClock-" + Guid.NewGuid().ToString("N") + ".partial");
            }

            internal Task Start(HistoryStore store, DateTime start, DateTime end, bool anonymous, CsvSeries series)
            {
                cancel = new CancellationTokenSource();
                return completion = Task.Run(() => Publish(store, start, end, anonymous, series, Token), Token);
            }

            internal void Publish(HistoryStore store, DateTime start, DateTime end, bool anonymous, CsvSeries series,
                CancellationToken stop)
            {
                stop.ThrowIfCancellationRequested();
                bool published = false;
                try
                {
                    Export(store, stage, start, end, anonymous, series, stop);
                    stop.ThrowIfCancellationRequested();
                    Directory.Move(stage, target);
                    published = true;
                }
                finally
                {
                    if (!published)
                    {
                        CleanupPending = true;
                        Cleanup();
                        CleanupPending = false;
                    }
                }
            }

            private void Cleanup()
            {
                // Idempotent: timeout cleanup can race the writer's finally.
                try
                {
                    foreach (string file in new[] { "hardware.csv", "frames.csv", "events.csv", "summary.csv" })
                        File.Delete(Path.Combine(stage, file));
                    Directory.Delete(stage);
                }
                catch (DirectoryNotFoundException) { }
            }

            internal bool Stop(int timeoutMs = 3000)
            {
                cancel.Cancel();
                // Never wait for the dispatcher continuation. If the file worker
                // stalls, remove only this job's staging files, never the target.
                try { if (completion.Wait(timeoutMs)) return true; }
                catch (AggregateException) { } // cancellation or failed export
                try { Cleanup(); CleanupPending = false; return true; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }

        internal static void Export(HistoryStore store, string directory, DateTime start, DateTime end,
            bool anonymizeProcessNames, CsvSeries series, CancellationToken stop = default(CancellationToken))
        {
            Directory.CreateDirectory(directory);
            stop.ThrowIfCancellationRequested();
            if ((series & CsvSeries.Hardware) != 0)
            using (var w = Writer(directory, "hardware.csv"))
            {
                w.Write("utc,mono_ms,gpu_state");
                foreach (string key in new[] { "cpu_temp_c", "cpu_power_w", "cpu_fan_rpm", "gpu_temp_c", "gpu_power_w", "gpu_fan_rpm" })
                    w.Write(",{0},{0}_source,{0}_quality", key);
                w.WriteLine();
                foreach (var s in store.Hardware(start, end, stop))
                {
                    stop.ThrowIfCancellationRequested();
                    w.Write("{0},{1},{2}", Time(s.TimestampUtc), s.MonoMs, s.GpuState);
                    foreach (var r in s.Metrics())
                        w.Write(",{0},{1},{2}", r.Value.HasValue ? Number(r.Value.Value) : "", r.Source, r.Quality);
                    w.WriteLine();
                }
            }
            stop.ThrowIfCancellationRequested();
            if (series == CsvSeries.Hardware) return;
            bool details = (series & CsvSeries.FramesAndEvents) != 0;
            if (details)
            using (var w = Writer(directory, "events.csv"))
            {
                w.WriteLine("utc,event");
                foreach (var e in store.Events(start, end, stop))
                {
                    stop.ThrowIfCancellationRequested();
                    w.WriteLine("{0},{1}", Time(e.TimestampUtc), e.Kind);
                }
            }
            stop.ThrowIfCancellationRequested();
            DateTime from, to;
            var blocks = store.Frames(start, end, out from, out to, stop);
            stop.ThrowIfCancellationRequested();
            var identities = new Dictionary<GameSession, string>();
            var segments = new Dictionary<Guid, int>();
            const string columns = "session_id,process_name,pid,process_start_utc,fps_source";
            using (var w = details ? Writer(directory, "frames.csv") : null)
            {
                if (details) w.WriteLine("utc,segment," + columns);
                foreach (var b in blocks)
                {
                    stop.ThrowIfCancellationRequested();
                    GameSession s = b.Session;
                    if (!identities.ContainsKey(s))
                    {
                        string alias = "session_" + (identities.Count + 1).ToString("D2", Inv);
                        identities[s] = anonymizeProcessNames ? alias + "," + alias + ",," :
                            s.SessionId + "," + Name(s.ProcessName) + "," + s.Pid + "," + Time(s.ProcessStartUtc);
                    }
                    if (!details) continue;
                    if (!segments.ContainsKey(b.Segment)) segments[b.Segment] = segments.Count + 1;
                    string tail = "," + segments[b.Segment] + "," + identities[s] + "," + b.Source;
                    for (int i = 0; i < b.Offsets.Length; i++)
                    {
                        if ((i & 63) == 0) stop.ThrowIfCancellationRequested();
                        w.WriteLine(Time(HistoryStore.Utc(b.Origin + b.Offsets[i])) + tail);
                    }
                }
            }
            stop.ThrowIfCancellationRequested();
            if ((series & CsvSeries.Summary) != 0)
            using (var w = Writer(directory, "summary.csv"))
            {
                w.WriteLine("start_utc,end_exclusive_utc,effective_start_utc,effective_end_exclusive_utc," + columns +
                    ",valid_seconds,valid_frames,complete_intervals,avg_fps,selection_low_1pct");
                foreach (var r in Selection.Compute(blocks))
                {
                    stop.ThrowIfCancellationRequested();
                    w.WriteLine(string.Join(",", Time(start), Time(end), Time(from), Time(to), identities[r.Session], r.Source,
                        Number(r.ValidSeconds), r.FrameCount, r.IntervalCount, Number(r.AverageFps), r.Low1Pct));
                }
            }
        }
    }
}
