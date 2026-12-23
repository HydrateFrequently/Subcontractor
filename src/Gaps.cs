using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// The check of a split build's area for streets that stop short: an open road end that points at a road or junction close ahead, on either side of
    /// the area's border, should have joined it. No game types, so it can be tested outside the game (the game test of 2026-12-23 left four such gaps
    /// of 22 to 38 m between two areas).
    /// </summary>
    public static class Gaps
    {
        /// <summary>How far ahead of an open end a road counts as one it should have joined.</summary>
        public const float Reach = 50f;
        /// <summary>Roughly straight ahead: within 35 degrees of the end's direction.</summary>
        private const float Cone = 0.82f;
        /// <summary>Closer than this, the end is taken as joined (the game snaps within a few metres).</summary>
        private const float Touching = 1.5f;

        /// <summary>An open road end: where it is, the way the road points out of it, the road it belongs to, and whether this area's job built it.</summary>
        public struct End { public string id, road; public float2 at, dir; public bool mine; }

        /// <summary>A road as points along its middle line, a few metres apart.</summary>
        public struct Road { public string id; public float2[] pts; public bool mine; }

        public struct Gap { public string end, road; public float2 at, to; public float dist; }

        /// <summary>The gaps around an area: open ends within Reach of the area that point at a road close ahead, where the end or that road was built by this area's job.</summary>
        public static List<Gap> Find(IList<float2> area, IList<End> ends, IList<Road> roads)
        {
            var gaps = new List<Gap>();
            foreach (var e in ends)
            {
                if (!Shape.Within(area, e.at, Reach)) continue;
                var dir = math.lengthsq(e.dir) > 0 ? math.normalize(e.dir) : float2.zero;
                if (math.lengthsq(dir) == 0) continue;
                Gap? best = null;
                foreach (var r in roads)
                {
                    if (r.id == e.road || !(e.mine || r.mine) || r.pts == null) continue;
                    foreach (var q in r.pts)
                    {
                        var v = q - e.at;
                        float d = math.length(v);
                        if (d <= Touching) { best = null; goto joined; } // this road meets the end: not a gap
                        if (d > Reach || math.dot(v / d, dir) < Cone) continue;
                        if (best == null || d < best.Value.dist) best = new Gap { end = e.id, road = r.id, at = e.at, to = q, dist = d };
                    }
                }
                if (best != null) gaps.Add(best.Value);
                joined:;
            }
            return gaps.OrderBy(g => g.dist).ToList();
        }

        /// <summary>The problem text for the area's check, or null.</summary>
        public static string Text(List<Gap> gaps)
        {
            if (gaps.Count == 0) return null;
            return $"{gaps.Count} street{(gaps.Count == 1 ? "" : "s")} stop{(gaps.Count == 1 ? "s" : "")} short of a road ahead instead of joining it: "
                + string.Join("; ", gaps.Take(6).Select(g => $"the end {g.end} at {g.at.x:0},{g.at.y:0} is {g.dist:0} m from road {g.road} at {g.to.x:0},{g.to.y:0}"))
                + (gaps.Count > 6 ? $", and {gaps.Count - 6} more" : "") + ". Join each with a street that ends on that road.";
        }

        /// <summary>A main road of the plan that ends inside the plan, not at a junction: it should run on to a junction or to the outer edge.</summary>
        public static bool LooseMainEnd(IList<float2> outer, float2 at, int roadsThere) => roadsThere < 3 && outer != null && Shape.Contains(outer, at) && Shape.ToBorder(outer, at) > Reach;
    }
}
