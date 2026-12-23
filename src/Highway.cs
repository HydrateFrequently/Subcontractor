using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.City;
using Game.Net;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;

namespace CityMcp
{
    /// <summary>
    /// build_highway: both carriageways of a highway through a few points in one call. The mod works out the curve and one steady grade,
    /// with bridges over water and roads. Only offered with diagnostics on until its exact heights have been seen working in the game.
    /// </summary>
    internal static class Highway
    {
        private static EntityManager EM => City.EM;
        private const float kPiece = 80f, kBlend = 160f, kOverWater = 6f, kSpare = 1f;

        /// <summary>An open end that the highway goes on from. forward: its traffic goes along the new highway at the start, or comes from it at the end.</summary>
        private sealed class Open { public Entity node, edge; public float3 at; public float2 away; public bool leaves; public RoadKind kind; }

        private static Open Read(string id)
        {
            var n = City.Live(id);
            if (!EM.HasComponent<Node>(n)) throw new ToolError($"{id} is not a road node.");
            var roads = Courses.Ends(n);
            if (roads.Count != 1) throw new ToolError($"{id} has {roads.Count} roads, so it is not an open end.");
            var e = roads[0];
            bool end = EM.GetComponentData<Edge>(e).m_End == n;
            var c = EM.GetComponentData<Curve>(e).m_Bezier;
            return new Open { node = n, edge = e, at = EM.GetComponentData<Node>(n).m_Position, away = Layout.Tangent(c, end ? 1f : 0f) * (end ? 1f : -1f), leaves = end, kind = RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab) };
        }

        private static List<Open> Ends(JObject a, string key)
        {
            var l = (a[key] as JArray)?.Select(x => Read((string)x)).ToList() ?? new List<Open>();
            if (l.Count > 2) throw new ToolError($"\"{key}\" takes at most two open ends: one for each carriageway.");
            if (l.Count == 2 && l.All(o => o.kind.oneway) && l[0].leaves == l[1].leaves) throw new ToolError($"The two nodes in \"{key}\" have traffic in the same direction, so they are not the two carriageways of one highway.");
            if (l.Count == 2 && math.dot(l[0].away, l[1].away) < 0.8f) throw new ToolError($"The two nodes in \"{key}\" do not point the same way.");
            return l;
        }

        private sealed class Plan { public List<Course> courses = new List<Course>(); public float length, steepest, highest, deepest, radius; public List<Entity> nodes; }

