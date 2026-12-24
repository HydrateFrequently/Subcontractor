using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// The land of a survey, from a grid of heights and water: which pieces there are, how flat, and where the water between them is narrowest.
    /// Also the lines of existing highways, simplified. No game types, so it is tested outside the game.
    /// </summary>
    internal static class SurveyMap
    {
        /// <summary>Steeper ground than this needs cuttings or bridges for a highway.</summary>
        private const float kFlat = 0.05f;
        /// <summary>Smaller than this many cells is a rock in the water, not a place for a road.</summary>
        private const int kLeast = 4;

        /// <summary>The samples: x east, y north, step metres apart from lo.</summary>
        public sealed class Grid
        {
            public float2 lo; public float step; public int nx, ny;
            public float[] ground; public bool[] wet;
            public float2 At(int i) => lo + step * new float2(i % nx, i / nx);
            public int Cell(float2 p) { int2 c = (int2)math.round((p - lo) / step); return c.x < 0 || c.y < 0 || c.x >= nx || c.y >= ny ? -1 : c.y * nx + c.x; }
        }

        public sealed class Piece
        {
            public List<float2> outline;
            public float area, flat, highest, lowest;
            public float2 centre;
            /// <summary>The sides of the survey that it reaches: it goes on there.</summary>
            public List<string> on = new List<string>();
            internal List<int> cells = new List<int>(), shore = new List<int>();
        }

        /// <summary>a and b: the shores that face each other. width: of the water between them.</summary>
        public sealed class Gap { public int one, other; public float2 a, b; public float width; public float2 At => (a + b) / 2f; }

        /// <summary>The biggest pieces first, at most so many. of: for each cell its piece, or -1.</summary>
        public static List<Piece> Land(Grid g, int most, int corners, out int[] of)
        {
            int n = g.nx * g.ny;
            var mark = Enumerable.Repeat(-1, n).ToArray();
            var all = new List<Piece>();
            for (int s = 0; s < n; s++)
            {
                if (g.wet[s] || mark[s] >= 0) continue;
                var p = new Piece { highest = float.MinValue, lowest = float.MaxValue }; int id = all.Count;
                all.Add(p); mark[s] = id; p.cells.Add(s);
                for (int k = 0; k < p.cells.Count; k++) foreach (int o in Beside(g, p.cells[k])) if (!g.wet[o] && mark[o] < 0) { mark[o] = id; p.cells.Add(o); }
            }
            var kept = all.Where(p => p.cells.Count >= kLeast).OrderByDescending(p => p.cells.Count).Take(most).ToList();
            var number = all.Select(p => kept.IndexOf(p)).ToArray();
            of = mark.Select(m => m < 0 ? -1 : number[m]).ToArray();
            foreach (var p in kept)
            {
                int flat = 0; float2 sum = 0f;
                foreach (int i in p.cells)
                {
                    float h = g.ground[i], up = 0f; bool shore = false;
                    foreach (int o in Beside(g, i)) { if (g.wet[o]) shore = true; else up = math.max(up, math.abs(g.ground[o] - h) / g.step); }
                    if (shore) p.shore.Add(i);
                    if (up <= kFlat) flat++;
                    p.highest = math.max(p.highest, h); p.lowest = math.min(p.lowest, h); sum += g.At(i);
                    Side(p, i % g.nx == g.nx - 1, "east"); Side(p, i % g.nx == 0, "west"); Side(p, i / g.nx == g.ny - 1, "north"); Side(p, i / g.nx == 0, "south");
                }
                p.area = p.cells.Count * g.step * g.step; p.flat = flat / (float)p.cells.Count; p.centre = sum / p.cells.Count;
                p.outline = Shape.Simplify(Around(g, new HashSet<int>(p.cells)), g.step * 0.6f, corners);
            }
            return kept;
        }

        private static void Side(Piece p, bool there, string side) { if (there && !p.on.Contains(side)) p.on.Add(side); }

        private static IEnumerable<int> Beside(Grid g, int i)
        {
            int x = i % g.nx, y = i / g.nx;
            if (x > 0) yield return i - 1;
            if (x < g.nx - 1) yield return i + 1;
            if (y > 0) yield return i - g.nx;
            if (y < g.ny - 1) yield return i + g.nx;
        }

        /// <summary>The outer border of a piece, as a ring round its cells (each a square round its sample). Lakes inside are left out.</summary>
        private static List<float2> Around(Grid g, HashSet<int> cells)
        {
            // Each open side of a cell is one step along the border with the land on the left; the corners are numbered on a grid one larger.
            int w = g.nx + 1;
            Func<int, int, bool> has = (x, y) => x >= 0 && y >= 0 && x < g.nx && y < g.ny && cells.Contains(y * g.nx + x);
            var next = new Dictionary<int, List<int>>();
            Action<int, int> step = (a, b) => { List<int> l; if (!next.TryGetValue(a, out l)) next[a] = l = new List<int>(); l.Add(b); };
            foreach (int c in cells)
            {
                int x = c % g.nx, y = c / g.nx, q = y * w + x;
                if (!has(x, y - 1)) step(q, q + 1);
                if (!has(x + 1, y)) step(q + 1, q + 1 + w);
                if (!has(x, y + 1)) step(q + 1 + w, q + w);
                if (!has(x - 1, y)) step(q + w, q);
            }
            // The lowest corner of all is on the outer border.
            int start = next.Keys.Min(), at = start, was = start - 1;
            var ring = new List<int>();
            do
            {
                ring.Add(at);
                var l = next[at];
                int to = l[0];
                // Where two cells touch at a corner only, turn left, so that the ring stays one.
                if (l.Count > 1) { int2 d = Way(was, at, w); to = l.OrderByDescending(o => { int2 e = Way(at, o, w); return d.x * e.y - d.y * e.x; }).First(); }
                l.Remove(to);
                was = at; at = to;
            } while (at != start && next.ContainsKey(at) && next[at].Count > 0);
            return ring.Select(q => g.lo + g.step * new float2(q % w - 0.5f, q / w - 0.5f)).ToList();
        }

        private static int2 Way(int a, int b, int w) => new int2(b % w - a % w, b / w - a / w);

        /// <summary>Where the water between two pieces is narrowest, the narrowest first. A gap with a third piece in it is left out: the way there goes over that piece.</summary>
        public static List<Gap> Gaps(Grid g, List<Piece> land, int[] of, float widest)
        {
            var r = new List<Gap>();
            for (int i = 0; i < land.Count; i++)
                for (int k = i + 1; k < land.Count; k++)
                {
                    float near = widest + g.step; float2 a = 0f, b = 0f; bool any = false;
                    var other = land[k].shore.Select(g.At).ToArray();
                    foreach (int s in land[i].shore) { var p = g.At(s); foreach (var q in other) { float d = math.distance(p, q); if (d < near) { near = d; a = p; b = q; any = true; } } }
                    if (!any) continue;
                    bool third = false;
                    for (float s = 0f; s <= near; s += g.step / 2f) { int c = g.Cell(math.lerp(a, b, s / near)); if (c >= 0 && of[c] >= 0 && of[c] != i && of[c] != k) third = true; }
                    if (!third) r.Add(new Gap { one = i, other = k, a = a, b = b, width = math.max(g.step / 2f, near - g.step) });
                }
            return r.OrderBy(x => x.width).ToList();
        }

        /// <summary>The water between two shores, measured closer than the grid does: the width from the first to the last wet place on the line.</summary>
        public static void Measure(Gap x, Func<float2, bool> wet, float more)
        {
            float length = math.distance(x.a, x.b); if (length < 1f) return;
            float2 u = (x.b - x.a) / length, from = x.a - u * more; float all = length + 2f * more, first = -1f, last = -1f;
            for (float s = 0f; s <= all; s += 5f) if (wet(from + u * s)) { if (first < 0f) first = s; last = s; }
            if (first < 0f) return;
            x.a = from + u * first; x.b = from + u * last; x.width = math.max(5f, last - first);
        }

        // ---- highways as lines ----

        /// <summary>A highway as a line. oneway: along its points. pair: both carriageways are in it, and it runs between them.</summary>
        public sealed class Strand { public List<float2> at; public string prefab, id; public bool oneway, pair; public float Length { get { float l = 0f; for (int i = 0; i + 1 < at.Count; i++) l += math.distance(at[i], at[i + 1]); return l; } } }

        /// <summary>Two carriageways become one line in their middle. A shorter one that runs along a longer one for most of its length goes into it.</summary>
        public static List<Strand> Join(List<Strand> all, float apart)
        {
            var left = all.OrderByDescending(s => s.Length).ToList();
            var r = new List<Strand>();
            while (left.Count > 0)
            {
                var s = left[0]; left.RemoveAt(0);
                var with = s.oneway ? left.Where(o => o.oneway && o.at.Count(p => Beside(s, p, Heading(o, p), apart) != null) >= o.at.Count * 0.6f).ToList() : new List<Strand>();
                foreach (var o in with) left.Remove(o);
                if (with.Count > 0)
                {
                    // Where the other carriageway has a hole or stops earlier, the middle runs on beside this one as before.
                    float2? by = null; int known = 0; var at = new List<float2>();
                    foreach (var p in s.at)
                    {
                        var h = Heading(s, p); var q = with.Select(o => Beside(o, p, h, apart)).Where(x => x != null).OrderBy(x => math.distance(x.Value, p)).FirstOrDefault();
                        if (q != null) { if (by == null) for (int i = 0; i < known; i++) at[i] += (q.Value - p) / 2f; by = (q.Value - p) / 2f; }
                        at.Add(p + (by ?? float2.zero)); known++;
                    }
                    s = new Strand { prefab = s.prefab, id = s.id, oneway = true, pair = true, at = at };
                }
                r.Add(s);
            }
            return r;
        }

        /// <summary>The nearest place on a line that runs the other way, or null when there is none so near.</summary>
        private static float2? Beside(Strand s, float2 p, float2 heading, float apart)
        {
            float2? best = null; float near = apart;
            for (int i = 0; i + 1 < s.at.Count; i++)
            {
                float2 v = s.at[i + 1] - s.at[i]; float l = math.lengthsq(v); if (l < 1f) continue;
                if (math.dot(math.normalize(v), heading) > -0.7f) continue;
                float2 q = s.at[i] + v * math.saturate(math.dot(p - s.at[i], v) / l); float d = math.distance(p, q);
                if (d < near) { near = d; best = q; }
            }
            return best;
        }

        private static float2 Heading(Strand s, float2 p)
        {
            int k = 0; for (int i = 1; i < s.at.Count; i++) if (math.distancesq(s.at[i], p) < math.distancesq(s.at[k], p)) k = i;
            return math.normalizesafe(s.at[math.min(k + 1, s.at.Count - 1)] - s.at[math.max(k - 1, 0)], new float2(0f, 1f));
        }

        /// <summary>An open line with at most so many points, none of the others more than off beside it if that can be.</summary>
        public static List<float2> Thin(List<float2> p, float off, int most)
        {
            for (; ; off *= 1.5f)
            {
                var keep = new bool[p.Count]; keep[0] = keep[p.Count - 1] = true;
                var todo = new Stack<int2>(); todo.Push(new int2(0, p.Count - 1));
                while (todo.Count > 0)
                {
                    var x = todo.Pop(); int at = -1; float far = off;
                    for (int i = x.x + 1; i < x.y; i++) { float d = Shape.ToLine(p[x.x], p[x.y], p[i]); if (d > far) { far = d; at = i; } }
                    if (at < 0) continue;
                    keep[at] = true; todo.Push(new int2(x.x, at)); todo.Push(new int2(at, x.y));
                }
                var r = p.Where((_, i) => keep[i]).ToList();
                if (r.Count <= most) return r;
            }
        }

        /// <summary>Things that stand near each other, as groups: the indexes of each, the biggest first.</summary>
        public static List<List<int>> Groups(List<float2> at, float near)
        {
            var r = new List<List<int>>(); var seen = new bool[at.Count];
            for (int s = 0; s < at.Count; s++)
            {
                if (seen[s]) continue;
                var g = new List<int> { s }; seen[s] = true;
                for (int k = 0; k < g.Count; k++) for (int o = 0; o < at.Count; o++) if (!seen[o] && math.distance(at[g[k]], at[o]) < near) { seen[o] = true; g.Add(o); }
                r.Add(g);
            }
            return r.OrderByDescending(g => g.Count).ToList();
        }

        private static readonly string[] s_Winds = { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
        /// <summary>Where a place is in the survey, in a word.</summary>
        public static string Where(float2 p, float2 lo, float2 hi)
        {
            float2 v = (p - (lo + hi) / 2f) / ((hi - lo) / 2f);
            return math.length(v) < 0.3f ? "middle" : s_Winds[(int)math.round(((math.degrees(math.atan2(v.x, v.y)) + 360f) % 360f) / 45f) % 8];
        }
    }
}
