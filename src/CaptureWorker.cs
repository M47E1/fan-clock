using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace FanClock
{
    // Serialize focus/power boundaries with sensor polls. No sampling on the UI thread.
    internal sealed class CaptureWorker : IDisposable
    {
        private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        private readonly BlockingCollection<Action<Exception>> commands = new BlockingCollection<Action<Exception>>();
        private readonly object lifetime = new object();
        private Exception stopped;
        private readonly Thread thread;
        private readonly string directory;
        private readonly ISensorProvider sensors;
        private readonly IFrameEventSource frames;
        private HistoryStore history;
        private CaptureEngine engine;
        private bool sleeping;
        private int generation, applied;
        private FocusSpan foreground;
        internal event Action<HardwareSnapshot> Sample;
        internal event Action<FrameReadout, string> Frames;
        internal event Action<string> Error;
        internal event Action<HistoryStore> Ready;
        internal HardwareTelemetry Telemetry { get { return sensors as HardwareTelemetry; } }

        internal Task ClearHistory()
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Enqueue(failure => {
                if (failure != null) { done.TrySetException(failure); return; }
                try { engine.ClearHistory(); done.TrySetResult(true); }
                catch (Exception e) { done.TrySetException(e); }
            });
            return done.Task;
        }

        internal CaptureWorker(string folder = null, ISensorProvider hardware = null, IFrameEventSource events = null)
        {
            directory = folder ?? Path.Combine(SettingsStore.Folder, "history");
            sensors = hardware ?? new HardwareTelemetry();
            frames = events ?? new PresentMonBridge();
            thread = new Thread(Run) { IsBackground = true, Name = "FanClock.Capture" };
        }
        internal void Start() { thread.Start(); }

        private void Enqueue(Action<Exception> command)
        {
            lock (lifetime)
            {
                if (stopped == null) commands.Add(command);
                else command(stopped);
            }
        }

        // Called under lifetime. A hung sampler must not hold queued UI requests
        // hostage during shutdown; only the worker may dispose a live queue.
        private void StopAccepting(Exception cause)
        {
            stopped = cause ?? stopped ?? new ObjectDisposedException("CaptureWorker");
            commands.CompleteAdding();
            Action<Exception> pending;
            while (commands.TryTake(out pending)) pending(stopped);
        }

        internal void Change(GameSession game, bool manual, EventKind boundary, long? eventTicks = null)
        {
            int version = ++generation;
            long now = FrameMetrics.NowTicks(), mono = eventTicks ?? now;
            var utc = DateTime.UtcNow.AddTicks(mono - now);
            // Publish the cutoff before queuing: a native drain may still be in flight.
            // Separate spans keep rapid out/back transitions from overwriting it.
            if (foreground != null) foreground.Close(mono);
            var next = foreground = game == null ? null : new FocusSpan();
            Enqueue(failure => {
                if (failure != null) return;
                applied = version;
                if (boundary == EventKind.Wake)
                {
                    history.Log(utc, boundary);
                    sleeping = false;
                    return;
                }
                if (engine.HasTarget || boundary == EventKind.Sleep) engine.Pause(utc, mono, boundary);
                engine.Span = next;
                sleeping = boundary == EventKind.Sleep;
                if (!sleeping && next != null && next.End == long.MaxValue) engine.Focus(game, utc, mono, manual);
            });
        }

        private void Post(Action action)
        {
            if (!ui.HasShutdownStarted) ui.BeginInvoke(DispatcherPriority.Background, action);
        }

        private void Run()
        {
            Exception failure = null;
            try
            {
                using (Telemetry)
                using (frames)
                using (history = new HistoryStore(directory))
                {
                    engine = new CaptureEngine(sensors, frames, history);
                    if (Ready != null) Post(delegate { Ready(history); });
                    engine.HardwareUpdated += s => { if (Sample != null) Post(delegate { Sample(s); }); };
                    engine.FramesUpdated += f => {
                        if (Frames == null) return;
                        int version = applied;
                        string reason = engine.UnavailableReason;
                        Post(delegate { if (version == generation) Frames(f, reason); });
                    };
                    int timeout = 0;
                    while (!commands.IsCompleted)
                    {
                        Action<Exception> command;
                        if (commands.TryTake(out command, timeout))
                        {
                            command(null);
                            // Process any queued boundaries before the next poll, including after resume.
                            timeout = sleeping ? Timeout.Infinite : 0;
                            continue;
                        }
                        if (commands.IsCompleted) break;
                        engine.Tick(DateTime.UtcNow, FrameMetrics.NowTicks());
                        long remaining = engine.NextTick - FrameMetrics.NowTicks();
                        timeout = (int)Math.Max(0, (remaining + 9999) / TimeSpan.TicksPerMillisecond);
                    }
                    if (engine.HasTarget) engine.Pause(DateTime.UtcNow, FrameMetrics.NowTicks(), EventKind.Background);
                }
            }
            catch (Exception e)
            {
                failure = new InvalidOperationException("采集线程已停止：" + e.Message, e);
                if (Error != null) Post(delegate { Error(failure.Message); });
            }
            finally
            {
                lock (lifetime)
                {
                    StopAccepting(failure);
                    commands.Dispose();
                }
            }
        }

        public void Dispose()
        {
            lock (lifetime)
            {
                if (stopped != null) return;
                StopAccepting(null);
                if ((thread.ThreadState & ThreadState.Unstarted) != 0)
                {
                    commands.Dispose();
                    frames.Dispose();
                    return;
                }
            }
            thread.Join(2000); // background worker retains ownership of its queue on timeout
        }
    }
}
