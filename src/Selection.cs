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
        /// <summary>Roads and junctions that the player clicked with Pick (shape "picked" when there is no drawn area).</summary>
        public readonly List<Entity> picked = new List<Entity>();
        public float2 centre;
        public float radius;
        /// <summary>The numbered parts a big drawn area is split into for a split build (Split), or null.</summary>
        public List<List<float2>> parts;

        /// <summary>Splits a drawn area or district; says in the chat when it is too big to split.</summary>
        private static List<List<float2>> PartsOf(Selection s, bool say)
        {
            if (s == null || s.shape == "picked" || s.points == null || Models.HelpersOff) return null;
            var r = Split.Divide(s.points, s.shape);
            // Once per selection: a copy of the same outline (Pick, Stay inside) says nothing again.
            if (say && r.tooBig != null && (s_Told == null || !s_Told.SequenceEqual(s.points))) Chat.Note(r.tooBig, "cost");
            if (say) s_Told = r.tooBig != null ? s.points.ToList() : null;
            return r.parts.Count > 0 ? r.parts : null;
        }

        private static List<float2> s_Told;

        public static Selection Current { get; private set; }
        /// <summary>While on, the build tool refuses every change outside the area, for every connected program. Only the player can change it.</summary>
        public static bool Stay { get; private set; } = true;
        /// <summary>The outline that changes must stay inside, or null.</summary>
        public static List<float2> Limit => PlanGame.Area ?? (Stay ? Current?.points : null);

        public static void Set(Selection s)
        {
            if (s != null && s.parts == null) s.parts = PartsOf(s, true);
            Current = s;
            Stay = true; // a new area always starts closed
            Show();
        }

        /// <summary>Pick: a click on a road or junction adds it, a second click removes it. With a drawn area the picks join it and Stay inside
        /// keeps limiting; alone they get a box around them with room for joined roads (owner: the agent may change neighbours too), and Stay inside off.</summary>
        public static void Pick(EntityManager em, Entity e)
        {
            var s = Current;
            bool alone = s == null || s.shape == "picked";
            s = s == null ? new Selection { shape = "picked" } : s.Copy();
            if (!s.picked.Remove(e)) { if (s.picked.Count >= 50) return; s.picked.Add(e); }
            s.picked.RemoveAll(x => !em.Exists(x)); // replaced or demolished since it was picked
            if (alone)
            {
                if (s.picked.Count == 0) { Set(null); return; }
                var pts = s.picked.SelectMany(x => Ends(em, x)).ToList();
                Shape.Bounds(pts, out var lo, out var hi);
                lo -= 60f; hi += 60f; // joined roads and their junctions
                s.points = new List<float2> { lo, new float2(hi.x, lo.y), hi, new float2(lo.x, hi.y) };
                bool wasStay = Current?.shape == "picked" ? Stay : false;
                Current = s; Stay = wasStay;
            }
            else Current = s;
            Show();
        }

        private Selection Copy()
        {
            var c = new Selection { shape = shape, name = name, entity = entity, points = points, centre = centre, radius = radius, parts = parts };
            c.picked.AddRange(picked);
            return c;
        }

        /// <summary>Points of a picked road or junction, for the box and the overlay.</summary>
        internal static IEnumerable<float2> Ends(EntityManager em, Entity e)
        {
            if (!em.Exists(e)) yield break;
            if (em.HasComponent<Game.Net.Curve>(e)) { var b = em.GetComponentData<Game.Net.Curve>(e).m_Bezier; yield return b.a.xz; yield return b.b.xz; yield return b.c.xz; yield return b.d.xz; }
            else if (em.HasComponent<Game.Net.Node>(e)) yield return em.GetComponentData<Game.Net.Node>(e).m_Position.xz;
        }

        public static void ToggleStay() { if (Current == null) return; Stay = !Stay; Show(); }

        private static void Show()
        {
            var s = Current;
            string label = s == null ? "" : s.shape == "picked" ? $"{s.picked.Count} picked" : (s.name ?? $"{s.shape}, {math.abs(Shape.Area(s.points)) / 10000f:0.0} ha") + (s.parts != null ? $", {s.parts.Count} parts" : "") + (s.picked.Count > 0 ? $", {s.picked.Count} picked" : "");
            Chat.SetSelection(s?.Json(), label, Stay);
        }

        public static Selection Need() => PlanGame.AreaSelection ?? Current ?? throw new ToolError("The player has not selected an area.");

        public JObject Json()
        {
            Shape.Bounds(points, out var min, out var max);
            var o = new JObject { ["shape"] = shape };
            if (picked.Count > 0)
            {
                var em = City.EM;
                o["picked"] = new JArray(picked.Where(e => em.Exists(e) && !em.HasComponent<Deleted>(e)).Select(e => new JObject { ["id"] = Fmt.Id(e), ["what"] = em.HasComponent<Game.Net.Edge>(e) ? "road" : "junction", ["prefab"] = City.PrefabOf(e) }));
                o["note"] = "the player picked these roads and junctions: work on them; roads joined to them may be changed too";
            }
            if (name != null) o["untrusted_name"] = Fmt.Untrusted(name);
            if (entity != null) o["district_id"] = entity;
            o["changes_outside_allowed"] = !Stay;
            o["area_m2"] = Mathf.Round(math.abs(Shape.Area(points)));
            o["bounds"] = new JObject { ["min"] = new JArray(Fmt.R(min.x), Fmt.R(min.y)), ["max"] = new JArray(Fmt.R(max.x), Fmt.R(max.y)) };
            if (shape == "circle") { o["centre"] = new JArray(Fmt.R(centre.x), Fmt.R(centre.y)); o["radius"] = Fmt.R(radius); }
            else o["outline"] = new JArray(points.Select(p => new JArray(Fmt.R(p.x), Fmt.R(p.y))));
            if (parts != null && !Models.HelpersOff)
            {
                o["parts"] = new JArray(parts.Select((p, i) => new JObject
                {
                    ["n"] = i + 1, ["area_m2"] = Mathf.Round(math.abs(Shape.Area(p))), ["outline"] = new JArray(p.Select(q => new JArray(Fmt.R(q.x), Fmt.R(q.y)))),
                }));
                o["parts_note"] = "the mod split this selection into numbered parts, shown on the map. For a big build, propose_plan names parts by number; a small job is built directly in the selection";
            }
            return o;
        }
    }

    /// <summary>Drag a box, circle or outline on the ground, or click a district.</summary>
    public partial class SelectToolSystem : ToolBaseSystem
    {
        private string m_Mode;
        private bool m_Drag;
        /// <summary>A box, circle or outline is being drawn: taking the tool slot now would lose it.</summary>
        public bool Drawing => m_Drag;
        /// <summary>What the cursor's hint says while this tool is open.</summary>
        public string Hint
        {
            get
            {
                int n = Selection.Current?.picked.Count ?? 0;
                switch (m_Mode)
                {
                    case "pick": return $"Pick roads and junctions ({n} picked). Right-click or Esc to finish";
                    case "district": return "Click a district. Esc to cancel";
                    case "freeform": return "Draw the area. Esc to cancel";
                    default: return "Drag to draw the area. Esc to cancel";
                }
            }
        }
        /// <summary>Closes the tool and keeps the selection and picks, for a prompt that is sent while it is open.</summary>
        public void Close() { if (m_ToolSystem.activeTool == this) End(); }
        private float2 m_Start, m_Dir;
        private readonly List<float2> m_Path = new List<float2>();
        private EntityQuery m_Districts;

        /// <summary>Outline being drawn now, or null.</summary>
        public List<float2> Preview { get; private set; }
        /// <summary>How the outline being drawn would be split, or null.</summary>
        public List<List<float2>> PreviewParts { get; private set; }
        private int m_Frames;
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
            if (mode != "box" && mode != "circle" && mode != "freeform" && mode != "district" && mode != "pick") return;
            if (!MainThreadSystem.InCity) return; // if the agent is building, its work steps aside and continues later
            if (m_ToolSystem.activeTool == this && m_Mode == mode) { End(); return; }
            m_Mode = mode;
            m_Drag = false;
            Preview = null;
            PreviewParts = null;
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
            PreviewParts = null;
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
            if (m_Mode == "pick") { m_ToolRaycastSystem.typeMask = TypeMask.Net; m_ToolRaycastSystem.netLayerMask = Game.Net.Layer.All; } // roads and junctions
            else m_ToolRaycastSystem.typeMask = TypeMask.Terrain | TypeMask.Water;
        }

        protected override JobHandle OnUpdate(JobHandle deps)
        {
            applyMode = ApplyMode.Clear;
            applyAction.shouldBeEnabled = true;
            cancelAction.shouldBeEnabled = true;
            secondaryApplyAction.shouldBeEnabled = true;
            if (cancelAction.WasPressedThisFrame() || secondaryApplyAction.WasPressedThisFrame()) { End(); return deps; }
            bool ui = (m_ToolRaycastSystem.raycastFlags & (RaycastFlags.DebugDisable | RaycastFlags.UIDisable)) != 0;
            bool hit = GetRaycastResult(out Entity found, out RaycastHit ray) && !ui;
            float2 at = ray.m_HitPosition.xz;

            if (m_Mode == "pick")
            {
                // Stays on for more clicks; right click or Escape ends it.
                if (hit && applyAction.WasPressedThisFrame() && found != Entity.Null && !EntityManager.HasComponent<Owner>(found)
                    && (EntityManager.HasComponent<Game.Net.Edge>(found) || EntityManager.HasComponent<Game.Net.Node>(found)))
                    Selection.Pick(EntityManager, found);
                return deps;
            }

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
                // The split shows while dragging; a drawn outline is split from a simpler copy, every few frames.
                if (Models.HelpersOff) PreviewParts = null;
                else if (m_Mode != "freeform") PreviewParts = Split.Divide(Preview, m_Mode).parts;
                else if (++m_Frames % 10 == 0 && m_Path.Count >= 3) PreviewParts = Split.Divide(Shape.Simplify(m_Path, 4f, 64), m_Mode).parts;
            }
            if (!applyAction.WasReleasedThisFrame()) return deps;
            m_Drag = false;
            var drawn = Preview;
            Preview = null;
            PreviewParts = null;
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
            var picked = Selection.Current?.picked;
            if (picked != null && picked.Count > 0)
            {
                var pc = new Color(1f, 0.75f, 0.2f, 0.95f);
                foreach (var e in picked)
                {
                    if (!EntityManager.Exists(e)) continue;
                    if (EntityManager.HasComponent<Game.Net.Curve>(e)) buffer.DrawCurve(pc, EntityManager.GetComponentData<Game.Net.Curve>(e).m_Bezier, 4f);
                    else if (EntityManager.HasComponent<Game.Net.Node>(e)) buffer.DrawCircle(pc, EntityManager.GetComponentData<Game.Net.Node>(e).m_Position, 12f);
                }
                if (Selection.Current.shape == "picked") return; // its box is only for the checks, not drawn
            }
            var color = new Color(0.35f, 0.8f, 1f, 0.9f);
            var h = City.Sys<Game.Simulation.TerrainSystem>().GetHeightData();
            float3 At(float2 v) { var q = new float3(v.x, 0, v.y); q.y = Game.Simulation.TerrainUtils.SampleHeight(ref h, q); return q; }
            int step = math.max(1, p.Count / 256);
            float3 first = At(p[0]), last = first;
            for (int i = step; i < p.Count; i += step) { var q = At(p[i]); Line(last, q); last = q; }
            Line(last, first);
            // The numbered parts of a split build, thinner than the edge; a plan draws its own areas instead.
            var parts = m_Tool.Preview != null ? m_Tool.PreviewParts : Selection.Current?.parts;
            // A new selection shows its parts whatever plan is on the list; only the selection a running plan was made from leaves that to the plan.
            bool planned = m_Tool.Preview == null && Selection.Current != null && Selection.Current == PlanGame.PlannedFrom && Plans.Open;
            if (parts != null && !planned && !Models.HelpersOff)
            {
                var up = PlanOverlaySystem.Up();
                for (int k = 0; k < parts.Count; k++)
                {
                    var q = parts[k];
                    for (int i = 0, j = q.Count - 1; i < q.Count; j = i++) Line(At(q[j]), At(q[i]), 1.5f);
                    PlanOverlaySystem.Number(k + 1, Split.Centre(q), (a, b) => Line(At(a), At(b), 2f), up);
                }
            }

            void Line(float3 a, float3 b, float width = 3f)
            {
                if (math.distancesq(a.xz, b.xz) > 0.01f)
                    buffer.DrawLine(color, color, 0f, OverlayRenderSystem.StyleFlags.Projected, new Line3.Segment(a, b), width, new float2(1f, 1f));
            }
        }
    }
}

namespace CityMcp
{
    /// <summary>The hint beside the mouse while the selection or Pick tool is open, as the game's own tools show one: the cursor itself does not change.</summary>
    public partial class SelectTooltipSystem : Game.UI.Tooltip.TooltipSystemBase
    {
        private Game.Tools.ToolSystem m_Tools;
        private SelectToolSystem m_Select;
        private Game.UI.Tooltip.StringTooltip m_Hint;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Tools = World.GetOrCreateSystemManaged<Game.Tools.ToolSystem>();
            m_Select = World.GetOrCreateSystemManaged<SelectToolSystem>();
            m_Hint = new Game.UI.Tooltip.StringTooltip { path = "cityMcpSelect" };
        }

        protected override void OnUpdate()
        {
            if (m_Tools.activeTool != m_Select) return;
            string hint = m_Select.Hint;
            if (string.IsNullOrEmpty(hint)) return;
            m_Hint.value = Game.UI.Localization.LocalizedString.Value(hint);
            AddMouseTooltip(m_Hint);
        }
    }
}
