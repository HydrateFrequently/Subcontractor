using System;
using System.Collections.Generic;
using System.Linq;
using Line = System.Collections.Generic.KeyValuePair<RampSolver.V, double>;

namespace RampSolver
{
    /// <summary>
    /// Two highways cross. Every right turn is an outer ramp. Every left turn is a loop (to the right all the way round), a flyover (over the
    /// middle) or a sweep (around the middle), and the well-known types are just different choices of those four.
    /// The four quarters: left turn i, when it is a loop, lies in the quarter of right turn 3 - i.
    /// </summary>
    internal static class Crossings
    {
        private static readonly Knob
            s_Loop = new Knob("loop_radius", 50, 65, 90, "bend of the loops"),
            s_Stretch = new Knob("loop_stretch", 0, 0, 140, "straight in the middle of the loops, which moves them away from the crossing"),
            s_Outer = new Knob("outer_radius", 80, 160, 260, "bend of the outer ramps"),
            s_Fly = new Knob("flyover_radius", 100, 180, 320, "bend of the flyovers"),
            s_Lead = new Knob("flyover_lead", 0, 60, 260, "straight before and after a flyover's bend"),
            s_Swing = new Knob("swing", 0, 8, 45, "degrees that a flyover first turns away from the highway"),
            s_SwingR = new Knob("swing_radius", 140, 220, 360, "bend of that first turn"),
            s_Split = new Knob("split", 70, 110, 190, "from the exit to where a two-lane ramp splits"),
            s_Share = new Knob("shared_exits", 1, 1, 1, "1: an outer ramp and a flyover share one two-lane exit, 0: each has its own") { whole = true, least = 0 };

        public static IEnumerable<Recipe> All()
        {
            yield return New("Cloverstack", "two loops and two flyovers", new[] { "LFLF", "FLFL" }, s_Loop, s_Stretch, s_Outer, s_Fly, s_Lead, s_Swing, s_SwingR, s_Split, s_Share);
            yield return New("Stack", "four flyovers", new[] { "FFFF" }, s_Outer, s_Fly, new Knob("flyover_lead", 20, 160, 320, s_Lead.about), s_Swing, s_SwingR, s_Split, s_Share);
            yield return New("Turbine", "four ramps that sweep around the middle, on few levels", new[] { "SSSS" }, s_Outer, new Knob("sweep_radius", 110, 170, 260, "bend around the middle"), new Knob("sweep_lead", 0, 60, 200, "straight before and after the sweep"),
                new Knob("swing", 20, 42, 65, "degrees that a sweep first turns away from the highway"), new Knob("swing_radius", 140, 220, 360, s_SwingR.about), s_Split, s_Share);
            yield return New("Three flyovers and a loop", "for a corner with less room", new[] { "LFFF", "FLFF", "FFLF", "FFFL" }, s_Loop, s_Stretch, s_Outer, s_Fly, s_Lead, s_Swing, s_SwingR, s_Split, s_Share);
            var leaf = New("Cloverleaf", "four loops, traffic weaves between them", new[] { "LLLL" }, s_Loop, s_Stretch, s_Outer);
            leaf.weaves = true;
            yield return leaf;
        }

        /// <summary>lefts: for each left turn a Loop, a Flyover or a Sweep. Where there are several, they put the loops in different corners, and the search picks.</summary>
        private static Recipe New(string name, string about, string[] lefts, params Knob[] knobs)
        {
            if (lefts.Length > 1) knobs = knobs.Concat(new[] { new Knob("corners", 0, 0, lefts.Length - 1, "which corners the loops are in, counted from 0") { whole = true } }).ToArray();
            return new Recipe { name = name, about = about, joins = "cross", knobs = knobs, build = (s, k) => Build(name, s, k, lefts[lefts.Length > 1 ? (int)k("corners") : 0]) };
        }

