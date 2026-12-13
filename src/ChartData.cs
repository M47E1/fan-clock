using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FanClock
{
    internal struct TimeRange
    {
        internal readonly DateTime Start, End;
        internal TimeRange(DateTime start, DateTime end) { Start = start; End = end; }
        internal bool Valid { get { return Start < End; } }
        internal double Fraction(DateTime t) { return (t - Start).Ticks / (double)(End - Start).Ticks; }
        internal DateTime At(double ratio)
        {
            return Start.AddTicks((long)Math.Round((End - Start).Ticks * Math.Min(1, Math.Max(0, ratio))));
        }

        internal static TimeRange Drag(TimeRange axis, double width, double down, double current, TimeRange prior)
        {
            if (width <= 0 || Math.Abs(current - down) < 4) return prior;
            DateTime a = axis.At(down / width), b = axis.At(current / width);
            if (prior.Valid)
            {
                double left = Math.Abs(Math.Max(0,axis.Fraction(prior.Start)) * width - down);
                double right = Math.Abs(Math.Min(1,axis.Fraction(prior.End)) * width - down);
                if (Math.Min(left, right) <= 7) a = left <= right ? prior.End : prior.Start;
            }
            return a == b ? prior : a < b ? new TimeRange(a, b) : new TimeRange(b, a);
        }
    }

    internal sealed class Playback
    {
        internal TimeRange Requested, Effective;
        internal List<Selection> Rows;
        internal bool Clipped { get { return Requested.Start < Effective.Start; } }

        // One sequencer per dashboard. A superseded result must never overwrite a newer band.
        internal sealed class Reader
        {
            private int generation;
            public void Cancel() { Interlocked.Increment(ref generation); }
            public async Task<Playback> Read(HistoryStore history, TimeRange range)
            {
                int request = Interlocked.Increment(ref generation);
                await Task.Delay(40).ConfigureAwait(false);
                if (request != Volatile.Read(ref generation)) return null;
                DateTime from, to;
                var rows = history.Select(range.Start, range.End, out from, out to);
                if (request != Volatile.Read(ref generation)) return null;
                return new Playback { Requested = range, Effective = new TimeRange(from, to), Rows = rows };
            }
        }
    }

    // Independent runs in a single pixel stay independent. First/last join adjacent
    // columns, while the vertical extent retains short peaks and troughs.
    internal struct PlotColumn
    {
        internal int Pixel;
        internal bool Break;
        internal double First, Last, Min, Max;
    }

    internal struct FpsBin
    {
        internal long Start, End;
        internal int Count;
        internal Guid Segment;
        internal FpsSource Source;
        internal double Rate { get { return Count * (double)TimeSpan.TicksPerSecond / (End - Start); } }
    }

    internal sealed class ChartFrame
    {
        internal TimeRange Axis;
        internal HardwareSnapshot[] Samples;
        internal HistoryEvent[] Events;
        internal FpsBin[] Fps;
        internal PlotColumn[][] Lines;
        internal int Pixels;
        private const long Second = TimeSpan.TicksPerSecond;
        private const long Gap = Second * 3 / 4;

        // Re-read the open tail, not all 24 hours and millions of frames at every tick.
        internal static ChartFrame Load(HistoryStore store, TimeRange axis, int pixels, ChartFrame previous)
        {
            DateTime split = axis.Start;
            if (previous != null && previous.Axis.Start <= axis.Start && previous.Axis.End <= axis.End)
            {
                long whole = previous.Axis.End.Ticks / Second * Second - 3 * Second;
                if (whole > split.Ticks) split = HistoryStore.Utc(whole);
            }
            var hw = store.Hardware(split, axis.End);
            var events = store.Events(split, axis.End);
            DateTime from, to;
            var bins = Bin(store.Frames(split, axis.End, out from, out to)).AsEnumerable();
            if (split > axis.Start)
            {
                hw = previous.Samples.Where(s => s.TimestampUtc >= axis.Start && s.TimestampUtc < split).Concat(hw);
                events = previous.Events.Where(e => e.TimestampUtc >= axis.Start && e.TimestampUtc < split).Concat(events);
                long cutoff = Math.Max(axis.Start.Ticks, axis.End.AddHours(-6).Ticks);
                bins = previous.Fps.Where(b => b.Start >= cutoff && b.End <= split.Ticks).Concat(bins);
            }
            return Build(axis, pixels, hw.ToArray(), events.OrderBy(e => e.TimestampUtc).ToArray(), bins.ToArray());
        }

        // Split each foreground segment into UTC seconds. Never combine processes, gaps or
        // sources. A batch/chunk boundary inside a second is not a segment boundary.
        internal static List<FpsBin> Bin(IEnumerable<FrameBlock> blocks)
        {
            var result = new List<FpsBin>();
            foreach (var block in blocks)
            {
                int i = 0;
                for (long t = block.Start; t < block.End;)
                {
                    long next = Math.Min(block.End, (t / Second + 1) * Second);
                    int first = i;
                    while (i < block.Offsets.Length && block.Origin + block.Offsets[i] < next) i++;
                    int last = result.Count - 1;
                    var bin = new FpsBin { Start = t, End = next, Segment = block.Segment, Source = block.Source, Count = i - first };
                    if (last >= 0 && t % Second != 0 && result[last].End == t && result[last].Segment == block.Segment)
                    {
                        bin.Start = result[last].Start;
                        bin.Count += result[last].Count;
                        result[last] = bin;
                    }
                    else result.Add(bin);
                    t = next;
                }
            }
            return result;
        }

        internal static ChartFrame Build(TimeRange axis, int pixels, HardwareSnapshot[] samples, HistoryEvent[] events, FpsBin[] fps)
        {
            var frame = new ChartFrame { Axis = axis, Pixels = Math.Max(1, pixels), Samples = samples, Events = events,
                Fps = fps, Lines = new PlotColumn[7][] };
            for (int i = 0; i < 7; i++) frame.Lines[i] = frame.Reduce(i);
            return frame;
        }

        internal static Reading Metric(HardwareSnapshot s, int line)
        {
            switch (line)
            {
                case 0: return s.CpuTempC;
                case 1: return s.GpuTempC;
                case 2: return s.CpuFanRpm;
                case 3: return s.GpuFanRpm;
                case 4: return s.CpuPowerW;
                default: return s.GpuPowerW;
            }
        }

        private static bool Interrupt(EventKind kind)
        {
            return kind == EventKind.Sleep || kind == EventKind.Wake || kind == EventKind.Gap;
        }

        private PlotColumn[] Reduce(int line)
        {
            var output = new List<PlotColumn>();
            int marker = 0;
            long previous = 0;
            bool broken = true;
            for (int i = 0; i < (line == 6 ? Fps.Length : Samples.Length); i++)
            {
                long tick;
                double value;
                if (line == 6)
                {
                    var bin = Fps[i];
                    tick = bin.Start;
                    broken = i == 0 || bin.Segment != Fps[i-1].Segment || tick != Fps[i-1].End;
                    value = bin.Rate;
                }
                else
                {
                    var sample = Samples[i];
                    tick = sample.TimestampUtc.Ticks;
                    while (marker < Events.Length && Events[marker].TimestampUtc.Ticks <= tick)
                        if (Interrupt(Events[marker++].Kind)) broken = true;
                    var r = Metric(sample, line);
                    if (r.Quality != SampleQuality.Valid || !r.Value.HasValue) { broken = true; continue; }
                    value = r.Value.Value;
                    if (tick - previous > Gap || tick <= previous) broken = true;
                    previous = tick;
                }
                int x = (int)((tick - Axis.Start.Ticks) * (double)Pixels / (Axis.End.Ticks - Axis.Start.Ticks));
                int last = output.Count - 1;
                if (broken || output[last].Pixel != x)
                    output.Add(new PlotColumn { Pixel = x, Break = broken, First = value, Last = value, Min = value, Max = value });
                else
                {
                    var col = output[last];
                    col.Last = value;
                    col.Min = Math.Min(col.Min, value);
                    col.Max = Math.Max(col.Max, value);
                    output[last] = col;
                }
                broken = false;
            }
            return output.ToArray();
        }

        // Cursor reads raw samples, never an interpolated point on the downsampled trace.
        internal HardwareSnapshot SampleAt(DateTime utc)
        {
            int lo = 0, hi = Samples.Length;
            while (lo < hi)
            {
                int m = (lo + hi) / 2;
                if (Samples[m].TimestampUtc <= utc) lo = m + 1; else hi = m;
            }
            if (lo == 0 || (utc - Samples[lo-1].TimestampUtc).Ticks > Gap) return null;
            var sample = Samples[lo-1];
            lo = 0; hi = Events.Length;
            while (lo < hi)
            {
                int m = (lo + hi) / 2;
                if (Events[m].TimestampUtc <= sample.TimestampUtc) lo = m + 1; else hi = m;
            }
            for (; lo < Events.Length && Events[lo].TimestampUtc <= utc; lo++)
                if (Interrupt(Events[lo].Kind)) return null;
            return sample;
        }

        internal string FpsAt(DateTime utc)
        {
            int lo = 0, hi = Fps.Length;
            while (lo < hi)
            {
                int m = (lo + hi) / 2;
                if (Fps[m].End <= utc.Ticks) lo = m + 1; else hi = m;
            }
            if (lo == Fps.Length || Fps[lo].Start > utc.Ticks) return "—";
            return Fps[lo].Rate.ToString("0.#") + (Fps[lo].Source == FpsSource.Submitted ? "  FPS*" : "  FPS");
        }
    }
}
