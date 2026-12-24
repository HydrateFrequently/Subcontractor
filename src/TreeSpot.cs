using Colossal.Mathematics;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>Whether a tree stands on a road's surface. Apart from Trees.cs so that it can be tested without the game.</summary>
    internal static class TreeSpot
    {
        /// <summary>How far a tree may stand below or above the road and still be on it, in metres. A bridge higher up leaves the trees below.</summary>
        private const float kBelow = 6f, kAbove = 3f;

        /// <summary>True when the point is on the road's surface: within half its width of the curve, and near its height there.</summary>
        public static bool OnRoad(Bezier4x3 c, float width, float3 p)
        {
            float d = MathUtils.Distance(c.xz, p.xz, out float t);
            if (d > width / 2f) return false;
            float y = MathUtils.Position(c, t).y;
            return y - p.y <= kBelow && p.y - y <= kAbove;
        }

    }
}
