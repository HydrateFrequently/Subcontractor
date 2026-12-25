using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using BuildOrder = Game.Net.BuildOrder;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    /// <summary>
    /// Reads from a preview what the change will overwrite, and turns it into undo steps once the change is applied.
    /// Roads are found again by their place, because the game splits and joins segments and gives them new ids.
    /// </summary>
    internal sealed class Restore
    {
        /// <summary>One road segment as it was after the agent's change. order: the numbers the game gives a new segment. Pieces of it keep a part of them, a segment that the player builds has others.</summary>
        private class Track { public Entity entity, prefab; public Bezier4x3 curve; public uint2? order; }
        private sealed class Net : Track { public Entity temp, before, after; public CompositionFlags flags, flagsNow; public SubReplacement[] plants, plantsNow; public bool node, begun; public float2? spot; }
        private sealed class Zoned { public Entity block; public int2 size; public float3 at; public List<(int cell, ZoneType old, ZoneType now, bool occupied)> cells; }
        private sealed class Made : Track { public bool road; public float3 at; }

        private readonly List<Net> m_Nets = new List<Net>();
        private readonly List<Zoned> m_Zones = new List<Zoned>();
        private readonly List<Entity> m_Made = new List<Entity>();
        private readonly Dictionary<string, int> m_Lost = new Dictionary<string, int>();
        private readonly BuildOp m_Op;
        private Transform m_From;
        /// <summary>Courses: the roads that the new ones replace, as they were.</summary>
        private List<Course> m_Replaced;
        /// <summary>Reshape: where the nodes were, which segments ended at them, and the curves before.</summary>
        private Dictionary<Entity, (float3 at, Entity[] ends)> m_NodesBefore;
        private Dictionary<Entity, Bezier4x3> m_CurvesBefore;

        private static EntityManager EM => City.EM;
        private static CompositionFlags Flags(Entity e) => EM.HasComponent<Upgraded>(e) ? EM.GetComponentData<Upgraded>(e).m_Flags : default;
        private static SubReplacement[] Plants(Entity e) { if (!EM.HasBuffer<SubReplacement>(e)) return new SubReplacement[0]; using (var a = EM.GetBuffer<SubReplacement>(e, true).ToNativeArray(Allocator.Temp)) return a.ToArray(); }
        private static Entity Prefab(Entity e) => EM.GetComponentData<PrefabRef>(e).m_Prefab;
        private static bool Alive(Entity e) => EM.Exists(e) && !EM.HasComponent<Deleted>(e) && !EM.HasComponent<Temp>(e);
        private void Lose(string what) { m_Lost.TryGetValue(what, out int n); m_Lost[what] = n + 1; }

        /// <summary>Call before the preview is applied.</summary>
        public Restore(BuildOp op, EntityQuery temps)
        {
            m_Op = op;
            if (op.kind == OpKind.Move) m_From = EM.GetComponentData<Transform>(op.target);
            if (op.kind == OpKind.Courses && op.entities != null && op.entities.Count > 0) m_Replaced = op.entities.Where(EM.HasComponent<Edge>).Select(Courses.Of).ToList(); // the others are zoned buildings, which stay gone
            if (op.kind == OpKind.Reshape)
            {
                m_NodesBefore = op.moves.Keys.ToDictionary(n => n, n => (EM.GetComponentData<Node>(n).m_Position, Ends(n)));
                m_CurvesBefore = Reshape.Segments(op).ToDictionary(e => e, e => EM.GetComponentData<Curve>(e).m_Bezier);
            }
            using (var all = temps.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    var t = EM.GetComponentData<Temp>(e);
                    if ((t.m_Flags & TempFlags.Cancel) != 0) continue;
                    var o = t.m_Original;
                    bool known = o != Entity.Null && EM.Exists(o), owned = EM.HasComponent<Owner>(e);
                    if ((t.m_Flags & TempFlags.Delete) != 0)
                    {
                        if (!known) continue;
                        if (EM.HasComponent<Building>(o)) Lose("demolished buildings");
                        else if (op.kind == OpKind.Bulldoze && op.entities.Contains(o) && EM.HasComponent<Game.Buildings.Extension>(o)) Lose("demolished extensions");
                        else if (op.kind == OpKind.Move && EM.HasComponent<Game.Areas.Lot>(o)) Lose("drawn work area (the game gives a moved building its default one; draw it again with set_work_area)");
                        else if (op.kind != OpKind.Bulldoze || owned) continue; // the game also removes pieces that it builds again at once
                        else if (EM.HasComponent<Edge>(o) && (op.entities.Contains(o) || Ends(op, o))) Lose("demolished road segments");
                        else if (EM.HasComponent<Transform>(o)) Lose("removed objects");
                        continue;
                    }
                    if (EM.HasBuffer<Cell>(e) && EM.HasComponent<Block>(e)) { if (known && op.kind == OpKind.Zone) Zone(e, o); continue; }
                    if (!known)
                    {
                        // Pieces of a road that the game splits have no Create flag: they belong to the player.
                        if ((t.m_Flags & TempFlags.Create) == 0) continue;
                        bool upgrade = op.kind == OpKind.Upgrade && EM.HasComponent<PrefabRef>(e) && Prefab(e) == op.prefab;
                        if ((!owned || upgrade) && (EM.HasComponent<Edge>(e) || EM.HasComponent<Transform>(e))) m_Made.Add(e);
                        continue;
                    }
                    if (owned || !EM.HasComponent<PrefabRef>(o)) continue;
                    bool edge = EM.HasComponent<Edge>(e) && EM.HasComponent<Edge>(o), node = op.kind == OpKind.Service && EM.HasComponent<Node>(e) && EM.HasComponent<Node>(o);
                    if (!edge && !node) continue;
                    var n = new Net { entity = o, temp = e, node = node, before = Prefab(o), after = Prefab(e), flags = Flags(o), plants = Plants(o), spot = op.spot };
                    if (edge) n.curve = EM.GetComponentData<Curve>(o).m_Bezier;
                    bool same = node || n.before == n.after;
                    if (!same || n.flags != Flags(e) || !n.plants.SequenceEqual(Plants(e))) m_Nets.Add(n);
                }
        }

        private static Entity[] Ends(Entity node)
        {
            var r = new List<Entity>();
            if (EM.HasBuffer<ConnectedEdge>(node))
                foreach (var c in EM.GetBuffer<ConnectedEdge>(node, true)) { var d = EM.GetComponentData<Edge>(c.m_Edge); if (d.m_Start == node || d.m_End == node) r.Add(c.m_Edge); }
            return r.OrderBy(e => e.Index).ToArray();
        }

        /// <summary>Undo of a reshape: puts nodes and curves back, unless the player changed any of them since.</summary>
        private void Reshaped(Undo.Entry entry)
        {
            var nodesBefore = m_NodesBefore; var curvesBefore = m_CurvesBefore;
            var nodesNow = nodesBefore.Keys.Where(Alive).ToDictionary(n => n, n => EM.GetComponentData<Node>(n).m_Position);
            var curvesNow = curvesBefore.Keys.Where(Alive).ToDictionary(e => e, e => EM.GetComponentData<Curve>(e).m_Bezier);
            if (nodesNow.Count != nodesBefore.Count || curvesNow.Count != curvesBefore.Count) { Undo.Lost(entry, "road changes that could not be noted", 1); return; }
            bool theirs = false;
            Undo.Add(entry, "road shape restored (buildings and zoning that the move took away are not put back)", async () =>
            {
                theirs = false;
                var r = await Run(new BuildOp
                {
                    kind = OpKind.Reshape,
                    prepare = op =>
                    {
                        foreach (var n in nodesNow.Keys)
                            if (!Alive(n) || math.distance(EM.GetComponentData<Node>(n).m_Position, nodesNow[n]) > 0.5f || !Ends(n).SequenceEqual(nodesBefore[n].ends)) { op.skip = theirs = true; return; }
                        foreach (var e in curvesNow.Keys)
                        {
                            if (!Alive(e)) { op.skip = theirs = true; return; }
                            var c = EM.GetComponentData<Curve>(e).m_Bezier; var w = curvesNow[e];
                            if (math.distance(c.a, w.a) > 0.5f || math.distance(c.b, w.b) > 0.5f || math.distance(c.c, w.c) > 0.5f || math.distance(c.d, w.d) > 0.5f) { op.skip = theirs = true; return; }
                        }
                        op.moves = nodesBefore.ToDictionary(x => x.Key, x => x.Value.at);
                        op.bends = new Dictionary<Entity, Bezier4x3>(curvesBefore);
                    }
                });
                return theirs ? UndoResult.Theirs : r;
            });
        }

        private static bool Ends(BuildOp op, Entity edge) { var e = EM.GetComponentData<Edge>(edge); return op.entities.Contains(e.m_Start) || op.entities.Contains(e.m_End); }

        private void Zone(Entity temp, Entity block)
        {
            if (!EM.HasBuffer<Cell>(block) || !EM.HasComponent<Block>(block)) return;
            var now = EM.GetBuffer<Cell>(temp, true);
            var old = EM.GetBuffer<Cell>(block, true);
            if (now.Length != old.Length) return;
            List<(int, ZoneType, ZoneType, bool)> l = null;
            for (int i = 0; i < now.Length; i++)
                if ((now[i].m_State & CellFlags.Selected) != 0 && !now[i].m_Zone.Equals(old[i].m_Zone))
                    (l ??= new List<(int, ZoneType, ZoneType, bool)>()).Add((i, old[i].m_Zone, now[i].m_Zone, (old[i].m_State & CellFlags.Occupied) != 0));
            if (l == null) return;
            var b = EM.GetComponentData<Block>(block);
            m_Zones.Add(new Zoned { block = block, size = b.m_Size, at = b.m_Position, cells = l });
        }

        /// <summary>Call after the change is applied. The last step added here is the first one taken back.</summary>
        public void Commit()
        {
            var entry = m_Op.undo;
            foreach (var l in m_Lost) Undo.Lost(entry, l.Key, l.Value);
            foreach (var n in m_Nets)
            {
                if (!Alive(n.entity) && Alive(n.temp)) n.entity = n.temp; // a replaced segment has a new id
                if (Alive(n.entity))
                {
                    n.flagsNow = Flags(n.entity); n.plantsNow = Plants(n.entity);
                    if (!n.node) Remember(n, n.entity);
                }
                else { Undo.Lost(entry, "road changes that could not be noted", 1); continue; }
                if (n.node) Undo.Add(entry, "junction services restored", () => Services(() => Alive(n.entity) ? (new List<Entity> { n.entity }, null) : (new List<Entity>(), (string)null), n));
                else Undo.Add(entry, n.before != n.after ? "road type restored" : "road services restored", () => Road(n));
            }
            if (m_Zones.Count > 0) Undo.Add(entry, "zoning restored", () => MainThreadSystem.City(Zoning));
            if (m_Op.kind == OpKind.Reshape) Reshaped(entry);
            if (m_Op.kind == OpKind.Move)
            {
                var (target, from) = (m_Op.target, m_From);
                var to = Alive(target) ? EM.GetComponentData<Transform>(target) : from;
                bool theirs = false;
                Undo.Add(entry, EM.HasComponent<Building>(target) ? "building moved back" : "object moved back", async () =>
                {
                    theirs = false;
                    var r = await Run(new BuildOp
                {
                    kind = OpKind.Move, target = target,
                    prepare = op =>
                    {
                        if (!Alive(target)) { op.skip = true; return; }
                        var now = EM.GetComponentData<Transform>(target);
                        if (math.distance(now.m_Position.xz, to.m_Position.xz) > 0.5f || math.abs(math.dot(now.m_Rotation.value, to.m_Rotation.value)) < 0.9999f) { op.skip = theirs = true; return; }
                        op.prefab = Prefab(target);
                        op.points = new[] { new ControlPoint { m_Position = from.m_Position, m_HitPosition = from.m_Position, m_Rotation = from.m_Rotation, m_ElementIndex = new int2(-1, -1) } };
                    }
                });
                    return theirs ? UndoResult.Theirs : r;
                });
            }
            // Taken back after the new roads are gone, because the last step added is the first one undone.
            // Only on a place that is free again: over new roads that could not be removed it would lie on top of them.
            bool cleared = true;
            if (m_Replaced != null) Undo.Add(entry, "the road that was there built again", () => cleared ? Run(Courses.Again(m_Replaced)) : Task.FromResult(new UndoResult { left = true, why = "not built again, because some of the new roads are still there" }));
            var made = new List<Made>();
            foreach (var e in m_Made)
                if (Alive(e))
                {
                    var x = new Made { road = EM.HasComponent<Edge>(e) };
                    if (x.road) Remember(x, e); else { x.entity = e; x.prefab = Prefab(e); x.at = EM.GetComponentData<Transform>(e).m_Position; }
                    made.Add(x);
                }
            if (made.Count > 0)
                Undo.Add(entry, made.Count == 1 ? "1 new item removed" : made.Count + " new items removed", async () =>
                {
                    string wrong = null;
                    bool theirs = false;
                    int kept = 0;
                    cleared = false;
                    var r = await Run(new BuildOp
                    {
                        kind = OpKind.Bulldoze,
                        prepare = op =>
                        {
                            op.entities = new List<Entity>(); kept = 0;
                            var ours = new HashSet<Entity>(made.Where(x => x.road).Select(x => x.entity));
                            foreach (var x in made)
                            {
                                // A piece that was changed since stays, and the answer says so; the rest of a network is still taken back.
                                if (x.road) { string w; var l = Parts(x, x.prefab, out w, ours: ours); if (w != null) { wrong = w; kept++; if (kept == made.Count) throw new ToolError(wrong); continue; } op.entities.AddRange(l); }
                                else if (!Alive(x.entity)) continue;
                                else if (math.distance(EM.GetComponentData<Transform>(x.entity).m_Position, x.at) > 1f) theirs = true; // the player moved it
                                else op.entities.Add(x.entity);
                            }
                            op.entities = op.entities.Distinct().ToList();
                            op.skip = op.entities.Count == 0;
                        }
                    });
                    if (r.done && kept == 0 && !theirs) cleared = true;
                    if (kept > 0 && r.done) return new UndoResult { cost = r.cost, why = $"{kept} of its {made.Count} pieces were changed since and are still there ({wrong}): look at the place with map_image and tell the player" };
                    if (theirs && r.done) return new UndoResult { cost = r.cost, why = "what was moved since is left" };
                    return r;
                });
            // Never silent: without an entry the next undo would take back an older change instead.
            if (m_Op.kind != OpKind.Zone && m_Op.kind != OpKind.Area && m_Op.kind != OpKind.Line && !Undo.Noted(entry)) Undo.Lost(entry, "changes that could not be noted", 1);
        }

        private static uint2? Order(Entity e)
        {
            if (!EM.HasComponent<BuildOrder>(e)) return null;
            var o = EM.GetComponentData<BuildOrder>(e);
            return new uint2(math.min(o.m_Start, o.m_End), math.max(o.m_Start, o.m_End));
        }

        private static Heirs.Id Id(Entity e, uint2? order) => new Heirs.Id { id = (long)e.Index << 32 | (uint)e.Version, first = order?.x ?? 1u, last = order?.y ?? 0u };
        internal static Heirs.Id Who(Entity e) => Id(e, Order(e));

        /// <summary>After undo has built replaced roads again: older undo steps find them as the ones that were there, and what was the agent's still is.</summary>
        public static void Rebuilt(List<Course> courses, IEnumerable<Entity> created)
        {
            foreach (var e in created)
            {
                if (!Alive(e) || !EM.HasComponent<Edge>(e) || EM.HasComponent<Owner>(e)) continue;
                var curve = EM.GetComponentData<Curve>(e).m_Bezier;
                foreach (var c in courses)
                {
                    if (c.was == null || c.prefab != Prefab(e) || !On(c.curve, curve)) continue;
                    Heirs.Add(c.was.Value, Who(e));
                    if (c.made) Older.Made(new[] { e });
                    break;
                }
            }
        }

        private static void Remember(Track x, Entity e) { x.entity = e; x.prefab = Prefab(e); x.curve = EM.GetComponentData<Curve>(e).m_Bezier; x.order = Order(e); }

        private static async Task<UndoResult> Run(BuildOp op)
        {
            try
            {
                var r = await Tools.Build(op);
                return new UndoResult { done = r.ok, cost = r.cost, why = r.ok ? null : string.Join("; ", r.errors ?? new List<string>()) };
            }
            catch (ToolError) when (op.skip) { return UndoResult.Gone; }
        }

        /// <summary>True when the whole of c lies on the line of b.</summary>
        private static bool On(Bezier4x3 b, Bezier4x3 c)
        {
            for (int i = 0; i <= 8; i++)
            {
                var p = MathUtils.Position(c, i / 8f);
                if (MathUtils.Distance(b.xz, p.xz, out float t) >= 1f || math.abs(MathUtils.Position(b, t).y - p.y) >= 3f) return false;
            }
            return true;
        }

        /// <summary>
        /// What is left of a segment: itself, or the pieces it was split into. An empty list: it is gone.
        /// wrong: it is there, but no longer only the agent's work, so it must not be touched.
        /// ours: what the same step built, which does not count as built over it: two ramps of one interchange may run into each other for a while.
        /// </summary>
        private static List<Entity> Parts(Track x, Entity prefab, out string wrong, Entity other = default, HashSet<Entity> ours = null)
        {
            const string kForget = " Nothing was undone here. Take it back by hand, or drop it from the list with forget.";
            wrong = null;
            var r = new List<Entity>();
            bool covered = false, road = EM.HasComponent<RoadData>(x.prefab);
            using (var near = City.Nets(MathUtils.Expand(MathUtils.Bounds(x.curve.xz), 4f)))
                foreach (var e in near)
                {
                    if (!EM.HasComponent<Edge>(e) || EM.HasComponent<Owner>(e) || !Alive(e)) continue;
                    var c = EM.GetComponentData<Curve>(e).m_Bezier;
                    var o = Order(e);
                    // The place decides first. Numbers alone prove nothing: a joined road has all numbers between those of its two parts.
                    bool on = On(x.curve, c), same = e == x.entity || o != null && x.order != null && o.Value.x <= x.order.Value.y && o.Value.y >= x.order.Value.x || on && Heirs.Of(Id(x.entity, x.order), Id(e, o));
                    if (on && same) { if (Prefab(e) == prefab || Prefab(e) == other) r.Add(e); else wrong = "The type of this road was changed since." + kForget; }
                    else if (e == x.entity) wrong = "This road was joined with another one or reshaped since, so it is not only the agent's road any more." + kForget;
                    else covered |= ours?.Contains(e) != true && EM.HasComponent<RoadData>(Prefab(e)) == road && Over(x.curve, c);
                }
            if (wrong == null && covered) wrong = "This road was joined with another one or built again since, so it is not only the agent's road any more." + kForget;
            if (wrong != null) r.Clear();
            return r;
        }

        /// <summary>True when c runs along a part of b, not only across it or from its end.</summary>
        private static bool Over(Bezier4x3 b, Bezier4x3 c)
        {
            float length = math.max(1f, MathUtils.Length(b.xz)), h = math.clamp(3f / length, 0.1f, 0.3f);
            foreach (float t in length < 15f ? new[] { 0.5f } : new[] { 0.2f, 0.5f, 0.8f })
            {
                bool all = true;
                foreach (float u in new[] { t - h, t, t + h })
                {
                    var p = MathUtils.Position(b, math.saturate(u));
                    all &= MathUtils.Distance(c.xz, p.xz, out float v) < 1f && math.abs(MathUtils.Position(c, v).y - p.y) < 3f;
                }
                if (all) return true;
            }
            return false;
        }

        private static bool Same(Net n, Entity e) => Flags(e) == n.flagsNow && Plants(e).SequenceEqual(n.plantsNow);

        private static async Task<UndoResult> Road(Net n)
        {
            var all = new UndoResult();
            if (!n.begun) // a second try may find the first part done already
            {
                bool theirs = false;
                string bad = null;
                await MainThreadSystem.City<object>(() => { var l = Parts(n, n.after, out bad); theirs = bad == null && l.Any(e => !Same(n, e)); return null; });
                if (bad != null) return new UndoResult { done = false, why = bad };
                if (theirs) return UndoResult.Theirs;
            }
            if (n.before != n.after)
            {
                string bad = null;
                var edges = await MainThreadSystem.City(() => Parts(n, n.after, out bad, n.before).Where(e => Prefab(e) != n.before).Select(Fmt.Id).ToList());
                if (bad != null) return new UndoResult { done = false, why = bad };
                foreach (var id in edges)
                {
                    var r = await Run(new BuildOp { kind = OpKind.Replace, prefab = n.before, prepare = op => Tools.ReplacePoints(op, id) });
                    all.cost += r.cost;
                    if (!r.done) { all.done = false; all.why = r.why; return all; }
                    n.begun = true; // from here on a difference is our own half-done work
                }
            }
            var s = await Services(() => { var l = Parts(n, n.before, out var w); return (l, w); }, n);
            s.cost += all.cost;
            return s;
        }

        /// <summary>Puts the service flags and planted trees back. One change per step, as the game's own tool does it.</summary>
        private static async Task<UndoResult> Services(Func<(List<Entity> parts, string wrong)> find, Net n)
        {
            var all = new UndoResult();
            var (where, wrong) = await MainThreadSystem.City(find);
            if (wrong != null) return new UndoResult { done = false, why = wrong };
            if (where.Count == 0) return UndoResult.Gone;
            if (n.node && !n.begun && await MainThreadSystem.City(() => where.Any(e => !Same(n, e)))) return UndoResult.Theirs;
            foreach (var e in where)
                for (int guard = 0; guard < 8; guard++)
                {
                    bool same = false;
                    var r = await Run(new BuildOp { kind = OpKind.Service, spot = n.spot, prepare = op => op.skip = same = !Back(op, e, n) });
                    if (same) break;
                    all.cost += r.cost;
                    if (!r.done) { all.done = false; all.why = r.why; return all; }
                    n.begun = true;
                }
            return all;
        }

        /// <summary>Fills in the next difference between the road and its old state. False when there is none.</summary>
        private static bool Back(BuildOp op, Entity e, Net n)
        {
            if (!Alive(e)) return false;
            var now = Flags(e);
            var plants = Plants(e);
            var u = new NetToolSystem.UpgradeState { m_IsUpgrading = true, m_OldFlags = now, m_AddFlags = n.flags & ~now, m_RemoveFlags = now & ~n.flags };
            if (now == n.flags)
            {
                var missing = n.plants.Where(p => !plants.Contains(p)).ToArray();
                var extra = plants.Where(p => !n.plants.Any(q => q.m_Side == p.m_Side && q.m_Type == p.m_Type)).ToArray();
                if (missing.Length == 0 && extra.Length == 0) return false;
                var p0 = missing.Length > 0 ? missing[0] : extra[0];
                u.m_SubReplacementSide = p0.m_Side; u.m_SubReplacementType = p0.m_Type;
                u.m_SubReplacementPrefab = missing.Length > 0 ? p0.m_Prefab : Entity.Null;
            }
            op.prefab = Prefab(e);
            op.upgrade = u;
            if (EM.HasComponent<Edge>(e)) Tools.ReplacePoints(op, Fmt.Id(e));
            else { var c = City.NetPoint(op.prefab, default, 0f, 0f, Fmt.Id(e), 0f); op.points = new[] { c, c, c }; }
            return true;
        }

        /// <summary>Writes the old zone of each cell back, in the same way as the game applies zoning.</summary>
        private UndoResult Zoning()
        {
            var limit = Selection.Limit;
            int grown = 0, changed = 0;
            foreach (var z in m_Zones)
            {
                if (!Alive(z.block) || !EM.HasBuffer<Cell>(z.block)) continue;
                var b = EM.GetComponentData<Block>(z.block);
                if (math.any(b.m_Size != z.size) || math.distance(b.m_Position, z.at) > 1f) continue; // the road beside it changed
                if (limit != null)
                    foreach (var c in z.cells)
                        if (!Shape.Within(limit, ZoneUtils.GetCellPosition(b, new int2(c.cell % b.m_Size.x, c.cell / b.m_Size.x)).xz, 1f)) return new UndoResult { done = false, why = "OutsideSelectedArea: the player wants changes only inside the selected area" };
            }
            foreach (var z in m_Zones)
            {
                if (!Alive(z.block) || !EM.HasBuffer<Cell>(z.block)) continue;
                var b = EM.GetComponentData<Block>(z.block);
                if (math.any(b.m_Size != z.size) || math.distance(b.m_Position, z.at) > 1f) continue;
                var cells = EM.GetBuffer<Cell>(z.block);
                bool any = false;
                foreach (var c in z.cells)
                {
                    var cell = cells[c.cell];
                    if (!cell.m_Zone.Equals(c.now)) continue; // the player chose something else since
                    if (!c.occupied && (cell.m_State & CellFlags.Occupied) != 0) { grown++; continue; } // a building grew here
                    cell.m_Zone = c.old;
                    cells[c.cell] = cell;
                    any = true;
                    changed++;
                }
                if (any) City.Later.AddComponent<Updated>(z.block);
            }
            return new UndoResult { why = grown > 0 ? $"{changed} cells; {grown} stay because buildings have grown on them" : changed == 0 ? "already gone" : null };
        }
    }
}
