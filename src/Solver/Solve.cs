using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>What came out: plans from best to worst, and why the others were not possible, the most frequent reason first.</summary>
    public sealed class Answer
    {
        public readonly List<Plan> plans = new List<Plan>();
        public readonly Dictionary<string, int> refused = new Dictionary<string, int>();
        public int tried;
        /// <summary>Only found with steeper slopes than usual.</summary>
        public bool steeper;
        public Plan Best => plans.FirstOrDefault();
        public string Why => refused.Count == 0 ? null : refused.OrderByDescending(r => r.Value).First().Key;
    }

    public static class Solver
    {
        private static List<Recipe> s_All;
        public static IReadOnlyList<Recipe> Recipes => s_All ?? (s_All = Crossings.All().Concat(Ends.All()).Concat(Roads.All()).Concat(Rings.All()).ToList());

        /// <summary>
        /// Tries every type for this kind of junction, or those whose name has the word in it, and gives each one's answer, the best first. Types that
        /// weave, leave out directions or cannot be built yet only when they were asked for. seen: the best plan so far, each time it changes.
        /// </summary>
        public static List<KeyValuePair<Recipe, Answer>> Choose(Site site, string joins, string word, Action<Plan> seen = null, Func<bool> stop = null)
        {
            var usual = Once(site, joins, word, seen, stop); var steep = usual.Count == 0 || usual.Any(f => f.Value.Best != null) || stop != null && stop() ? null : site.Steeper(); if (steep == null) return usual;
            var other = Once(steep, joins, word, seen, stop); if (other.All(f => f.Value.Best == null)) return usual;
            foreach (var f in other) f.Value.steeper = true; return other;
        }

        private static List<KeyValuePair<Recipe, Answer>> Once(Site site, string joins, string word, Action<Plan> seen, Func<bool> stop)
        {
            var all = Recipes.Where(r => r.joins == joins).ToList(); bool exact = !string.IsNullOrEmpty(word);
            if (exact) { var same = all.Where(r => string.Equals(r.name, word, StringComparison.OrdinalIgnoreCase) || r.name.StartsWith(word + ",", StringComparison.OrdinalIgnoreCase)).ToList(); all = same.Count > 0 ? same : all.Where(r => r.name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0).ToList(); }
            else all = all.Where(r => !r.weaves && r.missing == 0).ToList();
            all.RemoveAll(r => r.drawn);
            Prepare(site); var found = new List<KeyValuePair<Recipe, Answer>>(); double least = 1e9; var gate = new object();
            System.Threading.Tasks.Parallel.ForEach(all, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, r =>
            {
                var a = Run(site, r, p => { lock (gate) if (p.score < least) { least = p.score; seen?.Invoke(p); } }, stop);
                lock (gate) found.Add(new KeyValuePair<Recipe, Answer>(r, a));
            });
            return found.OrderBy(f => f.Value.Best == null ? 1e9 : f.Value.Best.score).ThenBy(f => f.Key.name).ToList();
        }

        private static void Prepare(Site site) { if (site.land != null && site.graded == null) site.graded = new Grade(site, 0.6 * Math.Min(site.limits.highwaySlope, site.limits.rampSlope)).At; }

        /// <summary>Looks for the best values of one recipe. seen: each better plan as it is found, for a preview.</summary>
        public static Answer Run(Site site, Recipe recipe, Action<Plan> seen = null, Func<bool> stop = null)
        {
            var r = new Answer(); double angle = site.Angle * 180 / Math.PI;
            // At an end the angle is the one between A+ and the way in; at a crossing either direction of the second road will do.
            if (recipe.joins == "end") angle = 360 - angle;
            angle %= 180;
            if (angle < recipe.least - 0.01 || angle > recipe.most + 0.01) { r.refused[FormattableString.Invariant($"{recipe.name} takes angles from {recipe.least:0} to {recipe.most:0} degrees, and this is {angle:0}")] = 1; return r; }
            Prepare(site);
            var random = new Random(site.seed); double[] best = null; double least = 1e9; var first = new Dictionary<string, string>();
            var knobs = recipe.knobs.Select(k => site.given.TryGetValue(k.name, out var g) ? new Knob(k.name, g[0], g.Length > 1 ? (g[0] + g[1]) / 2 : g[0], g[g.Length - 1], k.about) { whole = k.whole } : k).ToArray();
            for (int n = 0; n < (r.Best != null && r.Best.onRoads > 0 ? 2 : 1) * site.tries && !(stop != null && stop()); n++)
            {
                // First the usual values, then anywhere, and in the end closer and closer around the best so far.
                double near = best == null ? 1 : n < site.tries / 3 || n >= site.tries ? 1 : 0.35 * (1 - (double)n / site.tries) + 0.03;
                var at = knobs.Select((k, i) => n == 0 ? k.usual : near >= 1 ? k.from + random.NextDouble() * (k.to - k.from) : Math.Max(k.from, Math.Min(k.to, best[i] + (random.NextDouble() - 0.5) * 2 * near * (k.to - k.from)))).ToArray();
                // A choice is made anew while anything goes, and stays with the best after that.
                for (int i = 0; i < at.Length; i++) if (knobs[i].whole) at[i] = near >= 1 ? knobs[i].from + n % (int)(knobs[i].to - knobs[i].from + 1) : best[i];
                Func<string, double> Get = name => at[Array.FindIndex(knobs, k => k.name == name)];
                r.tried++;
                var b = recipe.build(site, Get); if (b.plan != null) foreach (var h in new[] { site.a, site.b }) if (h != null) b.plan.legs.Add(h); string why = b.why ?? Judge(site, recipe, b.plan, best == null && n % 4 == 0 ? 1 : 0);
                if (why != null) { string kind = Plain(why); if (!first.TryGetValue(kind, out string f)) first[kind] = f = why; r.refused.TryGetValue(f, out int c); r.refused[f] = c + 1; continue; }
                // A post on a road is refused by the game: any plan without one is better, and the search goes on for it.
                if (!recipe.drawn && b.plan.score < least) { int bad = b.plan.onRoads = OnRoads(b.plan); if (bad > 0) b.plan.score += kBad + bad; }
                for (int i = 0; i < knobs.Length; i++) b.plan.used[knobs[i].name] = Math.Round(at[i], 1);
                if (b.plan.score < least) { least = b.plan.score; best = at; seen?.Invoke(b.plan); r.plans.Insert(0, b.plan); if (r.plans.Count > 5) r.plans.RemoveAt(5); }
            }
            return r;
        }

        /// <summary>Added to the score of a plan with a post on a road, more than any good one has.</summary>
        private const double kBad = 100;

        /// <summary>How many posts would stand on a road. Cutting a plan moves some of its ends, so it is done with a copy, which is the plan in the mirror.</summary>
        private static int OnRoads(Plan plan) { var copy = plan.Flipped(); Levels.Again(copy); return PostList.Of(new Pieces(copy)).Count(p => p.room < 0); }

        /// <summary>Reasons that only differ in their numbers count as one; the numbers of the first are kept.</summary>
        private static string Plain(string why) => System.Text.RegularExpressions.Regex.Replace(why, @"\d+(\.\d+)?", "#");

        /// <summary>Checks a plan and gives it its score, or says what is wrong with it.</summary>
        public static string Judge(Site site, Recipe recipe, Plan p, int flips)
        {
            double bends = 0, length = 0;
            foreach (var t in p.Ramps) { bends += t.rough; length += t.Length; }
            foreach (var m in p.mouths)
            {
                if (m.side == Side.On || m.station >= m.host.first - 1 && m.station <= m.host.Last + 1) continue; var to = Stumps.At(p, m.host, m.station < 0 ? -1 : 1);
                return to == null ? $"{m.ramp.name} would need {m.host.name} to be longer" : FormattableString.Invariant($"{m.host.name} is {Math.Max(m.host.first - m.station, m.station - m.host.Last):0} m too short for {m.ramp.name}: the interchange needs more room before the highway {to.stump.id}");
            }
            p.Mate();
            if (!recipe.weaves) { string w = Weaves(p); if (w != null) return w; }
            string why = Levels.Solve(p, flips); if (why != null) return why;
            why = Stumps.Reached(p) ?? Spans(p); if (why != null) return why;
            // Rounding the heights where roads part can make a slope steeper than it was solved.
            foreach (var t in p.tracks) if (t.kind != Kind.Fixed && !t.level) for (int i = 1; i < t.Count; i++) if (Math.Abs(t.y[i] - t.y[i - 1]) > (p.Slope(t) + 0.015) * t.step) return FormattableString.Invariant($"too steep: {t.name} climbs {Math.Abs(t.y[i] - t.y[i - 1]) / t.step * 100:0.0}% at {t.p[i]}");
            double outside = 0;
            if (site.inside != null)
                foreach (var t in p.Ramps) for (int i = 0; i < t.Count; i++) if (!Inside(site.inside, t.p[i])) outside += t.step;
            if (site.mustStayInside && outside > 0) return FormattableString.Invariant($"{outside:0} m of ramps lie outside the given area");
            var size = p.Size; double tight = p.Ramps.Min(t => t.radius), high = 0;
            foreach (var t in p.Ramps) for (int i = 0; i < t.Count; i++) high += Math.Abs(t.y[i] - p.Ground(t, i)) * t.step;
            // How much further the ramps turn than from one road to the other: a ramp that swings out and back does not flow.
            double extra = p.Ramps.Sum(t => t.radius < 50 ? 0 : t.turned - Math.Abs(t.heading[t.Count - 1] - t.heading[0]));
            p.score = site.size * (Math.Max(size.x, size.z) / 150 + length / 2500 + outside / 100) + site.flow * (bends * 4e4 + 60 / tight + 0.5 * extra) + site.height * (p.Top / 15 + high / 40000);
            return null;
        }

        /// <summary>On each side of a highway every exit has to come before every entry. Otherwise those who enter and those who leave cross.</summary>
        private static string Weaves(Plan p)
        {
            foreach (var g in p.mouths.Where(m => m.host.kind == Kind.Main && m.side != Side.On).GroupBy(m => m.host.name + m.side))
            {
                var l = g.OrderBy(m => m.station).ToList();
                for (int i = 1; i < l.Count; i++)
                {
                    double d = l[i].station - l[i - 1].station;
                    if (l[i].leaves && !l[i - 1].leaves && d < p.limits.weave) return $"{l[i - 1].ramp.name} enters just before {l[i].ramp.name} leaves, so traffic weaves";
                    // Between two exits, or two entries, there has to be room for the lane of the second.
                    if (l[i].leaves == l[i - 1].leaves && d < 60) return $"{l[i - 1].ramp.name} and {l[i].ramp.name} are too close together on the highway";
                }
            }
            return null;
        }

        /// <summary>
        /// For each place of a track whether its posts can stand there: not on a road below, with its extra lanes, and not right beside it.
        /// wide: with some room to spare.
        /// </summary>
        public static bool[] Free(Plan p, Track up, bool wide)
        {
            var free = Enumerable.Repeat(true, up.Count).ToArray(); var posts = new V[up.Count][];
            foreach (var m in p.meetings)
            {
                if (m.same || m.Over != up) continue;
                var low = m.Under; int more = 1 + (int)Math.Ceiling((2 * p.limits.lane + 10 + p.limits.pillar) / up.step), a = Math.Max(0, (m.aOver ? m.ia : m.ib).Min() - more), b = Math.Min(up.Count - 1, (m.aOver ? m.ia : m.ib).Max() + more);
                var il = m.aOver ? m.ib : m.ia; int beyond = 4 + (int)Math.Ceiling(10 / low.step), from = Math.Max(0, il.Min() - beyond), to = Math.Min(low.Count - 1, il.Max() + beyond);
                for (int j = from; j <= to; j++)
                {
                    double right = 0; int lanes = low.kind == Kind.Fixed ? low.lanes : p.Lanes(low, low.Station(j), out right, 5);
                    double near = low.width / 2 + p.limits.pillar + (wide ? 2 : 0) + Math.Max(0, lanes - low.lanes) * p.limits.lane / 2; var at = right == 0 ? low.p[j] : low.Beside(low.Station(j), right, out _);
                    for (int i = a; i <= b; i++) if (free[i]) foreach (var q in posts[i] ?? (posts[i] = Posts(p, up, i))) if ((at - q).Length < near) { free[i] = false; break; }
                }
            }
            return free;
        }

        /// <summary>Where the posts of a pillar stand at a place. Where a lane begins or ends the game may take those of either side: all of them.</summary>
        internal static V[] Posts(Plan p, Track up, int i)
        {
            var r = new List<V>();
            foreach (int side in new[] { -1, 1 })
            {
                double s = up.Station(i), right; int lanes = p.Lanes(up, s + side * 2, out right, 5); double off = p.limits.Post(up, lanes);
                foreach (double x in off == 0 ? new[] { right } : new[] { right - off, right + off }) { var q = up.p[i] + V.Right(up.heading[i]) * x; if (r.All(z => (z - q).Length > 0.1)) r.Add(q); }
            }
            return r.ToArray();
        }

        /// <summary>A bridge needs a place for a pillar at least every so many metres, and none may stand on a road below.</summary>
        private static string Spans(Plan p)
        {
            foreach (var t in p.meetings.Where(m => !m.same).Select(m => m.Over).Distinct())
            {
                var free = Free(p, t, false);
                for (int i = 0, run = 0; i < free.Length; i++)
                {
                    run = free[i] || t.y[i] - p.Ground(t, i) <= Pieces.kHigh ? 0 : run + 1; // near the ground it stands on that
                    if ((run + 1) * t.step > p.limits.bridge) return $"{t.name} has no place for a pillar over {Math.Round((run + 1) * t.step)} m at {t.p[i]}";
                }
            }
            return null;
        }

        public static bool Inside(V[] outline, V q)
        {
            bool r = false;
            for (int i = 0, j = outline.Length - 1; i < outline.Length; j = i++)
                if (outline[i].z > q.z != outline[j].z > q.z && q.x < (outline[j].x - outline[i].x) * (q.z - outline[i].z) / (outline[j].z - outline[i].z) + outline[i].x) r = !r;
            return r;
        }
    }
}
