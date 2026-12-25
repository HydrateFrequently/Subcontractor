using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RampSolver;

/// <summary>
/// The interchange solver, outside the game. Every type has to give a plan over its angles, on straight and on bent highways, and every plan is
/// checked again here by simpler means than the solver's own: gaps, slopes, clearances, and that each direction can be driven.
/// With a file name: answers the case in that file.
/// </summary>
internal static class SolverTest
{
    private static int s_Bad, s_Good, s_Posts, s_OnRoad; private static readonly List<string> s_Where = new List<string>();
    private static readonly List<double> s_Slopes = new List<double>(); private static double s_Steps;
    private static readonly object s_Lock = new object();
    private static void Check(bool ok, string what) { lock (s_Lock) { if (ok) s_Good++; else { s_Bad++; Console.WriteLine("FAIL " + what); } } }

    private static Site Place(Recipe r, double angle, double radius, int tries)
    {
        double turn = angle * Math.PI / 180, n = Math.PI / 2; var s = new Site { a = Highway.Bent("A", new V(), n, radius), tries = tries };
        if (r.joins == "road") { var h = n + turn; var t = Track.Through("road", Kind.Road, new[] { V.Along(h) * -700, V.Along(h) * 700 }); t.first = -700; s.road = t; }
        else s.b = Highway.Bent("B", new V(), n - (r.joins == "end" ? -1 : 1) * turn);
        return s;
    }

    /// <summary>As the mod asks: when nothing fits, once more with steeper roads.</summary>
    private static Answer Run(Site s, Recipe r) { var q = Solver.Run(s, r); var steep = q.Best == null ? s.Steeper() : null; return steep == null ? q : Solver.Run(steep, r); }

    /// <summary>The general settings that change the shape, from the least to the most that is of use.</summary>
    private static readonly string[] s_Limits = { "joint_length 15 60", "joint_angle 6 25", "extra_lane 60 200", "ramp_slope 5 10", "highway_slope 3 6", "clearance 8 14", "longest_span 60 150", "pillar_gap 1 6", "least_loop_radius 40 65", "least_ramp_radius 50 100", "compact 0 5", "flow 0 5", "low 0 5" };

    private const string s_Real = "440 442 442 443 443 443 443 443 442 443 442/438 438 441 442 443 443 443 443 443 443 441/440 440 438 442 442 443 443 443 443 443 438/448 447 442 442 442 443 443 443 443 443 440/467 464 458 448 441 442 442 442 442 442 441/497 493 489 465 445 442 442 442 442 442 441/516 517 506 479 455 444 441 442 441 442 442/523 525 517 494 474 453 446 442 441 442 442/519 530 524 518 486 463 456 454 452 445 444/528 528 531 531 501 480 469 474 469 460 462/527 535 542 557 528 499 498 514 507 494 489";