        internal static Built Build(string name, Site site, Func<string, double> k, string lefts)
        {
            var plan = site.Begin(name);
            var b = site.b; double t = site.Angle;
            if (t > Math.PI) { b = Ends.Turned(b); t -= Math.PI; }
            Track[] A = site.Carriageways(site.a, plan, 0), B = site.Carriageways(b, plan, 1);
            double u = Math.PI - t, deg = Math.PI / 180; string why;
            Track an = A[0], ax = A[1], be = B[0], bw = B[1];
            var right = new[] { (an, be, -t), (be, ax, -u), (ax, bw, -t), (bw, an, -u) };
            var left = new[] { (an, bw, u), (bw, ax, t), (ax, be, u), (be, an, t) };
            var made = new Track[4];
            for (int i = 0; i < 4; i++)
            {
                var (from, to, turn) = left[i]; string n = "left" + (i + 1);
                if (lefts[i] == 'L')
                {
                    double r = k("loop_radius");
                    made[i] = plan.Fit(n, from, to, turn - 2 * Math.PI, Loop(r, k("loop_stretch"), turn - 2 * Math.PI), r * 1.3 + 20, -r * 1.3 - 20, 0.5, out why);
                    if (made[i] != null && !(plan.Out(made[i]).station > 0 && plan.In(made[i]).station < 0)) return $"{n}: the loop does not fit in its corner";
                }
                else
                {
                    bool sweep = lefts[i] == 'S';
                    double r = k(sweep ? "sweep_radius" : "flyover_radius"), lead = k(sweep ? "sweep_lead" : "flyover_lead"), swing = k("swing") * deg, r1 = k("swing_radius");
                    var parts = new List<Part>();
                    if (swing > 0.03) parts.Add(Part.Bend(-swing, r1));
                    parts.Add(Part.Straight(lead)); parts.Add(Part.Rest(r)); parts.Add(Part.Straight(lead));
                    if (swing > 0.03) parts.Add(Part.Bend(-swing, r1));
                    double far = r + lead + r1 * Math.Sin(swing) + 60;
                    made[i] = plan.Fit(n, from, to, turn, parts, -far, far, 0, out why);
                    if (made[i] != null)
                    {
                        if (!(plan.Out(made[i]).station < 0 && plan.In(made[i]).station > 0)) return $"{n}: leaves after the crossing";
                        double ra = plan.Rank(from, 0) + 0.01 + i * 0.001, rb = plan.Rank(to, 0) + 0.01 + i * 0.001, high = 2 + i % 2 + 0.1 * i;
                        // A sweep goes under the road it does not yet belong to, and over the one it has left.
                        if (sweep) plan.ranks[n] = (x, q) => q < x.Count / 2 ? ra : rb; else plan.ranks[n] = (x, q) => high;
                    }
                }
                if (made[i] == null) return why;
            }
            for (int i = 0; i < 4; i++)
            {
                var (from, to, turn) = right[i]; string n = "right" + (i + 1);
                Track fa = null, fb = null;
                for (int j = 0; j < 4; j++) if (lefts[j] != 'L') { if (left[j].Item1 == from) fa = made[j]; if (left[j].Item2 == to) fb = made[j]; }
                bool share = !site.given.TryGetValue("shared_exits", out var g) || g[0] >= 0.5;
                if (!share) fa = fb = null;
                var around = made.Where(m => m != fa && m != fb).ToList(); if (fa != null) around.Add(fa); if (fb != null) around.Add(fb);
                // Both ends shared saves the most room. Where the shapes do not allow it, one end, or none, gets its own place on the highway.
                Track r = null; string first = null;
                foreach (int way in new[] { 3, 2, 1, 0 })
                {
                    Track sa = (way & 2) != 0 ? fa : null, sb = (way & 1) != 0 ? fb : null;
                    if (way != 0 && sa == null && sb == null || way == 3 && (fa == null || fb == null)) continue;
                    r = Outer(plan, n, from, to, turn, k("outer_radius"), sa, sb, sa == null && sb == null ? 0 : k("split"), around, out why);
                    first = first ?? why;
                    if (r != null) break;
                }
                if (r == null) return first;
            }
            for (int i = 0; i < 4; i++) { plan.ways.Add($"{right[i].Item1.name} to {right[i].Item2.name}"); plan.ways.Add($"{left[i].Item1.name} to {left[i].Item2.name}"); }
            return plan;
        }

        internal static Part[] Loop(double r, double stretch, double turn) => stretch < 5 ? new[] { Part.Rest(r) } : new[] { Part.Bend(turn / 2, r), Part.Straight(stretch), Part.Rest(r) };

