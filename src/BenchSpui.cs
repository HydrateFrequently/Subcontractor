using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// What only the game can answer before the solver makes a single point interchange (SPUI): whether it takes two road arms and four ramps in one
    /// node, what its lights and pillars do there, how low a road may cross a highway, and how the ready-made ones are drawn. These are questions,
    /// so they stand in the report as answers, not as passed or failed. All of it is undone.
    /// </summary>
    internal sealed partial class BenchTasks
    {
        private const double kSpuiBridge = 11;
        private string SpuiFile => Path.Combine(m_Dir, "spui.tsv");

        private async Task Spui(float2 c)
        {
            File.WriteAllText(SpuiFile, "test\tresult\terrors\tlights_by_itself\tphases_by_itself\tphases_with_lights\tways_missing\tpillars\tpillars_on_roads\n");
            await Look(c, 260f);
            foreach (string road in new[] { "Small Road", kRoad })
                foreach (bool bridge in new[] { false, true })
                    foreach (double bend in new[] { 25.0, 40, 50 })
                        await SpuiCase(FormattableString.Invariant($"Shared junction, {road}, {(bridge ? "bridge" : "ground")}, bends of {bend:0} m"), c, () => SharedJunction(c, road, bridge ? kSpuiBridge : 0, bend), bend);
            // The road needs no node over the highway when one piece of 80 m spans it.
            foreach (string road in new[] { "Small Road", kRoad })
                foreach (double up in new[] { 8.6, 9, 10, 11 })
                    await SpuiCase(FormattableString.Invariant($"{road} {up:0.0} m above a highway"), c, () => Crossing(c, road, up), null);
        }

        private static float3 P(float2 c, double x, double up, double z) => new float3(c.x + (float)x, City.Ground(c) + (float)up, c.y + (float)z);

        private static Course Straight(Entity prefab, float3 a, float3 d, string name) => new Course { prefab = prefab, curve = new Bezier4x3(a, math.lerp(a, d, 1f / 3f), math.lerp(a, d, 2f / 3f), d), name = name };

        /// <summary>Two carriageways of three lanes on the ground, their middles 24 m apart.</summary>
        private static List<Course> Carriageways(float2 c)
        {
            var wide = City.Find(kWide, "road").entity; double right = City.Sys<Game.City.CityConfigurationSystem>().leftHandTraffic ? -12 : 12; var r = new List<Course>();
            for (int i = -2; i < 2; i++) { r.Add(Straight(wide, P(c, right, 0, i * 75), P(c, right, 0, (i + 1) * 75), "A+")); r.Add(Straight(wide, P(c, -right, 0, -i * 75), P(c, -right, 0, -(i + 1) * 75), "A-")); }
            return r;
        }

        private static List<Course> Crossing(float2 c, string road, double up)
        {
            var e = City.Find(road, "road").entity; var r = Carriageways(c);
            r.Add(Straight(e, P(c, -100, up, 0), P(c, -40, up, 0), "road")); r.Add(Straight(e, P(c, -40, up, 0), P(c, 40, up, 0), "road")); r.Add(Straight(e, P(c, 40, up, 0), P(c, 100, up, 0), "road"));
            return r;
        }

        /// <summary>
        /// The road from west to east, and four ramps that end their bend alongside it, 10 m from its middle, at the same node. That is the way the
        /// SPUI is drawn that R likes (2026-12-25); only the method is taken from it.
        /// </summary>
        private static List<Course> SharedJunction(float2 c, string road, double up, double bend)
        {
            var e = City.Find(road, "road").entity; var ramp = City.Find(kRamp, "road").entity; float3 node = P(c, 0, up, 0);
            var r = up > 0 ? Carriageways(c) : new List<Course>(); const double beside = 10, more = 40; double k = bend * 0.5523;
            int side = City.Sys<Game.City.CityConfigurationSystem>().leftHandTraffic ? -1 : 1;
            r.Add(Straight(e, P(c, -60, up, 0), node, "road")); r.Add(Straight(e, node, P(c, 60, up, 0), "road"));
            foreach (int z in new[] { -1, 1 })
            {
                // Coming in from the south on the right and turning left into the middle; out of it to the south on the left. The same from the north, turned round.
                double x = -z * side; Func<double, double, float3> at = (px, pz) => P(c, px * x, up, z * (beside + pz));
                r.Add(Straight(ramp, at(bend, bend + more), at(bend, bend), z < 0 ? "in south" : "in north"));
                r.Add(new Course { prefab = ramp, curve = new Bezier4x3(at(bend, bend), at(bend, bend - k), at(k, 0), at(0, 0)), nodeB = node, name = z < 0 ? "in south" : "in north" });
                r.Add(new Course { prefab = ramp, curve = new Bezier4x3(at(0, 0), at(-k, 0), at(-bend, bend - k), at(-bend, bend)), nodeA = node, name = z < 0 ? "out south" : "out north" });
                r.Add(Straight(ramp, at(-bend, bend), at(-bend, bend + more), z < 0 ? "out south" : "out north"));
            }
            return r;
        }

        /// <summary>bend: the radius of a shared junction, or null when only the crossing counts.</summary>
        private async Task SpuiCase(string name, float2 c, Func<List<Course>> make, double? bend)
        {
            await Held(); Bench.Status(name); Work.Token = m_Stop; string id = "SPUI: " + name;
            string result = "", errors = "", itself = "", phases = "", lit = "", missing = "", pillars = "", standing = ""; bool built = false; int more = 0;
            try
            {
                var courses = await Main(make); var box = Around(c, 260f, 260f); var old = new HashSet<string>((await Roads(box, null)).Select(s => s.id));
                Func<bool, Task<BuildResult>> build = async dry => (BuildResult)await Undo.Track("solve_interchange", async () => await Tools.Build(new BuildOp { kind = OpKind.Courses, courses = courses, dryRun = dry, show = 5f }));
                var said = await build(true);
                if (!said.ok)
                {
                    result = "refused"; errors = string.Join("; ", SolveInterchange.Few(said.errors, 6)); await Task.Delay(1500, m_Stop); await Held();
                    await SpuiShot(name, c);
                }
                else
                {
                    said = await build(false); built = said.ok; await Settle(); result = built ? "built" : "refused when built"; errors = string.Join("; ", SolveInterchange.Few(said.errors, 6));
                }
                if (built)
                {
                    var now = await Roads(box, null); var mine = now.Where(s => !old.Contains(s.id)).ToList();
                    var over = await Main(() => mine.Where(s => City.PrefabOf(s.e) != kWide).ToList());
                    standing = string.Join("; ", await Main(() => PillarsOnRoads(over, now))); pillars = await Main(() => Posts(over, c));
                    if (bend != null)
                    {
                        var node = await Main(() => Courses.NodeAt(P(c, 0, courses.Max(x => x.curve.a.y) - City.Ground(c), 0), 12f)); int arms = await Main(() => node == Entity.Null ? 0 : Courses.Ends(node).Count);
                        if (arms != 6) errors = FormattableString.Invariant($"{arms} roads end in the middle node, 6 expected");
                        int? n = await Main(() => Phases(node)); itself = n == null ? "no" : "yes"; phases = n?.ToString(CultureInfo.InvariantCulture) ?? "";
                        if (n == null && node != Entity.Null)
                        {
                            string lights = await Main(Lamp);
                            var set = lights == null ? null : await Call("set_road_service", new JObject { ["service"] = lights, ["ids"] = new JArray(await Main(() => Fmt.Id(node))) });
                            if (set != null && set.Ok) { more++; await Settle(); lit = (await Main(() => Phases(node)))?.ToString(CultureInfo.InvariantCulture) ?? "none"; } else lit = "not set: " + (set?.Told ?? "no such service");
                        }
                        missing = await Drive(over, c, bend.Value + 50);
                    }
                    await SpuiShot(name, c);
                }
            }
            catch (Exception e) when (!m_Stop.IsCancellationRequested && Bench.TestCity && !(e is ToolError t && t.halt)) { result += (result == "" ? "" : ", ") + "it broke off: " + e.Message; }
            for (int i = 0; i < more + (built ? 1 : 0); i++) { var undone = await Call("undo_last", new JObject()); if (!undone.Ok) errors += " Undo: " + undone.Told; await Settle(); }
            Func<string, string> clean = s => Fmt.Cut((s ?? "").Replace('\t', ' ').Replace('\n', ' '), 900);
            try { File.AppendAllText(SpuiFile, string.Join("\t", new[] { name, result, errors, itself, phases, lit, missing, pillars, standing }.Select(clean)) + "\n"); } catch (IOException e) { Quiet.Warn("interchange batch: " + e.Message); }
            m_Report.setup[id] = Fmt.Cut(result + (errors == "" ? "" : ": " + errors) + (itself == "" ? "" : itself == "yes" ? ", lights by itself with " + phases + " phases" : ", no lights by itself, " + lit + " phases once set") + (missing == "" ? "" : ", " + missing) + (standing == "" ? "" : ", " + standing), 400);
        }

        private async Task SpuiShot(string name, float2 c)
        {
            await Held(); string file = "spui-" + FileName(name) + ".jpg"; var at = await Main(() => P(c, 0, 0, 0));
            if (await Shot(file, at, 170f, 1200)) m_Report.look.Add("SPUI, " + name + ": does it look right? (" + file + ")");
        }

        /// <summary>The number of light phases at a node, or null without lights.</summary>
        private static int? Phases(Entity node) => node != Entity.Null && City.EM.HasComponent<TrafficLights>(node) ? City.EM.GetComponentData<TrafficLights>(node).m_SignalGroupCount : (int?)null;

        /// <summary>The road service that sets traffic lights and as little else as possible, or null.</summary>
        private static string Lamp() => City.Prefabs().Where(p => p.service).Select(p => (p.name, set: City.EM.GetComponentData<PlaceableNetData>(p.entity).m_SetUpgradeFlags.m_General)).Where(p => (p.set & CompositionFlags.General.TrafficLights) != 0)
            .OrderBy(p => math.countbits((uint)p.set)).Select(p => p.name).FirstOrDefault();

        /// <summary>Whether cars can drive all six ways that a SPUI needs in its middle.</summary>
        private async Task<string> Drive(List<Seg> roads, float2 c, double far)
        {
            var ends = await Main(() => Traffic.Ends(new HashSet<Entity>(roads.Select(s => s.e).Where(Courses.Alive)))); var r = await Traffic.Check(ends);
            float2 west = c + new float2(-60f, 0f), east = c + new float2(60f, 0f), south = c - new float2(0f, (float)far), north = c + new float2(0f, (float)far);
            if (await Main(() => City.Sys<Game.City.CityConfigurationSystem>().leftHandTraffic)) { var w = west; west = east; east = w; }
            Func<float2, bool, int> find = (at, enters) => { int best = -1; float least = 80f; for (int i = 0; i < ends.Count; i++) { float d = math.distance(ends[i].at, at); if ((enters ? ends[i].enters : ends[i].leaves) && d < least) { least = d; best = i; } } return best; };
            var need = new[] { ("west to east", west, east), ("east to west", east, west), ("south to west", south, west), ("north to east", north, east), ("east to south", east, south), ("west to north", west, north) }; var no = new List<string>();
            foreach (var (what, from, to) in need) { int a = find(from, true), b = find(to, false); if (a < 0 || b < 0) no.Add(what + " (no such end)"); else if (r.gaps.Any(g => g.from == a && g.to == b)) no.Add(what); }
            return (no.Count == 0 ? "all 6 ways can be driven" : "no way " + string.Join(", ", no)) + (r.lanes ? "" : " (by the direction of the roads only)");
        }

        /// <summary>The pillars under these roads, seen from the middle.</summary>
        private static string Posts(List<Seg> roads, float2 c)
        {
            var em = City.EM; var seen = new HashSet<Entity>(); var r = new List<string>();
            foreach (var owner in roads.SelectMany(s => new[] { s.e, s.from, s.to }).Distinct())
            {
                if (!em.Exists(owner) || !em.HasBuffer<Game.Objects.SubObject>(owner)) continue;
                foreach (var so in em.GetBuffer<Game.Objects.SubObject>(owner, true))
                {
                    var o = so.m_SubObject; if (!seen.Add(o) || !em.HasComponent<PrefabRef>(o) || !em.HasComponent<Game.Objects.Transform>(o)) continue;
                    var prefab = em.GetComponentData<PrefabRef>(o).m_Prefab; if (!em.HasComponent<PillarData>(prefab)) continue;
                    var at = em.GetComponentData<Game.Objects.Transform>(o).m_Position; if (math.distance(at.xz, c) < 35f) r.Add(FormattableString.Invariant($"{City.PrefabName(prefab)} at {at.x - c.x:0.0},{at.z - c.y:0.0}"));
                }
            }
            return r.Count == 0 ? "none within 35 m" : string.Join("; ", r);
        }
    }
}
