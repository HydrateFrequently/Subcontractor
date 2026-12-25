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
            Roads.Ring(plan, "ring", c, r, 12, 1);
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
            Func<int, double> dir = i => { double x = f[i % 4], y = f[(i + 1) % 4]; double w = ((y - x) % (2 * kPi) + 2 * kPi) % (2 * kPi); return x + w / 2; };
            Func<int, double, Line> side = (i, off) => new Line(c + V.Along(dir((i + 4) % 4)) * (D + off), dir((i + 4) % 4) + kPi / 2);
            double h = l.clear, land = h / l.rampSlope + 60;
            var into = new Track[4]; var ring = new Track[4]; var outof = new Track[4]; var rest = new Track[4]; const double beside = 8;
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4; Track host = ins[i], goal = outs[j]; V from = host.At(-start, out double hi), to = goal.At(start, out double ho);
                
                Line s = side(i, -1.5 * lane - beside); V along = V.Along(s.Value);
                // In: over the ring and onto the inner side. The last part comes in at the angle of a joint.
                into[i] = Path.Corners("in " + (i + 1), new[] { new Line(from, hi), new Line(s.Key + along * (D * 0.9), s.Value) }, new[] { re }, l.ramp, out why); if (into[i] == null) return why;
                ring[i] = Path.Corners("ring " + (i + 1), new[] { side(i - 1, -lane), side(i, lane) }, new[] { k("ring_radius") }, l.ramp, out why); if (ring[i] == null) return why;
                outof[i] = Path.Corners("out " + (i + 1), new[] { side(i, 1.5 * lane), new Line(to, ho) }, new[] { re }, l.ramp, out why); if (outof[i] == null) return why;
                V r0 = from + V.Right(hi) * (1.5 * lane), r1 = to + V.Right(ho) * (1.5 * lane); double sr = k("outer_radius");
                // It parts from the road and joins it at the angle of a joint, as any ramp does.
                rest[i] = Path.Corners("right " + (i + 1), new[] { new Line(r0, hi - l.stubAngle), side(i, 4.5 * lane), new Line(r1, ho + l.stubAngle) }, new[] { sr, sr }, l.ramp, out why); if (rest[i] == null) return why;
                into[i].width = 2 * lane + 4; into[i].lanes = 2; outof[i].width = 2 * lane + 4; outof[i].lanes = 2; ring[i].width = 3 * lane + 4; ring[i].lanes = 3;
            }
            for (int i = 0; i < 4; i++) { plan.Add(into[i], 2); plan.Add(ring[i], 1); plan.Add(outof[i], 0.5); plan.Add(rest[i], 0.4); }
            for (int i = 0; i < 4; i++)
            {
                // Where the road in has come down beside the next piece of the ring they become one, and a little further the way out parts from it.
                int next = (i + 1) % 4; Line s = side(i, 0); V u = V.Along(s.Value); Track e = into[i], under = ring[i]; int cross = -1; double least = 1e9;
                for (int x = 0; x < e.Count; x++) for (int y = 0; y < under.Count; y += 2) { double d = (e.p[x] - under.p[y]).Length; if (d < least) { least = d; cross = x; } }
                double down = (e.p[cross] - s.Key).Dot(u) + 25 + land; // along the side, from its middle
                double corner = Math.Abs(Track.Wrap(dir(next) - dir(i))), upto = D * Math.Tan(corner / 2) - k("ring_radius") * Path.Tangent(corner);
                if (down + 70 > upto) return FormattableString.Invariant($"in {i + 1}: {down + 70 - upto:0} m too little room to come down beside the ring");
                double at = down + 60; V joint = s.Key + u * at;
                // Each part of the ring runs from joint to joint.
                into[i] = Upto(into[i], joint, u); var bent = Shift(into[i], down, 60, beside, s.Key, u); plan.tracks[plan.tracks.IndexOf(e)] = bent; into[i] = bent;
                var r0 = ring[i]; ring[i] = Upto(ring[i], joint, u); plan.tracks[plan.tracks.IndexOf(r0)] = ring[i];
                var r1 = ring[next]; ring[next] = From(ring[next], joint, u); plan.tracks[plan.tracks.IndexOf(r1)] = ring[next];
                var o1 = outof[i]; outof[i] = From(outof[i], joint, u); plan.tracks[plan.tracks.IndexOf(o1)] = outof[i];
                plan.Join(joint, 45, "in " + (i + 1), "ring " + (i + 1), "ring " + (next + 1), "out " + (i + 1));
                plan.Join(into[i].p[0], 60, "in " + (i + 1), "right " + (i + 1)); plan.Join(outof[i].p[outof[i].Count - 1], 60, "out " + (i + 1), "right " + (i + 1));
                plan.Join(outof[i].p[outof[i].Count - 1], 60, "out " + (i + 1), "right " + (i + 1), outs[next].name); plan.Join(into[i].p[0], 60, "in " + (i + 1), "right " + (i + 1), ins[i].name);
            }
            for (int i = 0; i < 4; i++)
            {
                plan.mouths.Add(new Mouth { ramp = rest[i], host = into[i], station = into[i].first, leaves = true, side = Side.Right });
                plan.mouths.Add(new Mouth { ramp = rest[i], host = outof[i], station = outof[i].Last, side = Side.Right });
            }
            foreach (var x in ins) plan.Cut(x, x.first, -start);
            for (int i = 0; i < 4; i++) { var whole = i < 2 ? (i == 0 ? A[0] : A[1]) : i == 2 ? B[0] : B[1]; var tail = whole.Part(start, whole.Last); tail.name = whole.name + " on"; plan.Add(tail, 0); foreach (var g in plan.joints.ToArray()) if (g.names.Contains(whole.name) && g.names[0].StartsWith("out")) plan.Join(g.at, g.reach, g.names[0], g.names[1], tail.name); }
            foreach (string x in new[] { "A+", "A-", "B+", "B-" }) { plan.ways.Add(x + " right"); plan.ways.Add(x + " left"); plan.ways.Add(x + " on"); }
            return plan;
        }

        private static Track Upto(Track t, V at, V u) { int i = t.Count - 1; while (i > 4 && (t.p[i] - at).Dot(u) > t.step / 2) i--; return t.Part(t.first, t.Station(i)); }
        private static Track From(Track t, V at, V u) { int i = 0; while (i < t.Count - 5 && (t.p[i] - at).Dot(u) < -t.step / 2) i++; return t.Part(t.Station(i), t.Last); }

        /// <summary>Moves the end of a track to its right, between two distances along a side.</summary>
        private static Track Shift(Track t, double from, double length, double right, V middle, V u)
        {
            double h = Math.Atan2(u.z, u.x);
            for (int i = 0; i < t.Count; i++) { double x = Math.Max(0, Math.Min(1, ((t.p[i] - middle).Dot(u) - from) / length)); if (i > t.Count / 3 && x > 0) t.p[i] += V.Right(h) * (right * x * x * x * (10 - 15 * x + 6 * x * x)); }
            double turned = t.turned, rough = t.rough; t.Head(); t.turned = turned; t.rough = rough;
            return t;
        }
    }
}
