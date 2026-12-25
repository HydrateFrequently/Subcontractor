using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Transform = Game.Objects.Transform;
using WaterSourceData = Game.Simulation.WaterSourceData;

namespace CityMcp
{
    /// <summary>
    /// Terrain and water sources. The game has no preview or validation for these, so the limits here are the mod's own, and stricter than the game's.
    /// </summary>
    internal static class Land
    {
        private static EntityManager EM => City.EM;
        private const float kStep = 2f; // metres of height per step

        internal static void Inside(float2 c, float r) { var l = Selection.Limit; if (l != null) Inside(l, c, r); }

        private static void Inside(List<float2> limit, float2 c, float r)
        {
            var ring = Shape.Circle(c, math.max(0.5f, r), 48);
            for (int i = 0; i < ring.Count; i++)
                if (Shape.Leaves(limit, ring[i], ring[(i + 1) % ring.Count], 1f) is float2 p) throw new ToolError($"OutsideSelectedArea at {p.x:0},{p.y:0}: the player wants changes only inside the selected area");
        }

        /// <summary>Outlines of the map tiles that the city does not own.</summary>
        private static List<List<float2>> Foreign()
        {
            var r = new List<List<float2>>();
            using (var q = EM.CreateEntityQuery(ComponentType.ReadOnly<MapTile>(), ComponentType.ReadOnly<Native>(), ComponentType.ReadOnly<Game.Areas.Node>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all) { var ring = Areas.Ring(e); if (ring.Count > 2) r.Add(ring); }
            return r;
        }

        /// <summary>Only maths, so it can run beside the game.</summary>
        private static void Owned(List<List<float2>> foreign, float2 c, float r)
        {
            if (Shape.Foreign(foreign, c, r) is string no) throw new ToolError(no);
        }

        /// <summary>Roads and buildings that stand where this is true.</summary>
        private static (int roads, int buildings) Built(Bounds2 box, Func<float2, float, bool> hit)
        {
            int roads = 0, buildings = 0;
            var nets = City.Nets(box);
            foreach (var e in nets)
            {
                if (!EM.HasComponent<Edge>(e) || !Labels.Alive(e) || EM.HasComponent<Owner>(e)) continue;
                var b = EM.GetComponentData<Curve>(e).m_Bezier;
                int n = math.clamp((int)(EM.GetComponentData<Curve>(e).m_Length / 8f), 2, 64);
                for (int i = 0; i <= n; i++) if (hit(MathUtils.Position(b, i / (float)n).xz, 6f)) { roads++; break; }
            }
            nets.Dispose();
            var objects = City.Objects(box);
            foreach (var e in objects)
            {
                if (!EM.HasComponent<Building>(e) || !Labels.Alive(e)) continue;
                var prefab = EM.GetComponentData<PrefabRef>(e).m_Prefab;
                float size = EM.HasComponent<BuildingData>(prefab) ? math.cmax(EM.GetComponentData<BuildingData>(prefab).m_LotSize) * 4f : 8f;
                if (hit(EM.GetComponentData<Transform>(e).m_Position.xz, size)) buildings++;
            }
            objects.Dispose();
            return (roads, buildings);
        }

        private static string Count((int roads, int buildings) n) => $"{n.roads} road segments and {n.buildings} buildings";

        // ---- terrain ----

        private static UnityEngine.Texture2D Round()
        {
            BrushPrefab best = null;
            using (var q = EM.CreateEntityQuery(ComponentType.ReadOnly<BrushData>(), ComponentType.ReadOnly<PrefabData>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all) if (City.Sys<PrefabSystem>().TryGetPrefab<BrushPrefab>(e, out var p) && p.m_Texture != null && (best == null || p.m_Priority < best.m_Priority)) best = p;
            return best?.m_Texture ?? throw new ToolError("The game's terrain brush was not found.");
        }

        /// <summary>One push of the brush. metres: how far the middle may move. Same call as the game's own terrain tool.</summary>
        private static void Push(TerraformingType type, float2 at, float r, float metres, float3 start, float3 target)
        {
            float speed = type == TerraformingType.Soften ? 1000f : type == TerraformingType.Shift ? 2000f : 4000f;
            float time = math.clamp(UnityEngine.Time.unscaledDeltaTime, 0.05f, 1f); // the game multiplies with this
            var brush = new Brush { m_Position = new float3(at.x, City.Ground(at), at.y), m_Start = start, m_Target = target, m_Size = r * 2f, m_Strength = metres / (time * speed), m_Opacity = 1f };
            City.Sys<TerrainSystem>().ApplyBrush(type, ToolUtils.GetBounds(brush), brush, Round());
        }

        /// <summary>Waits until the game has read the new heights back from the graphics card.</summary>
        private static async Task<float> Settled(float2 at, float before)
        {
            float now = before;
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(50);
                float h = await MainThreadSystem.City(() => City.Ground(at));
                if (math.abs(h - before) > 0.01f && math.abs(h - now) < 0.005f) return h; // changed, and stable
                now = h;
            }
            return now;
        }

        /// <summary>Only for the test city: makes a large piece of empty land level. Gives how much it still goes up and down, by range.</summary>
        internal static async Task<float> Flatten(float2 c, float r, Func<float> range, System.Threading.CancellationToken stop)
        {
            float height = 0f, left = 0f;
            await Bench.Main<object>(() => { float s = 0f; int n = 0; for (int i = -4; i <= 4; i++) for (int k = -4; k <= 4; k++) { s += City.Ground(c + new float2(i, k) * r / 8f); n++; } height = s / n; return null; }, stop);
            for (int i = 0; i < 60; i++)
            {
                await Bench.Main<object>(() => { Push(TerraformingType.Level, c, r, 100f, new float3(c.x, height, c.y), new float3(c.x, height, c.y)); return null; }, stop);
                await Task.Delay(100, stop);
                if (i % 5 == 4) { await Task.Delay(400, stop); left = await Bench.Main(range, stop); if (left < 3f) break; }
            }
            return left;
        }

        public static async Task<object> Terraform(JObject a)
        {
            string mode = Fmt.Req(a, "mode");
            if (Array.IndexOf(new[] { "raise", "lower", "level", "smooth", "slope" }, mode) < 0) throw new ToolError("\"mode\" must be raise, lower, level, smooth or slope.");
            bool dry = Fmt.B(a, "dry_run"), slope = mode == "slope";
            float2 c = Fmt.Pos(a), end = slope ? Fmt.Pos(a, "x2", "z2") : c;
            float r = Fmt.In(a, "radius", 8f, 250f);
            float amount = mode == "raise" || mode == "lower" ? Fmt.In(a, "amount", 0.2f, 100f) : 0f;
            int rounds = mode == "smooth" ? Fmt.I(a, "rounds", 5, 1, 30) : 0;
            float length = math.distance(c, end);
            if (slope && (length < 16f || length > 1500f || length > r * 30f)) throw new ToolError("A slope must be 16 to 1500 m long, and at most 30 times its radius.");
            var undo = Undo.Current;
            int n = slope ? math.max(1, (int)math.ceil(length / (r * 0.5f))) : 0;
            var spots = slope ? Enumerable.Range(0, n + 1).Select(i => math.lerp(c, end, i / (float)n)).ToList() : new List<float2> { c };

            var (first, from, to, built, foreign, limit, heights) = await MainThreadSystem.City(() =>
            {
                var b = Built(new Bounds2(math.min(c, end) - r - 40f, math.max(c, end) + r + 40f), (p, size) => Shape.ToLine(c, end, p) < r + size);
                if (b.roads + b.buildings > 0 && !Fmt.B(a, "near_buildings")) throw new ToolError($"There are {Count(b)} in this circle. Their ground would move too. Set near_buildings only when the player wants that.");
                float h = City.Ground(c), he = City.Ground(end);
                return (h, slope || mode == "level" ? Fmt.In(a, "height", -1000f, 5000f, h) : h, slope ? Fmt.In(a, "height2", -1000f, 5000f, he) : h, b, Foreign(), Selection.Limit?.ToList(), spots.Select(City.Ground).ToList());
            });
            // This part needs no game data, so it does not hold up the game.
            await Task.Run(() => { foreach (var s in spots) { if (limit != null) Inside(limit, s, r); Owned(foreign, s, r); } });
            float Wish(int i) => math.lerp(from, to, math.distance(spots[i], c) / math.max(1f, length));
            if (slope) for (int i = 0; i < spots.Count; i++) if (math.abs(Wish(i) - heights[i]) > 100f) throw new ToolError($"This would move the ground at {spots[i].x:0},{spots[i].y:0} by more than 100 m.");
            float goal = mode == "raise" ? first + amount : mode == "lower" ? first - amount : from;
            if (mode == "level" && math.abs(goal - first) > 100f) throw new ToolError("This would move the ground by more than 100 m.");
            if (dry) return new { ok = true, dry_run = true, height_now = Fmt.R(first), height_after = mode == "smooth" ? (double?)null : Fmt.R(goal), affected = Count(built) };
            await Saves.BeforeWrite();

            float3 start = new float3(c.x, from, c.y), target = new float3(end.x, slope ? to : goal, end.y);
            bool marked = false;
            float now = first;
            string stopped = null;
            async Task Do(TerraformingType type, float2 at, float metres)
            {
                await MainThreadSystem.City<object>(() =>
                {
                    Inside(at, r); // the player can switch Stay inside on, or draw a new area, while this runs
                    Push(type, at, r, metres, start, target);
                    return null;
                });
                if (!marked) { marked = true; Undo.Lost(undo, "change of the terrain", 1); }
            }
            try
            {
                if (mode == "raise" || mode == "lower")
                {
                    float gain = 1f; // how much of a push arrives in the middle
                    for (int i = 0, still = 0; i < 150 && math.abs(goal - now) > 0.15f && still < 5; i++)
                    {
                        float push = math.clamp(goal - now, -kStep, kStep);
                        await Do(TerraformingType.Shift, c, push / gain);
                        float h = await Settled(c, now);
                        float real = (h - now) / push;
                        if (real > 0.02f) { gain = math.clamp(gain * real, 0.1f, 5f); still = 0; } else still++;
                        now = h;
                    }
                }
                else if (mode == "level")
                    for (int i = 0, still = 0; i < 150 && math.abs(goal - now) > 0.15f && still < 8; i++)
                    {
                        await Do(TerraformingType.Level, c, kStep);
                        float h = await Settled(c, now);
                        still = math.abs(h - now) < 0.02f ? still + 1 : 0;
                        now = h;
                    }
                else if (slope)
                    for (int i = 0; i < 12; i++)
                    {
                        var now1 = await MainThreadSystem.City(() => spots.Select(City.Ground).ToList());
                        var open = Enumerable.Range(0, spots.Count).Where(k => math.abs(Wish(k) - now1[k]) >= 0.2f).ToList();
                        if (open.Count == 0) break;
                        foreach (int k in open) for (int j = 0; j < 4; j++) await Do(TerraformingType.Slope, spots[k], kStep);
                        int worst = open.OrderByDescending(k => math.abs(Wish(k) - now1[k])).First();
                        await Settled(spots[worst], now1[worst]); // one wait per round, not one per place
                    }
                else for (int i = 0; i < rounds; i++) { await Do(TerraformingType.Soften, c, 10f); await Task.Delay(30); }
            }
            catch (ToolError e) when (marked) { stopped = e.Message; } // what is done already stays
            var after = await MainThreadSystem.City(() => (City.Ground(c), City.Ground(end)), true);
            bool done = stopped == null && (mode == "smooth" || math.abs(goal - after.Item1) < 0.5f && (!slope || math.abs(to - after.Item2) < 0.5f));
            return new
            {
                ok = done, height_before = Fmt.R(first), height_now = Fmt.R(after.Item1), height_at_end = slope ? Fmt.R(after.Item2) : (double?)null, affected = Count(built),
                errors = done ? null : new[] { stopped ?? "The ground did not reach the wanted height. Use get_terrain to see its shape." }, note = "cannot be undone; the edge of the circle moves less than its middle"
            };
        }

        // ---- water ----

        private static readonly ComponentType[] s_Source = { ComponentType.ReadOnly<WaterSourceData>(), ComponentType.ReadOnly<Transform>(), ComponentType.Exclude<PrefabRef>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>() };

        private static Entity Source(string id)
        {
            var e = City.Live(id);
            return EM.HasComponent<WaterSourceData>(e) && EM.HasComponent<Transform>(e) && !EM.HasComponent<PrefabRef>(e) ? e : throw new ToolError($"{id} is not a water source. Use get_water_sources.");
        }

        private static void Modern() { if (City.Sys<WaterSystem>().UseLegacyWaterSources) throw new ToolError("This map still uses the game's old water system. Its sources cannot be changed."); }

        public static object Sources()
        {
            var t = new Table("id", "pos", "ground", "radius", "height", "pollution");
            using (var q = EM.CreateEntityQuery(s_Source))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    var d = EM.GetComponentData<WaterSourceData>(e);
                    var p = EM.GetComponentData<Transform>(e).m_Position;
                    t.Add(200, Fmt.Id(e), Fmt.XZ(p), Fmt.R(City.Ground(p.xz)), Fmt.R(d.m_Radius), Fmt.R(d.m_Height), Fmt.R(d.m_Polluted));
                }
            return new { note = "height is the water level above the ground at the source", sources = t };
        }