    private static void Sound(string what, Plan p)
    {
        var l = p.limits;
        foreach (var t in p.tracks)
        {
            double step = 0, slope = 0, bend = 0; double most = t.level ? 0 : t.kind == Kind.Main ? l.highwaySlope : t.kind == Kind.Ramp ? l.rampSlope : l.roadSlope;
            for (int i = 1; i < t.Count; i++) { step = Math.Max(step, Math.Abs((t.p[i] - t.p[i - 1]).Length - t.step)); if (t.kind != Kind.Fixed) slope = Math.Max(slope, Math.Abs(t.y[i] - t.y[i - 1]) / t.step); }
            for (int i = 2; i < t.Count; i++) { V a = t.p[i - 1] - t.p[i - 2], b = t.p[i] - t.p[i - 1]; bend = Math.Max(bend, Math.Abs(Math.Atan2(a.Cross(b), a.Dot(b)))); }
            Check(step < 1, $"{what}: {t.name} has a gap of {step:0.0} m");
            Check(bend < 0.35, $"{what}: {t.name} has a corner of {bend * 57.3:0} degrees");
            Check(slope <= most + 0.016, $"{what}: {t.name} climbs {slope * 100:0.0}%");
            Check(t.p.All(v => !double.IsNaN(v.x + v.z)) && t.y.All(y => !double.IsNaN(y)), $"{what}: {t.name} has no number somewhere");
        }
        // Two roads at one place are either one surface or far enough above each other.
        for (int a = 0; a < p.tracks.Count; a++) for (int b = 0; b < a; b++)
        {
            Track s = p.tracks[a], t = p.tracks[b]; if (p.joints.Any(j => j.Has(s, t)) || s.kind == Kind.Fixed && t.kind == Kind.Fixed) continue;
            double near = (s.width + t.width) / 2 - 1, least = 1e9; V at = new V();
            for (int i = 0; i < s.Count; i++) for (int k = 0; k < t.Count; k++) { V d = s.p[i] - t.p[k]; if (d.x > near || d.x < -near || d.z > near || d.z < -near || d.Length > near) continue; double h = Math.Abs(s.y[i] - t.y[k]); if (h < least) { least = h; at = s.p[i]; } }
            Check(least > l.clear - 1, $"{what}: only {least:0.0} m between {s.name} and {t.name} at {at}");
        }
        // The game refuses a joint where a road goes onto a bridge or into a cutting beside it.
        foreach (var m in p.meetings.Where(m => m.same && !m.a.level && !m.b.level && (m.a.kind == Kind.Ramp || m.b.kind == Kind.Ramp) && m.a.kind != Kind.Road && m.b.kind != Kind.Road))
        {
            var kinds = new HashSet<int>(); double lo = 1e9, hi = -1e9; Action<Track, int[]> add = (t, at) => { for (int i = at.Min(); i <= at.Max(); i++) { double y = t.y[i] - p.Ground(t, i); lo = Math.Min(lo, y); hi = Math.Max(hi, y); kinds.Add(new[] { -12.0, -4, -2, 2, 4 }.Count(x => y > x)); } };
            add(m.a, m.ia); add(m.b, m.ib); Check(kinds.Count == 1, $"{what}: {m.a.name} and {m.b.name} join from {lo:0.0} to {hi:0.0} m above the ground at {m.at}");
        }
        // Ramps reach a roundabout from outside and end on it.
        var ring = p.tracks.FirstOrDefault(t => t.level && t.name == "ring");
        if (ring != null)
        {
            V c = new V(ring.p.Take(ring.Count - 1).Average(q => q.x), ring.p.Take(ring.Count - 1).Average(q => q.z)); double r = (ring.p[0] - c).Length;
            foreach (var t in p.Ramps) Check(t.p.Min(q => (q - c).Length) > r - 1.5, $"{what}: {t.name} goes {r - t.p.Min(q => (q - c).Length):0} m into the roundabout");
        }
        // Each ramp begins and ends at a road: at its place on the host, or where another road ends or passes.
        foreach (var m in p.mouths)
        {
            var e = m.leaves ? m.ramp.p[0] : m.ramp.p[m.ramp.Count - 1]; double far = m.host.p.Min(q => (q - e).Length);
            Check(far < m.host.width / 2 + 6, $"{what}: {m.ramp.name} is {far:0} m from {m.host.name}");
            double dy = Math.Abs((m.leaves ? m.ramp.y[0] : m.ramp.y[m.ramp.Count - 1]) - m.host.Height(m.station)); Check(dy < 0.6, $"{what}: {m.ramp.name} meets {m.host.name} with a step of {dy:0.0} m");
        }
    }

    /// <summary>Where a highway goes on, its two directions end side by side.</summary>
    private static void Level(string what, Plan p)
    {
        foreach (string h in new[] { "A", "B" })
        {
            Track x0 = p.tracks.FirstOrDefault(t => t.name == h + "+"), z0 = p.tracks.FirstOrDefault(t => t.name == h + "-"); if (x0 == null || z0 == null) continue;
            Track x1 = p.tracks.FirstOrDefault(t => t.name == h + "+ on") ?? x0, z1 = p.tracks.FirstOrDefault(t => t.name == h + "- on") ?? z0;
            foreach (bool first in h == "B" && p.ways.All(w => !w.StartsWith("B+ to") && !w.EndsWith("to B+")) ? new bool[0] : new[] { true, false })
            {
                Track x = first ? x0 : x1, z = first ? z1 : z0; V a = first ? x.p[0] : x.p[x.Count - 1], b = first ? z.p[z.Count - 1] : z.p[0]; if (Math.Min(a.Length, b.Length) < 250) continue; // it ends in the interchange
                double off = Math.Abs((a - b).Dot(V.Along(x.heading[first ? 0 : x.Count - 1]))); Check(off < 12, $"{what}: one direction of {h} ends {off:0} m further on than the other");
            }
        }
    }

