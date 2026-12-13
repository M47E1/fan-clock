using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace FanClock
{
    public enum EventKind : byte { SessionSwitch, SourceChange, Anomaly, Sleep, Wake, Background, Gap, Foreground }
    public struct HistoryEvent { public DateTime TimestampUtc; public EventKind Kind; }

    internal sealed class FrameBlock
    {
        internal GameSession Session;
        internal Guid Segment;
        internal FpsSource Source;
        internal long Origin, Start, End;
        internal uint[] Offsets;

        // Retain only complete endpoints in the requested half-open range.
        internal bool Clip(long from, long to)
        {
            if (Start >= to || End <= from) return false;
            if (Start >= from && End <= to) return true;
            Start = Math.Max(Start, from);
            End = Math.Min(End, to);
            int first = 0, last = Offsets.Length;
            while (first < last && Origin + Offsets[first] < Start) first++;
            while (last > first && Origin + Offsets[last - 1] >= End) last--;
            var slice = new uint[last - first];
            Array.Copy(Offsets, first, slice, 0, slice.Length);
            Offsets = slice;
            return true;
        }
    }

    // Single writer, concurrent snapshot readers. Never yield under the lock to caller code.
    public sealed class HistoryStore : IDisposable
    {
        private const long Chunk = 5 * TimeSpan.TicksPerMinute;
        private const long HardwareLife = TimeSpan.TicksPerDay, FrameLife = 6 * TimeSpan.TicksPerHour;
        private const int Slots = 600, SlotSize = 8 + 8 + 1 + 6 * (8 + 1 + 1), EventSize = 9;
        private const int Capacity = 16384;
        private readonly object gate = new object();
        private readonly string root;
        private readonly Func<DateTime> clock;
        private readonly uint[] pending = new uint[Capacity];
        private readonly byte[] buffer = new byte[Capacity * 4];
        private FrameBlock current;
        private GameSession lastSession;
        private FpsSource lastSource;
        private int used;
        private long rotated = -1, lastFrame = -1, confirmed;
        private long hardwareOrigin = -1, nextSlot, appendLength;
        private string appendPath;

        public HistoryStore(string directory, Func<DateTime> utcNow = null)
        {
            root = Directory.CreateDirectory(directory).FullName;
            clock = utcNow ?? (() => DateTime.UtcNow);
            Rotate();
        }

        internal static long Ticks(DateTime utc)
        {
            if (utc.Kind != DateTimeKind.Utc) throw new ArgumentException("Expected UTC");
            return utc.Ticks;
        }
        internal static DateTime Utc(long ticks) { return new DateTime(ticks, DateTimeKind.Utc); }
        private static long Bucket(long t) { return t - t % Chunk; }
        private string FileFor(char kind, long t)
        {
            return Path.Combine(root, "fc1-" + kind + "-" + Bucket(t).ToString("D19", CultureInfo.InvariantCulture) + ".bin");
        }

        private long CheckClock()
        {
            long now = Ticks(clock());
            if (Bucket(now) != rotated) Prune(now);
            return now;
        }
        public void Rotate() { lock (gate) Prune(Ticks(clock())); }

        // ReplaceFile demands ACL merge rights that a normal restricted process may lack.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string source, string destination, uint flags);

        // Only recognized, canonical FanClock chunks in our own directory, never the directory itself.
        internal void Clear()
        {
            lock (gate)
            {
                current = null;
                lastSession = null;
                hardwareOrigin = -1;
                appendPath = null;
                lastFrame = -1;
                used = 0;
                confirmed = 0;
                Prune(Ticks(clock()), true);
            }
        }

        private void Prune(long now, bool clear = false)
        {
            foreach (string file in Directory.EnumerateFiles(root, "fc1-?-*.bin*"))
            {
                bool interrupted = file.EndsWith(".bin.trim", StringComparison.Ordinal);
                string path = interrupted ? file.Substring(0, file.Length - 5) : file;
                string name = Path.GetFileNameWithoutExtension(path);
                long origin;
                if (name.Length != 25 || "hef".IndexOf(name[4]) < 0 ||
                    !long.TryParse(name.Substring(6), NumberStyles.None, CultureInfo.InvariantCulture, out origin) ||
                    origin > DateTime.MaxValue.Ticks || path != FileFor(name[4], origin)) continue;
                if (interrupted || clear) { File.Delete(file); continue; }
                long cutoff = now - (name[4] == 'f' ? FrameLife : HardwareLife);
                if (origin >= cutoff) continue;
                if (origin + Chunk <= cutoff) File.Delete(path);
                else if (name[4] == 'f')
                {
                    var keep = ReadBlocks(path, origin, cutoff, long.MaxValue, new byte[Capacity * 4]).ToList();
                    if (keep.Count == 0) { File.Delete(path); continue; }
                    string tmp = path + ".trim";
                    using (var writer = new BinaryWriter(File.Create(tmp)))
                        foreach (var b in keep) WriteBlock(writer, b, b.Offsets.Length, cutoff);
                    if (!MoveFileEx(tmp, path, 1 | 8))
                    {
                        int code = Marshal.GetLastWin32Error();
                        File.Delete(tmp);
                        throw new IOException("Frame trim failed: Win32=" + code);
                    }
                }
                else TrimFixed(path, name[4] == 'h', cutoff);
            }
            rotated = Bucket(now);
        }

        private static void TrimFixed(string path, bool hardware, long cutoff)
        {
            int size = hardware ? SlotSize : EventSize, kept = 0;
            byte[] bytes = File.ReadAllBytes(path);
            for (int i = 0; i + size <= bytes.Length; i += size)
            {
                if (BitConverter.ToInt64(bytes, i) < cutoff) { Array.Clear(bytes, i, size); continue; }
                if (!hardware) Buffer.BlockCopy(bytes, i, bytes, kept, size);
                kept += size;
            }
            if (kept == 0) { File.Delete(path); return; }
            if (!hardware) Array.Resize(ref bytes, kept);
            File.WriteAllBytes(path, bytes);
        }

        public void Append(HardwareSnapshot snapshot)
        {
            lock (gate)
            {
                long t = Ticks(snapshot.TimestampUtc);
                if (t < CheckClock() - HardwareLife) return;
                bool anomaly = false;
                using (var file = File.Open(FileFor('h', t), FileMode.OpenOrCreate, FileAccess.ReadWrite))
                using (var w = new BinaryWriter(file))
                {
                    // UTC identifies the chunk, not the slot. Keep real timestamps and append
                    // in capture order, even if jitter puts 601 readings in one 5-minute file.
                    if (hardwareOrigin != Bucket(t) || file.Length == 0)
                    {
                        nextSlot = file.Length / SlotSize;
                        var stamp = new byte[8];
                        while (nextSlot > 0)
                        {
                            file.Position = (nextSlot - 1) * SlotSize;
                            if (file.Read(stamp, 0, 8) == 8 && BitConverter.ToInt64(stamp, 0) != 0) break;
                            nextSlot--;
                        }
                        if (file.Length == 0) file.SetLength(Slots * SlotSize);
                        hardwareOrigin = Bucket(t);
                    }
                    file.Position = nextSlot * SlotSize;
                    w.Write(t);
                    w.Write(snapshot.MonoMs);
                    w.Write((byte)snapshot.GpuState);
                    foreach (Reading r in snapshot.Metrics())
                    {
                        w.Write(r.Value ?? double.NaN);
                        w.Write((byte)r.Source);
                        w.Write((byte)r.Quality);
                        anomaly |= r.Quality == SampleQuality.Anomaly;
                    }
                    nextSlot++;
                }
                if (anomaly) Log(snapshot.TimestampUtc, EventKind.Anomaly);
            }
        }

        public void Log(DateTime utc, EventKind kind)
        {
            lock (gate)
            {
                if (current != null && (kind == EventKind.Sleep || kind == EventKind.Background || kind == EventKind.Gap))
                    EndSegment(utc);
                long t = Ticks(utc);
                if (t < CheckClock() - HardwareLife) return;
                using (var w = new BinaryWriter(new FileStream(FileFor('e', t), FileMode.Append, FileAccess.Write)))
                {
                    w.Write(t);
                    w.Write((byte)kind);
                }
            }
        }

        private static Reading ReadMetric(BinaryReader r)
        {
            return new Reading(r.ReadDouble(), (SensorSource)r.ReadByte(), (SampleQuality)r.ReadByte());
        }

        private IEnumerable<long> Chunks(char kind, long from, long to, CancellationToken stop)
        {
            for (long origin = Bucket(from); origin < to; origin += Chunk)
            {
                stop.ThrowIfCancellationRequested();
                if (File.Exists(FileFor(kind, origin))) yield return origin;
            }
        }

        public IEnumerable<HardwareSnapshot> Hardware(DateTime start, DateTime end, CancellationToken stop = default(CancellationToken))
        {
            lock (gate) return ReadHardware(start, end, stop).ToArray();
        }

        private IEnumerable<HardwareSnapshot> ReadHardware(DateTime start, DateTime end, CancellationToken stop)
        {
            long now = CheckClock(), from = Math.Max(Ticks(start), now - HardwareLife), to = Math.Min(Ticks(end), now + 1);
            foreach (long origin in Chunks('h', from, to, stop))
            using (var r = new BinaryReader(File.OpenRead(FileFor('h', origin))))
            {
                while (r.BaseStream.Position + SlotSize <= r.BaseStream.Length)
                {
                    long t = r.ReadInt64();
                    if (t == 0 || t < from || t >= to) { r.BaseStream.Position += SlotSize - 8; continue; }
                    yield return new HardwareSnapshot { TimestampUtc = Utc(t), MonoMs = r.ReadInt64(), GpuState = (GpuState)r.ReadByte(),
                        CpuTempC = ReadMetric(r), CpuPowerW = ReadMetric(r), CpuFanRpm = ReadMetric(r),
                        GpuTempC = ReadMetric(r), GpuPowerW = ReadMetric(r), GpuFanRpm = ReadMetric(r) };
                }
            }
        }

        public IEnumerable<HistoryEvent> Events(DateTime start, DateTime end, CancellationToken stop = default(CancellationToken))
        {
            lock (gate) return ReadEvents(start, end, stop).ToArray();
        }

        private IEnumerable<HistoryEvent> ReadEvents(DateTime start, DateTime end, CancellationToken stop)
        {
            long now = CheckClock(), from = Math.Max(Ticks(start), now - HardwareLife), to = Math.Min(Ticks(end), now + 1);
            foreach (long origin in Chunks('e', from, to, stop))
            using (var r = new BinaryReader(File.OpenRead(FileFor('e', origin))))
                while (r.BaseStream.Position + EventSize <= r.BaseStream.Length)
                {
                    long t = r.ReadInt64();
                    var kind = (EventKind)r.ReadByte();
                    if (t >= from && t < to) yield return new HistoryEvent { TimestampUtc = Utc(t), Kind = kind };
                }
        }

        public void BeginSegment(GameSession session, FpsSource source, DateTime utc)
        {
            lock (gate)
            {
                if (session == null) throw new ArgumentNullException("session");
                if (current != null) EndSegment(utc);
                long t = Ticks(utc);
                if (!session.Equals(lastSession)) Log(utc, EventKind.SessionSwitch);
                if (lastSession != null && source != lastSource) Log(utc, EventKind.SourceChange);
                Log(utc, EventKind.Foreground);
                lastSession = session;
                lastSource = source;
                current = new FrameBlock { Session = session, Segment = Guid.NewGuid(), Source = source,
                    Origin = Bucket(t), Start = t, Offsets = pending };
                lastFrame = t - 1;
                confirmed = t;
            }
        }

        public void AddFrame(DateTime utc)
        {
            long t = Ticks(utc);
            lock (gate)
            {
                if (current == null || t < current.Start || t <= lastFrame) throw new InvalidOperationException("Frame outside ordered segment");
                if (used == Capacity || t >= current.Origin + Chunk) FlushThrough(utc);
                pending[used++] = (uint)(t - current.Origin);
                lastFrame = t;
            }
        }

        internal void ConfirmThrough(DateTime utc)
        {
            lock (gate) if (current != null) confirmed = Math.Max(confirmed, Ticks(utc));
        }

        // Only seal batches when no more events before this watermark can arrive.
        public void FlushThrough(DateTime endExclusive)
        {
            lock (gate)
            {
                long end = Ticks(endExclusive);
                if (current == null || end < current.Start || end <= lastFrame) throw new InvalidOperationException("Invalid watermark");
                confirmed = Math.Max(confirmed, end);
                long cutoff = CheckClock() - FrameLife;
                while (current.Start < end)
                {
                    current.End = Math.Min(current.Origin + Chunk, end);
                    if (current.End > cutoff) AppendBlock(cutoff);
                    used = 0;
                    current.Start = current.End;
                    current.Origin = Bucket(current.Start);
                }
            }
        }

        public void EndSegment(DateTime endExclusive)
        {
            lock (gate)
            {
                long end = Ticks(endExclusive);
                // A delayed foreground notification can predate the entire pending
                // block, even after a new source/chain was observed during a drain.
                if (current != null && end <= current.Start)
                {
                    current = null;
                    used = 0;
                    lastFrame = -1;
                    confirmed = 0;
                    return;
                }
                if (current != null && end <= lastFrame)
                {
                    while (used > 0 && current.Origin + pending[used - 1] >= end) used--;
                    lastFrame = used > 0 ? current.Origin + pending[used - 1] : current.Start - 1;
                }
                FlushThrough(endExclusive);
                current = null;
            }
        }

        // Block header amortizes session identity. Payload = uint32 ticks since 5-minute UTC boundary.
        private void WriteBlock(BinaryWriter w, FrameBlock b, int count, long cutoff)
        {
            int first = 0;
            while (first < count && b.Origin + b.Offsets[first] < cutoff) first++;
            w.Write(Math.Max(cutoff, b.Start));
            w.Write(b.End);
            w.Write(b.Segment.ToByteArray());
            w.Write(b.Session.SessionId.ToByteArray());
            w.Write(b.Session.Pid);
            w.Write(b.Session.ProcessStartUtc.Ticks);
            w.Write(b.Session.ProcessName);
            w.Write((byte)b.Source);
            w.Write(count - first);
            int length = (count - first) * 4;
            Buffer.BlockCopy(b.Offsets, first * 4, buffer, 0, length);
            w.Write(buffer, 0, length);
        }

        // One parser for recovery and playback. A short final record is never a frame.
        private static FrameBlock ReadBlock(BinaryReader r, long origin, byte[] scratch)
        {
            try
            {
                if (r.BaseStream.Length - r.BaseStream.Position < 66) return null;
                var b = new FrameBlock { Origin = origin, Start = r.ReadInt64(), End = r.ReadInt64() };
                if (b.Start < origin || b.End > origin + Chunk || b.Start >= b.End) return null;
                b.Segment = new Guid(r.ReadBytes(16));
                Guid id = new Guid(r.ReadBytes(16));
                int pid = r.ReadInt32();
                DateTime start = Utc(r.ReadInt64());
                b.Session = new GameSession(id, r.ReadString(), pid, start);
                b.Source = (FpsSource)r.ReadByte();
                int count = r.ReadInt32();
                if (b.Source > FpsSource.Submitted || count < 0 || count > Capacity) return null;
                if (r.Read(scratch, 0, count * 4) != count * 4) return null;
                b.Offsets = new uint[count];
                Buffer.BlockCopy(scratch, 0, b.Offsets, 0, count * 4);
                return b;
            }
            catch (EndOfStreamException) { return null; }
            catch (ArgumentException) { return null; }
            catch (FormatException) { return null; }
        }

        private static IEnumerable<FrameBlock> ReadBlocks(string path, long origin, long from, long to, byte[] readBuffer)
        {
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                FrameBlock b;
                while ((b = ReadBlock(r, origin, readBuffer)) != null)
                    if (b.Clip(from, to)) yield return b;
            }
        }

        private static long CompleteLength(FileStream file, long origin)
        {
            long validEnd = 0;
            var scratch = new byte[Capacity * 4];
            using (var r = new BinaryReader(file, System.Text.Encoding.UTF8, true))
            {
                FrameBlock b;
                while ((b = ReadBlock(r, origin, scratch)) != null)
                {
                    long previous = b.Start - 1;
                    foreach (uint offset in b.Offsets)
                    {
                        long t = origin + offset;
                        if (t <= previous || t >= b.End) return validEnd;
                        previous = t;
                    }
                    validEnd = file.Position;
                }
            }
            return validEnd;
        }

        private void AppendBlock(long cutoff)
        {
            string path = FileFor('f', current.Origin);
            bool known = appendPath == path;
            appendPath = null; // even a failed Flush/Dispose must invalidate the fast path
            using (var file = File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite))
            using (var w = new BinaryWriter(file))
            {
                if (file.Length > 0 && (!known || file.Length != appendLength))
                {
                    long valid = CompleteLength(file, current.Origin);
                    if (valid < file.Length) file.SetLength(valid);
                }
                file.Position = file.Length;
                WriteBlock(w, current, used, cutoff);
                appendLength = file.Position;
            }
            appendPath = path;
        }

        internal List<FrameBlock> Frames(DateTime start, DateTime end, out DateTime effectiveStart, out DateTime effectiveEnd,
            CancellationToken stop = default(CancellationToken))
        {
            lock (gate)
            {
                long now = CheckClock(), from = Math.Max(Ticks(start), now - FrameLife), to = Math.Min(Ticks(end), now + 1);
                effectiveStart = Utc(from);
                effectiveEnd = Utc(Math.Max(from, to));
                var result = new List<FrameBlock>();
                var readBuffer = new byte[Capacity * 4];
                if (from < to)
                    foreach (long origin in Chunks('f', from, to, stop)) result.AddRange(ReadBlocks(FileFor('f', origin), origin, from, to, readBuffer));
                long tailEnd = Math.Max(confirmed, lastFrame + 1);
                if (current != null && from < to && tailEnd > current.Start && from < tailEnd && to > current.Start)
                {
                    var tail = new FrameBlock { Session = current.Session, Segment = current.Segment, Source = current.Source,
                        Origin = current.Origin, Start = current.Start, End = tailEnd, Offsets = new uint[used] };
                    Array.Copy(pending, tail.Offsets, used);
                    if (tail.Clip(from, to)) result.Add(tail);
                }
                return result;
            }
        }

        public List<Selection> Select(DateTime start, DateTime end)
        {
            DateTime from, to;
            return Select(start, end, out from, out to);
        }

        internal List<Selection> Select(DateTime start, DateTime end, out DateTime from, out DateTime to)
        {
            return Selection.Compute(Frames(start, end, out from, out to));
        }

        public void Dispose()
        {
            lock (gate) if (current != null) EndSegment(Utc(Math.Max(confirmed, lastFrame + 1)));
        }
    }
}
