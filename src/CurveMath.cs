using System;
using System.Collections.Generic;

namespace FanClock
{
    // Firmware order: temperatures first, then the corresponding duty percentages.
    internal static class CurveMath
    {
        internal static bool Valid(int[] p)
        {
            if (p == null || p.Length != 16) return false;
            for (int i = 0; i < 8; i++)
                if (p[i] < 20 || p[i] > 100 || p[i+8] < 0 || p[i+8] > 100 ||
                    i > 0 && (p[i] <= p[i-1] || p[i+8] < p[i+7])) return false;
            return true;
        }

        private static double End(double h, double next, double slope, double other)
        {
            return Math.Max(0, Math.Min(3 * slope, ((2*h + next)*slope - h*other) / (h + next)));
        }

        // PCHIP on monotone data: weighted harmonic interior slopes, limited ends.
        private static void Fill(int[] p, List<int> keys)
        {
            int n = keys.Count - 1;
            if (n < 1) return;
            var h = new double[n];
            var d = new double[n];
            var m = new double[n+1];
            for (int i = 0; i < n; i++)
            {
                int a = keys[i], b = keys[i+1];
                h[i] = p[b] - p[a];
                d[i] = (p[b+8] - p[a+8]) / h[i];
            }
            if (n == 1) m[0] = m[1] = d[0];
            else
            {
                m[0] = End(h[0], h[1], d[0], d[1]);
                m[n] = End(h[n-1], h[n-2], d[n-1], d[n-2]);
                for (int i = 1; i < n; i++)
                {
                    if (d[i-1] == 0 || d[i] == 0) continue;
                    double a = 2*h[i] + h[i-1], b = h[i] + 2*h[i-1];
                    m[i] = (a+b) / (a/d[i-1] + b/d[i]);
                }
            }
            for (int i = 0; i < n; i++)
            {
                int a = keys[i], b = keys[i+1];
                for (int j = a+1; j < b; j++)
                {
                    double y;
                    if (n == 1)
                        y = p[a+8] + (p[b+8] - p[a+8]) * (p[j] - p[a]) / (double)(p[b] - p[a]);
                    else
                    {
                        double t = (p[j] - p[a]) / h[i], u = 1-t;
                        y = p[a+8] + (p[b+8]-p[a+8])*t*t*(1+2*u) + h[i]*t*u*(u*m[i]-t*m[i+1]);
                    }
                    p[j+8] = Math.Max(p[a+8], Math.Min(p[b+8], (int)Math.Round(y, MidpointRounding.AwayFromZero)));
                }
            }
        }

        internal static void SmoothSelected(int[] points, int selected, int locks)
        {
            if (!Valid(points) || (selected & (selected-1)) == 0) return;
            var keys = new List<int>();
            for (int i = 0; i < 8; i++)
            {
                int bit = 1 << i;
                if (((selected | locks) & bit) == 0) continue;
                if (keys.Count == 0 && (selected & bit) == 0) continue;
                keys.Add(i);
                if ((locks & bit) != 0)
                {
                    Fill(points, keys);
                    keys.Clear();
                    keys.Add(i);
                }
                if ((selected >> (i+1)) == 0) break;
            }
            Fill(points, keys);
        }
    }

    internal sealed class CurveEdit
    {
        internal readonly int[] Points;
        private readonly Stack<int[]> undo = new Stack<int[]>();
        internal int Locks { get; private set; }
        internal bool CanUndo { get { return undo.Count != 0; } }
        internal CurveEdit(int[] points) { Points = points; }
        internal bool Locked(int i) { return (Locks & (1 << i)) != 0; }
        private void Remember()
        {
            var before = new int[17];
            Points.CopyTo(before, 0);
            before[16] = Locks;
            undo.Push(before);
        }
        internal void Undo()
        {
            if (!CanUndo) return;
            var before = undo.Pop();
            Array.Copy(before, Points, 16);
            Locks = before[16];
        }
        internal void ToggleLock(int i) { Remember(); Locks ^= 1 << i; }
        internal bool Move(int i, int x, int y, bool remember)
        {
            if (Locked(i)) return false;
            x = Math.Max(i == 0 ? 20 : Points[i-1]+1, Math.Min(i == 7 ? 100 : Points[i+1]-1, x));
            y = Math.Max(i == 0 ? 0 : Points[i+7], Math.Min(i == 7 ? 100 : Points[i+9], y));
            if (x == Points[i] && y == Points[i+8]) return false;
            if (remember) Remember();
            Points[i] = x;
            Points[i+8] = y;
            return true;
        }
        internal void SmoothSelected(int selected)
        {
            if ((selected & (selected-1)) == 0) return;
            Remember();
            CurveMath.SmoothSelected(Points, selected, Locks);
        }
        internal void EraseCurve(int[] baseline)
        {
            Remember();
            Locks = 0;
            if (baseline == null) CurveMath.SmoothSelected(Points, 129, 0);
            else Array.Copy(baseline, Points, 16);
        }
    }
}
