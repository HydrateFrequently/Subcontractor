using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>Plain polygon maths, no game types, so it can be tested outside the game.</summary>
    public static class Shape
    {
        public static float Area(IList<float2> p)
        {
            double s = 0;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) s += (double)p[j].x * p[i].y - (double)p[i].x * p[j].y;
            return (float)(s * 0.5);
        }

        public static bool Contains(IList<float2> p, float2 q)
        {
            bool c = false;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
                if (p[i].y > q.y != p[j].y > q.y && q.x < (p[j].x - p[i].x) * (q.y - p[i].y) / (p[j].y - p[i].y) + p[i].x) c = !c;
            return c;
        }

        /// <summary>Inside the outline, or at most slack metres outside of it.</summary>
        public static bool Within(IList<float2> p, float2 q, float slack)
        {
            if (Contains(p, q)) return true;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
            {
                float2 d = p[i] - p[j];
                float t = math.lengthsq(d) > 0 ? math.saturate(math.dot(q - p[j], d) / math.lengthsq(d)) : 0;
                if (math.distance(q, p[j] + d * t) <= slack) return true;
            }
            return false;
        }

        /// <summary>First point of a line that is outside the outline, or null. Looks every 2 metres, so a notch in the outline is seen too.</summary>
        public static float2? Leaves(IList<float2> p, float2 a, float2 b, float slack)
        {
            int n = math.max(1, (int)math.ceil(math.distance(a, b) / 2f));
            for (int i = 0; i <= n; i++) { var q = math.lerp(a, b, i / (float)n); if (!Within(p, q, slack)) return q; }
            return null;
        }

        /// <summary>Why a circle of the map may not be changed, or null: off the map, or reaching a tile the city does not own (outlines in foreign).</summary>
        public static string Foreign(IList<List<float2>> foreign, float2 c, float r)
        {
            if (math.any(math.abs(c) + r > 7168f)) return "ExceedsCityLimits: outside the map.";
            foreach (var ring in foreign)
            {
                Bounds(ring, out var lo, out var hi);
                if (math.any(c + r < lo) || math.any(c - r > hi)) continue;
                if (Within(ring, c, r)) return $"ExceedsCityLimits: the circle of {r:0} m reaches land that the city does not own.";
            }
            return null;
        }

        /// <summary>A water source may be changed or removed only where the city may change the land: where it is now (its river or sea may
        /// reach far beyond the city), and where it is to go. was is null for a new source, at null for a removal.</summary>
        public static string WaterSource(IList<List<float2>> foreign, (float2 c, float r)? was, (float2 c, float r)? at)
        {
            string no = was.HasValue ? Foreign(foreign, was.Value.c, was.Value.r) : null;
            if (no != null) return no.Replace("the circle of", "this water source, with its circle of") + " Rivers and sea outside the city's own tiles stay as they are.";
            return at.HasValue ? Foreign(foreign, at.Value.c, at.Value.r) : null;
        }

        public static void Bounds(IList<float2> p, out float2 min, out float2 max)
        {
            min = max = p[0];
            foreach (var v in p) { min = math.min(min, v); max = math.max(max, v); }
        }

        /// <summary>Box between two corners, with its sides along dir.</summary>
        public static List<float2> Box(float2 a, float2 b, float2 dir)
        {
            float2 side = new float2(-dir.y, dir.x), d = b - a;
            float2 u = dir * math.dot(d, dir), v = side * math.dot(d, side);
            return new List<float2> { a, a + u, a + u + v, a + v };
        }

        public static List<float2> Circle(float2 c, float r, int n = 32)
        {
            var l = new List<float2>(n);
            for (int i = 0; i < n; i++) { float t = 2f * (float)Math.PI * i / n; l.Add(c + r * new float2((float)Math.Cos(t), (float)Math.Sin(t))); }
            return l;
        }

        /// <summary>Reduces a drawn outline to at most max points.</summary>
        public static List<float2> Simplify(List<float2> p, float tolerance, int max)
        {
            if (p.Count < 4) return new List<float2>(p);
            for (; ; tolerance *= 1.5f)
            {
                // Split at the point farthest from the start, then reduce both halves.
                int far = 0;
                for (int i = 1; i < p.Count; i++) if (math.distancesq(p[i], p[0]) > math.distancesq(p[far], p[0])) far = i;
                var ring = new List<float2>(p) { p[0] };
                var keep = new bool[ring.Count];
                keep[0] = keep[far] = true;
                Reduce(ring, 0, far, tolerance, keep);
                Reduce(ring, far, ring.Count - 1, tolerance, keep);
                var r = new List<float2>();
                for (int i = 0; i < p.Count; i++) if (keep[i]) r.Add(p[i]);
                if (r.Count <= max) return r;
            }
        }

        private static void Reduce(List<float2> p, int a, int b, float tol, bool[] keep)
        {
            float best = tol; int at = -1;
            for (int i = a + 1; i < b; i++)
            {
                float2 d = p[b] - p[a];
                float t = math.lengthsq(d) > 0 ? math.saturate(math.dot(p[i] - p[a], d) / math.lengthsq(d)) : 0;
                float dist = math.distance(p[i], p[a] + d * t);
                if (dist > best) { best = dist; at = i; }
            }
            if (at < 0) return;
            keep[at] = true;
            Reduce(p, a, at, tol, keep);
            Reduce(p, at, b, tol, keep);
        }

        /// <summary>
        /// Splits a triangle into three four-sided shapes: corner, middle of a side, centre, middle of the other side.
        /// A triangle with an extra point on a side looks simpler, but the game then skips most zone blocks: its overlap test fails on a flat corner.
        /// </summary>
        public static IEnumerable<float2[]> Quads(float2[] t)
        {
            float2 centre = (t[0] + t[1] + t[2]) / 3f;
            for (int i = 0; i < 3; i++) yield return new[] { t[i], (t[i] + t[(i + 1) % 3]) * 0.5f, centre, (t[(i + 2) % 3] + t[i]) * 0.5f };
        }

        /// <summary>Leaves out points that are closer than gap to the one before, also across the end.</summary>
        public static List<float2> Spread(IList<float2> p, float gap)
        {
            var r = new List<float2>();
            foreach (var q in p) if (r.Count == 0 || math.distance(r[r.Count - 1], q) >= gap) r.Add(q);
            while (r.Count > 1 && math.distance(r[0], r[r.Count - 1]) < gap) r.RemoveAt(r.Count - 1);
            return r;
        }

        /// <summary>Distance from a point to the nearest border.</summary>
        public static float ToBorder(IList<float2> p, float2 q)
        {
            float best = float.MaxValue;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) best = math.min(best, ToLine(p[j], p[i], q));
            return best;
        }

        public static float ToLine(float2 a, float2 b, float2 q)
        {
            float2 d = b - a;
            return math.distance(q, a + d * math.saturate(math.dot(q - a, d) / math.max(1e-6f, math.lengthsq(d))));
        }

        public enum Cell { Dry, Wet, Stop, Edge }

        /// <summary>All wet cells connected to 0,0. Stop: water, but it does not spread from there. open: it reached an edge, or more than max cells.</summary>
        public static HashSet<int2> Flood(Func<int2, Cell> look, int max, out bool open)
        {
            var seen = new HashSet<int2> { default };
            var wet = new HashSet<int2>();
            var todo = new Queue<int2>();
            todo.Enqueue(default);
            open = false;
            while (todo.Count > 0)
            {
                var c = todo.Dequeue();
                var k = look(c);
                if (k == Cell.Edge) { open = true; continue; }
                if (k != Cell.Wet) continue;
                wet.Add(c);
                if (wet.Count >= max) { open = true; break; }
                foreach (var d in new[] { new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1) }) if (seen.Add(c + d)) todo.Enqueue(c + d);
            }
            return wet;
        }

        private static float Cross(float2 a, float2 b, float2 c) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

        /// <summary>Ear clipping. Returns null when the outline crosses itself.</summary>
        public static List<float2[]> Triangles(IList<float2> poly)
        {
            var p = new List<float2>(poly);
            if (Area(p) < 0) p.Reverse();
            var r = new List<float2[]>();
            while (p.Count > 3)
            {
                bool cut = false;
                for (int i = 0; i < p.Count && !cut; i++)
                {
                    float2 a = p[(i + p.Count - 1) % p.Count], b = p[i], c = p[(i + 1) % p.Count];
                    float turn = Cross(a, b, c);
                    if (turn < 0) continue;
                    bool clear = true;
                    if (turn > 0)
                        foreach (var q in p)
                        {
                            if (q.Equals(a) || q.Equals(b) || q.Equals(c)) continue;
                            if (Cross(a, b, q) >= 0 && Cross(b, c, q) >= 0 && Cross(c, a, q) >= 0) { clear = false; break; }
                        }
                    if (!clear) continue;
                    if (turn > 0) r.Add(new[] { a, b, c });
                    p.RemoveAt(i);
                    cut = true;
                }
                if (!cut) return null;
            }
            if (Cross(p[0], p[1], p[2]) > 0) r.Add(p.ToArray());
            float sum = 0;
            foreach (var t in r) sum += Area(t);
            float want = math.abs(Area(poly));
            return math.abs(sum - want) <= want * 0.01f + 1f ? r : null;
        }
    }
}