    /// <summary>Cut into roads, it still follows the lines, hangs together, and every direction can be driven.</summary>
    private static void Cut(string what, Recipe r, Plan p)
    {
        if (r.drawn) return; // their crossings on one level are not cut into roads yet
        var c = new Pieces(p);
        foreach (var b in c.bits)
        {
            Check(b.length > 12, $"{what}: a piece of {b.track} is {b.length:0} m short"); Check(b.length < 200, $"{what}: a piece of {b.track} is {b.length:0} m long");
            Check(b.off < 1.5, $"{what}: a piece of {b.track} of {b.length:0} m is {b.off:0.0} m beside its line at {b.a.Flat}");
            foreach (var e in new[] { Tuple.Create(b.a, b.from), Tuple.Create(b.d, b.to) }) { var n = c.nodes[e.Item2]; double d = (n.Flat - e.Item1.Flat).Length; Check(d < 10.1 && Math.Abs(n.y - e.Item1.y) < 1, $"{what}: {b.track} ends {d:0.0} m from its node, {Math.Abs(n.y - e.Item1.y):0.0} m in height, at {n.Flat}"); }
        }
        // Where a ramp leaves or joins, both roads meet at one height and with one slope.
        foreach (var j in Looks.Of(p, c))
        {
            Check(j.step < 0.3, $"{what}: {j.ramp} and {j.host} meet with a step of {j.step:0.00} m"); Check(j.slopeOff < 0.6, $"{what}: {j.ramp} meets {j.host} with {j.rampSlope:0.0}% against {j.hostSlope:0.0}%, {j.slopeOff:0.0} apart");
            Check(Math.Abs(j.angle - p.limits.stubAngle * 180 / Math.PI) < 1.5, $"{what}: {j.ramp} meets {j.host} at {j.angle:0.0} degrees");
            lock (s_Lock) { s_Slopes.Add(j.slopeOff); s_Steps = Math.Max(s_Steps, j.step); }
        }
        // No ramp or part of a ring just ends: something goes on from it, and something leads into it.
        foreach (var b in c.bits.Where(b => b.kind == Kind.Ramp && !b.twoWay))
        {
            Check(c.bits.Any(x => x != b && (x.from == b.to || x.twoWay && x.to == b.to)), $"{what}: {b.track} leads nowhere at {b.d.Flat}"); Check(c.bits.Any(x => x != b && (x.to == b.from || x.twoWay && x.from == b.from)), $"{what}: nothing leads into {b.track} at {b.a.Flat}");
        }
        // One junction for all left turns: both arms of the road and four ramps, which keep to their own sides. It has the lights, and nobody turns against a ramp's traffic.
        if (r.name.StartsWith("Single point"))
        {
            Check(c.lights.Count == 1, $"{what}: {c.lights.Count} junctions with lights"); int mid = c.lights.FirstOrDefault(); var all = c.bits.Where(b => b.from == mid || b.to == mid).ToList(); Check(all.Count == 6 && all.Count(b => b.kind == Kind.Road) == 2, $"{what}: {all.Count} roads end in the middle");
            foreach (var b in all.Where(b => b.kind == Kind.Ramp)) { double d = ((b.from == mid ? b.a : b.d).Flat - c.nodes[mid].Flat).Length; Check(d > 9.5, $"{what}: {b.track} ends {d:0.0} m from the middle"); }
            Check(all.Count(b => ((b.to == mid ? b.banTo : b.banFrom) & Turning.Right) != 0) == 4 && c.bits.Count(b => (b.banTo & Turning.Left) != 0 && b.kind == Kind.Ramp) == 2, $"{what}: turn bans are missing");
            Check(c.bits.Count(b => b.kind == Kind.Road && ((b.banTo | b.banFrom) & Turning.Left) != 0) == 2, $"{what}: turn bans on the road");
        }
        // The posts as the game puts them, also where it cuts a long piece itself: those that stand on a road below, counted for the last line.
        foreach (var post in PostList.Of(c)) { Interlocked.Increment(ref s_Posts); if (post.room < 0) { Interlocked.Increment(ref s_OnRoad); lock (s_Lock) s_Where.Add($"{what}: {post}"); } }
        // The right turns are on the outside: exits before every entry, except between the loops of a cloverleaf.
        foreach (var m in p.mouths) if (m.ramp.name.StartsWith("right") && m.host.kind == Kind.Main) foreach (var o in p.mouths) if (o.host == m.host && o.leaves != m.leaves) Check(o.station > m.station == m.leaves, $"{what}: {m.ramp.name} lies inside of {o.ramp.name}");
        foreach (string w in p.ways)
        {
            int i = w.IndexOf(" to ", StringComparison.Ordinal); Check(i > 0, $"{what}: \"{w}\" is no direction to check"); if (i < 0) continue; string from = w.Substring(0, i), to = w.Substring(i + 4); if (r.name == "Half diamond" && (from == "road") == (to == "A+")) continue;
            foreach (string t in to == "road" ? p.tracks.Where(x => x.kind == Kind.Road && (x.name == "road" || x.name == "road out")).Take(1).Select(x => x.name) : new[] { to }) Check(c.Drives(from == "road" ? p.tracks.First(x => x.name == "road" || x.name == "road in").name : from, t), $"{what}: no way from {from} to {to}");
        }
    }

