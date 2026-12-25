using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Colossal.Mathematics;
using Colossal.UI.Binding;
using Game;
using Game.Rendering;
using Game.Simulation;
using Game.Tools;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace CityMcp
{
    /// <summary>Shift+click on the map while the text box is in use: the window writes "Point A x, z" into the prompt. The window lays an invisible
    /// sheet over the map while Shift is down, so the click does not reach the game's own tools; the place under the mouse is worked out here.</summary>
    internal sealed class MapPoint
    {
        /// <summary>Whether Shift is down in a city. The game's browser does not surely report a lone Shift, so it is read here.</summary>
        public readonly ValueBinding<bool> shift = new ValueBinding<bool>("cityMcp", "shift", false);
        /// <summary>The last point as "number:x, z". The number makes a second click on the same spot count too.</summary>
        public readonly ValueBinding<string> point = new ValueBinding<string>("cityMcp", "point", "");
        /// <summary>The names to draw over the map: [["Point A", left %, top %, sent], ...]. The rings are drawn by MarkOverlaySystem.</summary>
        public readonly ValueBinding<string> marks = new ValueBinding<string>("cityMcp", "marks", "[]");
        /// <summary>The marked places, on the ground or on the water above it.</summary>
        public static readonly List<(string name, float3 at, bool sent, bool wet)> Now = new List<(string, float3, bool, bool)>();
        /// <summary>How many points are marked, also those off the screen: the window shows Clear markers.</summary>
        public readonly ValueBinding<int> marked = new ValueBinding<int>("cityMcp", "marked", 0);
        private int m_Count;
        private float m_Next;

        public void Tick()
        {
            var k = Keyboard.current;
            shift.Update(k != null && k.shiftKey.isPressed && Application.isFocused && MainThreadSystem.InCity);
            float now = Time.realtimeSinceStartup;
            if (now >= m_Next)
            {
                m_Next = now + 0.2f;
                Now.Clear();
                if (!MainThreadSystem.InCity) Chat.Unmark();
                else
                {
                    var all = Chat.Marks();
                    if (all.Count > 0) Place(all);
                }
            }
            marked.Update(Now.Count);
            marks.Update(Labels());
        }

        public void Clear() { Chat.ClearMarks(); m_Next = 0f; }

        private static void Place(List<MapMarks.Mark> all)
        {
            var ground = City.Sys<TerrainSystem>().GetHeightData();
            var water = City.Sys<WaterSystem>().GetSurfaceData(out var deps);
            deps.Complete();
            if (!ground.isCreated || !water.isCreated) return; // just after a city has loaded
            foreach (var m in all)
            {
                var p = new float3(m.x, 0, m.z);
                p.y = WaterUtils.SampleHeight(ref water, ref ground, p, out float depth);
                Now.Add((m.name, p, m.sent, depth >= 0.2f));
            }
        }

        /// <summary>Where each name is on the screen now, for the window's browser: it follows the camera, so this runs each frame.</summary>
        private static string Labels()
        {
            var cam = Now.Count > 0 ? Camera.main : null;
            if (cam == null) return "[]";
            var parts = new List<string>();
            foreach (var (name, at, sent, _) in Now)
            {
                var v = cam.WorldToViewportPoint(at);
                if (v.z <= 0f || v.x < -0.05f || v.x > 1.05f || v.y < -0.05f || v.y > 1.05f) continue; // behind the camera, or off the screen
                parts.Add(string.Format(CultureInfo.InvariantCulture, "[\"{0}\",{1:0.00},{2:0.00},{3}]", name, v.x * 100f, (1f - v.y) * 100f, sent ? 1 : 0));
            }
            return "[" + string.Join(",", parts) + "]";
        }

        public void Click()
        {
            if (!MainThreadSystem.InCity || !(UnderMouse() is float2 at)) return; // the sky, or outside the map
            point.Update(++m_Count + ":" + string.Format(CultureInfo.InvariantCulture, "{0:0}, {1:0}", Whole(at.x), Whole(at.y)));
        }

        private static int Whole(float v) => (int)math.round(v); // never "-0"

        /// <summary>Where the mouse points: the ground, or the water's surface above it. x, z as in the tools.</summary>
        private static float2? UnderMouse()
        {
            var cam = Camera.main;
            if (cam == null) return null;
            Line3.Segment line = ToolRaycastSystem.CalculateRaycastLine(cam);
            var ground = City.Sys<TerrainSystem>().GetHeightData();
            float t = 2f;
            if (TerrainUtils.Raycast(ref ground, line, false, out float land, out _, out _)) t = land;
            var depths = City.Sys<WaterSystem>().GetSurfaceData(out var deps);
            deps.Complete();
            // The game's water grid also covers dry land, as a coarser copy of the ground, so a hit counts only where there is water.
            var water = new WaterSurfacesData(depths, default, false);
            if (WaterUtils.Raycast(ref water, ref ground, line, false, out float wet, out _) && WaterUtils.SampleDepth(ref depths, MathUtils.Position(line, wet)) > 0.2f) t = math.min(t, wet);
            return t > 1f ? (float2?)null : MathUtils.Position(line, t).xz;
        }
    }

    /// <summary>A ring and a dot at each marked point: blue while it is in the text box, yellow while the agent works with it, as the areas of a plan.</summary>
    public partial class MarkOverlaySystem : GameSystemBase
    {
        private OverlayRenderSystem m_Overlay;

        protected override void OnCreate() { base.OnCreate(); m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>(); }

        protected override void OnUpdate()
        {
            if (MapPoint.Now.Count == 0 || !MainThreadSystem.InCity) return;
            var cam = Camera.main;
            if (cam == null) return;
            float3 eye = cam.transform.position;
            var buffer = m_Overlay.GetBuffer(out var deps);
            deps.Complete();
            foreach (var (_, at, sent, wet) in MapPoint.Now)
            {
                var color = sent ? new Color(1f, 0.8f, 0.2f, 0.95f) : new Color(0.35f, 0.8f, 1f, 0.95f);
                float size = math.clamp(math.distance(eye, at) * 0.025f, 8f, 160f); // about as large on the screen from near and far
                // As the game's own circles: over water flat at the height of its surface, on land laid onto the ground, so that a slope hides no part.
                var style = wet ? (OverlayRenderSystem.StyleFlags)0 : OverlayRenderSystem.StyleFlags.Projected;
                var north = new float2(0f, 1f);
                buffer.DrawCircle(color, new Color(color.r, color.g, color.b, 0f), size * 0.12f, style, north, at, size);
                buffer.DrawCircle(color, color, 0f, style, north, at, size * 0.2f);
            }
        }
    }
}
