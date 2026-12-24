using System.Collections.Generic;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>Which open road ends are the two carriageways of one highway. No game types, so it is tested outside the game.</summary>
    internal static class EndPairs
    {
        /// <summary>The widest gap between two carriageways, as build_highway's own limit.</summary>
        private const float kGap = 100f;

        /// <summary>away: from the road into the open. leaves: the traffic runs out of the road there. single: one end of a two-way road, which needs no partner.</summary>
        public struct End { public float3 at; public float2 away; public bool leaves, single; }

        /// <summary>
        /// For each end the index of its partner, or -1. hand: 1 where traffic keeps right, -1 where it keeps left. Side by side with a second
        /// highway the nearest end is often the neighbour's, so the side of the road counts: whoever drives out has those who come in on the
        /// inner side.
        /// </summary>
        public static int[] Match(IList<End> ends, float hand)
        {
            var r = new int[ends.Count];
            for (int i = 0; i < r.Length; i++) r[i] = -1;
            for (;;)
            {
                int a = -1, b = -1; float near = kGap;
                for (int i = 0; i < r.Length; i++)
                {
                    if (r[i] >= 0 || ends[i].single || !ends[i].leaves) continue;
                    for (int k = 0; k < r.Length; k++)
                    {
                        if (r[k] >= 0 || ends[k].single || ends[k].leaves || math.dot(ends[i].away, ends[k].away) < 0.9f) continue;
                        float3 v = ends[k].at - ends[i].at;
                        float side = -hand * math.dot(v.xz, Layout.Right(ends[i].away)), along = math.abs(math.dot(v.xz, ends[i].away));
                        if (side < 3f || along > math.max(20f, side) || math.abs(v.y) > 12f) continue;
                        float d = math.length(v.xz) + along; // side by side is better than one behind the other
                        if (d < near) { near = d; a = i; b = k; }
                    }
                }
                if (a < 0) return r;
                r[a] = b; r[b] = a;
            }
        }

        public static double Heading(float2 d) => System.Math.Round((math.degrees(math.atan2(d.x, d.y)) + 360f) % 360f) % 360.0;
    }
}
