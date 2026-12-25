using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Finds the way for a highway over land and water, so that nobody has to guess points: round towns and hills, and over water where it is
    /// narrow. It searches a grid in which the heading counts as well as the place, so it never turns tighter than a highway may (the method is
    /// called hybrid A*). Then it pulls the line taut to a few long straights with wide bends, because a wobbly highway is ugly.
    /// It only works out the line. Heights, bridges and what stands in the way are Fit's.
    /// </summary>
    internal static class RouteSearch
    {
        /// <summary>The land as a grid. Value x + y * w stands for the place min + (x, y) * cell. ground: the height of the land, or of the bed under water.</summary>
        public sealed class Map
        {
            public float2 min; public float cell; public int w, h;
            public float[] ground; public bool[] water, blocked;
            /// <summary>What a metre costs there on top, such as for zoned buildings: 1 doubles it. Null: nothing.</summary>
            public float[] dear;
            public int Index(float2 p) { int x = (int)math.round((p.x - min.x) / cell), y = (int)math.round((p.y - min.y) / cell); return x < 0 || y < 0 || x >= w || y >= h ? -1 : x + y * w; }
        }

        /// <summary>A place and how near counts. straight: metres of straight road wanted there, for an interchange that comes later.</summary>
        public struct Area { public float2 at; public float reach, straight; }

        public sealed class Ask
        {
            public float2 from, to;
            /// <summary>Directions of travel at the ends, or null for any.</summary>
            public float2? dirFrom, dirTo;
            /// <summary>The tightest bend, and how wide bends get where there is room.</summary>
            public float radius = 350f, wide = 600f;
            public float slope = 0.04f;
            /// <summary>Places where tighter bends are fine. Null: none.</summary>
            public IList<Near> compact;
            /// <summary>Places to pass, in this order, each within its reach.</summary>
            public IList<Area> via;
            /// <summary>Places to keep out of.</summary>
            public IList<Area> avoid;
            /// <summary>What a metre over water costs on top of 1, and how much more for each 100 m to the nearest land: a long bridge is dearer per metre than a short one.</summary>
            public float bridge = 1.5f, far = 1f;
            /// <summary>What a metre costs on top for each percent that the land is steeper than slope along the road, and for each percent over 10 across it.</summary>
            public float steep = 0.3f, side = 0.05f;
            /// <summary>Nearer than margin metres to something blocked a metre costs up to close on top.</summary>
            public float margin = 100f, close = 0.5f;
            /// <summary>So near its ends the line may start beside things that are blocked: an open end always has roads around it.</summary>
            public float free = 80f;
            /// <summary>How many metres of detour one bend less is worth.</summary>
            public float bend = 150f;
        }

        private const int kHeads = 16;
        private const double kStep = Math.PI * 2.0 / kHeads;
        private const int kMost = 500000;
        /// <summary>Above 1 the search runs more straight at its goal: several times faster, and pulling the line taut makes up for what it misses.</summary>
        private const float kEager = 1.1f;

        /// <summary>The line, or null and why there is none. legs of the answer holds its straights and arcs.</summary>
        public static Layout.Route Find(Map map, Ask ask, out string why) { var s = new Search(map, ask, null); return s.Run(out why); }

        /// <summary>Several lines that differ, the cheapest first: each later one is kept away from those before it.</summary>
        public static List<Layout.Route> Several(Map map, Ask ask, int most, out string why)
        {
            var r = new List<Layout.Route>(); why = null;
            var worn = new float[map.w * map.h];
            for (int k = 0; k < most * 2 && r.Count < most; k++)
            {
                string no; var q = new Search(map, ask, worn).Run(out no);
                if (q == null) { if (r.Count == 0) why = no; break; }
                if (r.All(o => Apart(o, q) > 200f)) r.Add(q);
                // The ends are the same for all, so only the middle gets dearer.
                for (float s = 0f; s < q.Length; s += map.cell / 2f)
                {
                    float2 _; var p = q.At(s, out _); float near = math.min(1f, math.min(s, q.Length - s) / 800f); int m = (int)math.ceil(300f / map.cell), c = map.Index(p);
                    if (c < 0) continue;
                    for (int y = math.max(0, c / map.w - m); y <= math.min(map.h - 1, c / map.w + m); y++) for (int x = math.max(0, c % map.w - m); x <= math.min(map.w - 1, c % map.w + m); x++) { float d = math.distance(map.min + new float2(x, y) * map.cell, p); if (d < 300f) worn[x + y * map.w] = math.max(worn[x + y * map.w], (k + 1) * near * (1f - d / 300f)); }
                }
            }
            return r;
        }

        /// <summary>How far one line gets from another at most.</summary>
        private static float Apart(Layout.Route a, Layout.Route b)
        {
            float most = 0f; float2 _;
            for (float s = 0f; s <= a.Length; s += 100f) { var p = a.At(s, out _); float near = float.MaxValue; for (float t = 0f; t <= b.Length; t += 50f) near = math.min(near, math.distance(p, b.At(t, out _))); most = math.max(most, near); }
            return most;
        }

        /// <summary>How many metres of a line are over water.</summary>
        public static float OverWater(Map map, Layout.Route r)
        {
            float sum = 0f; float2 _; for (float s = 5f; s < r.Length; s += 10f) { int c = map.Index(r.At(s, out _)); if (c >= 0 && map.water[c]) sum += 10f; }
            return sum;
        }

        /// <summary>The lowest key comes out first.</summary>
        private sealed class Heap
        {
            private float[] m_Key = new float[1024]; private int[] m_Id = new int[1024]; public int Count;
            public float Least => m_Key[0];
            public void Push(float key, int id)
            {
                if (Count == m_Key.Length) { Array.Resize(ref m_Key, Count * 2); Array.Resize(ref m_Id, Count * 2); }
                int i = Count++;
                while (i > 0) { int up = (i - 1) / 2; if (m_Key[up] <= key) break; m_Key[i] = m_Key[up]; m_Id[i] = m_Id[up]; i = up; }
                m_Key[i] = key; m_Id[i] = id;
            }
            public int Pop()
            {
                int r = m_Id[0]; float key = m_Key[--Count]; int id = m_Id[Count], i = 0;
                for (; ; ) { int c = i * 2 + 1; if (c >= Count) break; if (c + 1 < Count && m_Key[c + 1] < m_Key[c]) c++; if (m_Key[c] >= key) break; m_Key[i] = m_Key[c]; m_Id[i] = m_Id[c]; i = c; }
                m_Key[i] = key; m_Id[i] = id; return r;
            }
        }

        /// <summary>One step of the search: straight on, or an arc over a fixed angle. at: places on it, as seen from its start (x to the right, y ahead).</summary>
        private sealed class Move { public float radius, length; public double turn; public float2[] at, dir; }
        private struct Node { public float2 at; public double head; public float cost; public int from, stage; public Leg leg; public List<Leg> shot; }

        private sealed class Search
        {
            private readonly Map m; private readonly Ask a;
            /// <summary>What a metre costs in each cell on the level, infinite where the road cannot go. gx, gy: how the land rises there, seen over some 100 m.</summary>
            private readonly float[] m_Cost, m_Gx, m_Gy, m_Level;
            private readonly float m_Least;

            public Search(Map map, Ask ask, float[] worn)
            {
                m = map; a = ask; int n = m.w * m.h;
                m_Least = a.radius; if (a.compact != null) foreach (var c in a.compact) m_Least = math.min(m_Least, c.floor);
                m_Cost = new float[n];
                var shut = new bool[n];
                for (int i = 0; i < n; i++)
                {
                    var p = Place(i);
                    if (m.blocked == null || !m.blocked[i]) { if (a.avoid == null || !a.avoid.Any(o => math.distance(o.at, p) < o.reach)) continue; }
                    shut[i] = math.distance(p, a.from) > a.free && math.distance(p, a.to) > a.free;
                }
                int[] shore; var wet = Away(i => !m.water[i], out shore);
                int[] skip; var near = Away(i => shut[i], out skip);
                // A bridge runs on from shore to shore, so water counts as high as the land beside it.
                m_Level = new float[n];
                for (int i = 0; i < n; i++) m_Level[i] = m.water[i] && shore[i] >= 0 ? m.ground[shore[i]] : m.water[i] ? 0f : m.ground[i];
                var rough = (float[])m_Level.Clone();
                Blur(m_Level); Blur(m_Level);
                m_Gx = new float[n]; m_Gy = new float[n];
                for (int y = 0; y < m.h; y++) for (int x = 0; x < m.w; x++)
                {
                    int i = x + y * m.w, l = math.max(0, x - 1), r = math.min(m.w - 1, x + 1), d = math.max(0, y - 1), u = math.min(m.h - 1, y + 1);
                    m_Gx[i] = (m_Level[r + y * m.w] - m_Level[l + y * m.w]) / (math.max(1, r - l) * m.cell); m_Gy[i] = (m_Level[x + u * m.w] - m_Level[x + d * m.w]) / (math.max(1, u - d) * m.cell);
                    float c = 1f + (m.dear != null ? m.dear[i] : 0f) + (worn != null ? worn[i] : 0f);
                    if (m.water[i]) c += a.bridge + a.far * math.min(wet[i], 1500f) / 100f;
                    else c += math.max(0f, math.abs(rough[i] - m_Level[i]) - 6f) * 0.05f; // cuts and banks
                    if (near[i] < a.margin) c += a.close * (1f - near[i] / a.margin);
                    m_Cost[i] = shut[i] ? float.PositiveInfinity : c;
                }
            }

            private float2 Place(int i) => m.min + new float2(i % m.w, i / m.w) * m.cell;

            /// <summary>How far each cell is from the nearest one of a kind, and which that is.</summary>
            private float[] Away(Func<int, bool> of, out int[] which)
            {
                int n = m.w * m.h; var d = new float[n]; var to = new int[n];
                for (int i = 0; i < n; i++) { bool y = of(i); d[i] = y ? 0f : 1e9f; to[i] = y ? i : -1; }
                Action<int, int, int, int> see = (x, y, dx, dy) => { int u = x + dx, v = y + dy; if (u < 0 || v < 0 || u >= m.w || v >= m.h) return; int i = x + y * m.w, j = u + v * m.w; float q = d[j] + m.cell * (dx != 0 && dy != 0 ? 1.4142f : 1f); if (q < d[i]) { d[i] = q; to[i] = to[j]; } };
                for (int y = 0; y < m.h; y++) { for (int x = 0; x < m.w; x++) { see(x, y, -1, 0); see(x, y, -1, -1); see(x, y, 0, -1); see(x, y, 1, -1); } for (int x = m.w - 1; x >= 0; x--) see(x, y, 1, 0); }
                for (int y = m.h - 1; y >= 0; y--) { for (int x = m.w - 1; x >= 0; x--) { see(x, y, 1, 0); see(x, y, 1, 1); see(x, y, 0, 1); see(x, y, -1, 1); } for (int x = 0; x < m.w; x++) see(x, y, -1, 0); }
                which = to; return d;
            }

            private void Blur(float[] v)
            {
                int k = math.max(1, (int)math.round(150f / m.cell)); if (m.cell > 300f) return;
                var row = new float[math.max(m.w, m.h)];
                for (int pass = 0; pass < 2; pass++)
                {
                    int lines = pass == 0 ? m.h : m.w, n = pass == 0 ? m.w : m.h, step = pass == 0 ? 1 : m.w;
                    for (int l = 0; l < lines; l++)
                    {
                        int o = pass == 0 ? l * m.w : l;
                        for (int i = 0; i < n; i++) { float sum = 0f; for (int j = -k; j <= k; j++) sum += v[o + math.clamp(i + j, 0, n - 1) * step]; row[i] = sum / (2 * k + 1); }
                        for (int i = 0; i < n; i++) v[o + i * step] = row[i];
                    }
                }
            }

            /// <summary>What a metre costs at a place in a direction.</summary>
            private float Metre(float2 p, float2 d)
            {
                int i = m.Index(p); if (i < 0) return float.PositiveInfinity;
                float gx = m_Gx[i], gy = m_Gy[i], along = math.abs(gx * d.x + gy * d.y) - a.slope, across = math.abs(gx * d.y - gy * d.x) - 0.1f;
                return m_Cost[i] + (along > 0f ? along * 100f * a.steep : 0f) + (across > 0f ? across * 100f * a.side : 0f);
            }

            /// <summary>What legs cost, infinite when they hit something.</summary>
            private float Price(List<Leg> legs)
            {
                float sum = 0f, step = m.cell / 2f;
                foreach (var g in legs)
                {
                    int k = math.max(1, (int)math.ceil(g.length / step)); float each = g.length / k, part = 0f;
                    for (int j = 0; j < k; j++) { float2 d; var p = Dubins.At(g, each * (j + 0.5f), out d); part += Metre(p, d); }
                    sum += part * each;
                    if (float.IsInfinity(sum)) return sum;
                }
                return sum;
            }

            /// <summary>What it costs at least from every cell to a place, any turn allowed: this is what leads the search.</summary>
            private float[] Lead(float2 to)
            {
                var r = new float[m.w * m.h]; for (int i = 0; i < r.Length; i++) r[i] = float.PositiveInfinity;
                int start = m.Index(to); if (start < 0) return r;
                int[] dx = { 1, 1, 0, -1, -1, -1, 0, 1, 2, 1, -1, -2, -2, -1, 1, 2 }, dy = { 0, 1, 1, 1, 0, -1, -1, -1, 1, 2, 2, 1, -1, -2, -2, -1 };
                var heap = new Heap(); r[start] = 0f; heap.Push(0f, start);
                while (heap.Count > 0)
                {
                    float key = heap.Least; int i = heap.Pop(); if (key > r[i]) continue;
                    int x = i % m.w, y = i / m.w;
                    for (int k = 0; k < 16; k++)
                    {
                        int u = x + dx[k], v = y + dy[k]; if (u < 0 || v < 0 || u >= m.w || v >= m.h) continue;
                        int j = u + v * m.w; float c = m_Cost[j]; if (float.IsInfinity(c)) continue;
                        float l = (k < 8 ? (k & 1) == 0 ? 1f : 1.41421f : 2.23607f) * m.cell; c = (c + math.min(m_Cost[i], 1e6f)) / 2f;
                        if (k >= 8) { int g = x + dx[k] / 2 + (y + dy[k] / 2) * m.w, o = x + (dx[k] - dx[k] / 2) + (y + dy[k] - dy[k] / 2) * m.w; c = (c + (m_Cost[g] + m_Cost[o]) / 2f) / 2f; if (float.IsInfinity(c)) continue; }
                        float up = math.abs(m_Level[j] - m_Level[i]) / l - a.slope; if (up > 0f) c += up * 100f * a.steep;
                        float q = key + l * c; if (q < r[j]) { r[j] = q; heap.Push(q, j); }
                    }
                }
                return r;
            }

            private Move Make(double radius, int side, double turn)
            {
                var v = new Move { radius = (float)(radius * side), turn = side == 0 ? 0.0 : turn * side, length = (float)(side == 0 ? turn : radius * turn) };
                int k = math.max(2, (int)math.ceil(v.length / (m.cell * 0.75f))); v.at = new float2[k]; v.dir = new float2[k];
                var g = new Leg { dir = new float2(0f, 1f), length = v.length, radius = v.radius };
                for (int j = 1; j <= k; j++) v.at[j - 1] = Dubins.At(g, v.length * j / k, out v.dir[j - 1]);
                return v;
            }

            private bool Open(Leg g) => g.radius == 0f || math.abs(g.radius) >= Layout.Route.FloorAt(a.compact, a.radius, g) - 0.01f;

            public Layout.Route Run(out string why)
            {
                why = null;
                string ends = $"{a.from.x:0},{a.from.y:0} to {a.to.x:0},{a.to.y:0}";
                if (m.Index(a.from) < 0 || m.Index(a.to) < 0) { why = $"From {ends}: one end lies outside the land that was looked at."; return null; }
                var vias = a.via ?? new Area[0]; int last = vias.Count;
                var goals = vias.Select(v => v.at).Concat(new[] { a.to }).ToArray();
                foreach (var v in vias) if (m.Index(v.at) < 0) { why = $"The place {v.at.x:0},{v.at.y:0} lies outside the land that was looked at."; return null; }
                var lead = goals.Select(Lead).ToArray();
                // What is still to come after each place on the way.
                var rest = new float[last + 1]; for (int k = last - 1; k >= 0; k--) rest[k] = rest[k + 1] + lead[k + 1][m.Index(goals[k])];
                if (float.IsInfinity(lead[0][m.Index(a.from)] + rest[0]))
                {
                    int bad = 0; var at = a.from; for (; bad < last && !float.IsInfinity(lead[bad][m.Index(at)]); bad++) at = goals[bad];
                    why = $"There is no open land between {at.x:0},{at.y:0} and {goals[bad].x:0},{goals[bad].y:0}: something that must stay is in the way all round. Take another end, or allow it to go through one of the blocked places."; return null;
                }

                // A little wider than asked: that is the room that pulling it taut needs at the start.
                float tight = a.radius * 1.01f, least = m_Least * 1.01f;
                double angle = Math.Max(kStep, Math.Ceiling(m.cell * 1.1 / tight / kStep) * kStep);
                var moves = new List<Move> { Make(0, 0, m.cell * 1.5) };
                foreach (int side in new[] { 1, -1 }) { moves.Add(Make(tight, side, angle)); if (a.wide > tight * 1.3f) moves.Add(Make(a.wide, side, angle)); if (least < tight) moves.Add(Make(least, side, Math.Max(angle, Math.Ceiling(m.cell * 1.1 / least / kStep) * kStep))); }

                int cells = m.w * m.h; var best = new float[cells * kHeads * (last + 1)]; for (int i = 0; i < best.Length; i++) best[i] = float.PositiveInfinity;
                var nodes = new List<Node>(1 << 16); var heap = new Heap();
                int goal = -1; float goalCost = float.PositiveInfinity;
                Action<Node> put = q =>
                {
                    while (q.stage < last && math.distance(q.at, vias[q.stage].at) <= vias[q.stage].reach) q.stage++;
                    int c = m.Index(q.at); if (c < 0) return;
                    int h = (int)Math.Round(q.head / kStep) % kHeads; if (h < 0) h += kHeads;
                    int key = (q.stage * kHeads + h) * cells + c; if (best[key] <= q.cost + 0.01f) return;
                    float f = q.cost + (lead[q.stage][c] + rest[q.stage]) * kEager; if (f >= goalCost) return;
                    best[key] = q.cost; nodes.Add(q); heap.Push(f, nodes.Count - 1);
                };
                if (a.dirFrom != null) put(new Node { at = a.from, head = Math.Atan2(a.dirFrom.Value.x, a.dirFrom.Value.y), from = -1 });
                else { double w = Math.Atan2(goals[0].x - a.from.x, goals[0].y - a.from.y); for (int k = 0; k < kHeads; k++) put(new Node { at = a.from, head = w + k * kStep, from = -1 }); }

                int seen = 0;
                while (heap.Count > 0 && seen < kMost && heap.Least < goalCost)
                {
                    int id = heap.Pop(); var n = nodes[id];
                    int cell = m.Index(n.at), bin = (int)Math.Round(n.head / kStep) % kHeads; if (bin < 0) bin += kHeads;
                    if (n.cost > best[(n.stage * kHeads + bin) * cells + cell] + 0.02f) continue;
                    seen++;
                    float2 fwd = new float2((float)Math.Sin(n.head), (float)Math.Cos(n.head)), right = Layout.Right(fwd);
                    foreach (var v in moves)
                    {
                        float sum = 0f; int stage = n.stage;
                        for (int j = 0; j < v.at.Length; j++)
                        {
                            float2 p = n.at + right * v.at[j].x + fwd * v.at[j].y;
                            sum += Metre(p, right * v.dir[j].x + fwd * v.dir[j].y);
                            if (stage < last && math.distance(p, vias[stage].at) <= vias[stage].reach) stage++;
                        }
                        if (float.IsInfinity(sum)) continue;
                        var g = new Leg { at = n.at, dir = fwd, length = v.length, radius = v.radius };
                        if (v.radius != 0f && math.abs(v.radius) < tight - 0.01f && !Open(g)) continue;
                        var end = v.at[v.at.Length - 1];
                        put(new Node { at = n.at + right * end.x + fwd * end.y, head = n.head + v.turn, cost = n.cost + sum * v.length / v.at.Length * (v.radius == 0f ? 1f : 1.05f), from = id, stage = stage, leg = g });
                    }
                    // Now and then, and more often near the place: can it be reached from here in one go?
                    float togo = lead[n.stage][cell]; int every = togo < 1500f ? 3 : togo < 4000f ? 12 : 40;
                    if (seen > 1 && seen % every != 0) continue;
                    bool final = n.stage == last;
                    foreach (float r in least < tight ? new[] { tight, least } : new[] { tight })
                    {
                        List<Leg> legs = null; float price = float.PositiveInfinity;
                        if (final && a.dirTo != null)
                        {
                            foreach (var w in Dubins.Words(n.at, fwd, a.to, a.dirTo.Value, r, r))
                            {
                                if (w.Turn > Math.PI * 1.6) continue;
                                var l = w.Legs(); if (r < tight && !l.All(Open)) continue;
                                float c = Price(l); if (c < price) { price = c; legs = l; }
                                if (!float.IsInfinity(price)) break;
                            }
                        }
                        else { legs = Dubins.To(n.at, fwd, goals[n.stage], r); if (legs != null && legs.Sum(g => g.radius == 0f ? 0f : g.length) < r * 5f && (r >= tight || legs.All(Open))) price = Price(legs); }
                        if (legs == null || float.IsInfinity(price)) continue;
                        if (final) { if (n.cost + price < goalCost) { goalCost = n.cost + price; nodes.Add(new Node { at = a.to, from = id, shot = legs, stage = last, cost = goalCost }); goal = nodes.Count - 1; } }
                        else if (legs.Count > 0) { var z = legs[legs.Count - 1]; float2 d; Dubins.At(z, z.length, out d); put(new Node { at = goals[n.stage], head = Math.Atan2(d.x, d.y), cost = n.cost + price, from = id, stage = n.stage, shot = legs }); }
                        break;
                    }
                }
                if (goal < 0)
                {
                    why = $"There is open land from {ends}, but no line with bends of {a.radius:0} m over it" + (a.dirFrom != null || a.dirTo != null ? ", in the directions that its ends point." : ".") + " Take tighter bends, another end, or fewer places to keep out of.";
                    return null;
                }
                var way = new List<Leg>();
                for (int i = goal; i >= 0; i = nodes[i].from) { if (nodes[i].shot != null) way.InsertRange(0, nodes[i].shot); else if (nodes[i].from >= 0) way.Insert(0, nodes[i].leg); }
                var points = new List<float2> { a.from }; points.AddRange(vias.Select(v => v.at)); points.Add(a.to);
                var straight = vias.Where(v => v.straight > 0f).Select(v => v.at).ToList();
                return new Layout.Route(Taut(way) ?? Joined(way), points, a.radius, a.compact, straight);
            }

            /// <summary>The same way with arcs that go on in the same bend as one arc, and straights as one straight.</summary>
            private static List<Leg> Joined(List<Leg> way)
            {
                var r = new List<Leg>();
                foreach (var g in way)
                {
                    if (g.length < 0.01f) continue;
                    if (r.Count > 0 && math.abs(r[r.Count - 1].radius - g.radius) < 0.01f && g.length + r[r.Count - 1].length < (g.radius == 0f ? 1e9f : math.abs(g.radius) * 6f)) { var o = r[r.Count - 1]; o.length += g.length; r[r.Count - 1] = o; } else r.Add(g);
                }
                return r;
            }

            // ---- pulling it taut ----

            /// <summary>
            /// The found way as a line with corners, which then lose what they do not need: corners go, two become one, and each moves to where
            /// the whole costs least. The first corner stays on the line that the start points along, the last on the one of the end.
            /// </summary>
            private List<Leg> Taut(List<Leg> way)
            {
                var c = new List<float2> { a.from };
                foreach (var g in Joined(way))
                {
                    if (g.radius == 0f || g.length < 1f) continue;
                    double turn = g.length / Math.Abs(g.radius); int k = (int)Math.Ceiling(turn / 1.7);
                    for (int j = 0; j < k; j++) { float2 d, p = Dubins.At(g, g.length * j / k, out d); c.Add(p + d * (float)(Math.Abs(g.radius) * Math.Tan(turn / k / 2.0))); }
                }
                c.Add(a.to);
                // Arcs of a few centimetres were left out, so put the first and the last corner back on the lines of the ends.
                int z = c.Count - 2;
                if (z == 1 && a.dirFrom != null && a.dirTo != null)
                {
                    float2 u = a.dirFrom.Value, v = a.dirTo.Value, w = a.to - a.from; float cross = u.x * v.y - u.y * v.x;
                    if (math.abs(cross) > 1e-3f) c[1] = a.from + u * ((w.x * v.y - w.y * v.x) / cross);
                }
                else if (z >= 1)
                {
                    if (a.dirFrom != null) c[1] = a.from + a.dirFrom.Value * math.dot(c[1] - a.from, a.dirFrom.Value);
                    if (a.dirTo != null) c[z] = a.to - a.dirTo.Value * math.dot(a.to - c[z], a.dirTo.Value);
                }
                List<Leg> legs, trial; float have = Judge(c, out legs);
                if (float.IsInfinity(have)) return null;
                float step = math.max(250f, m.cell * 4f);
                for (int round = 0; round < 200; round++)
                {
                    bool better = false;
                    for (int i = 1; i + 1 < c.Count; i++)
                    {
                        // One corner less.
                        var q = new List<float2>(c); q.RemoveAt(i); float cost = Judge(q, out trial);
                        if (cost < have) { c = q; have = cost; legs = trial; better = true; i--; continue; }
                        if (i + 2 >= c.Count) continue;
                        // One for two: where the legs before and after them meet.
                        float2 u = c[i] - c[i - 1], v = c[i + 2] - c[i + 1], w = c[i + 1] - c[i]; float cross = u.x * v.y - u.y * v.x;
                        if (math.abs(cross) < 1e-3f * math.length(u) * math.length(v)) continue;
                        float t = (w.x * v.y - w.y * v.x) / cross; if (t <= -1f) continue;
                        q = new List<float2>(c); q.RemoveAt(i + 1); q[i] = c[i] + u * t; cost = Judge(q, out trial);
                        if (cost < have) { c = q; have = cost; legs = trial; better = true; i--; }
                    }
                    // Several at once: a wobble goes only as a whole.
                    if (round < 3)
                        for (int many = 6; many > 1; many--)
                            for (int i = 1; i + many < c.Count; i++)
                            {
                                var q = new List<float2>(c); q.RemoveRange(i, many); float cost = Judge(q, out trial);
                                if (cost < have) { c = q; have = cost; legs = trial; better = true; }
                            }
                    for (int i = 1; i + 1 < c.Count; i++)
                    {
                        bool one = i == 1 && a.dirFrom != null, two = i == c.Count - 2 && a.dirTo != null;
                        if (one && two) continue;
                        float2 was = c[i], to = was;
                        for (int k = 0; k < (one || two ? 2 : 8); k++)
                        {
                            float2 by = one || two ? (one ? a.dirFrom.Value : a.dirTo.Value) * (k == 0 ? step : -step) : new float2(math.sin(k * math.PI / 4f), math.cos(k * math.PI / 4f)) * step;
                            c[i] = was + by; float cost = Judge(c, out trial);
                            if (cost < have - 0.01f) { have = cost; legs = trial; to = c[i]; better = true; }
                        }
                        c[i] = to;
                    }
                    if (!better) { step /= 2f; if (step < 4f) break; }
                }
                return legs;
            }

            /// <summary>What a line with these corners costs, and its legs. Infinite when a bend gets too tight, a place is missed or something is in the way.</summary>
            private float Judge(List<float2> c, out List<Leg> legs)
            {
                // A wide bend cuts its corner: where that misses a place or hits something, a less wide one may not.
                var share = new float[c.Count]; for (int i = 0; i < share.Length; i++) share[i] = 1f;
                for (int tries = 0; ; tries++)
                {
                    float cost = Judge(c, share, out legs);
                    if (!float.IsInfinity(cost) || !m_Miss || tries == 5) return cost;
                    int near = -1; for (int i = 1; i < share.Length - 1; i++) if (share[i] > 0f && (near < 0 || math.distance(c[i], m_At) < math.distance(c[near], m_At))) near = i;
                    if (near < 0) return cost;
                    share[near] = share[near] == 1f ? 0.4f : 0f;
                }
            }

            /// <summary>The last line was right in itself but missed a place or hit something, and where.</summary>
            private bool m_Miss;
            private float2 m_At;

            private float Judge(List<float2> c, float[] share, out List<Leg> legs)
            {
                legs = null; m_Miss = false; int n = c.Count; const float no = float.PositiveInfinity;
                var t = new float[n]; var r = new float[n]; var len = new float[n]; var u = new float2[n];
                for (int i = 0; i + 1 < n; i++) { u[i] = c[i + 1] - c[i]; len[i] = math.length(u[i]); if (len[i] < 0.5f) return no; u[i] /= len[i]; }
                if (a.dirFrom != null && math.dot(u[0], a.dirFrom.Value) < 0.999999f || a.dirTo != null && math.dot(u[n - 2], a.dirTo.Value) < 0.999999f) return no;
                float sum = 0f;
                for (int i = 1; i < n - 1; i++)
                {
                    float dot = math.dot(u[i - 1], u[i]); if (dot < -0.85f) return no;
                    float turn = math.acos(math.clamp(dot, -1f, 1f)); t[i] = math.tan(turn / 2f); if (t[i] < 0.0005f) { t[i] = 0f; continue; }
                    r[i] = a.radius * 1.0005f; sum += a.bend + turn * 60f;
                    if (m_Least < a.radius && Open(Arc(c, u, i, m_Least * 1.0005f, t[i]))) r[i] = m_Least * 1.0005f;
                }
                for (int i = 0; i + 1 < n; i++) if (r[i] * t[i] + r[i + 1] * t[i + 1] > len[i] + 0.01f) return no;
                // Then each as wide as there is room.
                for (int pass = 0; pass < 4; pass++)
                    for (int i = 1; i < n - 1; i++)
                    {
                        if (t[i] == 0f) continue;
                        float most = math.min(a.wide, math.min(len[i - 1] - r[i - 1] * t[i - 1], len[i] - r[i + 1] * t[i + 1]) / t[i]);
                        most = r[i] + (most - r[i]) * share[i];
                        if (most > r[i]) { float x = pass == 3 ? most : (r[i] + most) / 2f; if (x >= a.radius || Open(Arc(c, u, i, x, t[i]))) r[i] = x; }
                    }
                var l = new List<Leg>(); float2 at = c[0], d;
                for (int i = 1; i < n; i++)
                {
                    if (i < n - 1 && t[i] == 0f) continue;
                    // From the end of the last bend: a corner that hardly turns is left out, so the direction is worked out again.
                    var g = i < n - 1 ? Arc(c, u, i, r[i], t[i]) : new Leg { at = c[n - 1] };
                    float2 v = g.at - at; float m1 = math.length(v); if (m1 > 0.05f) l.Add(new Leg { at = at, dir = v / m1, length = m1 });
                    if (i < n - 1) { l.Add(g); at = Dubins.At(g, g.length, out d); sum += (a.wide - math.min(a.wide, r[i])) * 0.4f; }
                }
                if (a.via != null)
                    foreach (var v in a.via)
                    {
                        float near = no, room = 0f;
                        foreach (var g in l)
                        {
                            if (math.distance(g.at, v.at) > g.length + v.reach + 1f) continue;
                            float d1;
                            if (g.radius == 0f) d1 = math.distance(g.at + g.dir * math.clamp(math.dot(v.at - g.at, g.dir), 0f, g.length), v.at);
                            else { d1 = no; int k = (int)math.ceil(g.length / 20f); for (int j = 0; j <= k; j++) d1 = math.min(d1, math.distance(Dubins.At(g, g.length * j / k, out d), v.at)); }
                            near = math.min(near, d1);
                            // A straight counts as far as its middle can lie near the place.
                            if (v.straight > 0f && g.radius == 0f && d1 <= v.reach) { float x = math.dot(v.at - g.at, g.dir); room = math.max(room, math.min(g.length, 2f * (math.min(x, g.length - x) + v.reach))); }
                        }
                        if (near > v.reach) { m_Miss = true; m_At = v.at; return no; }
                        sum += math.max(0f, v.straight - room) * 3f;
                    }
                foreach (var g in l)
                {
                    float p; if (!m_Known.TryGetValue(g, out p)) m_Known[g] = p = Price(new List<Leg> { g });
                    if (float.IsInfinity(p)) { m_Miss = true; m_At = Dubins.At(g, g.length / 2f, out d); return no; }
                    sum += p;
                }
                legs = l;
                return sum;
            }

            /// <summary>Most of the line stays as it is when one corner moves, so what its parts cost is kept.</summary>
            private readonly Dictionary<Leg, float> m_Known = new Dictionary<Leg, float>(new Same());
            private sealed class Same : IEqualityComparer<Leg>
            {
                public bool Equals(Leg x, Leg y) => x.at.x == y.at.x && x.at.y == y.at.y && x.dir.x == y.dir.x && x.dir.y == y.dir.y && x.length == y.length && x.radius == y.radius;
                public int GetHashCode(Leg g) => ((g.at.x.GetHashCode() * 31 + g.at.y.GetHashCode()) * 31 + g.length.GetHashCode()) * 31 + g.dir.x.GetHashCode();
            }

            private static Leg Arc(List<float2> c, float2[] u, int i, float r, float t) => new Leg { at = c[i] - u[i - 1] * (r * t), dir = u[i - 1], length = 2f * math.atan(t) * r, radius = u[i - 1].x * u[i].y - u[i - 1].y * u[i].x > 0f ? -r : r };
        }
    }
}
