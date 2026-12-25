using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>The open end of a highway that is there, which a leg of the interchange runs into: its two nodes, and which way it goes on.</summary>
    public sealed class Stump
    {
        public string id = "";
        /// <summary>Halfway between the two nodes.</summary>
        public V at;
        /// <summary>Away from the interchange, and how much it climbs that way for each metre.</summary>
        public double heading, grade;
        /// <summary>The two nodes, to the right and to the left as seen going away, with their heights.</summary>
        public V right, left;
        public double rightY, leftY;

        public double Gap => Math.Abs((right - left).Dot(V.Right(heading)));

        /// <summary>In a mirror, where the other carriageway is the one that goes away.</summary>
        public Stump Mirrored() => new Stump { id = id, at = new V(-at.x, at.z), heading = Math.PI - heading, grade = grade, right = new V(-left.x, left.z), left = new V(-right.x, right.z), rightY = leftY, leftY = rightY };
    }

    /// <summary>Where one carriageway runs into its node of a stump.</summary>
    public sealed class Meet
    {
        public Stump stump; public V node; public double y, station;
        /// <summary>1: at the end of the track, -1: at its beginning.</summary>
        public int end;
        /// <summary>The first metres climb as the stump does.</summary>
        private const double kSame = 30;

        /// <summary>How far to the right of the track the node lies.</summary>
        public double Aside(Track t) { var q = t.At(station, out double h); double d = (node - q).Dot(V.Right(h)); return Math.Abs(d) < 0.05 ? 0 : d; }

        /// <summary>The metres that a carriageway needs to get over to the node.</summary>
        public double Room(Plan p, Track t) { double d = Math.Abs(Aside(t)); return d < 0.3 ? 0 : Math.Max(60, Math.Sqrt(6 * d * p.limits.legBend)); }

        /// <summary>The lowest height at a distance, given the one that the land asks for: from the node on no steeper than the road may be.</summary>
        public double Floor(double s, double land, double deepest, double slope)
        {
            double away = (station - s) * end, g = Math.Max(-slope, Math.Min(slope, stump.grade)); // away: back towards the interchange
            if (away <= kSame) return y - g * away;
            double at = y - g * kSame, most = 0.9 * slope * (away - kSame);
            return Math.Max(at - most, Math.Max(deepest, Math.Min(at + most, land)));
        }
    }

    /// <summary>Legs that run into highways that are there.</summary>
    public static class Stumps
    {
        /// <summary>A leg goes on for so long behind the nodes while it is worked out, so that everything is smooth there.</summary>
        private const double kPast = 20;

        /// <summary>
        /// Bends the legs of a highway so that they end at stumps. Near the crossing it keeps its line for as long as it can. Null, or why it cannot.
        /// Every stump has to lie on the side that its leg goes to.
        /// </summary>
        public static string Join(Highway h, IList<Stump> stumps, double half = 1500)
        {
            var sides = new List<V>[2];
            for (int k = 0; k < 2; k++)
            {
                int way = k == 0 ? -1 : 1; var line = sides[k] = new List<V>();
                Func<double, KeyValuePair<V, double>> At = s => { var q = h.middle.At(way * s, out double a); return new KeyValuePair<V, double>(q, way > 0 ? a : a + Math.PI); };
                var mine = stumps.Where(s => (s.at - At(0).Key).Dot(h.middle.At(way * 400, out _) - At(0).Key) > 0).ToList();
                if (mine.Count > 1) return $"{mine[0].id} and {mine[1].id} lie on the same side of the crossing, and a leg can only run into one of them";
                if (mine.Count == 0) { for (double s = 5; s <= half; s += 5) line.Add(At(s).Key); continue; }
                var to = mine[0]; double far = (to.at - At(0).Key).Length; List<V> found = null;
                // Straight for long and a wide bend first; then less of both.
                foreach (double least in new[] { 400.0, 0 })
                {
                    foreach (double radius in new[] { 1000.0, 700, 500, 350, 250 })
                    {
                        for (double s = far - 20; s >= least && found == null; s -= 20) { var p = At(s); var l = Bend(p.Key, p.Value, to.at, to.heading, radius); if (l == null) continue; found = new List<V>(); for (double x = 5; x < s; x += 5) found.Add(At(x).Key); if (s > 0) found.Add(p.Key); found.AddRange(l); }
                        if (found != null) break;
                    }
                    if (found != null) break;
                }
                if (found == null) return FormattableString.Invariant($"no bend of at least 250 m radius leads from the crossing into {to.id}, {far:0} m away: turn the highway's heading more towards it, or move the crossing");
                line.AddRange(found); for (double s = 5; s <= kPast; s += 5) line.Add(to.at + V.Along(to.heading) * s);
                h.stumps.Add(to);
            }
            var m = Track.Through(h.middle.name, h.middle.kind, Enumerable.Reverse(sides[0]).Concat(new[] { h.middle.At(0, out _) }).Concat(sides[1]).ToList());
            var middle = h.middle.At(0, out _); m.first = -m.Nearest(middle); m.lanes = h.middle.lanes; m.width = h.middle.width; m.twoWay = h.middle.twoWay; h.middle = m;
            return null;
        }

        /// <summary>Two bends, one after the other, from a place to another with the headings given there. Null when one of them is too tight or turns too far.</summary>
        private static List<V> Bend(V a, double ha, V b, double hb, double least)
        {
            V v = b - a, s = V.Along(ha), e = V.Along(hb), t = s + e; double q = 2 * (s.Dot(e) - 1), d;
            if (v.Dot(s) <= 0 || v.Dot(e) <= 0) return null;
            if (Math.Abs(q) < 1e-9) d = v.Dot(v) / (2 * v.Dot(t));
            else { double k = 2 * v.Dot(t), root = Math.Sqrt(k * k - 4 * q * v.Dot(v)); d = (k - root) / (2 * q); } // q is below 0, so there is one above 0
            if (!(d > 1)) return null;
            V half = (a + s * d + b - e * d) * 0.5; var r = new List<V>();
            return Arc(a, ha, half, least, r) && Arc(b, hb + Math.PI, half, least, null) ? Back(r, b, hb, half) : null;
        }

        private static List<V> Back(List<V> r, V b, double hb, V half) { var l = new List<V>(); Arc(b, hb + Math.PI, half, 0, l); l.Reverse(); r.AddRange(l.Skip(1)); r.Add(b); return r; }

        /// <summary>An arc from a place with a heading to another place, without its first point.</summary>
        private static bool Arc(V a, double heading, V to, double least, List<V> into)
        {
            var d = to - a; double c = d.Length, turn = 2 * Track.Wrap(Math.Atan2(d.z, d.x) - heading);
            if (Math.Abs(turn) > 1.7) return false;
            double radius = Math.Abs(turn) < 1e-6 ? 1e9 : c / (2 * Math.Sin(Math.Abs(turn) / 2)); if (radius < least) return false;
            if (into == null) return true;
            double length = Math.Abs(turn) < 1e-6 ? c : radius * Math.Abs(turn); int n = Math.Max(1, (int)Math.Round(length / 5));
            for (int i = 1; i <= n; i++) { double f = (double)i / n, x = turn * f; into.Add(Math.Abs(turn) < 1e-6 ? a + d * f : a + V.Along(heading + x / 2) * (2 * radius * Math.Sin(Math.Abs(x) / 2))); }
            return true;
        }

        /// <summary>The stump that a carriageway runs into at its end (1) or its beginning (-1), or null.</summary>
        public static Meet At(Plan p, Track t, int end)
        {
            if (t.kind != Kind.Main) return null;
            var q = end > 0 ? t.p[t.Count - 1] : t.p[0]; double h = end > 0 ? t.heading[t.Count - 1] : t.heading[0] + Math.PI;
            foreach (var s in p.legs.SelectMany(l => l.stumps))
            {
                var d = q - s.at; if (Math.Cos(h - s.heading) < 0.9 || Math.Abs(d.Dot(V.Along(s.heading)) - kPast) > 10 || Math.Abs(d.Dot(V.Right(s.heading))) > 60) continue;
                // Traffic keeps right: what goes away does so on the right.
                var m = new Meet { stump = s, node = end > 0 ? s.right : s.left, y = end > 0 ? s.rightY : s.leftY, end = end }; double near = end > 0 ? t.Last : t.first; var at = t.At(near, out double g);
                m.station = near + (m.node - at).Dot(V.Along(g)); return m;
            }
            return null;
        }

        /// <summary>Why a leg does not fit between the last ramp and its stump, or null: then the heights end exactly at the nodes.</summary>
        public static string Reached(Plan p)
        {
            foreach (var t in p.tracks)
                foreach (int end in new[] { -1, 1 })
                {
                    var m = At(p, t, end); if (m == null) continue;
                    if (p.Needs(t, false, out double lo, out double hi))
                    {
                        double left = end > 0 ? m.station - hi : lo - m.station, need = 20 + m.Room(p, t);
                        if (left < need) return FormattableString.Invariant($"{t.name} is {need - left:0} m too short: the interchange needs more room before the highway {m.stump.id}");
                    }
                    double off = m.y - t.Height(m.station); if (Math.Abs(off) > 0.6) return FormattableString.Invariant($"{t.name} would reach the highway {m.stump.id} {Math.Abs(off):0.0} m too {(off < 0 ? "high" : "low")}");
                    for (int i = 0; i < t.Count; i++) { double d = Math.Abs(t.Station(i) - m.station); if (d < 100) t.y[i] += off * (1 - d / 100); }
                }
            return null;
        }
    }
}
