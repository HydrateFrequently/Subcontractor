using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;

namespace CityMcp
{
    /// <summary>
    /// survey_site: what a highway planner must know of a place, in one short answer. Raw height grids and look-ups one by one made the agents
    /// think long about geometry that the mod works out itself (logs of 2026-12-23 and 24).
    /// </summary>
    internal static class Survey
    {
        private static EntityManager EM => City.EM;
        private const float kAround = 800f, kMap = 7168f, kWide = 4000f, kGap = 1500f, kHighway = 1000f;
        /// <summary>The answer stays under this many characters: each later step of the agent reads it again.</summary>
        private const int kLong = 4000;
        private const int kCells = 80, kPieces = 6, kCorners = 12;

        // ---- places by name ----

        private static readonly Regex s_Named = new Regex(@"^\s*(?:point\s+)?([A-Z]{1,2})(?:\s+(-?\d{1,5}),\s*(-?\d{1,5}))?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The place of a map point by its name: "Point A", "A", or as it stands in the prompt, "Point A 120, -340". Null when there is none.</summary>
        internal static float2? MapPlace(string name)
        {
            var m = s_Named.Match(name ?? "");
            if (!m.Success) return null;
            if (m.Groups[2].Success) return new float2(int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
            string full = "Point " + m.Groups[1].Value.ToUpperInvariant();
            var mark = Chat.Marks().Where(x => x.name == full).OrderByDescending(x => x.sent).FirstOrDefault(); // the prompt that is worked on counts before the text box
            return mark == null ? (float2?)null : new float2(mark.x, mark.z);
        }

        /// <summary>A place as [x,z] or as the name of a map point. The error names the points that there are.</summary>
        internal static float2 Place(JToken t)
        {
            string s = Json.Str(t);
            if (s == null) return Fmt.Pos(t);
            var names = Chat.Marks().Select(m => m.name).Distinct().ToList();
            return MapPlace(s) ?? throw new ToolError($"There is no map point \"{Fmt.Cut(s, 40)}\". " + (names.Count == 0 ? "The player has marked none: give places as [x,z]." : "The player marked " + string.Join(", ", names) + "."));
        }

        // ---- the tool ----

        private sealed class Site
        {
            public float2 lo, hi;
            public List<(string name, float2 at)> points = new List<(string, float2)>();
            public SurveyMap.Grid grid;
            public List<SurveyMap.Piece> land;
            public List<SurveyMap.Gap> gaps;
            public int[] of;
        }

        public static async Task<object> Run(JObject a)
        {
            var s = await MainThreadSystem.City(() => Begin(a));
            // Pure arithmetic, so the game need not wait for it.
            await Task.Run(() => { s.land = SurveyMap.Land(s.grid, kPieces, kCorners, out s.of); s.gaps = SurveyMap.Gaps(s.grid, s.land, s.of, kGap); });
            foreach (string joins in s_Joins) await MainThreadSystem.City(() => Sizes(joins).Count); // the first look at them takes a while: not all in one frame
            return await MainThreadSystem.City(() => Tell(s));
        }

        private static Site Begin(JObject a)
        {
            var s = new Site();
            if (a["points"] is JArray given && given.Count > 0)
            {
                if (given.Count > 20) throw new ToolError("At most 20 points.");
                foreach (var p in given) s.points.Add((Json.Str(p), Place(p)));
            }
            var marks = Chat.Marks().Select(m => (m.name, at: new float2(m.x, m.z))).ToList();
            bool round = a["x"] != null || a["z"] != null || a["radius"] != null;
            if (round) { var c = Fmt.Pos(a); float r = Fmt.In(a, "radius", 100f, kWide); s.lo = c - r; s.hi = c + r; }
            else if (s.points.Count == 0 && (PlanGame.AreaSelection ?? Selection.Current) is Selection sel) { Shape.Bounds(sel.points, out s.lo, out s.hi); s.lo -= 200f; s.hi += 200f; }
            else
            {
                if (s.points.Count == 0) { s.points = marks.Select(m => (m.name, m.at)).ToList(); marks.Clear(); }
                if (s.points.Count == 0) throw new ToolError("Nothing is selected and no point is marked. Give points as [[x,z],...], or x, z and radius.");
                s.lo = s.hi = s.points[0].at;
                foreach (var p in s.points) { s.lo = math.min(s.lo, p.at); s.hi = math.max(s.hi, p.at); }
                s.lo -= kAround; s.hi += kAround;
            }
            s.lo = math.clamp(s.lo, -kMap, kMap); s.hi = math.clamp(s.hi, -kMap, kMap);
            if (math.cmin(s.hi - s.lo) < 50f) throw new ToolError("That is outside the map.");
            if (math.cmax(s.hi - s.lo) > 2f * kWide + 400f) throw new ToolError($"That is {math.cmax(s.hi - s.lo) / 1000f:0.0} km across. At most {2f * kWide / 1000f:0} km in one survey: choose a part.");
            foreach (var m in marks) if (math.all(m.at >= s.lo) && math.all(m.at <= s.hi) && !s.points.Any(p => math.distance(p.at, m.at) < 1f)) s.points.Add((m.name, m.at));

            var h = City.Sys<TerrainSystem>().GetHeightData();
            var w = City.Sys<WaterSystem>().GetSurfaceData(out var deps); deps.Complete();
            float step = math.max(20f, math.cmax(s.hi - s.lo) / kCells);
            var n = (int2)math.floor((s.hi - s.lo) / step) + 1;
            var g = s.grid = new SurveyMap.Grid { lo = s.lo, step = step, nx = n.x, ny = n.y, ground = new float[n.x * n.y], wet = new bool[n.x * n.y] };
            for (int i = 0; i < g.ground.Length; i++)
            {
                var p = g.At(i); var q = new float3(p.x, 0f, p.y);
                g.ground[i] = TerrainUtils.SampleHeight(ref h, q); g.wet[i] = WaterUtils.SampleDepth(ref w, q) > 0.3f;
            }
            return s;
        }

        private static JArray P(float2 p) => new JArray(Math.Round(p.x), Math.Round(p.y));

        private static readonly string[] s_Joins = { "highway_crosses", "highway_ends", "road_crosses" };
        private static JArray Sizes(string joins) => new JArray(Interchange.Designs(joins, null, null, 3000f, true, out _).Where(d => d.weave == null).OrderBy(d => d.size).Take(2).Select(d => $"{d.title ?? d.name} {d.size:0}"));

        private static JObject Tell(Site s)
        {
            var box = new Bounds2(s.lo, s.hi); float2 middle = (s.lo + s.hi) / 2f;
            foreach (var x in s.gaps) SurveyMap.Measure(x, q => City.WaterDepth(q) > 0.3f, s.grid.step * 1.5f);
            var highways = OpenEnds.Highways(box);
            var ends = OpenEnds.In(box).OrderBy(m => s.points.Count == 0 ? math.distance(m.At, middle) : s.points.Min(p => math.distance(p.at, m.At))).ToList();
            var main = highways.Where(e => { var k = KindOf(e); return !k.oneway || k.lanes > 1; }).ToList();
            var lines = SurveyMap.Join(Chains(main, 0.85f), 100f).Where(x => x.Length > 150f).OrderByDescending(x => x.Length).ToList();
            var points = new JArray(s.points.Select(p => Point(s, p.name, p.at, main)));
            var things = InTheWay(box, out int zoned);
            // The smallest ready-made ones that do not weave: how much room a junction takes.
            var sizes = new JObject();
            foreach (string joins in s_Joins) sizes[joins] = Sizes(joins);
            // Shorter lists and rougher outlines until it is short enough.
            JObject o = null;
            for (int k = 0; k < 4; k++)
            {
                o = new JObject { ["from"] = P(s.lo), ["to"] = P(s.hi) };
                if (points.Count > 0) o["points"] = points;
                if (ends.Count > 0) o["open_highway_ends"] = Some(ends.Select(End), 16 - 4 * k);
                if (lines.Count > 0) o["highways"] = Some(lines.Select(x => Line(x, 9 - 2 * k)), 10 - 2 * k);
                if (s.land.Count > 0) o["land"] = Some(s.land.Select((p, i) => Land(s, p, i, kCorners - 2 * k)), kPieces);
                if (s.gaps.Count > 0) o["water_gaps"] = Some(s.gaps.Select(Gap), 8 - 2 * k);
                o["interchanges_m"] = sizes;
                if (things.Count > 0) o["in_the_way"] = Some(things, 10 - 2 * k);
                if (zoned > 0) o["zoned_buildings"] = zoned;
                if (ends.Count == 0 && highways.Count == 0) o["note"] = "no highway here yet";
                if (o.ToString(Formatting.None).Length < kLong) break;
            }
            return o;
        }

        private static JArray Some(IEnumerable<JObject> all, int most)
        {
            var l = all.ToList(); var r = new JArray(l.Take(most));
            if (l.Count > most) r.Add($"and {l.Count - most} more");
            return r;
        }

        private static RoadKind KindOf(Entity e) => RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab);

        private static JObject Point(Site s, string name, float2 at, List<Entity> highways)
        {
            var o = new JObject();
            if (name != null) o["name"] = name;
            o["at"] = P(at); o["ground"] = Math.Round(City.Ground(at));
            float deep = City.WaterDepth(at); int cell = s.grid.Cell(at), piece = cell < 0 ? -1 : s.of[cell];
            if (deep > 0.3f) o["water_deep_m"] = Math.Round(deep); else if (piece >= 0) o["land"] = piece + 1;
            Entity best = Entity.Null; float near = kHighway, t = 0f;
            foreach (var e in highways) { float d = MathUtils.Distance(EM.GetComponentData<Curve>(e).m_Bezier.xz, at, out float x); if (d < near) { near = d; best = e; t = x; } }
            if (best != Entity.Null) o["nearest_highway"] = new JObject { ["id"] = Fmt.Id(best), ["t"] = Math.Round(t, 2), ["off_m"] = Math.Round(near), ["heading_deg"] = EndPairs.Heading(Layout.Tangent(EM.GetComponentData<Curve>(best).m_Bezier, t)) };
            return o;
        }

        private static JObject End(Mouth m)
        {
            var o = new JObject { ["at"] = P(m.At), ["y"] = Math.Round(m.Y), ["heading_deg"] = EndPairs.Heading(m.dir), ["lanes"] = m.lanes };
            var keys = new[] { m.keyLeave, m.keyEnter }.OfType<Entity>().Distinct().Select(Fmt.Id).ToArray();
            o["traffic"] = m.pair ? "pair, out and in" : m.keyEnter == null ? "out" : m.keyLeave == null ? "in" : "both ways";
            o["ids"] = new JArray(keys);
            return o;
        }

        private static JObject Line(SurveyMap.Strand x, int most)
        {
            var o = new JObject { ["line"] = new JArray(SurveyMap.Thin(x.at, 20f, math.max(most, 3)).Select(P)), ["prefab"] = x.prefab, ["id"] = x.id };
            if (x.oneway && !x.pair) o["one_way"] = true;
            return o;
        }

        private static JObject Land(Site s, SurveyMap.Piece p, int i, int corners)
        {
            var o = new JObject
            {
                ["n"] = i + 1, ["where"] = SurveyMap.Where(p.centre, s.lo, s.hi), ["hectares"] = Math.Round(p.area / 10000f), ["flat_percent"] = Math.Round(p.flat * 100f), ["lowest"] = Math.Round(p.lowest), ["highest"] = Math.Round(p.highest),
                ["outline"] = new JArray(Shape.Simplify(p.outline, s.grid.step * 0.6f, corners).Select(P))
            };
            if (p.on.Count > 0) o["goes_on"] = string.Join(", ", p.on);
            return o;
        }

        private static JObject Gap(SurveyMap.Gap x) => new JObject { ["between"] = new JArray(x.one + 1, x.other + 1), ["narrowest_m"] = Math.Round(x.width), ["from"] = P(x.a), ["to"] = P(x.b) };

        // ---- lines of what exists ----

        /// <summary>Segments joined into lines as long as they run on. straight: the least dot product of the directions at a node; highways run on past their ramps.</summary>
        private static List<SurveyMap.Strand> Chains(List<Entity> all, float straight)
        {
            var left = new HashSet<Entity>(all); var r = new List<SurveyMap.Strand>();
            foreach (var s in all)
            {
                if (!left.Remove(s)) continue;
                bool oneway = KindOf(s).oneway;
                var line = new LinkedList<(Entity e, bool back)>(); line.AddFirst((s, false));
                foreach (bool forward in new[] { true, false })
                    for (; ; )
                    {
                        var (e, back) = forward ? line.Last.Value : line.First.Value;
                        var d = EM.GetComponentData<Edge>(e); var node = forward != back ? d.m_End : d.m_Start;
                        float2 way = Out(e, node); // out of the line at this node
                        Entity best = Entity.Null; float most = straight;
                        foreach (var o in Courses.Ends(node))
                        {
                            if (!left.Contains(o) || KindOf(o).oneway != oneway) continue;
                            var od = EM.GetComponentData<Edge>(o);
                            if (oneway && (forward ? od.m_Start : od.m_End) != node) continue;
                            float dot = -math.dot(Out(o, node), way);
                            if (dot > most) { most = dot; best = o; }
                        }
                        if (best == Entity.Null) break;
                        left.Remove(best);
                        var bd = EM.GetComponentData<Edge>(best);
                        if (forward) line.AddLast((best, bd.m_End == node)); else line.AddFirst((best, bd.m_Start == node));
                    }
                var at = new List<float2>();
                foreach (var (e, back) in line)
                {
                    var c = EM.GetComponentData<Curve>(e).m_Bezier.xz; int n = math.max(1, (int)(MathUtils.Length(c) / 60f));
                    for (int i = at.Count == 0 ? 0 : 1; i <= n; i++) at.Add(MathUtils.Position(c, back ? 1f - i / (float)n : i / (float)n));
                }
                var mid = line.ElementAt(line.Count / 2).e;
                r.Add(new SurveyMap.Strand { at = at, oneway = oneway, prefab = City.PrefabOf(mid), id = Fmt.Id(mid) });
            }
            return r;
        }

        /// <summary>The direction out of a segment at one of its nodes.</summary>
        private static float2 Out(Entity e, Entity node)
        {
            var c = EM.GetComponentData<Curve>(e).m_Bezier; bool end = EM.GetComponentData<Edge>(e).m_End == node;
            return Layout.Tangent(c, end ? 1f : 0f) * (end ? 1f : -1f);
        }

        /// <summary>Placed buildings in groups, and overhead high-voltage lines: what a highway has to go round. zoned: buildings that it may be built over.</summary>
        private static List<JObject> InTheWay(Bounds2 box, out int zoned)
        {
            zoned = 0;
            var at = new List<float2>(); var name = new List<string>(); var big = new List<float>();
            using (var all = City.Objects(box))
                foreach (var e in all)
                {
                    if (!EM.HasComponent<Game.Buildings.Building>(e) || !Courses.Alive(e) || EM.HasComponent<Owner>(e)) continue;
                    var prefab = EM.GetComponentData<PrefabRef>(e).m_Prefab;
                    if (!EM.HasComponent<BuildingData>(prefab)) continue;
                    if (EM.HasComponent<SpawnableBuildingData>(prefab) && !EM.HasComponent<SignatureBuildingData>(prefab)) { zoned++; continue; }
                    if (at.Count >= 1500) continue;
                    at.Add(EM.GetComponentData<Game.Objects.Transform>(e).m_Position.xz); name.Add(City.PrefabName(prefab)); big.Add(math.csum(EM.GetComponentData<BuildingData>(prefab).m_LotSize) * 8f);
                }
            var r = new List<(float size, JObject o)>();
            foreach (var g in SurveyMap.Groups(at, 150f))
            {
                float2 lo = at[g[0]], hi = lo; foreach (int i in g) { lo = math.min(lo, at[i]); hi = math.max(hi, at[i]); }
                var names = g.OrderByDescending(i => big[i]).Select(i => name[i]).Distinct().ToList();
                var o = new JObject { ["what"] = string.Join(", ", names.Take(2)) + (g.Count > 2 ? $" ({g.Count} buildings)" : ""), ["at"] = P((lo + hi) / 2f) };
                float across = math.cmax(hi - lo) + g.Max(i => big[i]) / 2f; o["across_m"] = Math.Round(across);
                r.Add((across, o));
            }
            var power = new List<Entity>();
            using (var near = City.Nets(box))
                foreach (var e in near)
                {
                    if (!Courses.Alive(e) || !EM.HasComponent<Edge>(e) || !EM.HasComponent<Curve>(e) || EM.HasComponent<Owner>(e)) continue;
                    var prefab = EM.GetComponentData<PrefabRef>(e).m_Prefab;
                    if (EM.HasComponent<ElectricityConnectionData>(prefab) && !EM.HasComponent<RoadData>(prefab) && EM.GetComponentData<ElectricityConnectionData>(prefab).m_Voltage == Game.Prefabs.ElectricityConnection.Voltage.High && !City.Underground(prefab)) power.Add(e);
                }
            foreach (var x in Chains(power, -0.5f))
                if (x.Length > 60f) r.Add((x.Length, new JObject { ["what"] = x.prefab, ["line"] = new JArray(SurveyMap.Thin(x.at, 40f, 4).Select(P)) }));
            return r.OrderByDescending(x => x.size).Select(x => x.o).ToList();
        }
    }
}
