using System;
using System.Collections.Generic;
using System.Linq;
using Line = System.Collections.Generic.KeyValuePair<RampSolver.V, double>;

namespace RampSolver
{
    /// <summary>
    /// A normal road crosses a highway. Each is worked out for one side of the highway, and once more for the other side with everything turned
    /// round: on each side the road comes from outside, meets the ramps, and goes over the highway.
    /// </summary>
    internal static class Roads
    {
        private const double kPi = Math.PI;
        private static readonly Knob
            s_Reach = new Knob("reach", 230, 330, 520, "from the crossing to where the outer ramps leave and join the highway"),
            s_Apart = new Knob("road_distance", 55, 75, 130, "from the crossing to where the ramps meet the road"),
            s_Loop = new Knob("loop_radius", 50, 60, 85, "bend of the loops"),
            s_Out = new Knob("loop_start", 34, 44, 90, "from the crossing to where the loops touch the road"),
            s_Room = new Knob("around", 50, 72, 120, "from the loops to where the outer ramps meet the road");

        public static IEnumerable<Recipe> All()
        {
            yield return New("Diamond", "four ramps to two junctions on the road", 60, 120, new[] { s_Reach, s_Apart }, (s, k) => Diamond(s, k, 0));
            yield return New("Double roundabout", "a diamond with a roundabout at both junctions", 50, 130, new[] { s_Reach, new Knob("road_distance", 70, 80, 140, s_Apart.about), new Knob("ring_radius", 24, 32, 50, "radius of the roundabouts") }, (s, k) => Diamond(s, k, k("ring_radius")));
            var half = New("Half diamond", "only the ramps on the side the first highway direction comes from", 60, 120, new[] { s_Reach, s_Apart }, (s, k) => Diamond(s, k, 0, true)); half.missing = 4; yield return half;
            yield return New("Partial cloverleaf A", "loops onto the highway, before the bridge", 60, 120, new[] { s_Reach, s_Loop, s_Out, s_Room }, (s, k) => Leaf(s, k, "AA", true));
            yield return New("Partial cloverleaf B", "loops off the highway, after the bridge", 60, 120, new[] { s_Reach, s_Loop, s_Out, s_Room }, (s, k) => Leaf(s, k, "BB", true));
            yield return New("Partial cloverleaf A, two ramps a side", "as A, without the outer ramps onto the highway", 60, 120, new[] { s_Reach, s_Loop, s_Out, s_Room }, (s, k) => Leaf(s, k, "AA", false));
            yield return New("Folded diamond", "all ramps on one side of the road, for a river or a railway on the other", 60, 120, new[] { s_Reach, s_Loop, s_Out, s_Room }, (s, k) => Leaf(s, k, "BA", false));
            yield return New("Folded diamond, other side", "all ramps on the other side of the road", 60, 120, new[] { s_Reach, s_Loop, s_Out, s_Room }, (s, k) => Leaf(s, k, "AB", false));
            yield return New("Single point (SPUI)", "all left turns meet the road in one junction with traffic lights, right turns have ramps of their own; the most compact for a busy road", 70, 110, new[]
            {
                new Knob("reach", 160, 290, 420, "from the crossing to where the outer ramps leave and join the highway"),
                new Knob("turn_radius", 28, 36, 50, "bend of the left turns into and out of the middle") { street = true, least = 25 },
                new Knob("slip_radius", 25, 60, 70, "bend of the right turns") { street = true },
                new Knob("road_distance", 50, 64, 100, "from the crossing to where the right turns meet the road"),
                new Knob("road_over", 0, 1, 1, "1: the road passes over the highway, 0: under it, with the junction on the ground") { whole = true }
            }, Single);
            var swap = New("Diverging diamond", "the road swaps sides on the bridge, so left turns meet no traffic", 65, 115, new[] { s_Reach, new Knob("road_distance", 105, 115, 160, "from the crossing to where the road swaps sides"), new Knob("cross_angle", 40, 45, 60, "degrees between the two directions where they swap") }, Diverging); swap.drawn = true; yield return swap;
        }

