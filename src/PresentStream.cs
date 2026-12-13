using System;
using System.Collections.Generic;

namespace FanClock
{
    // Optional guarantees beyond ordered delivery. Until is exclusive; null means
    // that a poll conveys no proof beyond the events it returned.
    public interface IFrameDelivery
    {
        long? UntilExclusive { get; }
        ulong? SwapChain { get; }
    }

    internal struct PresentRow
    {
        internal ulong Chain;
        internal long Time, Delay;
    }

    // Count each chain over the whole poll, not over disjoint runs within a poll.
    internal sealed class PresentStream
    {
        private const long Stale = TimeSpan.TicksPerSecond / 2;
        private sealed class Activity
        {
            internal int Count, First, Last;
            internal long Seen = -1;
            internal bool Displayed;
        }
        private readonly List<PresentRow> rows = new List<PresentRow>(256);
        private readonly Dictionary<ulong,Activity> activity = new Dictionary<ulong,Activity>();
        private readonly List<ulong> expired = new List<ulong>();
        internal ulong? Primary { get; private set; }
        internal bool Received { get; private set; }

        internal void Reset() { Primary = null; rows.Clear(); activity.Clear(); }

        private void Deliver(ulong chain, Action<long,FpsSource> emit)
        {
            Primary = chain;
            var a = activity[chain];
            for (int i = a.First; i <= a.Last; i++)
            {
                var row = rows[i];
                if (row.Chain != chain || (a.Displayed && row.Delay < 0)) continue;
                emit(a.Displayed ? row.Time + row.Delay : row.Time, a.Displayed ? FpsSource.Displayed : FpsSource.Submitted);
            }
        }

        internal bool Drain(Func<List<PresentRow>,int> consume, Action<long,FpsSource> emit)
        {
            rows.Clear();
            Received = false;
            bool ok = true;
            for (int i = 0; i < 64; i++)
            {
                int count = consume(rows);
                if (count < 0) { ok = false; break; } // deliver earlier good batches before the gap
                if (count == 0) break; // a short nonempty batch is NOT end-of-stream
                Received = true;
            }
            if (rows.Count == 0) return ok;
            ulong winner = rows[0].Chain;
            int best = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                Activity a;
                if (!activity.TryGetValue(row.Chain, out a)) activity[row.Chain] = a = new Activity();
                if (a.Count++ == 0) a.First = i;
                a.Last = i;
                a.Displayed |= row.Delay >= 0;
                if (a.Count >= best) { best = a.Count; winner = row.Chain; }
            }

            long now = rows[rows.Count - 1].Time;
            if (!Primary.HasValue)
            {
                // Preserve a disjoint multi-frame splash before the initial game stream.
                var first = activity[rows[0].Chain];
                if (first.Count >= 2 && first.Last < activity[winner].First) Deliver(rows[0].Chain, emit);
            }
            else if (winner != Primary.Value)
            {
                var current = activity[Primary.Value];
                // An active primary yields only to a 2:1 lead. A known auxiliary
                // must wait out a missed poll; a fresh multi-frame replacement need not.
                if (current.Count > 0 ? best < 2 * current.Count :
                    now - current.Seen < Stale && (activity[winner].Seen >= 0 || best < 2))
                    winner = Primary.Value;
            }
            if (activity[winner].Count > 0) Deliver(winner, emit);

            expired.Clear();
            foreach (var pair in activity)
            {
                var a = pair.Value;
                if (a.Count > 0) a.Seen = rows[a.Last].Time;
                else if (pair.Key != Primary && now - a.Seen >= 4 * Stale) expired.Add(pair.Key);
                a.Count = 0;
            }
            foreach (ulong chain in expired) activity.Remove(chain);
            return ok;
        }
    }
}
