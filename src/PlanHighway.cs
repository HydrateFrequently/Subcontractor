using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;

namespace CityMcp
{
    /// <summary>The game's side of a plan's highway pieces (Plans.Area.highway): what a piece's helper must know, and the check after it.</summary>
    internal static class PlanHighway
    {
        private static EntityManager EM => City.EM;
        private const float kGap = 100f;

        private sealed class End { public Entity node; public float3 at; public float2 away; public bool leaves; public string prefab; }

        private static List<float2> F(List<double[]> p) => p.Select(q => new float2((float)q[0], (float)q[1])).ToList();

        /// <summary>The highway segments in an outline, not parts of buildings.</summary>
        private static List<Entity> Highways(List<float2> area)
        {
            Shape.Bounds(area, out var lo, out var hi);
            var r = new List<Entity>();
            using (var near = City.Nets(new Bounds2(lo, hi)))
                foreach (var e in near)
                    if (Courses.Alive(e) && EM.HasComponent<Edge>(e) && EM.HasComponent<Curve>(e) && !EM.HasComponent<Owner>(e)
                        && Shape.Within(area, MathUtils.Position(EM.GetComponentData<Curve>(e).m_Bezier.xz, 0.5f), 50f) && RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab).highway) r.Add(e);
            return r;
        }

        private static List<End> OpenEnds(List<Entity> roads)
        {
            var r = new List<End>();
            foreach (var e in roads)
            {
                var d = EM.GetComponentData<Edge>(e);
                var c = EM.GetComponentData<Curve>(e).m_Bezier;
                foreach (bool end in new[] { false, true })
                {
                    var n = end ? d.m_End : d.m_Start;
                    if (EM.HasComponent<Game.Net.OutsideConnection>(n) || Courses.Ends(n).Count != 1) continue;
                    r.Add(new End { node = n, at = EM.GetComponentData<Node>(n).m_Position, away = Layout.Tangent(c, end ? 1f : 0f) * (end ? 1f : -1f), leaves = end, prefab = City.PrefabOf(e) });
                }
            }
            return r;
        }

        /// <summary>For the brief: the highway at each point of the piece, and the open highway ends in reach, so that its helper need not search.</summary>
        public static object Contents(Plans.Area a)
        {
            var roads = Highways(F(a.points));
            var at = new JArray();
            foreach (var p in F(a.along))
            {
                Entity best = Entity.Null; float near = 200f, where = 0f;
                foreach (var e in roads) { float d = MathUtils.Distance(EM.GetComponentData<Curve>(e).m_Bezier.xz, p, out float t); if (d < near) { near = d; best = e; where = t; } }
                at.Add(best == Entity.Null ? new JObject { ["point"] = new JArray(Fmt.R(p.x), Fmt.R(p.y)), ["highway"] = null }
                    : new JObject { ["point"] = new JArray(Fmt.R(p.x), Fmt.R(p.y)), ["highway"] = Fmt.Id(best), ["t"] = Math.Round(where, 2), ["prefab"] = City.PrefabOf(best), ["off_m"] = Math.Round(near) });
            }
            var ends = new JArray(OpenEnds(roads).Take(30).Select(x => new JObject
            {
                ["id"] = Fmt.Id(x.node), ["at"] = new JArray(Fmt.R(x.at.x), Fmt.R(x.at.z)), ["y"] = Fmt.R(x.at.y), ["points_to_deg"] = Math.Round((math.degrees(math.atan2(x.away.x, x.away.y)) + 360f) % 360f),
                ["traffic"] = x.leaves ? "out of this end" : "into this end", ["prefab"] = x.prefab
            }));
            return new JObject { ["at"] = at, ["open_highway_ends"] = ends };
        }

        /// <summary>An interchange stands on a highway: null when there is one within reach of its place, otherwise what is missing.</summary>
        public static string NotYet(Plans.Area a)
        {
            var p = F(a.along)[0];
            foreach (var e in Highways(F(a.points))) if (MathUtils.Distance(EM.GetComponentData<Curve>(e).m_Bezier.xz, p, out float _) < 300f) return null;
            return $"there is no highway within 300 m of {p.x:0},{p.y:0} yet. The piece that builds it must be done first.";
        }

        /// <summary>The check after a piece, without AI: highway ends left just short of each other, traffic that runs head-on, and roads through a highway. Null when fine.</summary>
        public static string Check(Plans.Area a, IReadOnlyCollection<string> made)
        {
            var roads = Highways(F(a.points));
            var mine = new HashSet<string>(made);
            var touched = new HashSet<Entity>();
            foreach (var e in roads) if (mine.Contains(Fmt.Id(e))) { var d = EM.GetComponentData<Edge>(e); touched.Add(d.m_Start); touched.Add(d.m_End); }
            foreach (var n in touched)
            {
                int into = 0, from = 0, wideIn = 0, wideOut = 0, other = 0;
                var ends = Courses.Ends(n);
                foreach (var e in ends)
                {
                    var k = RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab);
                    if (!k.highway || !k.oneway) { if (k.road) other++; continue; }
                    if (EM.GetComponentData<Edge>(e).m_End == n) { into++; if (k.lanes > 1) wideIn++; } else { from++; if (k.lanes > 1) wideOut++; }
                }
                var p = EM.GetComponentData<Node>(n).m_Position;
                if (other == 0 && ends.Count > 1 && (into == 0 || from == 0)) return $"at {p.x:0},{p.z:0} (node {Fmt.Id(n)}) one-way highways meet with traffic in opposite directions, so nobody can drive on.";
                if (other > 0 && wideIn > 0 && wideOut > 0) return $"at {p.x:0},{p.z:0} (node {Fmt.Id(n)}) a road crosses the highway at the same level. It must go over or under it.";
            }
            var open = OpenEnds(roads);
            foreach (var x in open.Where(x => touched.Contains(x.node)))
                foreach (var y in open)
                    if (y.node != x.node && math.dot(x.away, y.away) < -0.5f && math.distance(x.at.xz, y.at.xz) < kGap && math.dot(y.at.xz - x.at.xz, x.away) > 0f)
                        return $"two highway ends stop {math.distance(x.at.xz, y.at.xz):0} m short of each other at {x.at.x:0},{x.at.z:0} (nodes {Fmt.Id(x.node)} and {Fmt.Id(y.node)}). Join them.";
            return null;
        }
    }
}
