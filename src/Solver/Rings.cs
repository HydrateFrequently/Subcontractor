using System;
using System.Collections.Generic;
using System.Linq;
using Line = System.Collections.Generic.KeyValuePair<RampSolver.V, double>;

namespace RampSolver
{
    /// <summary>Interchanges around a ring: a roundabout under, over or between the roads, and the Pinavia.</summary>
    internal static class Rings
    {
        private const double kPi = Math.PI;

        public static IEnumerable<Recipe> All()
        {
            var knobs = new[] { new Knob("ring_radius", 70, 95, 160, "radius of the roundabout"), new Knob("reach", 240, 270, 420, "from the crossing to where the ramps leave and join") };
            yield return new Recipe { name = "Roundabout, two levels", about = "the road ends at a large roundabout over the highway", joins = "road", least = 65, most = 115, knobs = knobs, build = (s, k) => Ring(s, k, false) };
            yield return new Recipe { name = "Roundabout, three levels", about = "a large roundabout between two highways", joins = "cross", least = 65, most = 115, knobs = knobs, build = (s, k) => Ring(s, k, true) };
            yield return new Recipe { name = "Pinavia", about = "all traffic runs around a wide ring; each road in climbs over it once, and nobody changes lanes", joins = "cross", least = 70, most = 110, build = Pinavia,
                knobs = new[] { new Knob("ring_size", 180, 260, 420, "from the middle to the sides of the ring"), new Knob("ring_radius", 100, 130, 200, "bend of the ring at its corners"), new Knob("entry_radius", 110, 170, 260, "bend of the roads in and out"), new Knob("outer_radius", 100, 150, 260, "bend of the right turns") } };
        }

        private static Built Ring(Site site, Func<string, double> k, bool three)
        {
            double r = k("ring_radius"), far = k("reach"); string why; Plan plan; Track[] hosts; V c; Track crossing = null;
            if (three)
            {
                plan = site.Begin("Roundabout, three levels"); hosts = site.Carriageways(site.a, plan, 0).Concat(site.Carriageways(site.b, plan, 2)).ToArray(); c = site.a.middle.At(0, out _);
                foreach (var h in hosts) { plan.ways.Add(h.name + " to ring"); plan.ways.Add("ring to " + h.name); }
            }
            else { plan = Roads.Begin(site, "Roundabout, two levels", out var halves); hosts = halves.Select(h => h.host).ToArray(); c = halves[0].road.At(0, out _); var road = crossing = halves[0].road; Roads.Lay(plan, site, road, "road in", road.first, -r); Roads.Lay(plan, site, road, "road out", r, road.Last); plan.Join(road.At(-r, out _), 25, "ring", "road in"); plan.Join(road.At(r, out _), 25, "ring", "road out"); }
            Roads.Ring(plan, "ring", c, r, 1);
            var names = new List<string> { "ring" }; foreach (var h in hosts) { names.Add("off " + h.name); names.Add("on " + h.name); }
            // As at any roundabout a ramp comes from outside, close to the leg that it belongs to, and reaches the ring at a steep angle. Between two
            // legs there are two of them, so where the legs are closer together the ramps lie closer to their legs.
            double lean = 60 * kPi / 180;
            foreach (var h in hosts)
            {
                h.At(0, out double g); double way = 0; if (three) hosts.First(o => o.name[0] != h.name[0]).At(0, out way); else crossing.At(0, out way);
                double x = Track.Wrap(way - g + kPi / 2); if (Math.Abs(x) > kPi / 2) x = Track.Wrap(x + kPi);
                Func<double, double> apart = between => Math.Min(30 * kPi / 180, between / 2 - 11 * kPi / 180);
                double a = g - kPi + apart(kPi / 2 + x); var p = c + V.Along(a) * r;
                if (plan.Reach("off " + h.name, h, -far, true, new[] { new Line(p, a + kPi / 2 + lean) }, new[] { 95.0 }, 38, 0.5, out why) == null) return why;
                plan.Join(p, 45, names.ToArray());
                a = g - apart(kPi / 2 - x); p = c + V.Along(a) * r;
                if (plan.Reach("on " + h.name, h, far, false, new[] { new Line(p, a + kPi / 2 - lean) }, new[] { 95.0 }, 38, 0.5, out why) == null) return why;
                plan.Join(p, 45, names.ToArray());
            }
            return plan;
        }

