using System.Globalization;
using Colossal.Mathematics;
using Colossal.UI.Binding;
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
        private int m_Count;

        public void Tick()
        {
            var k = Keyboard.current;
            shift.Update(k != null && k.shiftKey.isPressed && Application.isFocused && MainThreadSystem.InCity);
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
            if (TerrainUtils.Raycast(ref ground, line, false, out float land, out _)) t = land;
            var water = City.Sys<WaterSystem>().GetSurfaceData(out var deps);
            deps.Complete();
            if (WaterUtils.Raycast(ref water, ref ground, line, false, out float wet)) t = math.min(t, wet);
            return t > 1f ? (float2?)null : MathUtils.Position(line, t).xz;
        }
    }
}