        public static async Task<object> SetSource(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run"), remove = Fmt.B(a, "remove");
            string id = Fmt.S(a, "id");
            var undo = Undo.Current;
            if (remove && id == null) throw new ToolError("Give the \"id\" of the source to remove.");
            async Task<object> Run(bool check)
            {
                return await MainThreadSystem.City<object>(() =>
                {
                    Modern();
                    var e = id == null ? Entity.Null : Source(id);
                    var old = e == Entity.Null ? new WaterSourceData { m_Modifier = 1f } : EM.GetComponentData<WaterSourceData>(e);
                    var was = e == Entity.Null ? default : EM.GetComponentData<Transform>(e);
                    if (e != Entity.Null) Inside(was.m_Position.xz, old.m_Radius);
                    var foreign = Foreign();
                    if (e != Entity.Null && Shape.WaterSource(foreign, (was.m_Position.xz, old.m_Radius), null) is string theirs) throw new ToolError(theirs); // also for a removal
                    if (remove)
                    {
                        if (check) return new { ok = true, dry_run = true };
                        City.Later.AddComponent<Deleted>(e);
                        Undo.Add(undo, "water source restored", () => MainThreadSystem.City(() => { Inside(was.m_Position.xz, old.m_Radius); Make(old, was, e); return new UndoResult(); }));
                        return new { ok = true, removed = id, note = "the water that is there flows away slowly" };
                    }
                    var at = e != Entity.Null && a["x"] == null && a["z"] == null ? was.m_Position.xz : Fmt.Pos(a);
                    float r = Fmt.In(a, "radius", 5f, 100f, e == Entity.Null ? 20f : old.m_Radius), h = Fmt.In(a, "height", 0.5f, 30f, e == Entity.Null ? (float?)null : old.m_Height);
                    Inside(at, r); Owned(foreign, at, r);
                    var f = Flood(at, City.Ground(at) + h);
                    if ((f.open || f.built.roads + f.built.buildings > 0) && !Fmt.B(a, "allow_flooding"))
                        throw new ToolError((f.open ? "The water would spread over more than 5 square km or off the map" : $"The water would reach about {f.area:0} m2 with {Count(f.built)}") + ". Choose a lower height, or set allow_flooding only when the player wants that.");
                    string lake = f.open ? "very large" : $"about {f.area:0} m2";
                    if (check) return new { ok = true, dry_run = true, water_surface = Fmt.R(City.Ground(at) + h), expected_lake = lake, reaches = Count(f.built) };
                    var now = old;
                    now.m_Radius = r; now.m_Height = h;
                    var place = new Transform(new float3(at.x, City.Ground(at), at.y), quaternion.identity);
                    if (e == Entity.Null)
                    {
                        now.m_Id = City.Sys<WaterSystem>().GetNextSourceId();
                        e = Make(now, place, Entity.Null);
                        var made = e;
                        Undo.Add(undo, "new water source removed", () => MainThreadSystem.City(() => { var x = Reborn.Now(made); if (!Labels.Alive(x)) return UndoResult.Gone; if (!Is(x, now, place)) return UndoResult.Theirs; Inside(at, r); City.Later.AddComponent<Deleted>(x); return new UndoResult { why = "the water flows away slowly" }; }));
                    }
                    else
                    {
                        Put(e, now, place);
                        Undo.Add(undo, "water source set back", () => MainThreadSystem.City(() => { var x = Reborn.Now(e); if (!Labels.Alive(x)) return UndoResult.Gone; if (!Is(x, now, place)) return UndoResult.Theirs; Inside(at, r); Inside(was.m_Position.xz, old.m_Radius); Put(x, old, was); return new UndoResult(); }));
                    }
                    return new { ok = true, id = Fmt.Id(e), water_surface = Fmt.R(place.m_Position.y + h), expected_lake = lake, reaches = Count(f.built), note = "the water needs running game time to fill up" };
                });
            }
            if (dry) return await Run(true);
            await Run(true); // refuse bad requests before the backup save
            await Saves.BeforeWrite();
            return await Run(false);
        }