        /// <summary>
        /// Four legs, counted to the left, and a side of the ring between each and the next. Traffic from leg i that does not turn right climbs over the ring,
        /// lands on the inner lanes of side i, and is on the outer ones when its exit comes: every side starts new inner lanes and gives off its outer ones.
        /// </summary>
        private static Built Pinavia(Site site, Func<string, double> k)
        {
            var plan = site.Begin("Pinavia"); var l = plan.limits; double t = site.Angle; var b = site.b; string why;
            if (t > kPi) b = Ends.Turned(b);
            Track[] A = site.Carriageways(site.a, plan, 0), B = site.Carriageways(b, plan, 0); double D = k("ring_size"), re = k("entry_radius");
            // Outward along A, against B, against A, along B.
            var outs = new[] { A[0], B[1], A[1], B[0] }; var ins = new[] { A[1], B[0], A[0], B[1] };
            V c = site.a.middle.At(0, out _); var f = new double[4]; double lane = l.lane, start = D * 1.6;
            // The legs are where the roads really arrive, also on a curve. The bend into the widest side begins furthest out.
            for (int pass = 0; pass < 3; pass++)
            {
                for (int i = 0; i < 4; i++) { V q = outs[i].At(start, out _) - c; f[i] = Math.Atan2(q.z, q.x); }
                double far = 0;
                for (int i = 0; i < 4; i++) { double half = (((f[(i + 1) % 4] - f[i]) % (2 * kPi) + 2 * kPi) % (2 * kPi)) / 2; if (half > 1.4) return "Pinavia: two of the roads lie too far apart"; far = Math.Max(far, (D + 5 * lane) / Math.Cos(half) + Math.Max(re, k("outer_radius")) * Math.Abs(Path.Tangent(kPi / 2 - half))); }
                start = far + 40;
            }
            // The roads out go on from there: a leg that ends before has no room for the way in and out.
            for (int i = 0; i < 4; i++) { double most = outs[i].Last - 20; if (start > most) return FormattableString.Invariant($"Pinavia: a road is {start - most:0} m too short for the ring and its bends"); }
            Func<int, double> dir = i => { double x = f[i % 4], y = f[(i + 1) % 4]; double w = ((y - x) % (2 * kPi) + 2 * kPi) % (2 * kPi); return x + w / 2; };
            Func<int, double, Line> side = (i, off) => new Line(c + V.Along(dir((i + 4) % 4)) * (D + off), dir((i + 4) % 4) + kPi / 2);
            double land = l.clear / l.rampSlope + 60, sr = k("outer_radius"); const double beside = 8;
            var into = new Track[4]; var ring = new Track[4]; var core = new Track[4]; var outof = new Track[4]; var rest = new Track[4]; double[] part = new double[4], join = new double[4];
            Func<int, double, double, V> spot = (i, off, along) => side(i, off).Key + V.Along(side(i, off).Value) * along;
            for (int i = 0; i < 4; i++)
            {
                // The road in climbs over the corner of the ring and comes down on its inner side. Where it is down, the two become one; a little before
                // that the way out parts from the ring, so that those who leave and those who enter never cross.
                V from = ins[i].At(-start, out double hi); Line s = side(i, -1.5 * lane - beside); V u = V.Along(s.Value);
                var e = Path.Corners("in " + (i + 1), new[] { new Line(from, hi), new Line(s.Key + u * (D * 0.9), s.Value) }, new[] { re }, l.ramp, out why); if (e == null) return why;
                var under = Path.Corners("ring " + (i + 1), new[] { side(i - 1, -lane), side(i, lane) }, new[] { k("ring_radius") }, l.ramp, out why); if (under == null) return why;
                int cross = -1; double least = 1e9; for (int x = 0; x < e.Count; x++) for (int y = 0; y < under.Count; y += 2) { double d = (e.p[x] - under.p[y]).Length; if (d < least) { least = d; cross = x; } }
                double corner = Math.Abs(Track.Wrap(dir(i + 1) - dir(i))), upto = D * Math.Tan(corner / 2) - k("ring_radius") * Path.Tangent(corner);
                double down = (e.p[cross] - s.Key).Dot(u) + 25 + land + 60; join[i] = upto - 10; part[i] = join[i] - Math.Max(110, 2 * l.Beside(2, 1) - 20); // as late as can be: then the way out is short
                if (down > join[i]) return FormattableString.Invariant($"in {i + 1}: {down - join[i]:0} m too little room to come down beside the ring");
                into[i] = Path.Corners("in " + (i + 1), new[] { new Line(from, hi), s, new Line(spot(i, -1.5 * lane, join[i]), s.Value - l.stubAngle) }, new[] { re, re }, l.ramp, out why); if (into[i] == null) return why;
                into[i].width = 2 * lane + 4; into[i].lanes = 2;
            }
            for (int i = 0; i < 4; i++)
            {
                // Three lanes round each corner. Two leave, one stays, and two come in beside it: the ring moves in by a lane's width on each side.
                int j = (i + 1) % 4, last = (i + 3) % 4; V to = outs[j].At(start, out double ho); double along = side(i, 0).Value;
                ring[i] = Path.Corners("ring " + (i + 1), new[] { new Line(spot(last, -lane, join[last]), side(last, 0).Value), new Line(spot(i, lane, part[i]), along) }, new[] { k("ring_radius") }, l.ramp, out why); if (ring[i] == null) return why;
                core[i] = Path.Lay("core " + (i + 1), spot(i, 0, part[i]), along, new[] { Part.Straight(join[i] - part[i]) }, 0);
                // Straight for its leg where there is room for that bend; otherwise along the ring for a while.
                foreach (double off in new[] { 0, 6 * lane, 5 * lane, 4 * lane })
                {
                    var by = new List<Line> { new Line(spot(i, 1.5 * lane, part[i]), along - l.stubAngle), new Line(to, ho) }; if (off > 0) by.Insert(1, side(i, off));
                    outof[i] = Path.Corners("out " + (i + 1), by, off > 0 ? new[] { re, re } : new[] { re }, l.ramp, out why); if (outof[i] != null) break;
                }
                if (outof[i] == null) return why;
                ring[i].width = 3 * lane + 4; ring[i].lanes = 3; core[i].width = lane + 4; core[i].lanes = 1; outof[i].width = 2 * lane + 4; outof[i].lanes = 2;
            }
            for (int i = 0; i < 4; i++)
            {
                // The right turn parts from the road in and joins the road out like any ramp, and stays outside of everything between.
                V from = ins[i].At(-start, out double hi), to = outs[(i + 1) % 4].At(start, out double ho); V r0 = from + V.Right(hi) * (1.5 * lane), r1 = to + V.Right(ho) * (1.5 * lane); bool clear = false; why = null;
                for (double off = 4.5 * lane; off < 4.5 * lane + 160 && !clear; off += lane)
                {
                    rest[i] = Path.Corners("right " + (i + 1), new[] { new Line(r0, hi - l.stubAngle), side(i, off), new Line(r1, ho + l.stubAngle) }, new[] { sr, sr }, l.ramp, out why); if (rest[i] == null) continue;
                    clear = true; int skip = (int)(90 / rest[i].step);
                    foreach (var o in new[] { into[i], outof[i], ring[i], ring[(i + 1) % 4], core[i] }) for (int x = o == into[i] ? skip : 0; clear && x < rest[i].Count - (o == outof[i] ? skip : 0); x += 2) for (int y = 0; y < o.Count; y += 2) if ((rest[i].p[x] - o.p[y]).Length < (o.width + lane + 4) / 2 + 3) { clear = false; break; }
                }
                if (rest[i] == null) return why; if (!clear) return $"right {i + 1}: no room outside the ring";
            }
            for (int i = 0; i < 4; i++) { plan.Add(into[i], 2); plan.Add(ring[i], 1); plan.Add(core[i], 1); plan.Add(outof[i], 0.5); plan.Add(rest[i], 0.4); }
            for (int i = 0; i < 4; i++)
            {
                int next = (i + 1) % 4; string a = "in " + (i + 1), z = "out " + (i + 1), r = "right " + (i + 1), one = "core " + (i + 1);
                plan.Join(spot(i, 0, part[i]), 45, "ring " + (i + 1), one, z); plan.Join(spot(i, 0, join[i]), 45, a, one, "ring " + (next + 1));
                plan.Join(outof[i].p[outof[i].Count - 1], 60, z, r, outs[next].name); plan.Join(into[i].p[0], 60, a, r, ins[i].name);
                plan.mouths.Add(new Mouth { ramp = outof[i], host = core[i], station = core[i].first, leaves = true, side = Side.Right });
                plan.mouths.Add(new Mouth { ramp = into[i], host = core[i], station = core[i].Last, side = Side.Left });
                plan.mouths.Add(new Mouth { ramp = rest[i], host = into[i], station = into[i].first, leaves = true, side = Side.Right });
                plan.mouths.Add(new Mouth { ramp = rest[i], host = outof[i], station = outof[i].Last, side = Side.Right });
            }
            foreach (var x in ins) plan.Cut(x, x.first, -start);
            for (int i = 0; i < 4; i++) { var whole = i < 2 ? (i == 0 ? A[0] : A[1]) : i == 2 ? B[0] : B[1]; var tail = whole.Part(start, whole.Last); tail.name = whole.name + " on"; plan.Add(tail, 0); foreach (var g in plan.joints.ToArray()) if (g.names.Contains(whole.name) && g.names[0].StartsWith("out")) plan.Join(g.at, g.reach, g.names[0], g.names[1], tail.name); }
            for (int i = 0; i < 4; i++) for (int j = 1; j < 4; j++) plan.ways.Add($"{ins[i].name} to {outs[(i + j) % 4].name} on");
            return plan;
        }
    }
}