    private static int Main(string[] args)
    {
        var watch = Stopwatch.StartNew();
        Solver.broke = (name, e) => Check(false, $"{name}: {e}");
        if (args.Length > 0 && System.IO.File.Exists(args[0]))
        {
            var site = Case.Read(System.IO.File.ReadAllText(args[0]), out string type);
            foreach (var r in Solver.Recipes.Where(r => type == "" ? r.joins == (site.road != null ? "road" : site.ends ? "end" : "cross") && !r.drawn : r.name == type)) { var q = Run(site, r); Console.WriteLine(r.name + ": " + (q.Best == null ? q.Why : $"fits, {q.Best.Size.x:0} x {q.Best.Size.z:0} m")); }
            return 0;
        }
        // type=Turbine: only the cases that are the same for each type, for one of them.
        string only = args.Where(a => a.StartsWith("type=")).Select(a => a.Substring(5)).FirstOrDefault(); var kinds = Solver.Recipes.Where(r => only == null || r.name.IndexOf(only, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        var work = new List<Action>(); var slow = new List<string>(); var none = new List<string>(); var hills = new List<string>();
        foreach (var r in kinds)
        {
            foreach (double angle in new[] { r.least, (r.least + 90) / 2, 90, (r.most + 90) / 2, r.most }) foreach (double radius in r.name == "Pinavia" ? new[] { 0.0, 2500 } : new[] { 0.0, 900, -1500 })
            {
                var x = r; double g = angle, c = radius; work.Add(() =>
                {
                    string what = $"{x.name}, {g:0.#} degrees, " + (c == 0 ? "straight" : $"bend of {c:0} m"); var w = Stopwatch.StartNew(); Plan first = null;
                    var q = Solver.Run(Place(x, g, c, 24), x, p => first = first ?? p);
                    if (q.Best == null) q = Run(Place(x, g, c, 80), x);
                    Check(q.Best != null, $"{what}: {q.Why}"); if (q.Best != null) { Sound(what, q.Best); Cut(what, x, q.Best); }
                    if (w.ElapsedMilliseconds > 8000) lock (s_Lock) slow.Add($"{what}: {w.ElapsedMilliseconds / 1000.0:0.0} s");
                });
            }
        }
        // Each setting at its least and its most, one at a time, the others free: it is kept, and the plan is sound.
        foreach (var r in kinds)
        {
            var all = r.knobs.Where(k => k.to > k.from).SelectMany(k => new[] { Tuple.Create(k.name, k.from), Tuple.Create(k.name, k.to) }).ToList();
            foreach (string t in s_Limits) { var w = t.Split(' '); all.Add(Tuple.Create(w[0], double.Parse(w[1]))); all.Add(Tuple.Create(w[0], double.Parse(w[2]))); }
            foreach (var k in all)
            {
                var x = r; var set = k; work.Add(() =>
                {
                    string what = $"{x.name}, {set.Item1} {set.Item2:0.##}"; Answer q = null; string no = null;
                    foreach (int tries in new[] { 16, 120 }) { if (q?.Best != null) break; var s = Place(x, 90, 0, tries); no = Settings.Set(s, set.Item1, new[] { set.Item2 }); if (no != null) break; q = Solver.Run(s, x); }
                    // At the end of a range nothing may fit, but then it says why, and that is rare.
                    Check(no == null && (q.Best != null || !string.IsNullOrEmpty(q.Why)), $"{what}: {no ?? "no reason"}"); if (q?.Best == null) { lock (s_Lock) none.Add($"{what}: {q?.Why}"); return; }
                    if (q.Best.used.TryGetValue(set.Item1, out double got)) Check(Math.Abs(got - set.Item2) < 0.06, $"{what}: used {got}");
                    Sound(what, q.Best); Cut(what, x, q.Best);
                });
            }
        }
        // Too short by a little and by much: the reason tells the nearest miss, once for all its tries.
        if (kinds.Any(k => k.name == "Pinavia")) work.Add(() =>
        {
            var x = Solver.Recipes.First(k => k.name == "Pinavia"); var s = Place(x, 90, 0, 60); s.a.middle = s.a.middle.Part(-350, 350); var q = Solver.Run(s, x);
            foreach (var g in q.refused.Keys.Where(w => Solver.Miss(w) > 0).GroupBy(w => System.Text.RegularExpressions.Regex.Replace(w, @"\d+", "#"))) Check(g.Count() == 1, $"told more than once: {string.Join(", ", g)}");
            Check(q.refused.Values.Sum() == q.tried, $"{q.refused.Values.Sum()} reasons for {q.tried} tries");
        });
        // On highways that end soon a type may not fit, but it says so.
        foreach (var r in kinds.Where(k => !k.drawn)) foreach (double reach in new[] { 200.0, 350, 500, 700 })
        {
            var x = r; double far = reach; work.Add(() =>
            {
                var s = Place(x, 90, 0, 24); s.a.middle = s.a.middle.Part(-far, far); if (s.b != null) s.b.middle = s.b.middle.Part(-far, far); if (s.road != null) s.road = s.road.Part(-far, far);
                var q = Solver.Run(s, x); Check(q.Best != null || !string.IsNullOrEmpty(q.Why), $"{x.name}, highways of {far:0} m: no reason");
            });
        }
        // What the batch asks in the game has an answer here, on level land.
        foreach (var one in CityMcp.BenchCase.All())
        {
            var c = one; if (c.group == "Sizes" || kinds.All(k => k.name != c.type)) continue; work.Add(() =>
            {
                string what = "batch, " + c.name; double turn = Math.PI / 180; var s = new Site { tries = c.Tries, a = Highway.Bent("A", new V(), Math.PI / 2, c.bend, 1500, c.lanes, c.gap > 0 ? c.gap : 24) };
                bool ends = c.junction == "highway_ends"; var b = Highway.Bent("B", new V(), (90 - c.Second) * turn + (ends ? Math.PI : 0), ends ? -c.secondBend : c.secondBend, 1500, c.lanes, c.gap > 0 ? c.gap : 24);
                if (c.junction == "road_crosses") { b.middle.name = "road"; b.middle.kind = Kind.Road; s.road = b.middle; } else s.b = b; s.ends = ends;
                foreach (var g in c.settings) { string no = Settings.Set(s, g.Key, new[] { g.Value }); Check(no == null, what + ": " + no); }
                foreach (var g in c.legs) Check(s.Leg((90 - g.heading) * turn, g.gap) != null, what + ": a leg is not found");
                var r = Solver.Recipes.First(x => x.name == c.type); var q = Run(s, r); Check(q.Best != null, $"{what}: {q.Why}"); if (q.Best == null) return;
                Sound(what, q.Best); var p = q.Best; p.Trim(60); Level(what, p); Cut(what, r, p);
                foreach (var g in c.legs)
                {
                    // The two ends of that leg lie as far apart as it asked, side by side.
                    var d = V.Along((90 - g.heading) * turn); var e = p.tracks.Where(t => t.kind == Kind.Main).SelectMany(t => new[] { t.p[0], t.p[t.Count - 1] }).OrderByDescending(v => v.Dot(d) - 2 * Math.Abs(v.Cross(d))).Take(2).ToList();
                    Check(Math.Abs((e[0] - e[1]).Length - g.gap) < 3, $"{what}: the leg towards {g.heading:0} ends {(e[0] - e[1]).Length:0.0} m apart");
                }
            });
        }
        int same = work.Count;
        // Legs that run into highways that are there, off the straight line, turned, with another gap and height: they end at their nodes.
        foreach (string name in new[] { "Trumpet", "Semi-directional T", "Cloverstack", "Turbine", "Partial cloverleaf A", "Diamond", "Full Y", "Roundabout, three levels" }) for (int at = 0; at < 4; at++)
        {
            var r = Solver.Recipes.FirstOrDefault(x => x.name == name) ?? throw new Exception("no type " + name); int kind = at;
            work.Add(() =>
            {
                string what = $"{name} between highways, {kind}"; var s = Place(r, 90, 0, 80); if (kind == 3) s.land = v => 6 * Math.Sin(v.x / 400) + 0.004 * v.z;
                var ends = new List<Stump>();
                foreach (var h in new[] { s.a, s.b }) if (h != null)
                {
                    var mine = new List<Stump>();
                    foreach (int way in new[] { 1, -1 })
                    {
                        if (h == s.b && r.joins == "end" && way > 0 || kind == 1 && way < 0 && h == s.a) continue;
                        double far = 1000 + 60 * ends.Count, off = new[] { 0.0, 60, -90, 120 }[kind] * way, turn = new[] { 0.0, 0.3, -0.35, 0.1 }[kind], gap = new[] { 24.0, 44, 20, 30 }[(kind + ends.Count) % 4];
                        var q = h.middle.At(way * far, out double g); if (way < 0) g += Math.PI; q = q + V.Right(g) * off; g += turn; double y = (s.land == null ? 0 : s.land(q)) + new[] { 0.0, 6, 0, 2 }[kind];
                        mine.Add(new Stump { id = "stump" + ends.Count, at = q, heading = g, grade = kind == 1 ? 0.02 : 0, right = q + V.Right(g) * (gap / 2) + V.Along(g) * 4, left = q - V.Right(g) * (gap / 2) - V.Along(g) * 4, rightY = y, leftY = y + 0.4 }); ends.Add(mine.Last());
                    }
                    string no = Stumps.Join(h, mine); Check(no == null, what + ": " + no); if (no != null) return;
                }
                if (kind == 2) s = Case.Read(Case.Write(s.Mirrored(), ""), out _).Mirrored();
                s.ends = r.joins == "end"; var a = Run(s, r); Check(a.Best != null, $"{what}: {a.Why}"); if (a.Best == null) return;
                Sound(what, a.Best); var p = a.Best; p.Trim(60); Level(what, p); Cut(what, r, p); var c = new Pieces(p);
                foreach (var e in ends) foreach (bool away in new[] { true, false })
                {
                    V node = away ? e.right : e.left; double y = away ? e.rightY : e.leftY, near = p.tracks.Where(t => t.kind == Kind.Main).Min(t => ((away ? t.p[t.Count - 1] : t.p[0]) - node).Length);
                    var b = c.bits.Where(x => x.kind == Kind.Main).OrderBy(x => ((away ? x.d : x.a).Flat - node).Length).First(); var z = away ? b.d : b.a; double turn = Math.Abs(away ? Track.Wrap(Math.Atan2(b.d.z - b.c.z, b.d.x - b.c.x) - e.heading) : Track.Wrap(Math.Atan2(b.b.z - b.a.z, b.b.x - b.a.x) - e.heading - Math.PI));
                    Check((z.Flat - node).Length < 4 && Math.Abs(z.y - y) < 0.4 && turn < 0.06, $"{what}: at {e.id} it ends {(z.Flat - node).Length:0.0} m beside the node ({near:0.0} before the cut), {z.y - y:0.0} m too high, turned by {turn * 57.3:0.0} degrees");
                }
            });
        }
        // Too close, or on the wrong side: it says why.
        work.Add(() =>
        {
            var r = Solver.Recipes.First(x => x.name == "Trumpet"); var s = Place(r, 90, 0, 40); var q = s.a.middle.At(300, out double g); var near = new Stump { id = "near", at = q, heading = g, right = q + V.Right(g) * 12, left = q - V.Right(g) * 12 };
            Check(Stumps.Join(s.a, new[] { near }) == null, "a near highway"); var a = Run(s, r); Check(a.Best == null && !string.IsNullOrEmpty(a.Why), "a highway 300 m away is too near, yet it fits"); Console.WriteLine("near: " + a.Why);
            var t = Place(r, 90, 0, 1); near.heading += 2.5; string no = Stumps.Join(t.a, new[] { near }); Check(no != null && no.Contains("near"), "a highway that points elsewhere is taken");
        });
        int hilly = work.Count;
        // The place of the first run in the game (2026-12-25), where a hill begins at the crossing and nearly nothing fitted.
        var real = s_Real.Split('/').Reverse().Select(l => l.Split(' ').Select(double.Parse).ToArray()).ToArray(); // from the south
        Func<V, double> place = v => { double x = Math.Max(0, Math.Min(9.999, v.x / 200 + 5)), z = Math.Max(0, Math.Min(9.999, v.z / 200 + 5)); int i = (int)x, k = (int)z; x -= i; z -= k; return (real[k][i] * (1 - x) + real[k][i + 1] * x) * (1 - z) + (real[k + 1][i] * (1 - x) + real[k + 1][i + 1] * x) * z; };
        foreach (var x in kinds.Where(x => !x.drawn))
        {
            var r = x; work.Add(() => { string what = r.name + " at the place of the first run"; var s = Place(r, 90, 0, 120); s.land = place; var q = Run(s, r); Check(q.Best != null, $"{what}: {q.Why}"); if (q.Best == null) return; Sound(what, q.Best); q.Best.Trim(60); Level(what, q.Best); Cut(what, r, q.Best); });
        }
        // Hilly land: hills of so many metres from top to valley, the slopes far steeper than any road.
        foreach (var x in kinds.Where(x => !x.drawn)) foreach (double high in new[] { 30.0, 70, 130 }) foreach (int at in new[] { 1, 2, 3 })
        {
            var r = x; double h = high / 4; int kind = at; work.Add(() =>
            {
                string what = $"{r.name}, hills of {h * 4:0} m, {kind}"; var s = Place(r, 90, 0, 60); s.land = v => h * (Math.Sin(v.x / 210 + kind * 1.7) * Math.Cos(v.z / 260 + kind) + Math.Sin((v.x + v.z) / 330 + kind * 2.3));
                var q = Solver.Run(s, r); if (q.Best == null) { lock (s_Lock) hills.Add($"{what}: {q.Why}"); return; }
                Sound(what, q.Best); var p = q.Best; p.Trim(60); Level(what, p); Cut(what, r, p);
                double deep = p.tracks.Max(t => Enumerable.Range(0, t.Count).Max(i => p.Ground(t, i) - t.y[i])); Check(deep < 11.9, $"{what}: {deep:0.0} m below the ground");
            });
        }
        int alike = work.Count;
        // On a slope of 8 %, as in the first long batch, where the two directions of a trumpet ended 265 m apart.
        foreach (string name in new[] { "Trumpet", "Trumpet, other way round", "Cloverstack", "Diamond", "Turbine", "Partial cloverleaf A", "Single point (SPUI)" }) foreach (double way in new[] { 0.0, 1, 2.5 })
        {
            var r = Solver.Recipes.First(x => x.name == name); double g = way; work.Add(() => { string what = $"{name} on a slope towards {g:0.0}"; var s = Place(r, 90, 0, 60); s.land = v => 100 + 0.08 * v.Dot(V.Along(g)); var q = Run(s, r); if (q.Best == null) { lock (s_Lock) hills.Add($"{what}: {q.Why}"); return; } Sound(what, q.Best); q.Best.Trim(60); Level(what, q.Best); Cut(what, r, q.Best); });
        }
        // A steep hill far out, past the end of what is built, asks nothing of the interchange.
        foreach (string name in new[] { "Diamond", "Cloverstack", "Trumpet" })
        {
            var r = Solver.Recipes.First(x => x.name == name); work.Add(() => { var s = Place(r, 90, 0, 40); s.land = v => Math.Max(0, v.Length - 1000) * 0.2; var q = Solver.Run(s, r); Check(q.Best != null, $"{name}, a hill 1000 m away: {q.Why}"); if (q.Best != null) Check(q.Best.Top < 32, $"{name}, a hill 1000 m away: {q.Best.Top:0} m high"); });
        }
        // A railway that passes through beside the crossing: everything has to go over it.
        foreach (string name in new[] { "Cloverstack", "Trumpet", "Diamond", "Partial cloverleaf A", "Semi-directional T", "Single point (SPUI)" })
        {
            var r = Solver.Recipes.First(x => x.name == name); work.Add(() =>
            {
                var s = Place(r, 90, 0, 40); var rail = Track.Through("railway", Kind.Fixed, new[] { new V(-140, -1500), new V(-140, 1500) }, 5, new[] { 0.0, 0 }); rail.width = 10; s.through.Add(rail);
                var q = Solver.Run(s, r); Check(q.Best != null, $"{name} with a railway: {q.Why}"); if (q.Best != null) { Sound(name + " with a railway", q.Best); Check(q.Best.Top >= 9.5, name + " goes over the railway"); }
            });
        }
        // A case written down and read again gives the same answer, also with land and an outline.
        work.Add(() =>
        {
            var r = Solver.Recipes.First(x => x.name == "Trumpet"); var s = Place(r, 80, 1200, 12); s.land = v => 4 * Math.Sin(v.x / 300) + 0.005 * v.z; s.inside = new[] { new V(-500, -500), new V(500, -500), new V(500, 500), new V(-500, 500) }; s.given["loop_radius"] = new[] { 55.0, 70 };
            string text = Case.Write(s, r.name); var one = Solver.Run(Case.Read(text, out string type), r); var two = Solver.Run(Case.Read(Case.Write(Case.Read(text, out _), type), out _), r);
            Check(type == r.name && one.tried == two.tried && one.plans.Count == two.plans.Count && (one.Best == null ? one.Why == two.Why : one.Best.score == two.Best.score), "a case read again gives another answer");
            Check(one.Best != null && one.Best.used["loop_radius"] >= 55 && one.Best.used["loop_radius"] <= 70, "a given range is kept: " + one.Why);
        });
        // Traffic on the left: solved in a mirror, and right again after it. The roads end soon after the last ramp.
        work.Add(() =>
        {
            var r = Solver.Recipes.First(x => x.name == "Trumpet"); var s = Place(r, 80, 1500, 24); var q = Solver.Run(s.Mirrored().Mirrored(), r); var one = Solver.Run(s, r); Check(Math.Abs(q.Best.score - one.Best.score) < 1e-6, "twice mirrored is the same");
            var left = Solver.Choose(s.Mirrored(), "end", null).First().Value.Best; Check(left != null, "a trumpet with traffic on the left");
            double before = left.tracks.First(t => t.name == "A+").Length; left.Trim(60); double after = left.tracks.First(t => t.name == "A+").Length; Check(after < before - 500 && after > 300, $"roads are trimmed: {before:0} to {after:0} m");
            { Track x = left.tracks.First(t => t.name == "A+"), z = left.tracks.First(t => t.name == "A-"); Check((x.p[0] - z.p[z.Count - 1]).Length < 40 && (z.p[0] - x.p[x.Count - 1]).Length < 40, "both directions end side by side"); }
            var c = new Pieces(left); foreach (string w in left.ways) { var x = w.Split(new[] { " to " }, StringSplitOptions.None); Check(c.Drives(x[0], x[1]), "trimmed, no way " + w); }
            double most = c.nodes.Max(k => Math.Abs(k.x)); c.Mirror(); Check(Math.Abs(c.nodes.Max(k => Math.Abs(k.x)) - most) < 1e-9, "mirrored roads keep their place");
        });
        work.Add(() =>
        {
            var s = Place(Solver.Recipes.First(x => x.name == "Trumpet"), 90, 0, 30);
            Check(Settings.Set(s, "loop_radius", new[] { 80.0 }) == null && Settings.Set(s, "joint_angle", new[] { 8.0 }) == null && Math.Abs(s.limits.stubAngle - 8 * Math.PI / 180) < 1e-9, "settings are taken");
            Check(Settings.Set(s, "loop_radius", new[] { 8000.0 }) != null && Settings.Set(s, "nonsense", new[] { 1.0 }) != null && Settings.Set(s, "ramp_slope", new[] { 50.0 }) != null, "wrong settings are refused");
            int shown = 0; var l = Solver.Choose(s, "end", "trumpet", p => Interlocked.Increment(ref shown)); Check(l.Count == 2 && l[0].Value.Best != null && shown > 0, "both trumpets are tried: " + l.Count);
            Check(Settings.List(null).Count() > 10 && Settings.List(l[0].Key).Count() >= 5, "settings are listed");
        });
        // What cannot be built says why.
        work.Add(() => { var r = Solver.Recipes.First(x => x.name == "Cloverleaf"); var s = Place(r, 90, 0, 12); s.inside = new[] { new V(-100, -100), new V(100, -100), new V(100, 100), new V(-100, 100) }; s.mustStayInside = true; var q = Solver.Run(s, r); Check(q.Best == null && q.Why.Contains("outside"), "too little land: " + q.Why); });
        if (only != null) work = work.Take(same).Concat(work.Skip(hilly).Take(alike - hilly)).ToList();
        if (args.Contains("stumps")) work = work.Skip(hilly - 33).Take(33).ToList();
        if (args.Contains("slopes")) work = work.Skip(hilly).Skip(Solver.Recipes.Count(x => !x.drawn) * 10).Take(21).ToList();
        if (args.Contains("hills")) work = work.Skip(hilly).ToList(); if (args.Contains("place")) work = work.Skip(hilly).Take(Solver.Recipes.Count(x => !x.drawn)).ToList();
        int n = 0; string part = args.FirstOrDefault(a => a.Contains("/")); if (part != null) { var f = part.Split('/'); int of = int.Parse(f[1]), which = int.Parse(f[0]); work = work.Where((x, i) => i % of == which).ToList(); }
        Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, w => { try { w(); } catch (Exception e) { Check(false, e.ToString()); } Interlocked.Increment(ref n); });
        foreach (string x in slow) Console.WriteLine("slow: " + x);
        foreach (string x in hills) Console.WriteLine("hills, nothing fits: " + x);
        foreach (string x in none) Console.WriteLine("nothing fits: " + x); Check(none.Count < 15, none.Count + " settings give nothing");
        s_Slopes.Sort(); if (s_Slopes.Count > 0) Console.WriteLine($"joints: {s_Slopes.Count}, slopes apart by {s_Slopes[s_Slopes.Count / 2]:0.00}% in the middle, {s_Slopes[s_Slopes.Count * 99 / 100]:0.00}% at 99 of 100, {s_Slopes.Last():0.00}% at most; steps up to {s_Steps:0.00} m");
        // Settings that cannot be get an answer with the value to change, and what may be asked for counts.
        Func<string, string, double, Answer> asked = (type, name, v) =>
        {
            var x = new Site { tries = 6, a = Highway.Bent("A", new V(), Math.PI / 2), b = Highway.Bent("B", new V(), 0) }; string wrong = Settings.Set(x, name, new[] { v }); Check(wrong == null, $"{name} {v} is refused: {wrong}");
            if (name == "least_loop_radius") Settings.Set(x, "loop_radius", new[] { v - 15 }); return Solver.Run(x, Solver.Recipes.First(q => q.name == type));
        };
        Check(asked("Cloverstack", "corners", 2).Why?.Contains("corners from 0 to 1") == true, "corners 2 of a Cloverstack gets no clear answer"); Check(asked("Three flyovers and a loop", "corners", 2).tried > 0, "corners 2 of three flyovers is not tried");
        Check(asked("Cloverstack", "shared_exits", 0).tried > 0, "shared_exits 0 is not tried"); Check(asked("Cloverleaf", "least_loop_radius", 70).Why?.Contains("least_loop_radius") == true, "a loop under least_loop_radius is taken");
        Check(s_OnRoad <= 0.001 * s_Posts, $"{s_OnRoad} of {s_Posts} pillars stand on a road below: " + string.Join("; ", s_Where.Take(8))); Console.WriteLine($"pillars on a road below: {s_OnRoad} of {s_Posts}");
        Console.WriteLine($"{(s_Bad == 0 ? "ok" : "BAD")}: {s_Good} checks passed, {s_Bad} failed, {n} cases, {watch.Elapsed.TotalSeconds:0} s");
        return s_Bad == 0 ? 0 : 1;
    }
}
