using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>
    /// The second highway ends at the first. It is always worked out with the stem coming from the right of A+: A+ is the near carriageway,
    /// A- the far one, B+ comes in and B- goes out.
    /// </summary>
    internal static class Ends
    {
        private static readonly Knob
            s_Loop = new Knob("loop_radius", 50, 65, 110, "bend of the loop"),
            s_Outer = new Knob("outer_radius", 80, 170, 300, "bend of the two right turns"),
            s_Left = new Knob("left_radius", 90, 170, 320, "bend of the two left turns");

        public static IEnumerable<Recipe> All()
        {
            var trumpet = new[] { s_Loop, s_Outer, new Knob("around", 12, 17, 45, "from the loop to the ramp around it"), new Knob("swing", 20, 60, 105, "degrees that the ramp around the loop first turns away from the highway"),
                new Knob("swing_radius", 100, 170, 340, "bend of that first turn"), new Knob("loop_stretch", 0, 40, 110, "straight in the middle of the loop, which moves it away from the stem"), new Knob("loop_reach", 0, 10, 160, "straight across the highway before the loop") };
            yield return New("Trumpet", "a loop into the highway, and a ramp around it out of the highway", 50, 130, trumpet, Trumpet);
            yield return New("Trumpet, other way round", "a loop out of the highway, and a ramp around it into the highway", 50, 130, trumpet, (s, k) => { var b = Trumpet(Flip(s), k); return b.plan != null ? new Built { plan = b.plan.Flipped() } : b; });
            yield return New("Semi-directional T", "two flyovers that leave and join on the right", 60, 120, new[] { s_Left, s_Outer, new Knob("swing", 0, 6, 40, "degrees that the flyovers first turn away from the highway"), new Knob("swing_radius", 140, 220, 360, "bend of that first turn"), new Knob("lead", 0, 40, 200, "straight before and after the bends") }, (s, k) => Tee(s, k, false));
            yield return New("Full Y", "two flyovers that leave and join on the left, between the two directions, which move apart for it", 70, 105, new[] { s_Left, s_Outer, new Knob("spread", 30, 60, 130, "how far the two directions of the highway move apart"), new Knob("lead", 0, 20, 160, "straight before and after the bends") }, (s, k) => Tee(s, k, true));
        }

        private static Recipe New(string name, string about, double least, double most, Knob[] knobs, Func<Site, Func<string, double>, Built> build) => new Recipe { name = name, about = about, joins = "end", least = least, most = most, knobs = knobs, build = build };

        private static Site Flip(Site s)
        {
            var r = new Site { a = Flip(s.a), b = Flip(s.b), limits = s.limits };
            if (s.land != null) { var land = s.land; r.land = q => land(new V(-q.x, q.z)); }
            if (s.graded != null) { var graded = s.graded; r.graded = q => graded(new V(-q.x, q.z)); }
            foreach (var t in s.through) r.through.Add(t.Flipped(t.name));
            foreach (var g in s.given) r.given[g.Key] = g.Value;
            return r;
        }
        /// <summary>The stem comes from the same side as before: only then is the way in the way out.</summary>
        private static Highway Flip(Highway h) { var m = h.middle.Flipped(h.middle.name); return new Highway { middle = Turned(m), lanes = h.lanes, gap = h.gap, stays = h.stays }; }
        internal static Highway Turned(Highway h) => new Highway { middle = Turned(h.middle), lanes = h.lanes, gap = h.gap, stays = h.stays };
        /// <summary>The same line driven the other way.</summary>
        internal static Track Turned(Track t) { var r = t.Beside(t.name, 0, true); r.radius = t.radius; if (t.floor != null) r.floor = Enumerable.Reverse(t.floor).ToArray(); return r; }

        /// <summary>The four one-way roads, and how far the stem turns to the left of A+ (between 0 and half a turn).</summary>
        private static Plan Begin(Site site, string type, double spread, out Track near, out Track far, out Track way, out Track back, out double angle)
        {
            var plan = site.Begin(type); var a = site.a; double t = 2 * Math.PI - site.Angle;
            if (t > Math.PI) { a = Turned(a); t -= Math.PI; }
            angle = t;
            var A = site.Carriageways(a, plan, 0); near = A[0]; far = A[1];
            if (spread > 0)
            {
                // The far carriageway swings out and back, gently enough for a highway.
                double half = 260 + spread * 2, ease = 180 + spread * 3;
                var f = far; var moved = f.Moved(s => { double u = Math.Max(0, Math.Min(1, (half + ease - Math.Abs(s)) / ease)); return spread * u * u * u * (10 - 15 * u + 6 * u * u); });
                plan.tracks[plan.tracks.IndexOf(far)] = moved; far = moved; plan.bent[far.name] = half + ease;
            }
            var B = site.Carriageways(site.b, plan, 0.3); way = B[0]; back = B[1];
            return plan;
        }

        private static Built Finish(Plan plan, Track way, Track back, Track into, Track outof, double right, double rightOut)
        {
            // What is left of the stem ends where its ramps begin.
            double end = plan.Out(into).station, start = plan.In(outof).station;
            if (end < right + 40 || start > rightOut - 40) return "the ramps of the stem are in each other's way";
            plan.Cut(way, way.first, end); plan.Cut(back, start, back.Last);
            foreach (string w in new[] { "B+ to A+", "B+ to A-", "A+ to B-", "A- to B-" }) plan.ways.Add(w);
            return plan;
        }

        private static Built Trumpet(Site site, Func<string, double> k)
        {
            var plan = Begin(site, "Trumpet", 0, out var near, out var far, out var way, out var back, out double t); string why;
            double r = k("loop_radius"), ro = k("outer_radius"), al = k("swing") * Math.PI / 180;
            var loop = plan.Fit("loop", way, far, Math.PI - t - 2 * Math.PI, new[] { Part.Straight(k("loop_reach")) }.Concat(Crossings.Loop(r, k("loop_stretch"), -Math.PI - t)).ToArray(), 40, -r - 20, 0.5, out why, Side.On);
            if (loop == null) return why;
            if (plan.In(loop).station > -30) return "loop: no room for it beside the stem";
            double rr = r + k("around");
            var around = plan.Fit("around", far, back, t, new[] { Part.Bend(-al, k("swing_radius")), Part.Straight(30), Part.Rest(rr), Part.Straight(20) }, -rr * 2 - 150, -40, 0.4, out why, Side.Right, Side.On);
            if (around == null) return why;
            // The straight part of the ramp around the loop decides how far out it passes: long enough to clear the loop.
            double gap = Gap(around, loop); double want = (loop.width + around.width) / 2 + 3;
            for (int i = 0; i < 13 && gap < want; i++)
            {
                int more = i < 5 ? i + 1 : 2 * i - 3;
                Crossings.Drop(plan, around);
                around = plan.Fit("around", far, back, t, new[] { Part.Bend(-al, k("swing_radius")), Part.Straight(30), Part.Rest(rr + more * 9), Part.Straight(20 + more * 14) }, -rr * 2 - 200, -40, 0.4, out why, Side.Right, Side.On);
                if (around == null) return why;
                gap = Gap(around, loop);
            }
            if (gap < want) return "around: runs into the loop";
            return Rights(plan, near, way, back, loop, around, t, ro);
        }

        private static double Gap(Track a, Track b) { double d = 1e9; for (int i = 0; i < a.Count; i += 2) for (int j = 0; j < b.Count; j += 2) d = Math.Min(d, (a.p[i] - b.p[j]).Length); return d; }

        private static Built Rights(Plan plan, Track near, Track way, Track back, Track into, Track outof, double t, double radius)
        {
            string why;
            var right = plan.Fit("right in", way, near, -t, new[] { Part.Rest(radius) }, -radius - 100, radius + 100, 0.2, out why); if (right == null) return why;
            var left = plan.Fit("right out", near, back, -(Math.PI - t), new[] { Part.Rest(radius) }, -radius - 100, radius + 100, 0.2, out why); if (left == null) return why;
            return Finish(plan, way, back, into, outof, plan.Out(right).station, plan.In(left).station);
        }

        private static Built Tee(Site site, Func<string, double> k, bool y)
        {
            var plan = Begin(site, y ? "Full Y" : "Semi-directional T", y ? k("spread") : 0, out var near, out var far, out var way, out var back, out double t); string why;
            double r = k("left_radius"), lead = k("lead"), swing = y ? 0 : k("swing") * Math.PI / 180, r1 = y ? 0 : k("swing_radius"); var on = y ? Side.Left : Side.Right;
            var a = new List<Part> { Part.Straight(lead), Part.Rest(r), Part.Straight(lead) }; var b = new List<Part>(a);
            if (swing > 0.03) { a.Add(Part.Bend(-swing, r1)); b.Insert(0, Part.Bend(-swing, r1)); }
            var into = plan.Fit("left in", way, far, Math.PI - t, a, -r, r + 60, 0.6, out why, Side.On, on); if (into == null) return why;
            var outof = plan.Fit("left out", far, back, t, b, -r - 60, r, 0.5, out why, on, Side.On); if (outof == null) return why;
            return Rights(plan, near, way, back, into, outof, t, k("outer_radius"));
        }
    }
}
