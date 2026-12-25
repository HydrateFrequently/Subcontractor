using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>
    /// Everything that can be set, by name and in the units people use: metres, degrees, percent. Each is optional; what is left out is worked out
    /// or keeps its usual value. A sizes setting of a type takes one value or a range to look in.
    /// </summary>
    public static class Settings
    {
        private sealed class Rule { public string name, about; public double least, most, scale = 1; public Func<Limits, double> get; public Action<Limits, double> set; }

        private static Rule R(string name, double least, double most, double scale, Func<Limits, double> get, Action<Limits, double> set, string about) => new Rule { name = name, least = least, most = most, scale = scale, get = get, set = set, about = about };
        private const double kDeg = Math.PI / 180;

        private static readonly Rule[] s_Rules =
        {
            R("joint_length", 10, 80, 1, l => l.stub, (l, v) => l.stub = v, "straight piece of a ramp right where it leaves or joins a highway"),
            R("joint_angle", 2, 30, kDeg, l => l.stubAngle, (l, v) => l.stubAngle = v, "degrees between that piece and the highway"),
            R("extra_lane", 40, 400, 1, l => l.extra, (l, v) => l.extra = v, "length of the highway's extra lane before an exit and after an entry"),
            R("leg_radius", 150, 3000, 1, l => l.legBend, (l, v) => l.legBend = v, "bend with which the two directions go over to another gap at the end of a leg"),
            R("ramp_slope", 2, 12, 0.01, l => l.rampSlope, (l, v) => l.rampSlope = v, "steepest ramp, percent"),
            R("highway_slope", 1, 10, 0.01, l => l.highwaySlope, (l, v) => l.highwaySlope = v, "steepest highway, percent"),
            R("road_slope", 1, 12, 0.01, l => l.roadSlope, (l, v) => l.roadSlope = v, "steepest other road, percent"),
            R("clearance", 6, 30, 1, l => l.clear, (l, v) => l.clear = v, "from the surface of a road to that of the one above it"),
            R("clearance_existing", 6, 30, 1, l => l.clearFixed, (l, v) => l.clearFixed = v, "the same over railways and roads that pass through"),
            R("max_height", 10, 100, 1, l => l.highest, (l, v) => l.highest = v, "highest road above the ground"),
            R("max_cutting", 0, 11, 1, l => l.dig, (l, v) => l.dig = v, "how deep roads may lie below the ground"),
            R("longest_span", 30, 200, 1, l => l.bridge, (l, v) => l.bridge = v, "longest bridge piece between two pillars"),
            R("pillar_gap", 0, 15, 1, l => l.pillar, (l, v) => l.pillar = v, "from a pillar to the edge of a road below"),
            R("least_loop_radius", 25, 150, 1, l => l.loop, (l, v) => l.loop = v, "tightest bend of a loop"),
            R("least_ramp_radius", 25, 300, 1, l => l.ramp, (l, v) => l.ramp = v, "tightest bend of the other ramps"),
            R("weave_distance", 0, 1500, 1, l => l.weave, (l, v) => l.weave = v, "least distance between an entry and the next exit"),
        };

        /// <summary>Sets one thing. Null when done, otherwise what is wrong with it.</summary>
        public static string Set(Site site, string name, double[] v)
        {
            if (v == null || v.Length < 1 || v.Length > 2 || v.Any(x => double.IsNaN(x) || double.IsInfinity(x))) return $"{name}: give one number, or two for a range";
            Array.Sort(v = v.ToArray());
            switch (name)
            {
                case "compact": return Weight(name, v, x => site.size = x); case "flow": return Weight(name, v, x => site.flow = x); case "low": return Weight(name, v, x => site.height = x);
                case "tries": if (v[0] < 1 || v[0] > 2000) return "tries: 1 to 2000"; site.tries = (int)v[0]; return null;
                case "variant": site.seed = (int)Math.Max(-1e6, Math.Min(1e6, v[0])); return null;
            }
            var r = s_Rules.FirstOrDefault(x => x.name == name);
            if (r != null)
            {
                if (v.Length != 1) return $"{name}: give one number";
                if (v[0] < r.least || v[0] > r.most) return FormattableString.Invariant($"{name}: {r.least:0.##} to {r.most:0.##}, {r.about}");
                r.set(site.limits, v[0] * r.scale); return null;
            }
            var knobs = Solver.Recipes.SelectMany(x => x.knobs).Where(k => k.name == name).ToList();
            if (knobs.Count == 0) return $"there is no setting \"{name}\"";
            // Beyond the usual range is allowed, within reason: the checks still hold.
            double least = knobs.Min(k => k.least), most = knobs.Max(k => k.to), wide = most - least; if (knobs.All(k => k.whole)) wide = 0;
            if (v[0] < Math.Max(least >= 0 ? 0 : -1e9, least - wide) || v[v.Length - 1] > most + wide * 2) return FormattableString.Invariant($"{name}: {Math.Max(0, least - wide):0} to {most + wide * 2:0}, {knobs[0].about}");
            site.given[name] = v; return null;
        }

        private static string Weight(string name, double[] v, Action<double> set) { if (v[0] < 0 || v[0] > 10) return $"{name}: 0 to 10, 1 is usual"; set(v[0]); return null; }

        /// <summary>One line for each setting of a type, or for the general ones without a type: name, usual range, meaning.</summary>
        public static IEnumerable<string> List(Recipe type)
        {
            if (type != null) return type.knobs.Select(k => FormattableString.Invariant($"{k.name}: {k.least:0}-{k.to:0}, {k.about}"));
            var usual = new Limits();
            return s_Rules.Select(r => FormattableString.Invariant($"{r.name}: usually {r.get(usual) / r.scale:0.##}, {r.about}")).Concat(new[] { "compact, flow, low: 0-10, usually 1, what matters more: small, gentle bends, low bridges", "tries: usually 120, how long to look", "variant: another number gives another solution" });
        }
    }
}