        private static Recipe New(string name, string about, double least, double most, Knob[] knobs, Func<Site, Func<string, double>, Built> build) => new Recipe { name = name, about = about, joins = "road", least = least, most = most, knobs = knobs, build = build };

        /// <summary>One side of the highway: its carriageway there, and the road in the direction towards the highway.</summary>
        internal sealed class Half
        {
            public Plan plan; public Track host, road; public int k;
            /// <summary>From the carriageway's direction to the left, to the road's.</summary>
            public double angle;
            public double Heading { get { road.At(0, out double h); return h; } }
            public V Right => V.Right(Heading);
            /// <summary>Where the carriageway is beside a place on the road so far before the crossing.</summary>
            public double Beside(double before) => -before / Math.Tan(angle);
            public double Along(double station) { host.At(station, out double h); return h; }
            public string Name(string what) => what + " " + host.name;
        }

        internal static Plan Begin(Site site, string type, out Half[] halves)
        {
            var plan = site.Begin(type); var H = site.Carriageways(site.a, plan, 0); double t = 2 * kPi - site.Angle; var road = site.road;
            if (t > kPi) { road = Ends.Turned(road); t -= kPi; }
            halves = new[] { new Half { plan = plan, host = H[0], road = road, angle = t, k = 0 }, new Half { plan = plan, host = H[1], road = Ends.Turned(road), angle = t, k = 1 } };
            foreach (string w in new[] { H[0].name, H[1].name }) { plan.ways.Add(w + " to road"); plan.ways.Add("road to " + w); }
            plan.low = true;
            return plan;
        }

        internal static Track Lay(Plan plan, Site site, Track road, string name, double from, double to)
        {
            var t = road.Part(from, to); t.name = name; t.kind = Kind.Road; t.width = site.roadWidth; t.lanes = Math.Max(1, (int)((site.roadWidth - 4) / 3.5)); t.twoWay = true;
            return plan.Add(t, 2);
        }

        internal static Track Ring(Plan plan, string name, V middle, double radius, double rank)
        {
            int n = Math.Max(24, (int)(2 * kPi * radius / 5));
            var t = Track.Through(name, Kind.Road, Enumerable.Range(0, n + 1).Select(i => middle + V.Along(2 * kPi * i / n) * radius).ToList(), 2 * kPi * radius / n);
            t.radius = radius; t.width = plan.limits.ringWidth; t.lanes = 2; t.level = true;
            return plan.Add(t, rank);
        }

        private static Line L(V at, double heading) => new Line(at, heading);

        private static Built Diamond(Site site, Func<string, double> k, double ring, bool half = false)
        {
            var plan = Begin(site, half ? "Half diamond" : ring > 0 ? "Double roundabout" : "Diamond", out var halves); double far = k("reach"), j = k("road_distance"), l = plan.limits.ramp; string why;
            var road = halves[0].road;
            if (ring > 0)
            {
                // The nodes on the ring have posts, and those may not stand on the highway below.
                double clear = (site.a.gap + halves[0].host.width) / 2 + plan.limits.pillar + 2 + 6 * Math.Abs(Math.Cos(halves[0].angle)), least = ring + clear / Math.Sin(halves[0].angle);
                if (j < least) return FormattableString.Invariant($"road_distance has to be at least {least:0} m with ring_radius {ring:0}, or the roundabouts reach over the highway");
                Lay(plan, site, road, "road in", road.first, -j - ring); Lay(plan, site, road, "road", -j + ring, j - ring); Lay(plan, site, road, "road out", j + ring, road.Last);
                foreach (var h in halves) { var at = h.road.At(-j, out _); Ring(plan, h.Name("ring"), at, ring, 2); plan.Join(at, ring + 25, h.Name("ring"), "road", "road in", "road out", h.Name("off"), h.Name("on")); }
            }
            else Lay(plan, site, road, "road", road.first, road.Last);
            foreach (var h in halves)
            {
                var c = h.road.At(-j, out _); double b = h.Beside(j), n = h.Along(b) + (h.angle - kPi / 2) * 0.3;
                if (!half || h.k == 0) if (plan.Reach(h.Name("off"), h.host, b - far, true, new[] { L(c - V.Along(n) * ring, n) }, new[] { 220.0 }, l, 0.5, out why) == null) return why;
                if (!half || h.k == 1) if (plan.Reach(h.Name("on"), h.host, b + far, false, new[] { L(c + V.Along(n) * ring, n) }, new[] { 220.0 }, l, 0.5, out why) == null) return why;
                plan.Join(c, 40, "road", h.Name("off"), h.Name("on"));
            }
            return plan;
        }

