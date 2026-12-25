using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Divides a selected area into numbered parts for a split build: a grid of roughly square parts, turned with the area, clipped to its outline,
    /// with slivers merged into the neighbour they share the longest edge with. No game types, so it can be tested outside the game.
    /// </summary>
    public static class Split
    {
        // The numbers to tune after the game test (owner: "a suitable number and size of sub areas", and after a city with four helpers "the sub areas need to be able to be larger").
        /// <summary>The side of a normal part, in metres.</summary>
        public const float PartSize = 400f;
        /// <summary>Parts grow up to this side when there would be too many of them.</summary>
        public const float MaxPartSize = 800f;
        /// <summary>An area whose long side is shorter than this stays one area.</summary>
        public const float NoSplitBelow = 600f;
        public const int MaxParts = 12;
        /// <summary>The largest area the agent may draw itself in a plan (PlanGame's limit), for the notice.</summary>
        public const float AgentArea = 1200f;
        /// <summary>A part smaller than this share of a normal part is merged into a neighbour.</summary>
        public const float SliverShare = 1f / 3f;

        private const float Eps = 0.05f;

        public sealed class Result
        {
            /// <summary>The parts, numbered from 1 in this order; empty when the area is not split.</summary>
            public readonly List<List<float2>> parts = new List<List<float2>>();
            /// <summary>Why it was not split although it is big, for the chat; or null.</summary>
            public string tooBig;
        }

        /// <summary>Splits an outline. A circle's grid follows the map; other shapes follow the outline's own direction.</summary>
        public static Result Divide(IList<float2> outline, string shape)
        {
            var r = new Result();
            if (outline == null || outline.Count < 3 || math.abs(Shape.Area(outline)) < 1f) return r;
            var poly = Ccw(outline);
            float2 u = shape == "circle" ? new float2(1, 0) : Axis(poly), v = new float2(-u.y, u.x);
            var local = poly.Select(p => new float2(math.dot(p, u), math.dot(p, v))).ToList();
            Shape.Bounds(local, out var lo, out var hi);
            float w = hi.x - lo.x, h = hi.y - lo.y;
            if (math.max(w, h) < NoSplitBelow) return r;
            for (float size = PartSize; size <= MaxPartSize + 0.5f; size += 10f)
            {
                int cols = math.max(1, (int)math.round(w / size)), rows = math.max(1, (int)math.round(h / size));
                if (cols * rows > MaxParts * 2) continue; // far too many even before empty corners are left out
                var parts = Grid(local, lo, w / cols, h / rows, cols, rows);
                if (parts.Count > MaxParts) continue;
                if (parts.Count < 2) return r;
                foreach (var p in parts) r.parts.Add(p.Select(q => u * q.x + v * q.y).ToList());
                return r;
            }
            float side = (float)Math.Sqrt(MaxParts) * MaxPartSize;
            r.tooBig = $"This area (about {Km(w)} by {Km(h)}) is too big to show as numbered parts: at most {MaxParts} parts of up to {MaxPartSize:0} m. " +
                       $"The agent can still plan its own areas of up to {AgentArea:0} m across, or select up to about {Km(side)} by {Km(side)} and build the rest in a second plan.";
            return r;
        }

        /// <summary>The middle of an outline by area, for its number.</summary>
        public static float2 Centre(IList<float2> p)
        {
            double a = 0, x = 0, y = 0;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
            {
                double c = (double)p[j].x * p[i].y - (double)p[i].x * p[j].y;
                a += c; x += (p[j].x + p[i].x) * c; y += (p[j].y + p[i].y) * c;
            }
            if (Math.Abs(a) < 1e-6) { float2 s = float2.zero; foreach (var q in p) s += q; return s / math.max(1, p.Count); }
            return new float2((float)(x / (3 * a)), (float)(y / (3 * a)));
        }

        private static string Km(float m) => m >= 1000f ? $"{m / 1000f:0.#} km" : $"{m:0} m";

        /// <summary>Joins neighbouring parts into one outline; null when they do not form one piece.</summary>
        public static List<float2> Join(IList<List<float2>> parts)
        {
            if (parts == null || parts.Count == 0) return null;
            var left = parts.Select(Ccw).ToList();
            var all = left[0];
            left.RemoveAt(0);
            while (left.Count > 0)
            {
                int k = left.FindIndex(p => Shared(all, p) > 0.5f);
                if (k < 0) return null;
                all = Union(all, left[k]);
                if (all == null) return null;
                left.RemoveAt(k);
            }
            return all;
        }

        // ---- grid ----

        private sealed class Piece { public List<float2> pts; public float area; public float2 mid; }

        private static List<List<float2>> Grid(List<float2> poly, float2 lo, float cw, float ch, int cols, int rows)
        {
            var pieces = new List<Piece>();
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < cols; i++)
                {
                    float2 a = lo + new float2(i * cw, j * ch), b = a + new float2(cw, ch);
                    if (i == cols - 1) b.x = lo.x + cols * cw + 1f; // no gap at the far side from rounding
                    if (j == rows - 1) b.y = lo.y + rows * ch + 1f;
                    if (i == 0) a.x -= 1f;
                    if (j == 0) a.y -= 1f;
                    var c = Clean(Clip(poly, a, b));
                    if (c.Count < 3 || math.abs(Shape.Area(c)) < 1f) continue;
                    foreach (var l in Loops(new List<List<float2>> { c })) // a concave outline may cross a cell more than once
                    {
                        var x = Clean(l);
                        if (x.Count >= 3) pieces.Add(new Piece { pts = x, area = math.abs(Shape.Area(x)), mid = (a + b) / 2f });
                    }
                }
            // Slivers, smallest first, go to the neighbour with the longest shared edge.
            float small = cw * ch * SliverShare;
            var stuck = new HashSet<Piece>();
            for (;;)
            {
                var s = pieces.Where(p => p.area < small && !stuck.Contains(p)).OrderBy(p => p.area).FirstOrDefault();
                if (s == null) break;
                // The neighbour with the longest shared edge; the next one if that join would not make one outline.
                var near = pieces.Where(p => p != s).Select(p => (p: p, l: Shared(s.pts, p.pts))).Where(x => x.l > 0.5f).OrderByDescending(x => x.l).ToList();
                Piece best = null;
                List<float2> u = null;
                foreach (var x in near) { u = Union(x.p.pts, s.pts); if (u != null) { best = x.p; break; } }
                if (best == null) { stuck.Add(s); continue; }
                best.pts = Clean(u);
                best.area = math.abs(Shape.Area(best.pts));
                pieces.Remove(s);
            }
            // Numbered row by row, as the grid was laid out.
            return pieces.OrderBy(p => (int)math.floor((p.mid.y - lo.y) / ch)).ThenBy(p => p.mid.x).Select(p => p.pts).ToList();
        }

        /// <summary>Sutherland-Hodgman against an axis-aligned box: the outline may be concave, the box is convex.</summary>
        private static List<float2> Clip(List<float2> poly, float2 a, float2 b)
        {
            var o = poly;
            o = Half(o, p => p.x - a.x);
            o = Half(o, p => b.x - p.x);
            o = Half(o, p => p.y - a.y);
            o = Half(o, p => b.y - p.y);
            return o;
        }

        private static List<float2> Half(List<float2> poly, Func<float2, float> side)
        {
            var o = new List<float2>();
            for (int i = 0; i < poly.Count; i++)
            {
                float2 p = poly[i], q = poly[(i + 1) % poly.Count];
                float sp = side(p), sq = side(q);
                if (sp >= 0) o.Add(p);
                if (sp >= 0 != sq >= 0) o.Add(p + (q - p) * (sp / (sp - sq)));
            }
            return o;
        }

        /// <summary>Without repeated points and points in the middle of a straight edge.</summary>
        private static List<float2> Clean(List<float2> p)
        {
            var o = new List<float2>(p);
            bool again = true;
            while (again && o.Count >= 3)
            {
                again = false;
                for (int i = 0; i < o.Count && o.Count >= 3; i++)
                {
                    float2 a = o[(i + o.Count - 1) % o.Count], b = o[i], c = o[(i + 1) % o.Count];
                    float2 d1 = b - a, d2 = c - b;
                    bool same = math.distance(a, b) < Eps;
                    bool straight = math.abs(d1.x * d2.y - d1.y * d2.x) < Eps * (math.length(d1) + math.length(d2)) && math.dot(d1, d2) > 0;
                    if (same || straight) { o.RemoveAt(i); again = true; i--; }
                }
            }
            return o;
        }

        // ---- joining along shared edges ----

        private static List<(float2 a, float2 b)> Edges(List<float2> p, List<float2> other)
        {
            var o = new List<(float2, float2)>();
            for (int i = 0; i < p.Count; i++)
            {
                float2 a = p[i], b = p[(i + 1) % p.Count], d = b - a;
                float len2 = math.lengthsq(d);
                if (len2 < Eps * Eps) continue;
                var cuts = new List<float>();
                foreach (var q in other)
                {
                    float t = math.dot(q - a, d) / len2;
                    if (t <= 1e-4f || t >= 1 - 1e-4f) continue;
                    if (math.distance(a + d * t, q) < Eps) cuts.Add(t);
                }
                cuts.Sort();
                float2 from = a;
                foreach (var t in cuts) { var to = a + d * t; if (math.distance(from, to) >= Eps) { o.Add((from, to)); from = to; } }
                if (math.distance(from, b) >= Eps) o.Add((from, b));
            }
            return o;
        }

        private static bool Near(float2 a, float2 b) => math.distancesq(a, b) < Eps * Eps * 4;

        /// <summary>Length of the border two outlines share.</summary>
        public static float Shared(List<float2> p, List<float2> q)
        {
            var ep = Edges(p, q); var eq = Edges(q, p);
            float l = 0;
            foreach (var e in ep) if (eq.Any(f => Near(e.a, f.b) && Near(e.b, f.a))) l += math.distance(e.a, e.b);
            return l;
        }

        /// <summary>Two outlines (both counter-clockwise) that share a border, as one; null when they would not make one outline.</summary>
        private static List<float2> Union(List<float2> p, List<float2> q)
        {
            var loops = Loops(new List<List<float2>> { p, q });
            if (loops.Count != 1) return null;
            float size = Shape.Area(loops[0]);
            // A join that leaves a piece out (outlines that touch only in places) is refused: the parts must still cover the area once.
            if (math.abs(size - math.abs(Shape.Area(p)) - math.abs(Shape.Area(q))) > 1f + 1e-4f * size) return null;
            return Clean(loops[0]);
        }

        /// <summary>
        /// The outlines of what counter-clockwise outlines cover together: edges that run both ways cancel (a shared border, or the thin bridge
        /// that clipping leaves where a concave outline leaves the cell and comes back), the rest is chained into loops.
        /// </summary>
        private static List<List<float2>> Loops(List<List<float2>> polys)
        {
            var points = polys.SelectMany(x => x).ToList();
            var edges = polys.SelectMany(x => Edges(x, points)).ToList();
            var gone = new bool[edges.Count];
            for (int i = 0; i < edges.Count; i++)
            {
                if (gone[i]) continue;
                for (int k = i + 1; k < edges.Count; k++)
                    if (!gone[k] && Near(edges[i].a, edges[k].b) && Near(edges[i].b, edges[k].a)) { gone[i] = gone[k] = true; break; }
            }
            var keep = edges.Where((e, i) => !gone[i]).ToList();
            var used = new bool[keep.Count];
            var loops = new List<List<float2>>();
            for (int s = 0; s < keep.Count; s++)
            {
                if (used[s]) continue;
                var loop = new List<float2>();
                int at = s;
                while (at >= 0 && !used[at])
                {
                    used[at] = true;
                    loop.Add(keep[at].a);
                    var end = keep[at].b;
                    at = -1;
                    for (int i = 0; i < keep.Count; i++) if (!used[i] && Near(keep[i].a, end)) { at = i; break; }
                }
                if (loop.Count >= 3 && Shape.Area(loop) >= 1f) loops.Add(loop);
            }
            return loops;
        }

        // ---- direction ----

        private static List<float2> Ccw(IList<float2> p) { var l = p.ToList(); if (Shape.Area(l) < 0) l.Reverse(); return l; }

        /// <summary>The direction of the smallest rectangle around the outline: a box's own direction, a drawn shape's main one.</summary>
        private static float2 Axis(List<float2> poly)
        {
            var hull = Hull(poly);
            float2 best = new float2(1, 0);
            float least = float.MaxValue;
            for (int i = 0; i < hull.Count; i++)
            {
                float2 d = hull[(i + 1) % hull.Count] - hull[i];
                if (math.lengthsq(d) < 1f) continue;
                d = math.normalize(d);
                float2 n = new float2(-d.y, d.x);
                float a0 = float.MaxValue, a1 = float.MinValue, b0 = float.MaxValue, b1 = float.MinValue;
                foreach (var p in hull) { float a = math.dot(p, d), b = math.dot(p, n); a0 = math.min(a0, a); a1 = math.max(a1, a); b0 = math.min(b0, b); b1 = math.max(b1, b); }
                float area = (a1 - a0) * (b1 - b0);
                if (area < least - 1f) { least = area; best = d; }
            }
            // The same grid whichever edge was found: the direction closest to the map's x axis.
            for (int k = 0; k < 4 && !(best.x > 0 && math.abs(best.x) >= math.abs(best.y) - 1e-4f); k++) best = new float2(-best.y, best.x);
            return best;
        }

        private static float Cross(float2 o, float2 a, float2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

        private static List<float2> Hull(List<float2> pts)
        {
            var p = pts.OrderBy(q => q.x).ThenBy(q => q.y).ToList();
            if (p.Count < 3) return p;
            var h = new List<float2>();
            foreach (var q in p) { while (h.Count >= 2 && Cross(h[h.Count - 2], h[h.Count - 1], q) <= 0) h.RemoveAt(h.Count - 1); h.Add(q); }
            int lower = h.Count + 1;
            for (int i = p.Count - 2; i >= 0; i--) { var q = p[i]; while (h.Count >= lower && Cross(h[h.Count - 2], h[h.Count - 1], q) <= 0) h.RemoveAt(h.Count - 1); h.Add(q); }
            h.RemoveAt(h.Count - 1);
            return h;
        }
    }
}
