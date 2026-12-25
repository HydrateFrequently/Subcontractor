using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>A place where tracks are one surface: they share a node, or lie side by side until they are apart.</summary>
    public sealed class Joint
    {
        public string[] names;
        public V at;
        public double reach = 30;
        /// <summary>One junction for several ramps: they end beside the middle of the road, each on its own side, and not in it.</summary>
        public bool beside;
        public bool Has(Track a, Track b) => Array.IndexOf(names, a.name) >= 0 && Array.IndexOf(names, b.name) >= 0;
    }

    /// <summary>Which side of a road a ramp leaves or joins on. On: the road ends there and the ramp is its continuation.</summary>
    public enum Side { Right, Left, On }

    /// <summary>Where a ramp leaves (or joins) another road: that road has extra lanes before (or after) it.</summary>
    public sealed class Mouth
    {
        public Track ramp, host;
        public double station;
        public bool leaves;
        public Side side;
        /// <summary>Lanes of the ramp there: two when another ramp shares it.</summary>
        public int lanes = 1;
        /// <summary>Length of the extra lane, or below 0 for the usual one.</summary>
        public double extra = -1;
        /// <summary>For an entry with an exit soon after it, and for that exit: the other one. One extra lane runs from the first to the second.</summary>
        public Mouth mate;
    }

    [Flags] public enum Turning { None = 0, Left = 1, Right = 2, Straight = 4 }

    /// <summary>A turn that traffic of a road may not make where it arrives at a junction. heading: only traffic that drives about that way, for a two-way road.</summary>
    public sealed class Ban { public string track; public V at; public Turning turns; public double? heading; }

    /// <summary>One interchange while it is being worked out: its roads, where they join, and in the end their heights.</summary>
    public sealed class Plan
    {
        public string type;
        public readonly List<Track> tracks = new List<Track>();
        public readonly List<Joint> joints = new List<Joint>();
        public readonly List<Mouth> mouths = new List<Mouth>();
        public readonly HashSet<string> locked = new HashSet<string>();
        public List<Meeting> meetings = new List<Meeting>();
        public readonly Dictionary<string, Func<Track, int, double>> ranks = new Dictionary<string, Func<Track, int, double>>();
        /// <summary>Which directions it connects: from, to.</summary>
        public readonly List<string> ways = new List<string>();
        public Limits limits;
        /// <summary>Height of the land, or null for flat land at 0.</summary>
        public Func<V, double> land;
        /// <summary>The land as it is shaped for these roads: they lie on it, and only cut so deep into the real one as the limits allow.</summary>
        public Func<V, double> graded;
        public double highest = 40, score;
        /// <summary>How many posts of pillars would stand on a road below, which the game refuses.</summary>
        public int onRoads;
        public readonly Dictionary<string, double> used = new Dictionary<string, double>();

        /// <summary>Where junctions get traffic lights, and which turns are forbidden.</summary>
        public readonly List<V> lights = new List<V>();
        public readonly List<Ban> bans = new List<Ban>();

        /// <summary>Added to the score of a layout that is only for places where the usual one does not fit.</summary>
        public double malus;
        /// <summary>The highways should stay on the ground: each metre that they are lifted counts.</summary>
        public bool low;

        /// <summary>Stretches of highways that are not where the highway would be by itself: they belong to the interchange.</summary>
        public readonly Dictionary<string, double> bent = new Dictionary<string, double>();

        /// <summary>The highways as they were asked for, with the gaps where their legs end.</summary>
        public readonly List<Highway> legs = new List<Highway>();

        /// <summary>How far to its right a carriageway has to go until its leg ends at a distance along it.</summary>
        private double Leg(Track t, double s)
        {
            var at = t.At(s, out _); Highway best = null; double near = 1e9, station = 0;
            foreach (var h in legs) { double q = h.middle.Nearest(at), d = (h.middle.At(q, out _) - at).Length; if (d < near) { near = d; best = h; station = q; } }
            if (best == null) return 0;
            double gap = station > 0 ? best.ahead : best.behind; return gap > 0 ? (gap - best.gap) / 2 : 0;
        }

        public Plan(Limits l) { limits = l; highest = l.highest; }

        public Track Add(Track t, double rank) { tracks.Add(t); ranks[t.name] = (x, i) => rank; return t; }
        public Track Add(Track t, Func<Track, int, double> rank) { tracks.Add(t); ranks[t.name] = rank; return t; }
        public double Rank(Track t, int i) => t.kind == Kind.Fixed && !ranks.ContainsKey(t.name) ? (land != null && t.y[i] - land(t.p[i]) > 5 ? 50 : -1) : ranks[t.name](t, i);
        public void Join(V at, double reach, params string[] names) => joints.Add(new Joint { at = at, reach = reach, names = names });

        public double Slope(Track t) => t.level ? 0 : t.kind == Kind.Main ? limits.highwaySlope : t.kind == Kind.Ramp ? limits.rampSlope : limits.roadSlope;
        private double[] Land(Track t) { if (!m_Land.TryGetValue(t, out var y) || y.Length != t.Count) m_Land[t] = y = t.p.Select(q => land == null ? 0 : land(q)).ToArray(); return y; }
        private readonly Dictionary<Track, double[]> m_Land = new Dictionary<Track, double[]>();
        /// <summary>Whether the land around the middle is anything but level.</summary>
        public bool Uneven { get { if (m_Uneven == null) { double y = Ground(new V()); m_Uneven = land != null && Enumerable.Range(0, 48).Any(i => Math.Abs(Ground(V.Along(i % 12 * Math.PI / 6) * (100 + i / 12 * 120)) - y) > 0.5); } return m_Uneven.Value; } }
        private bool? m_Uneven;
        public double Ground(V q) => land == null ? 0 : land(q);
        public double Ground(Track t, int i) => t.kind == Kind.Fixed ? t.y[i] : Land(t)[i];
        public double Floor(Track t, int i) => Floors(t)[i];
        private readonly Dictionary<Track, double[]> m_Ends = new Dictionary<Track, double[]>();
        private readonly Dictionary<Track, double[]> m_Floor = new Dictionary<Track, double[]>();
        /// <summary>Whether two carriageways are the two directions of one highway: A+ and A-, also where one goes on as "A+ on" behind the interchange.</summary>
        private static bool Opposite(Track a, Track b) => a.kind == Kind.Main && b.kind == Kind.Main && a.name.Length > 1 && b.name.Length > 1 && a.name[0] == b.name[0] && (a.name[1] == '+' && b.name[1] == '-' || a.name[1] == '-' && b.name[1] == '+');

        /// <summary>The lowest that a road may lie. Far out a new highway is as high as where the interchange ends: that part is cut away later.</summary>
        private double[] Floors(Track t)
        {
            if (t.floor != null) return t.floor;
            if (m_Floor.TryGetValue(t, out var y) && y.Length == t.Count) return y;
            var g = Land(t); y = new double[t.Count]; for (int i = 0; i < y.Length; i++) y[i] = graded == null ? g[i] : Math.Max(g[i] - limits.dig, Math.Min(g[i] + kBank, graded(t.p[i])));
            if (t.kind == Kind.Main || t.kind == Kind.Road && !t.level)
            {
                var at = mouths.Where(m => m.host == t || m.ramp == t).Select(m => m.host == t ? m.station : m.leaves ? t.first : t.Last).ToList();
                // The other direction of the same highway counts too, so that both are cut off at the same place.
                at.AddRange(mouths.Where(m => Opposite(t, m.host)).Select(m => t.Nearest(m.host.At(m.station, out _))));
                if (t.kind == Kind.Main && bent.Count > 0) { double far = bent.Values.Max(); at.Add(-far); at.Add(far); }
                double legs = kLegs + (this.legs.Any(h => h.ahead > 0 || h.behind > 0) ? 300 : 0);
                Meet from = Stumps.At(this, t, -1), to = Stumps.At(this, t, 1);
                if (at.Count > 0) { int a = from != null ? 0 : t.Index(Math.Min(0, at.Min()) - legs), b = to != null ? t.Count - 1 : t.Index(Math.Max(0, at.Max()) + legs); m_Ends[t] = new[] { t.Station(a), t.Station(b) }; for (int i = 0; i < a; i++) y[i] = y[a]; for (int i = b + 1; i < y.Length; i++) y[i] = y[b]; }
                foreach (var m in new[] { from, to }) if (m != null) for (int i = 0; i < y.Length; i++) y[i] = m.Floor(t.Station(i), y[i], g[i] - limits.dig, Slope(t));
            }
            return m_Floor[t] = y;
        }
        private const double kLegs = 500, kDown = 450, kBank = 4; // no bank is higher just to be level
        /// <summary>Whether this place of a road can be part of what is built, and not of the long rest of a highway.</summary>
        public bool Counts(Track t, int i)
        {
            if (t.kind == Kind.Ramp) return true; double s = t.Station(i);
            return Math.Abs(s) < 300 || mouths.Any(m => m.host == t && Math.Abs(m.station - s) < limits.extra + 60);
        }
        /// <summary>From the surface of the lower road to the surface of the upper one.</summary>
        public double Clear(Track low, Track up) => low.kind == Kind.Fixed ? Math.Max(limits.clear, limits.clearFixed) : limits.clear;
        /// <summary>The first of two roads on one surface that the other follows.</summary>
        public bool Leads(Track a, Track b)
        {
            if (a.kind != b.kind) return a.kind == Kind.Main || a.kind == Kind.Road && b.kind == Kind.Ramp;
            return !mouths.Any(m => m.ramp == a && m.host == b && m.side != Side.On);
        }

        /// <summary>Lanes of a road at a place with those that ramps add there, and how far its middle moves to the right for them. most: the most it can have.</summary>
        public int Lanes(Track t, double s, out double right, int most, int deep = 0)
        {
            int n = t.lanes; right = 0;
            if (deep < 5)
                foreach (var m in mouths)
                {
                    if (m.host != t || m.side == Side.On || m.mate != null && m.leaves) continue;
                    double far = t.kind == Kind.Ramp ? 1e6 : m.mate != null ? m.extra : (m.extra < 0 ? limits.extra : m.extra) + Pieces.kShortest / 2;
                    if (m.leaves ? s > m.station || s < m.station - far : s < m.station || s > m.station + far) continue;
                    int more = Math.Min(Lanes(m.ramp, m.leaves ? m.ramp.first + 1 : m.ramp.Last - 1, out _, most, deep + 1), most - n); if (more <= 0) continue;
                    n += more; right += (m.side == Side.Left ? -1 : 1) * more * limits.lane / 2;
                }
            return n;
        }

        /// <summary>
        /// Where an exit follows an entry so closely that their extra lanes would meet, as between the loops of a cloverleaf, one lane runs through. Two lanes
        /// that overlap begin and end a few tens of metres from the joints, and the game refuses such short pieces between wide nodes (rc7, 2026-12-25).
        /// </summary>
        public void Mate()
        {
            foreach (var m in mouths) m.mate = null;
            foreach (var g in mouths.Where(m => m.side != Side.On && m.host.kind == Kind.Main).GroupBy(m => Tuple.Create(m.host, m.side)))
            {
                var l = g.OrderBy(m => m.station).ToList();
                for (int i = 1; i < l.Count; i++)
                {
                    Mouth a = l[i - 1], b = l[i]; double apart = b.station - a.station; if (a.leaves || !b.leaves || apart > 2.2 * limits.extra || Lanes(a.ramp, a.ramp.Last - 1, out _, 5) != Lanes(b.ramp, b.ramp.first + 1, out _, 5)) continue;
                    a.mate = b; b.mate = a; a.extra = b.extra = apart;
                }
            }
        }

        /// <summary>How far behind a joint its two roads have to stay in one piece.</summary>
        public double Beside(Mouth m) => limits.Beside(Lanes(m.ramp, m.leaves ? m.ramp.first + 1 : m.ramp.Last - 1, out _, 5), m.host.lanes);

        /// <summary>From the middle of a road to the middle of a ramp's lane beside it, once the extra lane has become the ramp.</summary>
        public double Aside(Track host) => host.kind == Kind.Ramp ? limits.lane : (host.lanes + 1) * limits.lane / 2;

        private void Start(Track host, double s, Side side, out V at, out double heading)
        {
            at = host.Beside(s, side == Side.On ? 0 : side == Side.Left ? -Aside(host) : Aside(host), out double h);
            heading = h + (side == Side.On ? 0 : side == Side.Left ? limits.stubAngle : -limits.stubAngle);
        }

        private void Stop(Track host, double s, Side side, out V at, out double heading)
        {
            at = host.Beside(s, side == Side.On ? 0 : side == Side.Left ? -Aside(host) : Aside(host), out double h);
            heading = h + (side == Side.On ? 0 : side == Side.Left ? -limits.stubAngle : limits.stubAngle);
        }

        /// <summary>
        /// A ramp of a given shape from one road to another: finds the two places along them where it fits exactly. turn: the whole turn between the
        /// two roads at distance 0. from, to: where to begin looking. The stubs come on top of the parts.
        /// </summary>
        public Track Fit(string name, Track a, Track b, double turn, IList<Part> parts, double from, double to, double rank, out string why, Side outOn = Side.Right, Side inOn = Side.Right)
        {
            why = null;
            var all = new List<Part> (); if (outOn != Side.On) all.Add(Part.Straight(limits.stub)); all.AddRange(parts); if (inOn != Side.On) all.Add(Part.Straight(limits.stub));
            a.At(0, out double ha); b.At(0, out double hb);
            Func<double, double, double> Whole = (hs, he) => turn + (he - hb) - (hs - ha);
            Func<double, double, V> Miss = (u, v) =>
            {
                V p, q; double hs, he; Start(a, u, outOn, out p, out hs); Stop(b, v, inOn, out q, out he);
                return p + Path.Reach(all, Whole(hs, he)).Turn(hs) - q;
            };
            double sa = from, sb = to; var m = Miss(sa, sb);
            for (int i = 0; i < 25 && m.Length > 0.002; i++)
            {
                V du = (Miss(sa + 1, sb) - m), dv = (Miss(sa, sb + 1) - m); double det = du.Cross(dv);
                if (Math.Abs(det) < 1e-4) break;
                double x = -m.Cross(dv) / det, z = -du.Cross(m) / det, k = Math.Min(1, 200 / Math.Max(Math.Abs(x), Math.Abs(z)));
                sa += x * k; sb += z * k;
                if (Math.Abs(sa) > 4000 || Math.Abs(sb) > 4000) break;
                m = Miss(sa, sb);
            }
            if (!(m.Length <= 0.002)) { why = $"{name}: no place where it fits both roads"; return null; }
            Start(a, sa, outOn, out var at, out double h0); Stop(b, sb, inOn, out _, out double h1);
            double whole = Whole(h0, h1); Path.Total(all, whole, out double rest);
            // The bend that takes the rest has to keep turning the way the ramp as a whole does.
            if (Math.Abs(rest) > 0.01 && Math.Sign(rest) != Math.Sign(turn)) { why = $"{name}: its bends turn more than the roads do"; return null; }
            return Placed(Path.Lay(name, at, h0, all, whole), a, sa, b, sb, rank, outOn, inOn);
        }

        /// <summary>A ramp between two given places, by way of given lines (a place and a heading each).</summary>
        public Track Link(string name, Track a, double sa, Track b, double sb, IList<KeyValuePair<V, double>> by, IList<double> radius, double least, double rank, out string why, Side outOn = Side.Right, Side inOn = Side.Right, IList<double> turns = null)
        {
            Start(a, sa, outOn, out var p, out double h0); Stop(b, sb, inOn, out var q, out double h1);
            var l = new List<KeyValuePair<V, double>> { new KeyValuePair<V, double>(p, h0) }; if (by != null) l.AddRange(by); l.Add(new KeyValuePair<V, double>(q, h1));
            var t = Path.Corners(name, l, radius, least, out why, turns);
            return t == null ? null : Placed(t, a, sa, b, sb, rank, outOn, inOn);
        }

        /// <summary>
        /// A ramp from a highway to a place on another road, or the other way round when it arrives there. Where it does not fit at this distance along
        /// the highway, the places near it are tried, up to slide metres on; below 0 only back, and with both set both ways.
        /// </summary>
        public Track Reach(string name, Track host, double s, bool leaves, IList<KeyValuePair<V, double>> by, IList<double> radius, double least, double rank, out string why, Side side = Side.Right, IList<double> turns = null, double slide = 240, bool both = true)
        {
            why = null; string first = null;
            // Where the highway and the first line run nearly side by side a single bend cannot join them: then over a slanted line between the two.
            foreach (double slant in turns == null ? new[] { 0.0, 8, 16, 26 } : new[] { 0.0 })
                for (double off = 0; off <= Math.Abs(slide); off += slant > 0 ? 24 : 12)
                    foreach (int way in off == 0 || !both ? new[] { Math.Sign(slide) } : new[] { 1, -1 })
                    {
                        var l = new List<KeyValuePair<V, double>>(by); var r = new List<double>(radius); V p; double h, at = s + off * way;
                        if (leaves) Start(host, at, side, out p, out h); else Stop(host, at, side, out p, out h);
                        int end = leaves ? 0 : l.Count - 1;
                        if (slant > 0)
                        {
                            var to = leaves ? l[end].Key - p : p - l[end].Key; double chord = Math.Atan2(to.z, to.x), off0 = Track.Wrap(chord - h);
                            if (Math.Abs(off0) > 1) continue;
                            l.Insert(leaves ? 0 : l.Count, new KeyValuePair<V, double>((l[end].Key + p) * 0.5, chord + Math.Sign(off0) * slant * Math.PI / 180)); r.Insert(leaves ? 0 : r.Count, 160);
                        }
                        l.Insert(leaves ? 0 : l.Count, new KeyValuePair<V, double>(p, h));
                        var t = Path.Corners(name, l, r, least, out why, turns);
                        if (t != null) return leaves ? Placed(t, host, at, null, 0, rank, side, Side.Right) : Placed(t, null, 0, host, at, rank, Side.Right, side);
                        first = first ?? why;
                    }
            why = first;
            return null;
        }

        private Track Placed(Track t, Track a, double sa, Track b, double sb, double rank, Side outOn, Side inOn)
        {
            Add(t, rank);
            if (a != null) { mouths.Add(new Mouth { ramp = t, host = a, station = sa, leaves = true, side = outOn }); Join(t.p[0], 30, t.name, a.name); }
            if (b != null) { mouths.Add(new Mouth { ramp = t, host = b, station = sb, side = inOn }); Join(t.p[t.Count - 1], 30, t.name, b.name); }
            return t;
        }

        public Mouth Out(Track ramp) => mouths.FirstOrDefault(m => m.ramp == ramp && m.leaves);
        public Mouth In(Track ramp) => mouths.FirstOrDefault(m => m.ramp == ramp && !m.leaves);

        /// <summary>From where to where a highway or road is needed: by ramps, extra lanes, and with meetings by roads above and below it. False when nothing needs it.</summary>
        public bool Needs(Track t, bool above, out double from, out double to)
        {
            double lo = 1e9, hi = -1e9; Action<double> need = s => { if (s < lo) lo = s; if (s > hi) hi = s; };
            foreach (var m in mouths) if (m.host == t) { need(m.station); if (m.side != Side.On) need(m.station + (m.leaves ? -1 : 1) * limits.extra); }
            foreach (var j in joints) if (Array.IndexOf(j.names, t.name) >= 0) for (int i = 0; i < t.Count; i++) if ((t.p[i] - j.at).Length < Math.Min(20, j.reach)) need(t.Station(i));
            if (above) foreach (var m in meetings) if (m.a == t || m.b == t) { var l = m.a == t ? m.ia : m.ib; need(t.Station(l.Min())); need(t.Station(l.Max())); }
            if (bent.TryGetValue(t.name, out double far)) { need(-far); need(far); }
            from = lo; to = hi; return lo <= hi;
        }

        /// <summary>
        /// Ends the highways and roads a little after the last thing that needs them: a ramp, an extra lane, or a bridge that has to come down.
        /// After that a carriageway eases over to where its leg wants it. node: where such a road may end, for one that is there already: gets the road, a
        /// distance and a direction, and gives the next such distance. aside: how far to its right the old road lies there.
        /// </summary>
        public void Trim(double arm, Func<Track, double, int, double> node = null, Func<Track, double, double> aside = null)
        {
            if (m_Trimmed) return; m_Trimmed = true;
            var span = new Dictionary<Track, double[]>();
            foreach (var t in tracks.ToList())
            {
                if (t.kind != Kind.Main && t.kind != Kind.Road || t.level) continue;
                if (!Needs(t, true, out double lo, out double hi)) continue;
                // On until it has come down, or up, to where it would lie by itself.
                if (t.y != null) { int i = t.Index(lo), k = t.Index(hi); int most = (int)(kDown / t.step), i0 = Math.Max(0, i - most), k0 = Math.Min(t.Count - 1, k + most); while (i > i0 && Math.Abs(t.y[i] - Floor(t, i)) > 0.3) i--; while (k < k0 && Math.Abs(t.y[k] - Floor(t, k)) > 0.3) k++; lo = Math.Min(lo, t.Station(i)); hi = Math.Max(hi, t.Station(k)); }
                span[t] = new[] { lo - arm, hi + arm };
            }
            foreach (var x in span.ToList())
            {
                // Both directions of a new highway end side by side, so that it can go on from there.
                var t = x.Key; double lo = x.Value[0], hi = x.Value[1]; bool stays = node != null && t.floor != null;
                if (!stays) foreach (var o in span) if (Opposite(t, o.Key))
                {
                    V far = o.Key.At(o.Value[1], out _), near = o.Key.At(o.Value[0], out _); double back = t.Nearest(far), on = t.Nearest(near);
                    if ((t.At(back, out _) - far).Length < 120) lo = Math.Min(lo, back); if ((t.At(on, out _) - near).Length < 120) hi = Math.Max(hi, on); // not one that ends on the other side of the interchange
                }
                if (m_Ends.TryGetValue(t, out var ends)) { lo = Math.Max(lo, ends[0]); hi = Math.Min(hi, ends[1]); }
                double from = lo, to = hi, before = 0, after = 0;
                for (int end = -1; end <= 1; end += 2)
                {
                    var stump = stays ? null : Stumps.At(this, t, end);
                    if (stump != null)
                    {
                        // Into the highway that is there, over all the way that is left for it.
                        if (end < 0) { lo = stump.station; before = stump.Aside(t); from = Math.Min(from, x.Value[0]); if (before != 0) from = Math.Max(from, lo + stump.Room(this, t)); }
                        else { hi = stump.station; after = stump.Aside(t); to = Math.Max(to, x.Value[1]); if (after != 0) to = Math.Min(to, hi - stump.Room(this, t)); }
                        continue;
                    }
                    double s = end < 0 ? lo : hi, was = s; if (end < 0 ? s <= t.first : s >= t.Last) continue; // the highway ends in the interchange
                    if (stays) s = node(t, s, end);
                    double off = t.kind != Kind.Main ? 0 : stays ? aside?.Invoke(t, s) ?? 0 : Leg(t, s);
                    if (Math.Abs(off) > 0.3)
                    {
                        s = was + end * Math.Max(60, Math.Sqrt(6 * Math.Abs(off) * limits.legBend));
                        if (stays) { s = node(t, s, end); off = aside(t, s); }
                    }
                    else off = 0;
                    if (end < 0) { lo = Math.Max(t.first, s); before = off; } else { hi = Math.Min(t.Last, s); after = off; }
                }
                var c = Cut(t, Math.Max(t.first, t.Station(t.Index(lo))), Math.Min(t.Last, t.Station(t.Index(hi))));
                if (c != null && (before != 0 || after != 0)) c.Aside(s => s < from ? before * Soft((from - s) / Math.Max(1, from - c.first)) : s > to ? after * Soft((s - to) / Math.Max(1, c.Last - to)) : 0);
            }
        }

        private bool m_Trimmed;
        private static double Soft(double f) { f = Math.Max(0, Math.Min(1, f)); return f * f * (3 - 2 * f); }

        /// <summary>Takes away the part of a road that nothing uses, for a highway that ends here.</summary>
        public Track Cut(Track t, double from, double to)
        {
            var c = t.Part(from, to); if (c == null) return null;
            tracks[tracks.IndexOf(t)] = c;
            foreach (var m in mouths) { if (m.host == t) m.host = c; if (m.ramp == t) m.ramp = c; }
            // Places along it are counted from its beginning.
            int off = (int)Math.Round((c.first - t.first) / t.step);
            foreach (var m in meetings) { if (m.a == t) { m.a = c; m.ia = m.ia.Select(i => Math.Max(0, Math.Min(c.Count - 1, i - off))).ToArray(); } if (m.b == t) { m.b = c; m.ib = m.ib.Select(i => Math.Max(0, Math.Min(c.Count - 1, i - off))).ToArray(); } }
            return c;
        }

        /// <summary>The same interchange in a mirror with all traffic going the other way, which keeps it on the right.</summary>
        public Plan Flipped()
        {
            var r = new Plan(limits) { type = type, highest = highest, score = score }; if (land != null) r.land = q => land(new V(-q.x, q.z)); if (graded != null) r.graded = q => graded(new V(-q.x, q.z));
            var to = new Dictionary<Track, Track>();
            foreach (var t in tracks) { var f = to[t] = t.Flipped(Other(t.name)); r.tracks.Add(f); if (ranks.TryGetValue(t.name, out var k)) { var was = t; r.ranks[f.name] = (x, i) => k(was, was.Count - 1 - i); } }
            foreach (var j in joints) r.joints.Add(new Joint { at = new V(-j.at.x, j.at.z), reach = j.reach, beside = j.beside, names = j.names.Select(Other).ToArray() });
            foreach (var m in mouths) r.mouths.Add(new Mouth { ramp = to[m.ramp], host = to[m.host], station = -m.station, leaves = !m.leaves, side = m.side, lanes = m.lanes });
            foreach (var x in bent) r.bent[Other(x.Key)] = x.Value;
            foreach (string w in ways) { int i = w.IndexOf(" to ", StringComparison.Ordinal); r.ways.Add(Other(w.Substring(i + 4)) + " to " + Other(w.Substring(0, i))); }
            return r;
        }
        /// <summary>The carriageway with the traffic of A+ is on the other side in the mirror, but it is still A+ when the highway is turned round as well.</summary>
        private static string Other(string name) => name;

        public IEnumerable<Track> Ramps => tracks.Where(t => t.kind == Kind.Ramp);
        public double Top => tracks.Where(t => t.kind != Kind.Fixed).Max(t => Enumerable.Range(0, t.Count).Max(i => Counts(t, i) ? t.y[i] - Ground(t, i) : 0));
        /// <summary>How wide and how deep all ramps together are.</summary>
        public V Size { get { var q = Ramps.SelectMany(t => t.p).ToList(); return new V(q.Max(v => v.x) - q.Min(v => v.x), q.Max(v => v.z) - q.Min(v => v.z)); } }
    }

    /// <summary>What the game and good taste allow. Everything can be set by whoever asks.</summary>
    public sealed class Limits
    {
        public Limits Copy() => (Limits)MemberwiseClone();
        public double lane = 4, border = 4;
        /// <summary>The joint of a ramp: a short straight at an angle from the node where the highway loses its extra lane.</summary>
        /// <summary>The bend with which the two directions of a highway go over to another gap at the end of a leg.</summary>
        public double legBend = 700;
        public double stub = 30, stubAngle = 15 * Math.PI / 180, extra = 140;
        public double rampSlope = 0.06, highwaySlope = 0.04, roadSlope = 0.06;
        public double clear = 11, clearFixed = 11, highest = 40;
        /// <summary>How deep a road may lie below the ground. From about 12 m the game makes a tunnel of it.</summary>
        public double dig = 9;
        /// <summary>The longest piece of a bridge, and how far beside a road below a pillar has to stand.</summary>
        public double bridge = 80, pillar = 3.5;
        /// <summary>
        /// How far from the middle of a road its posts stand: one below the middle of a narrow road, two below a wide one (0: one). The game chooses the
        /// frame that is nearest to the road's width less 1 m, and the frame says where its posts are; it does not look at what lies below. The frame
        /// itself ends 3 m under the surface, clear of the road below. Read from the game's code and road types on 2026-12-25 (SubObjectSystem).
        /// Seen on rc7 and rc8: two lanes stand on two posts 2 m from the middle, and the game wants 3 m from the middle of a post to a road.
        /// </summary>
        public double Post(Track t, int lanes) => Post(t.kind == Kind.Road || t.level, t.width, lanes);
        public double Post(Bit b) => Post(b.kind == Kind.Road || b.ring, b.width, b.lanes);
        private static double Post(bool street, double width, int lanes) => street ? width < 14 ? 2 : 6 : lanes <= 1 ? 0 : lanes == 2 ? 2 : lanes == 3 ? 4 : lanes == 4 ? 5.75 : 7.25;
        /// <summary>How wide the road of a roundabout is.</summary>
        public double ringWidth = 12;
        public double loop = 50, ramp = 65;
        /// <summary>The least distance between an entry and the next exit on the same side; closer than this traffic weaves.</summary>
        public double weave = 600;
        /// <summary>
        /// How far behind a joint both roads have to stay in one piece: until their facing borders meet, and a little more. The game cuts the roads of a node
        /// back to there. When a node or a change from the ground to a bridge comes before, it refuses the joint as InvalidShape: 22 of 26 refused joints
        /// had such a change 30 to 55 m behind them, and only 5 % of the accepted ones (2026-12-25).
        /// </summary>
        public double Beside(int ramp, int host) => Math.Min(90, (Width(ramp) + Width(host)) / 2 / Math.Sin(Math.Max(0.05, stubAngle)) + 12);
        public double Width(int lanes) => lanes * lane + border;
    }
}