        /// <summary>sides: for each side of the highway A (a loop onto it) or B (a loop off it). all: with both outer ramps on each side.</summary>
        private static Built Leaf(Site site, Func<string, double> k, string sides, bool all)
        {
            var plan = Begin(site, all ? "Partial cloverleaf " + sides[0] : sides == "AA" ? "Partial cloverleaf A, two ramps a side" : "Folded diamond", out var halves); double r = k("loop_radius"), start = k("loop_start"), j = 2 * r + k("around"), l = plan.limits.ramp; string why;
            Lay(plan, site, halves[0].road, "road", halves[0].road.first, halves[0].road.Last);
            foreach (var h in halves)
            {
                bool a = sides[h.k] == 'A'; var c = h.road.At(-j, out _); double b = h.Beside(j), g = h.Along(b), n = g + (h.angle - kPi / 2) * 0.3, slant = 38 * kPi / 180, far = Math.Max(k("reach"), j * 1.2 + 190);
                string off = h.Name("off"), on = h.Name("on"), loop = h.Name("loop");
                // On a bent highway the slanted line starts further round, so that it does not run back over the highway.
                if (a || all) if (plan.Reach(off, h.host, b - far, true, new[] { L(c - V.Along(n) * 150, Math.Min(g - slant, h.Along(b - far) - 0.3)), L(c, n) }, new[] { 150.0, 110 }, l, 0.5, out why) == null) return why;
                if (!a || all) if (plan.Reach(on, h.host, b + far, false, new[] { L(c, n), L(c + V.Along(n) * 150, Math.Max(g + slant, h.Along(b + far) + 0.3)) }, new[] { 110.0, 150 }, l, 0.5, out why) == null) return why;
                plan.Join(c, 40, "road", off, on);
                // The loop: with the road for a bit, then to the right all the way round.
                // It meets the road at an angle that a junction can have.
                // On a bent highway that can leave about half a turn, which only fits with a detour of kilometres: then another angle.
                var p = h.road.At(-start, out double along); double s = h.Beside(start) + (a ? -200 : 200); Track t = null; why = null;
                foreach (double meet in new[] { 40.0, 55, 25, 70 })
                {
                    double way = along + (a ? -meet : meet) * kPi / 180; string no;
                    if (a) t = plan.Reach(loop, h.host, s, false, new[] { L(p, way + kPi) }, new[] { r }, plan.limits.loop, 0.5, out no, Side.Right, new[] { -1.0 }, 170, false);
                    else t = plan.Reach(loop, h.host, s, true, new[] { L(p, way) }, new[] { r }, plan.limits.loop, 0.5, out no, Side.Right, new[] { -1.0 }, -170, false);
                    if (t != null && t.Length > 8 * r + 500) { no = $"{loop}: a detour of {t.Length:0} m"; Crossings.Drop(plan, t); t = null; }
                    if (t != null) break; why = why ?? no;
                }
                if (t == null) return why;
                plan.Join(p, 38, "road", loop);
            }
            return plan;
        }

        /// <summary>How far beside the middle of the road the left turns end their bend, and the angle at which the right turns meet the road.</summary>
        private const double kAside = 10, kMeet = 40 * kPi / 180;