        /// <summary>
        /// A right turn on the outside of everything in its corner. fa, fb: the ramps it splits from and merges into, or null for the highway itself.
        /// </summary>
        internal static Track Outer(Plan plan, string name, Track from, Track to, double turn, double radius, Track fa, Track fb, double split, IList<Track> around, out string why)
        {
            why = null; var l = plan.limits;
            if (fa == null && fb == null)
                foreach (double r in new[] { radius, radius * 1.4, radius * 0.7, l.ramp })
                {
                    var t = plan.Fit(name, from, to, turn, new[] { Part.Rest(Math.Max(l.ramp, r)) }, -r, r, 0.1, out why);
                    if (t == null) continue;
                    if (plan.Out(t).station < -40 && plan.In(t).station > 40 && Free(t, around, from, to) && Apart(plan, t)) return t;
                    Drop(plan, t); why = $"{name}: no room beside the other ramps";
                }
            from.At(0, out double h0); double m = h0 + turn / 2; V axis = V.Right(m);
            double reach = 0; // of what it has to go around, along the middle of its corner
            foreach (var t in around) { var at = t.p.Select(q => q.Dot(axis)).ToArray(); double side = t.p.Average(q => q.Dot(axis)); if (side > 0) reach = Math.Max(reach, at.Max()); }
            Track a = fa ?? from, b = fb ?? to;
            foreach (double way in new[] { 0.0, 1.0, 1.25, 1.55 })
            {
                double sa = fa != null ? split * way : 0, sb = fb != null ? fb.Last - split * way : 0;
                if (way == 0) { sa = fa != null ? split : 0; sb = fb != null ? fb.Last - split : 0; }
                foreach (double more in new[] { 0.0, 60, 140, 240, 380 })
                {
                    double far = reach / Math.Max(0.3, Math.Cos(turn / 2)) + 160 + more;
                    if (fa == null) sa = -far; if (fb == null) sb = far;
                    Track t = null;
                    if (way == 0) t = plan.Link(name, a, sa, b, sb, null, new[] { radius * 3 }, l.ramp, 0.1, out why);
                    else foreach (double aside in new[] { 14.0, 24, 40, 65 })
                    {
                        t = plan.Link(name, a, sa, b, sb, new[] { new Line(axis * (reach + aside), m) }, new[] { radius * 1.6, radius * 1.6 }, l.ramp, 0.1, out why);
                        if (t == null) continue;
                        if (Free(t, around, a, b) && Apart(plan, t)) return t;
                        Drop(plan, t); t = null; why = $"{name}: no room beside the other ramps";
                    }
                    if (t != null) { if (Free(t, around, a, b) && Apart(plan, t)) return t; Drop(plan, t); why = $"{name}: no room beside the other ramps"; }
                    if (fa != null && fb != null) break;
                }
            }
            return null;
        }

        /// <summary>Its own exit and entry are far enough from the others on the highway, the exit before every entry and the entry after every exit.</summary>
        private static bool Apart(Plan plan, Track t)
        {
            foreach (var m in plan.mouths) if (m.ramp == t && m.host.kind == Kind.Main) foreach (var o in plan.mouths) if (o != m && o.host == m.host && o.side == m.side && (Math.Abs(o.station - m.station) < (o.leaves == m.leaves ? 120 : 20) || o.leaves != m.leaves && o.station < m.station == m.leaves)) return false;
            return true;
        }

        internal static void Drop(Plan plan, Track t) { plan.tracks.Remove(t); plan.mouths.RemoveAll(m => m.ramp == t); plan.joints.RemoveAll(j => j.names[0] == t.name); }

        /// <summary>It touches none of these, except the ones it splits from or merges into, near its ends.</summary>
        private static bool Free(Track t, IEnumerable<Track> others, Track a, Track b)
        {
            foreach (var o in others)
            {
                double near = (t.width + o.width) / 2 + 3; int skip = o == a || o == b ? (int)(90 / t.step) : 0;
                for (int i = o == a ? skip : 0; i < t.Count - (o == b ? skip : 0); i += 2)
                    for (int j = 0; j < o.Count; j += 2) { var d = t.p[i] - o.p[j]; if (d.x < near && d.x > -near && d.z < near && d.z > -near && d.Length < near) return false; }
            }
            return true;
        }
    }
}