        private static bool Is(Entity e, WaterSourceData d, Transform t)
        {
            var x = EM.GetComponentData<WaterSourceData>(e);
            return math.abs(x.m_Radius - d.m_Radius) < 0.01f && math.abs(x.m_Height - d.m_Height) < 0.01f && math.distance(EM.GetComponentData<Transform>(e).m_Position.xz, t.m_Position.xz) < 0.5f;
        }

        private static Entity Make(WaterSourceData d, Transform t, Entity old)
        {
            var e = EM.CreateEntity(ComponentType.ReadWrite<WaterSourceData>(), ComponentType.ReadWrite<Transform>());
            EM.SetComponentData(e, d);
            EM.SetComponentData(e, t);
            var later = City.Later;
            later.AddComponent<Created>(e);
            later.AddComponent<Updated>(e);
            if (old != Entity.Null) Reborn.Add(old, e);
            return e;
        }

        private static void Put(Entity e, WaterSourceData d, Transform t)
        {
            EM.SetComponentData(e, d);
            EM.SetComponentData(e, t);
            City.Later.AddComponent<Updated>(e);
        }

        /// <summary>Estimates where water at this level ends up: the low ground that is connected to the source. Water that is there already takes the rest away.</summary>
        private static (bool open, float area, (int roads, int buildings) built) Flood(float2 at, float level)
        {
            const float cell = 16f;
            var h = City.Sys<TerrainSystem>().GetHeightData();
            var w = City.Sys<WaterSystem>().GetSurfaceData(out var deps);
            deps.Complete();
            float2 P(int2 c) => at + (float2)c * cell;
            var wet = Shape.Flood(c =>
            {
                var p = P(c);
                if (math.any(math.abs(p) > 7168f)) return Shape.Cell.Edge;
                var q = new float3(p.x, 0f, p.y);
                if (TerrainUtils.SampleHeight(ref h, q) >= level) return Shape.Cell.Dry;
                return WaterUtils.SampleDepth(ref w, q) > 0.2f ? Shape.Cell.Stop : Shape.Cell.Wet;
            }, 20000, out bool open);
            if (wet.Count == 0) return (open, 0f, default);
            int2 lo = int.MaxValue, hi = int.MinValue;
            foreach (var c in wet) { lo = math.min(lo, c); hi = math.max(hi, c); }
            var built = Built(new Bounds2(P(lo) - 64f, P(hi) + 64f), (p, size) =>
            {
                int n = (int)math.ceil(size / cell);
                var c = (int2)math.round((p - at) / cell);
                for (int y = -n; y <= n; y++) for (int x = -n; x <= n; x++) if (wet.Contains(c + new int2(x, y))) return true;
                return false;
            });
            return (open, wet.Count * cell * cell, built);
        }
    }
}