        /// <summary>
        /// Each exit ramp climbs beside the highway to a fork at its corner. The left turn ends alongside the road in the one node in the middle, the right
        /// turn goes on to the road further out. Ramps onto the highway are the same backwards.
        /// </summary>
        private static Built Single(Site site, Func<string, double> k)
        {
            var plan = Begin(site, "Single point (SPUI)", out var halves); double far = k("reach"), j = k("road_distance"), bend = k("turn_radius"), slip = k("slip_radius"); string why; bool over = k("road_over") > 0.5;
            Lay(plan, site, halves[0].road, "road", halves[0].road.first, halves[0].road.Last); double rank = over ? 0.5 : -0.5; plan.low = over; if (!over) { plan.ranks["road"] = (t, i) => -1; plan.malus = 6; }
            var all = new List<string> { "road" }; var centre = halves[0].road.At(0, out _);
            foreach (var h in halves)
            {
                double way = h.Heading, g = h.Along(0), back = way + kPi, turn = Track.Wrap(way - g); V u = V.Along(way), right = h.Right, meet = h.road.At(-j, out double along);
                string off = h.Name("off"), on = h.Name("on"), offLeft = h.Name("off left"), onLeft = h.Name("on left"), offRight = h.Name("off right"), onRight = h.Name("on right");
                if (!Quarter(plan, h.host, centre - right * kAside, u, g, turn, bend, false, out V fork, out double r0) || !Quarter(plan, h.host, centre + right * kAside, u, g, kPi - turn, bend, true, out V join, out double r1)) return "the left turns find no room beside the highway";
                var a = plan.Reach(off, h.host, h.host.Nearest(fork) - (far - (fork - centre).Length), true, new[] { L(fork, g) }, new[] { 220.0 }, plan.limits.ramp, rank, out why, slide: 60); if (a == null) return why;
                var b = plan.Reach(on, h.host, h.host.Nearest(join) + (far - (join - centre).Length), false, new[] { L(join, g) }, new[] { 220.0 }, plan.limits.ramp, rank, out why, slide: 60); if (b == null) return why;
                On(plan, a, plan.Add(Path.Lay(offLeft, fork, g, new[] { Turn(turn, r0) }, turn), rank), true); On(plan, b, plan.Add(Path.Lay(onLeft, centre + right * kAside, back, new[] { Turn(kPi - turn, r1) }, kPi - turn), rank), false);
                var c = Path.Corners(offRight, new[] { L(fork, g), L(meet, along + kPi + kMeet) }, new[] { slip }, Math.Min(slip, 25), out why, plain: true); if (c == null) return why;
                var d = Path.Corners(onRight, new[] { L(meet, along - kMeet), L(join, g) }, new[] { slip }, Math.Min(slip, 25), out why, plain: true); if (d == null) return why; c.loose = d.loose = 1.2;
                On(plan, a, plan.Add(c, rank), true); On(plan, b, plan.Add(d, rank), false);
                plan.Join(fork, 30, off, offLeft, offRight); plan.Join(join, 30, on, onLeft, onRight); plan.Join(meet, 40, "road", offRight, onRight); all.Add(offLeft); all.Add(onLeft);
                // Where the right turns meet the road nobody turns left, and in the middle nobody turns right: that would be against the traffic of a ramp.
                plan.bans.Add(new Ban { track = offRight, at = meet, turns = Turning.Left }); plan.bans.Add(new Ban { track = "road", at = meet, turns = Turning.Left, heading = back });
                plan.bans.Add(new Ban { track = offLeft, at = centre, turns = Turning.Right });
            }
            plan.bans.Add(new Ban { track = "road", at = centre, turns = Turning.Right }); plan.lights.Add(centre);
            plan.joints.Add(new Joint { at = centre, reach = 30, beside = true, names = all.ToArray() });
            return plan;
        }

        private static Part Turn(double turn, double radius) => new Part { turn = turn, radius = radius, plain = true };

