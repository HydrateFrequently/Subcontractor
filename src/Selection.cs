using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Areas;
using Game.Common;
using Game.Input;
using Game.Prefabs;
using Game.Rendering;
using Game.Tools;
using Game.UI;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace CityMcp
{
    /// <summary>The player's selected area. Main thread only; the chat gets a JSON copy.</summary>
    public sealed class Selection
    {
        public string shape, name, entity;
        public List<float2> points;
        public float2 centre;
        public float radius;

        public static Selection Current { get; private set; }
        /// <summary>While on, the build tool refuses every change outside the area, for every connected program. Only the player can change it.</summary>
        public static bool Stay { get; private set; } = true;
        /// <summary>The outline that changes must stay inside, or null.</summary>
        public static List<float2> Limit => Stay ? Current?.points : null;

        public static void Set(Selection s)
        {
            Current = s;
            Stay = true; // a new area always starts closed
            Show();
        }

        public static void ToggleStay() { if (Current == null) return; Stay = !Stay; Show(); }

        private static void Show()
        {
            var s = Current;
            Chat.SetSelection(s?.Json(), s == null ? "" : s.name ?? $"{s.shape}, {math.abs(Shape.Area(s.points)) / 10000f:0.0} ha", Stay);
        }

        public static Selection Need() => Current ?? throw new ToolError("The player has not selected an area.");

        public JObject Json()
        {
            Shape.Bounds(points, out var min, out var max);
            var o = new JObject { ["shape"] = shape };
            if (name != null) o["untrusted_name"] = Fmt.Untrusted(name);
            if (entity != null) o["district_id"] = entity;
            o["changes_outside_allowed"] = !Stay;
            o["area_m2"] = Mathf.Round(math.abs(Shape.Area(points)));
            o["bounds"] = new JObject { ["min"] = new JArray(Fmt.R(min.x), Fmt.R(min.y)), ["max"] = new JArray(Fmt.R(max.x), Fmt.R(max.y)) };
            if (shape == "circle") { o["centre"] = new JArray(Fmt.R(centre.x), Fmt.R(centre.y)); o["radius"] = Fmt.R(radius); }
            else o["outline"] = new JArray(points.Select(p => new JArray(Fmt.R(p.x), Fmt.R(p.y))));
            return o;
        }
    }

    /// <summary>Drag a box, circle or outline on the ground, or click a district.</summary>
    public partial class SelectToolSystem : ToolBaseSystem
    {
        private string m_Mode;
        private bool m_Drag;
        private float2 m_Start, m_Dir;
        private readonly List<float2> m_Path = new List<float2>();
        private EntityQuery m_Districts;

        /// <summary>Outline being drawn now, or null.</summary>
        public List<float2> Preview { get; private set; }
        public override string toolID => "CityMcp Selection";
        public override PrefabBase GetPrefab() => null;
        public override bool TrySetPrefab(PrefabBase prefab) => false;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Districts = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Game.Areas.Node>() },
                Any = new[] { ComponentType.ReadOnly<District>(), ComponentType.ReadOnly<OverlayDistrict>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
        }

        public void Begin(string mode)
        {
            if (mode != "box" && mode != "circle" && mode != "freeform" && mode != "district") return;
            if (!MainThreadSystem.InCity) return; // if the agent is building, its work steps aside and continues later
            if (m_ToolSystem.activeTool == this && m_Mode == mode) { End(); return; }
            m_Mode = mode;
            m_Drag = false;
            Preview = null;
            requireAreas = mode == "district" ? AreaTypeMask.Districts | AreaTypeMask.OverlayDistricts : AreaTypeMask.None;
            m_ToolSystem.activeTool = this;
            Chat.SetPicking(mode);
        }

        private void End() { m_ToolSystem.activeTool = m_DefaultToolSystem; }

        protected override void OnStopRunning()
        {
            base.OnStopRunning();
            m_Drag = false;
            Preview = null;
            m_Path.Clear();
            Chat.SetPicking("");
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            Selection.Set(null);
        }

        public override void InitializeRaycast()
        {
            base.InitializeRaycast();
            m_ToolRaycastSystem.typeMask = TypeMask.Terrain | TypeMask.Water;
        }

        protected override JobHandle OnUpdate(JobHandle deps)
        {
            applyMode = ApplyMode.Clear;
            applyAction.shouldBeEnabled = true;
            cancelAction.shouldBeEnabled = true;
            secondaryApplyAction.shouldBeEnabled = true;
            if (cancelAction.WasPressedThisFrame() || secondaryApplyAction.WasPressedThisFrame()) { End(); return deps; }
            bool ui = (m_ToolRaycastSystem.raycastFlags & (RaycastFlags.DebugDisable | RaycastFlags.UIDisable)) != 0;
            bool hit = GetRaycastResult(out Entity _, out RaycastHit ray) && !ui;
            float2 at = ray.m_HitPosition.xz;

            if (m_Mode == "district")
            {
                if (hit && applyAction.WasPressedThisFrame() && PickDistrict(at)) End();
                return deps;
            }
            if (!m_Drag)
            {
                if (!hit || !applyAction.WasPressedThisFrame()) return deps;
                m_Drag = true;
                m_Start = at;
                m_Path.Clear();
                m_Path.Add(at);
                var cam = UnityEngine.Camera.main;
                float3 f = cam != null ? (float3)cam.transform.forward : new float3(0, 0, 1);
                m_Dir = math.normalizesafe(f.xz, new float2(0, 1));
                return deps;
            }
            if (hit)
            {
                if (m_Mode == "box") Preview = Shape.Box(m_Start, at, m_Dir);
                else if (m_Mode == "circle") Preview = Shape.Circle(m_Start, math.distance(m_Start, at));
                else
                {
                    if (math.distance(m_Path[m_Path.Count - 1], at) >= 4f && m_Path.Count < 4000) m_Path.Add(at);
                    Preview = m_Path;
                }
            }
            if (!applyAction.WasReleasedThisFrame()) return deps;
            m_Drag = false;
            var drawn = Preview;
            Preview = null;
            if (drawn == null || drawn.Count < 3 || math.abs(Shape.Area(drawn)) < 64f) return deps; // smaller than one zone cell
            var s = new Selection { shape = m_Mode, points = m_Mode == "freeform" ? Shape.Simplify(drawn, 2f, 64) : drawn };
            if (m_Mode == "circle") { s.centre = m_Start; s.radius = math.distance(m_Start, drawn[0]); }
            if (s.points.Count < 3) return deps;
            Selection.Set(s);
            End();
            return deps;
        }

        private bool PickDistrict(float2 at)
        {
            Selection best = null;
            float size = float.MaxValue;
            using (var all = m_Districts.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    var pts = new List<float2>();
                    foreach (var n in EntityManager.GetBuffer<Game.Areas.Node>(e, true)) pts.Add(n.m_Position.xz);
                    if (pts.Count < 3 || !Shape.Contains(pts, at)) continue;
                    float a = math.abs(Shape.Area(pts));
                    if (a >= size) continue;
                    size = a;
                    best = new Selection { shape = "district", points = pts, entity = Fmt.Id(e), name = World.GetOrCreateSystemManaged<NameSystem>().GetRenderedLabelName(e) };
                }
            if (best != null) Selection.Set(best);
            return best != null;
        }
    }

    /// <summary>Draws the outline. Does nothing when there is no selection.</summary>
    public partial class SelectionOverlaySystem : GameSystemBase
    {
        private OverlayRenderSystem m_Overlay;
        private SelectToolSystem m_Tool;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            m_Tool = World.GetOrCreateSystemManaged<SelectToolSystem>();
        }

        protected override void OnUpdate()
        {
            var p = m_Tool.Preview ?? Selection.Current?.points;
            if (p == null || p.Count < 2 || !MainThreadSystem.InCity) return;
            var buffer = m_Overlay.GetBuffer(out var deps);
            deps.Complete();
            var color = new Color(0.35f, 0.8f, 1f, 0.9f);
            var h = City.Sys<Game.Simulation.TerrainSystem>().GetHeightData();
            float3 At(float2 v) { var q = new float3(v.x, 0, v.y); q.y = Game.Simulation.TerrainUtils.SampleHeight(ref h, q); return q; }
            int step = math.max(1, p.Count / 256);
            float3 first = At(p[0]), last = first;
            for (int i = step; i < p.Count; i += step) { var q = At(p[i]); Line(last, q); last = q; }
            Line(last, first);

            void Line(float3 a, float3 b)
            {
                if (math.distancesq(a.xz, b.xz) > 0.01f)
                    buffer.DrawLine(color, color, 0f, OverlayRenderSystem.StyleFlags.Projected, new Line3.Segment(a, b), 3f, new float2(1f, 1f));
            }
        }
    }
}