        private static Plan Make(JObject a)
        {
            var start = Ends(a, "from_ends"); var end = Ends(a, "to_ends");
            string name = Fmt.S(a, "prefab") ?? start.Concat(end).FirstOrDefault()?.kind.name ?? throw new ToolError("Give \"prefab\": the highway type, or open ends to go on from.");
            var kind = RoadKind.Of(City.Find(name, "road").entity);
            if (!kind.highway) throw new ToolError($"\"{name}\" is not a highway. Use build_road for other roads.");
            if (start.Concat(end).Any(o => o.kind.oneway != kind.oneway)) throw new ToolError($"\"{name}\" is {(kind.oneway ? "one-way" : "two-way")} and the open ends are not.");
            float gap = kind.oneway ? Fmt.In(a, "gap", kind.width, 100f, kind.width + 8f) : 0f;
            float slope = math.min(kind.slope, Fmt.In(a, "max_slope_percent", 1f, 15f, 4f) / 100f);

            float2 Middle(List<Open> o) => o.Count == 0 ? default : o.Aggregate(default(float2), (s, x) => s + x.at.xz) / o.Count;
            bool left = City.Sys<CityConfigurationSystem>().leftHandTraffic;
            float hand = left ? -1f : 1f;
            // With one of the two carriageways given, the middle is half a gap to its side.
            float2 Centre(List<Open> o, bool first) => o.Count != 1 || !kind.oneway ? Middle(o)
                : o[0].at.xz - Layout.Right(o[0].away) * hand * (o[0].leaves ? 1f : -1f) * gap / 2f;
            var points = (a["points"] as JArray)?.Select(Fmt.Pos).ToList() ?? new List<float2>();
            float2? dirA = null, dirB = null;
            if (start.Count > 0) { points.Insert(0, Centre(start, true)); dirA = math.normalize(start.Aggregate(default(float2), (s, x) => s + x.away)); }
            if (end.Count > 0) { points.Add(Centre(end, false)); dirB = -math.normalize(end.Aggregate(default(float2), (s, x) => s + x.away)); }
            for (int i = points.Count - 1; i > 0; i--) if (math.distance(points[i], points[i - 1]) < 20f) { if (i == points.Count - 1 && end.Count > 0) points.RemoveAt(i - 1); else points.RemoveAt(i); }
            if (points.Count < 2) throw new ToolError("Give at least two \"points\" that are 20 m or more apart, or open ends at both sides.");
            if (points.Count > 30) throw new ToolError("At most 30 points. A few are enough: the mod makes the curve.");

            var route = new Layout.Route(points, dirA, dirB);
            if (route.Length > 12000f) throw new ToolError($"This is {route.Length / 1000f:0.0} km. At most 12 km in one call.");
            float floor = Fmt.In(a, "min_radius", 50f, 2000f, 350f);
            if (route.radius < floor) throw new ToolError($"The bend near {route.bend.x:0},{route.bend.y:0} has a radius of {route.radius:0} m. Under {floor:0} m is too tight to be realistic, and about 600 m looks right for a highway: move the points further apart, or leave some out.");
            int n = math.max(1, (int)math.ceil(route.Length / kPiece));
            var along = Enumerable.Range(0, n + 1).Select(i => route.Length * i / n).ToArray();
            var ground = new float[n + 1]; var low = new float[n + 1]; var high = new float[n + 1];
            for (int i = 0; i <= n; i++)
            {
                float sum = 0f; int k = 0;
                for (float s = math.max(0f, along[i] - 40f); s <= math.min(route.Length, along[i] + 40f) + 0.01f; s += 10f) { sum += City.Ground(route.At(s, out _)); k++; }
                ground[i] = sum / k; low[i] = float.MinValue; high[i] = float.MaxValue;
            }

            // Water and the roads that it crosses. A need between two nodes counts for both, because the road is straight between them.
            float reach = gap / 2f + kind.width / 2f;
            float2 lo = points[0], hi = lo;
            for (float s = 0f; s <= route.Length; s += 20f) { var p = route.At(s, out _); lo = math.min(lo, p); hi = math.max(hi, p); }
            var without = new HashSet<Entity>(start.Concat(end).Select(o => o.edge));
            var roads = Site.Roads(new Bounds2(lo - reach - 30f, hi + reach + 30f), without);
            for (float s = 0f; s <= route.Length; s += 5f)
            {
                var p = route.At(s, out float2 d);
                int i = math.min(n - 1, (int)(s / route.Length * n));
                float need = float.MinValue, most = float.MaxValue;
                foreach (float off in new[] { -reach, 0f, reach }) { var w = Site.Water(p + Layout.Right(d) * off); if (w != null) need = math.max(need, w.Value + kOverWater - kind.below); }
                foreach (var r in roads)
                {
                    if (MathUtils.Distance(r.curve.xz, p, out float t) > reach + r.width / 2f) continue;
                    float theirs = MathUtils.Position(r.curve, t).y, under = theirs + r.body.min - kind.above - kSpare;
                    if (under >= ground[i] - 1f && under >= ground[i + 1] - 1f) most = math.min(most, under); // a high bridge: go below it
                    else need = math.max(need, theirs + r.body.max - kind.below + kSpare);
                }
                for (int k = i; k <= i + 1; k++) { low[k] = math.max(low[k], need); high[k] = math.min(high[k], most); }
            }
            float? ya = start.Count > 0 ? start.Average(o => o.at.y) : (float?)null, yb = end.Count > 0 ? end.Average(o => o.at.y) : (float?)null;
            var y = Layout.Grade(along, ground, low, high, slope, ya, yb, out int bad);
            if (bad >= 0)
            {
                var p = route.At(along[bad], out _);
                float miss = y[bad] < low[bad] ? low[bad] - y[bad] : math.abs(y[bad] - (y[bad] > high[bad] ? high[bad] : ya ?? y[bad]));
                throw new ToolError($"Too steep: at {p.x:0},{p.y:0} the highway is {miss:0.0} m from the height it needs to clear what is there, at {slope * 100f:0.0}% at most. It needs about {math.ceil(miss / slope / 10f) * 10f:0} m more length before that place, another line, or a larger max_slope_percent.");
            }

            var plan = new Plan { length = route.Length, radius = route.radius, nodes = start.Concat(end).Select(o => o.node).ToList() };
            for (int i = 0; i < n; i++) plan.steepest = math.max(plan.steepest, math.abs(y[i + 1] - y[i]) / (along[i + 1] - along[i]));
            for (int i = 0; i <= n; i++) { plan.highest = math.max(plan.highest, y[i] - ground[i]); plan.deepest = math.max(plan.deepest, ground[i] - y[i]); }

            foreach (bool forward in kind.oneway ? new[] { true, false } : new[] { true })
            {
                var s = kind.oneway ? start.FirstOrDefault(o => o.leaves == forward) : start.FirstOrDefault();
                var e = kind.oneway ? end.FirstOrDefault(o => o.leaves != forward) : end.FirstOrDefault();
                float usual = kind.oneway ? (forward ? 1f : -1f) * hand * gap / 2f : 0f;
                float Off(Open o, float at) { var c = route.At(at, out float2 d); return o == null ? usual : math.dot(o.at.xz - c, Layout.Right(d)); }
                float offA = Off(s, 0f), offB = Off(e, route.Length);
                float blend = math.min(kBlend, route.Length / 2f);
                float Ease(float x) { x = math.saturate(x); return x * x * (3f - 2f * x); }
                var at = new float3[n + 1]; var dir = new float2[n + 1];
                for (int i = 0; i <= n; i++)
                {
                    float wa = 1f - Ease(along[i] / blend), wb = 1f - Ease((route.Length - along[i]) / blend);
                    float off = usual + (offA - usual) * wa + (offB - usual) * wb;
                    var c = route.At(along[i], out dir[i]);
                    var q = c + Layout.Right(dir[i]) * off;
                    at[i] = new float3(q.x, y[i] + (s != null ? (s.at.y - ya.Value) * wa : 0f) + (e != null ? (e.at.y - yb.Value) * wb : 0f), q.y);
                }
                if (s != null) { at[0] = s.at; dir[0] = s.away; }
                if (e != null) { at[n] = e.at; dir[n] = -e.away; }
                for (int i = 0; i < n; i++)
                {
                    var c = new Course { prefab = kind.entity };
                    Entity a0 = i == 0 && s != null ? s.node : Entity.Null, b0 = i == n - 1 && e != null ? e.node : Entity.Null;
                    if (forward) { c.curve = Layout.Join(at[i], dir[i], at[i + 1], dir[i + 1]); c.from = a0; c.to = b0; }
                    else { c.curve = Layout.Join(at[i + 1], -dir[i + 1], at[i], -dir[i]); c.from = b0; c.to = a0; }
                    plan.courses.Add(c);
                }
            }
            return plan;
        }

        public static async Task<object> Build(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run");
            var plan = await MainThreadSystem.City(() => Make(a));
            if (!dry) await Saves.BeforeWrite();
            var r = await Tools.Build(new BuildOp
            {
                kind = OpKind.Courses, courses = plan.courses, dryRun = dry,
                prepare = op => { if (plan.nodes.Any(e => !Courses.Alive(e))) throw new ToolError("An open end changed meanwhile. Look again."); }
            });
            return new
            {
                r.ok, dry_run = dry ? true : (bool?)null, r.cost, length_m = Math.Round(plan.length), steepest_percent = Math.Round(plan.steepest * 100f, 1), tightest_radius_m = Math.Round(math.min(plan.radius, 9999f)),
                tight_bend = plan.radius < 350f ? "tighter than 350 m, as asked" : null,
                highest_above_ground_m = Math.Round(plan.highest), deepest_below_ground_m = Math.Round(plan.deepest), r.ends, r.errors, r.warnings
            };
        }
    }
}