        /// <summary>
        /// Between the middle of a single point interchange and a ramp beside the highway: one round bend, as tight as asked or wider where the ramp would
        /// come too close to the highway. end: where it meets the road, u: along the road towards the highway. corner: its end beside the highway.
        /// </summary>
        private static bool Quarter(Plan plan, Track host, V end, V u, double heading, double turn, double radius, bool on, out V corner, out double r)
        {
            // Clear of the highway with its pillars, and with room for the short straight with which a ramp leaves the highway and a bend after it.
            double need = Math.Max((host.width + 8) / 2 + plan.limits.pillar, plan.Aside(host) + (plan.limits.stub + 22) * Math.Sin(plan.limits.stubAngle)), t = radius * Math.Tan(turn / 2); corner = end; r = radius;
            for (double most = t + 80; t < most; t += 1)
            {
                V at = end - u * t; corner = at + V.Along(heading) * (on ? t : -t); r = t / Math.Tan(turn / 2); bool free = true;
                foreach (var q in new[] { at, corner }) if ((host.At(host.Nearest(q), out _) - q).Length < need) free = false;
                if (free) return true;
            }
            return false;
        }

        /// <summary>A ramp goes on as another one, or as two.</summary>
        private static void On(Plan plan, Track from, Track to, bool leaves) => plan.mouths.Add(new Mouth { ramp = to, host = from, station = leaves ? from.Last : from.first, leaves = leaves, side = Side.On });

        /// <summary>How far along a track it comes nearest to a place.</summary>
        private static double Near(Track t, V at) { int n = 0; for (int i = 1; i < t.Count; i++) if ((t.p[i] - at).Length < (t.p[n] - at).Length) n = i; return t.Station(n); }

        private static Built Diverging(Site site, Func<string, double> k)
        {
            var plan = Begin(site, "Diverging diamond", out var halves); double far = Math.Max(k("reach"), 290), j = k("road_distance"), q = k("cross_angle") * kPi / 360, a = 9; string why;
            foreach (var h in halves)
            {
                var from = h.road.Beside(h.road.first, a, out double h0); var to = h.road.Beside(h.road.Last, a, out double h1); V c0 = h.road.At(-j, out double g0), c1 = h.road.At(j, out double g1), mid = h.road.Beside(0, -a, out double gm);
                var t = Path.Corners("road " + (h.k + 1), new[] { L(from, h0), L(c0, g0 + q), L(mid, gm), L(c1, g1 - q), L(to, h1) }, new[] { 50.0, 50, 50, 50 }, 30, out why);
                if (t == null) return why;
                t.kind = Kind.Road; t.width = 10; t.lanes = 2; plan.Add(t, 2);
            }
            // Both directions are one road at one height.
            plan.Join(halves[0].road.At(0, out _), 3000, "road 1", "road 2");
            foreach (var h in halves)
            {
                double way = h.Heading, b = h.Beside(j); double slant = 32 * kPi / 180; V r = h.Right, outer = h.road.At(-j - 55, out _), inner = h.road.At(-j + 40, out _); V u = V.Along(way);
                string or = h.Name("off right"), nr = h.Name("on right"), ol = h.Name("off left"), nl = h.Name("on left"); double l = 20; double n = way - kPi / 2;
                var left = plan.Reach(ol, h.host, b - far, true, new[] { L(inner, n), L(h.road.Beside(-30, -a, out _), way) }, new[] { 200.0, 28 }, l, 0.5, out why); if (left == null) return why;
                var onto = plan.Reach(nl, h.host, b + far, false, new[] { L(h.road.Beside(-30, a, out _), way + kPi), L(inner, n) }, new[] { 28.0, 200 }, l, 0.5, out why); if (onto == null) return why;
                if (plan.Reach(or, left, 110, true, new[] { L(outer - V.Along(n) * 100, n - slant), L(outer, n), L(outer - r * a - u * 95, way + kPi) }, new[] { 150.0, 110, 28 }, l, 0.5, out why, slide: 120) == null) return why;
                if (plan.Reach(nr, onto, onto.Last - 110, false, new[] { L(outer + r * a - u * 95, way), L(outer, n), L(outer + V.Along(n) * 100, n + slant) }, new[] { 28.0, 110, 150 }, l, 0.5, out why, slide: 120) == null) return why;
                plan.Join(h.road.At(-j - 80, out _), 75, or, nr, "road 1", "road 2"); plan.Join(h.road.At(-j + 50, out _), 50, ol, nl, "road 1", "road 2");
            }
            return plan;
        }
    }
}
