using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;

namespace CityMcp
{
    /// <summary>The open ends of highways: where they are, which way they point, and which two belong together. Main thread only.</summary>
    internal static class OpenEnds
    {
        private static EntityManager EM => City.EM;

        internal sealed class End { public Entity node, edge; public float3 at; public float2 away; public bool leaves; public RoadKind kind; }

        /// <summary>The end of the only road at a node, or null when it is not an open end.</summary>
        internal static End At(Entity n)
        {
            if (!Courses.Alive(n) || !EM.HasComponent<Node>(n) || EM.HasComponent<Game.Net.OutsideConnection>(n)) return null;
            var roads = Courses.Ends(n);
            if (roads.Count != 1 || !EM.HasComponent<Curve>(roads[0])) return null;
            var e = roads[0]; bool end = EM.GetComponentData<Edge>(e).m_End == n;
            var c = EM.GetComponentData<Curve>(e).m_Bezier;
            return new End { node = n, edge = e, at = EM.GetComponentData<Node>(n).m_Position, away = Layout.Tangent(c, end ? 1f : 0f) * (end ? 1f : -1f), leaves = end, kind = RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab) };
        }

        /// <summary>The open ends of these roads.</summary>
        internal static List<End> Of(IEnumerable<Entity> roads)
        {
            var seen = new HashSet<Entity>(); var r = new List<End>();
            foreach (var e in roads)
            {
                var d = EM.GetComponentData<Edge>(e);
                foreach (var n in new[] { d.m_Start, d.m_End }) if (seen.Add(n)) { var x = At(n); if (x != null) r.Add(x); }
            }
            return r;
        }

        /// <summary>The highway segments in a rectangle, not parts of buildings.</summary>
        internal static List<Entity> Highways(Bounds2 box)
        {
            var r = new List<Entity>();
            using (var near = City.Nets(box))
                foreach (var e in near)
                    if (Courses.Alive(e) && EM.HasComponent<Edge>(e) && EM.HasComponent<Curve>(e) && !EM.HasComponent<Owner>(e) && RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab).highway) r.Add(e);
            return r;
        }

        /// <summary>For each end the index of the other carriageway's, or -1.</summary>
        internal static int[] Pairs(List<End> ends) => EndPairs.Match(ends.Select(x => new EndPairs.End { at = x.at, away = x.away, leaves = x.leaves, single = !x.kind.oneway }).ToList(), City.Sys<CityConfigurationSystem>().leftHandTraffic ? -1f : 1f);

        /// <summary>The open highway ends in a rectangle, two carriageways of one road as one. A lone one-way end has only keyLeave or only keyEnter.</summary>
        internal static List<Mouth> In(Bounds2 box)
        {
            // With room around it: the other half of a pair can lie just outside.
            var ends = Of(Highways(new Bounds2(box.min - 110f, box.max + 110f)));
            var pairs = Pairs(ends);
            var r = new List<Mouth>();
            for (int i = 0; i < ends.Count; i++)
            {
                var a = ends[i]; var b = pairs[i] >= 0 ? ends[pairs[i]] : null;
                if (b != null && !a.leaves) continue; // told with its partner
                var m = new Mouth { leave = a.at, enter = (b ?? a).at, dir = b == null ? a.away : math.normalizesafe(a.away + b.away, a.away), highway = a.kind.highway, pair = b != null, lanes = a.kind.lanes };
                if (!a.kind.oneway) { m.keyLeave = a.node; m.keyEnter = a.node; }
                else { if (a.leaves) m.keyLeave = a.node; else m.keyEnter = a.node; if (b != null) m.keyEnter = b.node; }
                if (MathUtils.Intersect(box, m.leave.xz) || MathUtils.Intersect(box, m.enter.xz)) r.Add(m);
            }
            return r;
        }

        /// <summary>The same within reach of a place, the nearest first.</summary>
        internal static List<Mouth> Near(float2 at, float reach) =>
            In(new Bounds2(at - reach, at + reach)).Where(m => Off(m, at) <= reach).OrderBy(m => Off(m, at)).ToList();

        private static float Off(Mouth m, float2 at) => math.min(math.distance(m.At, at), math.min(math.distance(m.leave.xz, at), math.distance(m.enter.xz, at)));

        /// <summary>What stands at a place instead of an open highway end, for an error that says what to do.</summary>
        internal static string None(float2 at, float reach)
        {
            string s = $"There is no open highway end within {reach:0} m of {at.x:0},{at.y:0}. ";
            var far = Near(at, 1500f).FirstOrDefault();
            if (far != null) s += $"The nearest is at {far.At.x:0},{far.At.y:0}, {math.distance(far.At, at):0} m away, and points to {EndPairs.Heading(far.dir):0} degrees. ";
            Entity best = Entity.Null; float near = 300f, t = 0f;
            foreach (var e in Highways(new Bounds2(at - near, at + near))) { float d = MathUtils.Distance(EM.GetComponentData<Curve>(e).m_Bezier.xz, at, out float x); if (d < near) { near = d; best = e; t = x; } }
            if (best != Entity.Null) s += $"The highway {Fmt.Id(best)} runs past there, {near:0} m away at t {t:0.00}: place_interchange puts a junction on it, and leave_highway or join_highway a ramp. ";
            else if (far == null) s += "No highway is near either: give the place as a point of the road instead. ";
            return s.Trim();
        }

        /// <summary>Whether the highway behind an open end comes out of an interchange: a node with ramps within 500 m.</summary>
        internal static bool AtInterchange(Entity node, Entity edge)
        {
            float far = 0f;
            for (int guard = 0; guard < 40 && far < 500f; guard++)
            {
                far += MathUtils.Length(EM.GetComponentData<Curve>(edge).m_Bezier.xz);
                var d = EM.GetComponentData<Edge>(edge);
                node = d.m_Start == node ? d.m_End : d.m_Start;
                var all = Courses.Ends(node);
                if (all.Count > 2) return true;
                if (all.Count < 2) return false;
                edge = all[0] == edge ? all[1] : all[0];
            }
            return false;
        }

        /// <summary>
        /// The ends that a build leaves, for its answer: where the next road can go on, which way it points and which two belong together, so
        /// that the agent need not look again. roads: all roads there, so 1 is open and more is joined.
        /// </summary>
        internal static List<object> Tell(List<Entity> nodes)
        {
            var open = nodes.Select(At).ToList();
            var known = open.Where(x => x != null && x.kind.road).ToList();
            var pairs = Pairs(known);
            var number = new Dictionary<Entity, int>(); int n = 0;
            for (int i = 0; i < known.Count; i++) if (pairs[i] > i) { number[known[i].node] = ++n; number[known[pairs[i]].node] = n; }
            var r = new List<object>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var p = EM.GetComponentData<Node>(nodes[i]).m_Position; var x = open[i];
                r.Add(new
                {
                    id = Fmt.Id(nodes[i]), pos = Fmt.XZ(p), y = Fmt.R(p.y), roads = EM.HasBuffer<ConnectedEdge>(nodes[i]) ? EM.GetBuffer<ConnectedEdge>(nodes[i], true).Length : 1,
                    heading_deg = x == null ? (double?)null : EndPairs.Heading(x.away), traffic = x == null || !x.kind.oneway ? null : x.leaves ? "out" : "in", pair = number.TryGetValue(nodes[i], out int k) ? k : (int?)null
                });
            }
            return r;
        }
    }
}
