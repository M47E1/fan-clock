using System;
using System.Threading;

namespace FanClock
{
    internal sealed class FocusSpan
    {
        private long end = long.MaxValue;
        internal long End { get { return Interlocked.Read(ref end); } }
        internal void Close(long ticks) { Interlocked.Exchange(ref end, ticks); }
    }

    // All boundaries use QPC ticks. UTC is sampled once per successful attachment
    // and used only to project those intervals onto the local history timeline.
    public sealed class CaptureEngine
    {
        private const long Second = TimeSpan.TicksPerSecond, FramePeriod = Second / 5, SensorPeriod = Second / 2;
        private readonly ISensorProvider sensors;
        private readonly IFrameEventSource frames;
        private readonly IFrameDelivery delivery;
        private readonly HistoryStore history;
        private readonly FrameMetrics metrics = new FrameMetrics();
        private readonly Func<long> monoNow;
        private readonly Func<DateTime> utcNow;
        private readonly Func<GpuState> power;
        private GameSession desired;
        private DateTime anchorUtc;
        private long anchor, latest, confirmed, retryAt, nextFrame = -1, nextSensor = -1;
        private FpsSource? source;
        private ulong? chain;
        private Reading[] previous;
        public event Action<HardwareSnapshot> HardwareUpdated;
        public event Action<FrameReadout> FramesUpdated;
        public bool Tracking { get; private set; }
        public string UnavailableReason { get; private set; }
        internal bool HasTarget { get { return desired != null; } }
        internal FocusSpan Span;
        private long Cutoff(long end) { return Span == null ? end : Math.Min(end, Span.End); }
        internal long NextTick { get { return Math.Min(nextFrame, nextSensor); } }

        public CaptureEngine(ISensorProvider sensors, IFrameEventSource frames, HistoryStore history,
            Func<long> monotonic = null, Func<DateTime> wallClock = null, Func<GpuState> gpuState = null)
        {
            this.sensors = sensors;
            this.frames = frames;
            this.history = history;
            delivery = frames as IFrameDelivery;
            monoNow = monotonic ?? FrameMetrics.NowTicks;
            utcNow = wallClock ?? (() => DateTime.UtcNow);
            power = gpuState;
            // PresentMonBridge also guards the individual native calls and every drain.
            var hw = sensors as HardwareTelemetry;
            if (power == null && hw != null && !(frames is PresentMonBridge)) power = hw.PowerState;
        }

        private void ResetAnchor()
        {
            source = null;
            chain = null;
            anchor = confirmed = monoNow();
            latest = anchor - 1;
            anchorUtc = utcNow();
        }
        internal void ClearHistory()
        {
            history.Clear();
            ResetAnchor();
        }

        private bool Safe()
        {
            if (power == null || power() != GpuState.SleepingD3) return true;
            UnavailableReason = PresentMonBridge.Sleeping;
            return false;
        }

        public bool Focus(GameSession target, DateTime utc, long monoTicks, bool manualLock = false)
        {
            if (HasTarget) Pause(utc, monoTicks, EventKind.Background);
            if (!manualLock && !GameSession.CanAutoTarget(target.ProcessName)) return false;
            desired = target;
            return Connect();
        }

        private bool Connect()
        {
            UnavailableReason = null;
            // TryStart revalidates the original PID and creation time on every retry.
            if (!Safe() || !frames.TryStart(desired))
            {
                UnavailableReason = UnavailableReason ?? frames.UnavailableReason;
                retryAt = monoNow() + 2 * Second;
                return false;
            }
            ResetAnchor(); // never bill time spent waiting in the queue or opening the session
            Tracking = true;
            return true;
        }

        private DateTime Project(long ticks) { return anchorUtc.AddTicks(Math.Max(0, ticks - anchor)); }

