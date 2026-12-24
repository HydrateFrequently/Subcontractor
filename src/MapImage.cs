using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Rendering;
using Game.Simulation;
using Game.Tools;
using Game.Zones;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    /// <summary>
    /// Map picture of any part of the city, drawn from game data.
    /// The player's camera is not used: the game only loads detail around that camera, so a second one would see an empty city.
    /// </summary>
    public static class MapImage
    {
        private struct Road { public float2[] line; public float width; public int color; }
        private struct Shape4 { public float2[] corners; public int color; }

        /// <summary>Runs f for 0..n-1 on the main thread, at most about 1.5 ms per frame.</summary>
        private static async Task Slices(int n, Action<int> f)
        {
            int i = 0;
            while (i < n)
                i = await MainThreadSystem.City(() =>
                {
                    var t = Stopwatch.StartNew();
                    int k = i;
                    while (k < n && t.Elapsed.TotalMilliseconds < 1.5) f(k++);
                    return k;
                });
        }

        public static Task<object> Draw(JObject a) => Draw(a, null);

        /// <summary>A picture that shows all of a plan, and what is around it. Small, because it stays in the chat.</summary>
        internal static async Task<ImageResult> Plan(Overlay over)
        {
            Canvas.Frame(over, out var c, out float r);
            return (ImageResult)await Draw(new JObject { ["x"] = c.x, ["z"] = c.y, ["radius"] = r, ["size"] = 640 }, over);
        }

        /// <summary>over: a plan drawn on top of the map.</summary>
        internal static async Task<object> Draw(JObject a, Overlay over)
        {
            float most = over == null ? 2500f : 6000f;
            int size = Fmt.I(a, "size", 512, 256, 768); // a picture stays in the chat and is read again at every step: 512 is about 350 tokens, 768 about 800
            var (c, r, outline) = await MainThreadSystem.City(() =>
            {
                var sel = Selection.Current?.points;
                if (Fmt.B(a, "selection"))
                {
                    Shape.Bounds(Selection.Need().points, out var lo, out var hi);
                    return ((lo + hi) * 0.5f, math.clamp(math.cmax(hi - lo) * 0.6f, 50f, 2500f), sel);
                }
                return (Fmt.Pos(a), math.clamp(Fmt.F(a, "radius"), 50f, most), sel);
            });
            // So far out a house or a zone cell is under 2 pixels: only roads and tracks are read then, and coarser.
            bool far = r > 2500f;

            const int G = 97; // ground samples per side
            var height = new float[G * G];
            var water = new float[G * G];
            await Slices(G, j =>
            {
                var h = City.Sys<TerrainSystem>().GetHeightData();
                var w = City.Sys<WaterSystem>().GetSurfaceData(out var deps);
                deps.Complete();
                for (int i = 0; i < G; i++)
                {
                    var p = new float3(c.x - r + 2 * r * i / (G - 1), 0, c.y - r + 2 * r * j / (G - 1));
                    height[j * G + i] = TerrainUtils.SampleHeight(ref h, p);
                    water[j * G + i] = WaterUtils.SampleDepth(ref w, p);
                }
            });

            var box = new Bounds2(c - r, c + r);
            Entity[] nets = null, blocks = null;
            await MainThreadSystem.City<object>(() => { var l = City.Nets(box); nets = l.AsArray().ToArray(); l.Dispose(); return null; });
            if (far) blocks = new Entity[0];
            else await MainThreadSystem.City<object>(() => { var l = City.Blocks(box); blocks = l.AsArray().ToArray(); l.Dispose(); return null; });

            var roads = new List<Road>();
            var buildings = new HashSet<Entity>();
            await Slices(nets.Length, i =>
            {
                var em = City.EM; var e = nets[i];
                if (!em.Exists(e) || !em.HasComponent<Game.Net.Edge>(e) || em.HasComponent<Temp>(e) || em.HasComponent<Deleted>(e)) return;
                if (!far && em.HasBuffer<ConnectedBuilding>(e)) foreach (var b in em.GetBuffer<ConnectedBuilding>(e, true)) buildings.Add(b.m_Building);
                if (em.HasComponent<Owner>(e)) return; // pieces inside buildings
                var prefab = em.GetComponentData<PrefabRef>(e).m_Prefab;
                bool road = em.HasComponent<RoadData>(prefab), track = em.HasComponent<TrackData>(prefab);
                if (!road && !track && (far || !em.HasComponent<PathwayData>(prefab))) return;
                var curve = em.GetComponentData<Curve>(e);
                int n = math.clamp((int)(curve.m_Length / (far ? 40f : 12f)), 1, 16);
                var line = new float2[n + 1];
                for (int k = 0; k <= n; k++) line[k] = MathUtils.Position(curve.m_Bezier, k / (float)n).xz;
                float width = em.HasComponent<NetGeometryData>(prefab) ? em.GetComponentData<NetGeometryData>(prefab).m_DefaultWidth : 4f;
                bool highway = road && (em.GetComponentData<RoadData>(prefab).m_Flags & Game.Prefabs.RoadFlags.UseHighwayRules) != 0;
                roads.Add(new Road { line = line, width = width, color = highway ? 0xE08A2E : road ? 0x3C3F45 : track ? 0x7A3B2E : 0xB8A88A });
            });

            var houses = new List<Shape4>();
            var list = buildings.ToArray();
            await Slices(list.Length, i =>
            {
                var em = City.EM; var e = list[i];
                if (!em.Exists(e) || !em.HasComponent<Transform>(e) || em.HasComponent<Temp>(e) || em.HasComponent<Deleted>(e)) return;
                var prefab = em.GetComponentData<PrefabRef>(e).m_Prefab;
                if (!em.HasComponent<BuildingData>(prefab)) return;
                var t = em.GetComponentData<Transform>(e);
                float2 half = (float2)em.GetComponentData<BuildingData>(prefab).m_LotSize * 4f - 0.5f;
                float2 f = math.normalizesafe(math.mul(t.m_Rotation, new float3(0, 0, 1)).xz, new float2(0, 1)), s = new float2(f.y, -f.x), o = t.m_Position.xz;
                int color = 0xA259C4;
                if (em.HasComponent<SpawnableBuildingData>(prefab))
                {
                    var z = em.GetComponentData<SpawnableBuildingData>(prefab).m_ZonePrefab;
                    if (em.Exists(z) && em.HasComponent<ZoneData>(z)) color = ZoneColor(em.GetComponentData<ZoneData>(z));
                }
                houses.Add(new Shape4 { color = color, corners = new[] { o + s * half.x + f * half.y, o - s * half.x + f * half.y, o - s * half.x - f * half.y, o + s * half.x - f * half.y } });
            });

            var cells = new List<Shape4>();
            await Slices(blocks.Length, i =>
            {
                var em = City.EM; var e = blocks[i];
                if (!em.Exists(e) || !em.HasComponent<Block>(e) || !em.HasBuffer<Cell>(e) || em.HasComponent<Temp>(e) || em.HasComponent<Deleted>(e)) return;
                var b = em.GetComponentData<Block>(e);
                var buffer = em.GetBuffer<Cell>(e, true);
                var zones = City.Sys<ZoneSystem>();
                float2 f = b.m_Direction * 3.6f, s = new float2(f.y, -f.x);
                for (int k = 0; k < buffer.Length; k++)
                {
                    var cell = buffer[k];
                    if ((cell.m_State & (CellFlags.Visible | CellFlags.Occupied)) != CellFlags.Visible) continue;
                    var z = cell.m_Zone.m_Index == 0 ? Entity.Null : zones.GetPrefab(cell.m_Zone);
                    int color = z != Entity.Null && em.HasComponent<ZoneData>(z) ? ZoneColor(em.GetComponentData<ZoneData>(z)) : 0xFFFFFF;
                    float2 o = ZoneUtils.GetCellPosition(b, new int2(k % b.m_Size.x, k / b.m_Size.x)).xz;
                    cells.Add(new Shape4 { color = color, corners = new[] { o + f + s, o + f - s, o - f - s, o - f + s } });
                }
            });

            // From here on nothing touches the game.
            return await Task.Run<object>(() =>
            {
                var v = new Canvas(size, c, r);
                float step = 2f * r / (G - 1);
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        float gx = (x + 0.5f) / size * (G - 1), gy = (y + 0.5f) / size * (G - 1);
                        int i = math.min((int)gx, G - 2), j = math.min((int)gy, G - 2), k = j * G + i;
                        float u = gx - i, w = gy - j;
                        float Lerp(float[] m) => math.lerp(math.lerp(m[k], m[k + 1], u), math.lerp(m[k + G], m[k + G + 1], u), w);
                        if (Lerp(water) > 0.2f) { v.Set(x, y, 0x4A90C8); continue; }
                        float slope = (height[k + 1] - height[k] + height[k] - height[k + G]) / step; // light from the north-west
                        int shade = (int)math.clamp(200 + slope * 160, 120, 245);
                        v.Set(x, y, (shade * 235 / 255) << 16 | shade << 8 | shade * 215 / 255);
                    }
                float grid = r <= 300 ? 100 : r <= 1000 ? 250 : r <= 2500 ? 500 : 1000;
                for (float g = math.ceil((c.x - r) / grid) * grid; g <= c.x + r; g += grid) v.Line(new[] { new float2(g, c.y - r), new float2(g, c.y + r) }, 0, 0x9AA39A, 1f);
                for (float g = math.ceil((c.y - r) / grid) * grid; g <= c.y + r; g += grid) v.Line(new[] { new float2(c.x - r, g), new float2(c.x + r, g) }, 0, 0x9AA39A, 1f);
                foreach (var q in cells) v.Polygon(q.corners, q.color, 0.45f);
                foreach (var q in houses) v.Polygon(q.corners, q.color);
                foreach (var q in roads) v.Line(q.line, q.width, q.color);
                if (over != null) v.Plan(over);
                else if (outline != null) v.Line(outline, 3f, 0xE0218A, 2.5f, true);
                return new ImageResult
                {
                    jpeg = ImageConversion.EncodeArrayToJPG(v.px, GraphicsFormat.R8G8B8A8_SRGB, (uint)size, (uint)size, 0, 85),
                    note = (over == null ? "" : Canvas.Key) + $"North is up. x {c.x - r:0} to {c.x + r:0}, z {c.y - r:0} to {c.y + r:0}; {2 * r / size:0.##} m per pixel; grid lines at multiples of {grid:0} m. " +
                           (over != null ? "Existing roads dark grey, highways orange, tracks brown, water blue." + (far ? " Buildings are left out." : "") : "Roads dark grey, highways orange, tracks brown, paths beige, water blue. Buildings: residential green, commercial blue, industrial yellow, office violet-blue, other purple. " +
                           "Pale squares are empty zone cells, white when not zoned. The player's selection is outlined in pink. Buildings without a road connection are not drawn.")
                };
            });
        }

        private static int ZoneColor(ZoneData z) =>
            z.IsOffice() ? 0x6A5ACD : z.m_AreaType == AreaType.Residential ? 0x4CAF50 : z.m_AreaType == AreaType.Commercial ? 0x2F7FE0 : z.m_AreaType == AreaType.Industrial ? 0xE0C22E : 0xFFFFFF;
    }
}
