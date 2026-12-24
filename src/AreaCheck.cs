using System.Collections.Generic;
using Colossal.Mathematics;
using Game.Buildings;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    /// <summary>
    /// Finds the first part of a preview that is outside the player's area. Reads what the game will really build or remove, not what was asked for.
    /// Roads: the planned courses. Neighbour roads that the game only splits or joins at a connection are not counted.
    /// </summary>
    internal readonly struct AreaCheck
    {
        private const float kSlack = 1f, kCleared = 8f;
        private readonly EntityManager m_EM;
        private readonly List<float2> m_Area;
        private readonly BuildOp m_Op;
        /// <summary>A split build's area: a road may run this far past the edge when it ends on an existing junction, road or road end. 0 elsewhere.</summary>
        private readonly float m_Edge;

        public AreaCheck(EntityManager em, List<float2> area, BuildOp op, float edge = 0f) { m_EM = em; m_Area = area; m_Op = op; m_Edge = edge; }

        private bool Has<T>(Entity e) where T : unmanaged, IComponentData => m_EM.HasComponent<T>(e);
        private T Get<T>(Entity e) where T : unmanaged, IComponentData => m_EM.GetComponentData<T>(e);

        /// <summary>Error text, or null when everything is inside.</summary>
        public string Run(EntityQuery definitions, EntityQuery temps, EntityQuery? warned = null)
        {
            float2? at = null;
            bool seen = false, gone = false;
            bool stamp = m_Op.kind == OpKind.Object && m_EM.HasComponent<AssetStampData>(m_Op.prefab); // its roads must be inside too
            if (m_Op.kind == OpKind.Net || m_Op.kind == OpKind.Replace || m_Op.kind == OpKind.Bulldoze || m_Op.kind == OpKind.Service || m_Op.kind == OpKind.Reshape || m_Op.kind == OpKind.Courses || stamp)
                using (var all = definitions.ToEntityArray(Allocator.Temp))
                    foreach (var e in all)
                    {
                        if (!Has<NetCourse>(e) || Has<OwnerDefinition>(e) && !stamp) continue; // parts of a building are covered by its lot
                        var d = Get<CreationDefinition>(e);
                        bool removed = (d.m_Flags & CreationFlags.Delete) != 0;
                        if (m_Op.kind == OpKind.Bulldoze ? !removed : (m_Op.kind == OpKind.Net || m_Op.kind == OpKind.Courses) && d.m_Original != Entity.Null && !removed) continue;
                        seen = true;
                        if (m_Op.spot != null) at = Shape.Within(m_Area, m_Op.spot.Value, kSlack) ? null : m_Op.spot; // one end of a segment: only that junction changes
                        else { var c = Get<NetCourse>(e); var p = Curve(c.m_Curve.xz); if (p != null && m_Edge > 0f && Joins(c)) p = null; at = at ?? p; }
                    }
            if (m_Op.kind == OpKind.Move) at = at ?? Footprint(m_Op.target, kSlack);
            using (var all = temps.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    if (at != null) break;
                    var t = Get<Temp>(e);
                    if ((t.m_Flags & TempFlags.Cancel) != 0) continue;
                    if (m_EM.HasBuffer<Cell>(e) && Has<Block>(e))
                    {
                        if (m_Op.kind == OpKind.Zone) { seen = true; at = Cells(e); }
                        continue;
                    }
                    if (Has<Game.Areas.Area>(e) && m_EM.HasBuffer<Game.Areas.Node>(e))
                    {
                        if ((Get<Game.Areas.Area>(e).m_Flags & Game.Areas.AreaFlags.Slave) != 0) continue;
                        // A changed area counts with its old and its new outline. A building brings its work area along, also when it moves or goes away.
                        bool counts = m_Op.kind == OpKind.Area || Has<Game.Areas.Lot>(e) && (m_Op.kind == OpKind.Object && (t.m_Flags & TempFlags.Create) != 0 || m_Op.kind == OpKind.Bulldoze && (t.m_Flags & TempFlags.Delete) != 0 || m_Op.kind == OpKind.Move);
                        if (!counts) continue;
                        seen = true;
                        at = Outline(e) ?? (m_Op.kind == OpKind.Area && t.m_Original != Entity.Null ? Outline(t.m_Original) : null);
                        continue;
                    }
                    if (m_EM.HasBuffer<Game.Routes.RouteWaypoint>(e))
                    {
                        if (m_Op.kind != OpKind.Line) continue;
                        seen = true;
                        at = Stops(e) ?? (t.m_Original != Entity.Null ? Stops(t.m_Original) : null);
                        continue;
                    }
                    if (!Has<Transform>(e) || !Has<PrefabRef>(e)) continue;
                    bool building = Has<Building>(e);
                    if ((t.m_Flags & TempFlags.Delete) != 0)
                    {
                        if (!building && Has<Owner>(e) && !(m_Op.kind == OpKind.Bulldoze && m_Op.entities.Contains(t.m_Original))) continue; // parts of something else; extensions that were asked for count
                        seen = true;
                        at = Footprint(e, building || m_Op.kind == OpKind.Bulldoze ? kSlack : kCleared);
                        gone = at != null && building && m_Op.kind != OpKind.Bulldoze;
                        continue;
                    }
                    bool mine = m_Op.kind == OpKind.Move ? t.m_Original == m_Op.target
                        : (m_Op.kind == OpKind.Object || m_Op.kind == OpKind.Upgrade) && (t.m_Flags & TempFlags.Create) != 0 && (Get<PrefabRef>(e).m_Prefab == m_Op.prefab || m_Op.kind == OpKind.Object && !Has<Owner>(e)); // the game may choose a variant
                    if (mine) { seen = true; at = Footprint(e, kSlack); }
                }
            // Buildings that the new road touches are not in the preview: the game marks them with Warning and deletes them when it applies the change.
            if (at == null && warned != null && m_Op.kind != OpKind.Bulldoze)
                using (var all = warned.Value.ToEntityArray(Allocator.Temp))
                    foreach (var e in all)
                    {
                        if (!Has<Transform>(e) || !Has<PrefabRef>(e)) continue;
                        at = Footprint(e, kSlack);
                        if (at != null) { gone = true; break; }
                    }
            if (at != null && gone && m_Edge > 0f) return Outside(at.Value);
            if (at != null) return m_Edge > 0f
                ? $"OutsideYourArea at {at.Value.x:0},{at.Value.y:0}: only your area of the plan is yours. A road may cross its edge only to end on an existing junction, road or road end up to {m_Edge:0} m past it."
                : $"OutsideSelectedArea at {at.Value.x:0},{at.Value.y:0}: the player wants changes only inside the selected area";
            // Nothing recognised: refuse, because the place of the change is not known.
            return seen ? null : m_Edge > 0f ? "OutsideYourArea: the place of this change could not be checked against your area of the plan" : "OutsideSelectedArea: the place of this change could not be checked against the selected area";
        }

        /// <summary>A helper's road would demolish a building outside its area, such as in the strip where it may join a road. Nothing was built.</summary>
        internal static string Outside(float2 at) => Plans.ZonedOutside(at.x, at.y);

        /// <summary>Every part of the road outside the area is within m_Edge of it and of an end that joins a road that exists already.</summary>
        private bool Joins(NetCourse c)
        {
            var b = c.m_Curve.xz;
            var em = m_EM;
            bool Real(Entity x) => x != Entity.Null && em.Exists(x) && !em.HasComponent<Temp>(x);
            bool aJoin = Real(c.m_StartPosition.m_Entity), dJoin = Real(c.m_EndPosition.m_Entity);
            if (!aJoin && !dJoin) return false;
            float length = math.distance(b.a, b.b) + math.distance(b.b, b.c) + math.distance(b.c, b.d);
            int n = math.clamp((int)math.ceil(length / 2f), 1, 2000);
            for (int i = 0; i <= n; i++)
            {
                var q = MathUtils.Position(b, i / (float)n);
                if (Shape.Within(m_Area, q, kSlack)) continue;
                if (!Shape.Within(m_Area, q, m_Edge)) return false;
                if (!(aJoin && math.distance(q, b.a) <= m_Edge + 1f) && !(dJoin && math.distance(q, b.d) <= m_Edge + 1f)) return false;
            }
            return true;
        }

        private float2? Curve(Bezier4x2 b)
        {
            float length = math.distance(b.a, b.b) + math.distance(b.b, b.c) + math.distance(b.c, b.d); // never shorter than the curve
            int n = math.clamp((int)math.ceil(length / 2f), 1, 2000);
            for (int i = 0; i <= n; i++) { var p = MathUtils.Position(b, i / (float)n); if (!Shape.Within(m_Area, p, kSlack)) return p; }
            return null;
        }

        /// <summary>The border of a building's lot, or the position of anything else.</summary>
        private float2? Footprint(Entity e, float slack)
        {
            var t = Get<Transform>(e);
            var prefab = Get<PrefabRef>(e).m_Prefab;
            int2 lot = Has<BuildingData>(prefab) ? Get<BuildingData>(prefab).m_LotSize : Has<BuildingExtensionData>(prefab) ? Get<BuildingExtensionData>(prefab).m_LotSize : default;
            float2 centre = t.m_Position.xz;
            if (math.any(lot <= 0)) return Shape.Within(m_Area, centre, slack) ? (float2?)null : centre;
            float2 x = math.rotate(t.m_Rotation, new float3(lot.x * 4f, 0, 0)).xz, z = math.rotate(t.m_Rotation, new float3(0, 0, lot.y * 4f)).xz;
            float2 a = centre - x - z, b = centre + x - z, c = centre + x + z, d = centre - x + z;
            return Shape.Leaves(m_Area, a, b, slack) ?? Shape.Leaves(m_Area, b, c, slack) ?? Shape.Leaves(m_Area, c, d, slack) ?? Shape.Leaves(m_Area, d, a, slack);
        }

        private float2? Outline(Entity area)
        {
            var l = Areas.Ring(area);
            for (int i = 0, j = l.Count - 1; i < l.Count; j = i++) { var p = Shape.Leaves(m_Area, l[j], l[i], kSlack); if (p != null) return p; }
            return null;
        }

        /// <summary>Only the stops: the way between them follows roads that exist already.</summary>
        private float2? Stops(Entity line)
        {
            foreach (var w in m_EM.GetBuffer<Game.Routes.RouteWaypoint>(line, true))
            {
                if (!Has<Game.Routes.Position>(w.m_Waypoint)) continue;
                var p = Get<Game.Routes.Position>(w.m_Waypoint).m_Position.xz;
                if (!Shape.Within(m_Area, p, kSlack)) return p;
            }
            return null;
        }

        private float2? Cells(Entity e)
        {
            var block = Get<Block>(e);
            var cells = m_EM.GetBuffer<Cell>(e, true);
            for (int y = 0; y < block.m_Size.y; y++)
                for (int x = 0; x < block.m_Size.x; x++)
                {
                    if ((cells[y * block.m_Size.x + x].m_State & CellFlags.Selected) == 0) continue;
                    var p = ZoneUtils.GetCellPosition(block, new int2(x, y)).xz;
                    if (!Shape.Within(m_Area, p, kSlack)) return p;
                }
            return null;
        }
    }
}