        private void Accept(long ticks, FpsSource mode)
        {
            if (ticks <= latest) return;
            ulong? nextChain = delivery == null ? null : delivery.SwapChain;
            if (source != mode || nextChain != chain)
            {
                // PresentMon's first consume skips to the current cursor. Only an
                // explicit delivery guarantee can account for the pre-frame span.
                bool covered = confirmed > anchor || (delivery != null && delivery.UntilExclusive >= ticks);
                long start = !source.HasValue && covered ? anchor : ticks;
                if (source.HasValue && nextChain != chain)
                {
                    history.EndSegment(Project(Math.Min(confirmed, ticks)));
                    if (source == mode) history.Log(Project(ticks), EventKind.SourceChange);
                }
                history.BeginSegment(desired, mode, Project(start));
                metrics.Begin(start, mode);
                source = mode;
                chain = nextChain;
            }
            metrics.Add(ticks);
            history.AddFrame(Project(ticks));
            latest = ticks;
            confirmed = Math.Max(confirmed, latest + 1);
        }

        private bool Drain(long cutoff)
        {
            if (!Safe() || !frames.Drain((t, mode) => { if (t < Cutoff(cutoff)) Accept(t, mode); }))
            {
                UnavailableReason = UnavailableReason ?? frames.UnavailableReason;
                return false;
            }
            // Only an explicit source guarantee can extend an empty tail. A successful
            // ETW poll, even one that returned some frames, is not such a guarantee.
            long? until = delivery == null ? null : delivery.UntilExclusive;
            confirmed = Math.Min(Cutoff(cutoff), Math.Max(confirmed, until ?? confirmed));
            history.ConfirmThrough(Project(confirmed));
            return true;
        }

        private void Disconnect(long end, bool gap)
        {
            var boundary = Project(Math.Min(Cutoff(end), confirmed));
            frames.Stop();
            Tracking = false;
            if (source.HasValue) history.EndSegment(boundary);
            source = null;
            if (gap) history.Log(boundary, EventKind.Gap);
        }

        public void Pause(DateTime utc, long monoTicks, EventKind reason)
        {
            if (reason != EventKind.Background && reason != EventKind.Gap && reason != EventKind.Sleep)
                throw new ArgumentException("Expected a foreground break");
            if (Tracking)
            {
                bool gap = reason == EventKind.Gap || !Drain(monoTicks);
                Disconnect(monoTicks, gap);
                if (reason != EventKind.Gap) history.Log(Project(monoTicks), reason);
            }
            else if (reason == EventKind.Sleep) history.Log(utc, reason);
            desired = null;
            UnavailableReason = null;
        }

        private static bool Due(ref long next, long now, long period, long tolerance = 0)
        {
            if (next < 0) next = now;
            if (now + tolerance < next) return false;
            next += (Math.Max(0, now - next) / period + 1) * period;
            return true;
        }

        public void Tick(DateTime utc, long monoTicks)
        {
            if (Due(ref nextFrame, monoTicks, FramePeriod))
            {
                if (!Tracking && HasTarget && monoTicks >= retryAt) Connect();
                if (Tracking && !Drain(long.MaxValue))
                {
                    Disconnect(long.MaxValue, true);
                    retryAt = monoNow() + 2 * Second;
                }
                if (FramesUpdated != null)
                    FramesUpdated(source.HasValue && monoTicks - confirmed <= Second ?
                        metrics.Read(confirmed) : new FrameReadout());
            }
            if (Due(ref nextSensor, monoTicks, SensorPeriod, Second / 20))
            {
                var s = sensors.Read(utc, monoTicks / TimeSpan.TicksPerMillisecond);
                var readings = s.Metrics();
                if (previous != null)
                    for (int i = 0; i < readings.Length; i++)
                        if (readings[i].Source != previous[i].Source) { history.Log(utc, EventKind.SourceChange); break; }
                previous = readings;
                history.Append(s);
                if (HardwareUpdated != null) HardwareUpdated(s);
            }
        }
    }
}
