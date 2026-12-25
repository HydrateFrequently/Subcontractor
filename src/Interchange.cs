using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.City;
using Game.Net;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// place_interchange: the agent says where on an existing highway and what for, and the mod does the rest. Instachange is asked first, for one made
    /// to measure for this place (R, 2026-12-25: the preferred method for all models). When it has none, this reads every ready-made
    /// interchange that the player has (the game's, downloads and saved blueprints), picks one that fits, turns it onto the highway, and in one
    /// step takes the old stretch away and builds the interchange with smooth joins to what is left. The other roads stay open ends. Where no
    /// ready-made one fits, it makes one to measure (MadeRoads). Designs and On do the choosing and fitting without building, for other tools.
    /// R's rule (2026-12-23): no weaving where it can be avoided, so types that weave come last.
    /// </summary>
    internal static class Interchange
    {
        private static EntityManager EM => City.EM;
        /// <summary>How many the game is asked to check before giving up: at the place given, at each place further along, and in all. Each later choice gets a few more.</summary>
        private const int kTries = 4, kFurther = 2, kPreviews = 10, kMorePreviews = 3;
        private const string kNone = "No ready-made interchange fits here";
        /// <summary>How far along the highway it looks for a better place, in metres.</summary>
        private static readonly float[] s_Along = { 0f, 150f, -150f, 300f, -300f, 450f, -450f, 600f, -600f };
        /// <summary>What was read of each ready-made one, by the side traffic drives on: reading all takes about a tenth of a second.</summary>
        private static readonly Dictionary<(Entity, bool), Design> s_Read = new Dictionary<(Entity, bool), Design>();
        internal const float kGrade = 0.05f, kLastGrade = Highway.kLastSlope;
        /// <summary>
        /// Tighter than this is not realistic (R, 2026-12-23), so it is left out unless the player asks for that type. Ramps: the tightest of the
        /// game's own are the loops of its Trumpet (31 m), T (34) and Cloverleaf (36), its Stack has 92; a higher floor would leave none of them.
        /// Wider ones are preferred up to kEasy. The highway may bend down to kCompact where it joins an interchange, when nothing at kHighway
        /// fits (R agreed to a compact class near interchanges, 2026-12-24).
        /// </summary>
        internal const float kHighway = 350f, kCompact = 250f, kRamp = 30f, kEasy = 65f;
        private static readonly float[] s_Joins = { 60f, 100f, 150f, 220f, 300f, 400f, 500f };
        /// <summary>A ready-made one larger than this, and half as large again as one made to measure, comes after that one.</summary>
        private const float kLarge = 900f, kFarLarger = 1.5f;

        /// <summary>An interchange laid on a highway, not built yet; or why it cannot lie there.</summary>
        /// <summary>
        /// A note when the game refused a ready-made one only at its centre, where its roads cross: then they do not pass over each other there,
        /// as the asset was drawn on level land (standard test, 2026-12-24: a SPUI on a highway that climbs 4 %, refused at its centre three times).
        /// </summary>
        internal static string AtCentre(Placed f, List<string> errors)
        {
            if (f.design.made || errors == null || errors.Count == 0) return "";
            var at = errors.Select(e => System.Text.RegularExpressions.Regex.Match(e, @" at (-?\d+),(-?\d+)")).ToList();
            if (at.Any(m => !m.Success)) return "";
            bool centre = at.All(m => math.distance(new float2(float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), float.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)), f.at) < 30f);
            return centre ? " (at its centre, where its roads cross: a ready-made one is drawn for level land; try it where the highway runs level and near the ground, or prefab \"made\", which sets its own heights)" : "";
        }

        internal sealed class Placed
        {
            public Design design;
            /// <summary>All its roads and the joins to the highway: one BuildOp of kind Courses with gone as entities builds it.</summary>
            public List<Course> courses = new List<Course>();
            /// <summary>gone: the highway segments that it replaces. keep: what stays at the cuts and may touch the new roads.</summary>
            public HashSet<Entity> gone = new HashSet<Entity>(), keep = new HashSet<Entity>();
            /// <summary>The open ends for the other road, at their exact places.</summary>
            public List<Mouth> mouths = new List<Mouth>();
            /// <summary>Lower is better, among those of the same rank.</summary>
            public float score;
            /// <summary>Null when it fits. rank: what comes first, 0 for the best kind (see Rank).</summary>
            public string why;
            public int rank;
            /// <summary>Where it goes past a target (a tighter bend or a steeper grade than wanted, within the last resort), or null.</summary>
            public string past;
            public float2 at, dir;
            public float weave => design.weave ?? 0f;
            /// <summary>The tightest bend of the highway where it joins, in metres.</summary>
            public float bend = float.MaxValue;
            /// <summary>It has an arm that nothing was asked for.</summary>
            public bool spare;
            public Layout.Through through;
            public Layout.Pose pose;
            /// <summary>Junctions that get traffic lights once it is built. Only those from Instachange have some.</summary>
            public List<float3> lights = new List<float3>();
            internal List<(Course course, float2 skip, float width)> check = new List<(Course, float2, float)>();
            public bool Tight => bend < kHighway;
        }

        internal static List<(Entity prefab, CompositionFlags upgrades)> Roads(Design d) => (List<(Entity prefab, CompositionFlags upgrades)>)d.roads;

        /// <summary>The steepest of the layout's own roads as they would be placed, as a fraction: the type's own design, not the ground's.</summary>
        private static float Steepest(Placed f)
        {
            float most = 0f;
            for (int i = 0; i < f.design.layout.pieces.Count && i < f.courses.Count; i++) most = math.max(most, Slope(f.courses[i].curve));
            return most;
        }

        internal static float Slope(Bezier4x3 c)
        {
            float most = 0f;
            var last = MathUtils.Position(c, 0f);
            for (int k = 1; k <= 16; k++)
            {
                var p = MathUtils.Position(c, k / 16f);
                float run = math.distance(p.xz, last.xz);
                if (run > 0.5f) most = math.max(most, math.abs(p.y - last.y) / run);
                last = p;
            }
            return most;
        }

        /// <summary>The next two that would fit here, one line each, so that the agent can choose before anything is built. Not previewed yet.</summary>
        private static string[] Others(List<Placed> fits, Placed chosen)
        {
            var r = fits.Where(o => o != chosen && o.design.name != chosen.design.name).Take(2).Select(o => FormattableString.Invariant($"{o.design.name} ({o.design.size:0} m): {(o.design.weave != null ? $"weaves over {o.design.weave:0} m" : "no weaving")}{(o.design.ring ? ", roundabout" : "")}, steepest ramp {Steepest(o) * 100f:0.0}%")).ToArray();
            return r.Length == 0 ? null : r;
        }

        /// <summary>A design from pieces and their road types.</summary>
        internal static Design Of(string name, string title, float cost, Layout l, List<(Entity, CompositionFlags)> roads)
        {
            float2 lo = l.nodes[0].xz, hi = lo;
            foreach (var p in l.nodes) { lo = math.min(lo, p.xz); hi = math.max(hi, p.xz); }
            return new Design { name = name, title = title, cost = cost, layout = l, roads = roads, weave = l.Weave(), missing = l.Missing().Count, ring = l.pieces.Any(p => p.ring), size = math.cmax(hi - lo) };
        }

        /// <summary>The roads of a ready-made layout as the game would build them in this city.</summary>
        private static Design Read(PrefabInfo info)
        {
            if (!EM.HasBuffer<Game.Prefabs.SubNet>(info.entity)) return null;
            bool left = City.Sys<CityConfigurationSystem>().leftHandTraffic;
            var look = AgentToolSystem.Instance.GetComponentLookup<NetGeometryData>(true);
            var nets = EM.GetBuffer<Game.Prefabs.SubNet>(info.entity, true);
            var pieces = new List<Layout.Piece>();
            var roads = new List<(Entity, CompositionFlags)>();
            for (int i = 0; i < nets.Length; i++)
            {
                var n = NetUtils.GetSubNet(nets, i, left, ref look);
                if (n.m_Prefab == Entity.Null || !EM.HasComponent<RoadData>(n.m_Prefab)) continue;
                if (math.distance(n.m_Curve.a.xz, n.m_Curve.d.xz) < 0.5f) continue;
                var k = RoadKind.Of(n.m_Prefab);
                pieces.Add(new Layout.Piece { curve = n.m_Curve, nodes = n.m_NodeIndex, highway = k.highway, oneway = k.oneway, lanes = k.lanes, width = k.width });
                roads.Add((n.m_Prefab, n.m_Upgrades));
            }
            return pieces.Count < 4 ? null : Of(info.name, info.title, info.cost, new Layout(pieces), roads);
        }

        /// <summary>
        /// How the ready-made interchanges with these words in their names are drawn, one line for each road, for the scripted test. Also the roads
        /// without a length, which put lights or a turn ban on a node.
        /// </summary>
        internal static string Dump(params string[] words)
        {
            var b = new System.Text.StringBuilder("interchange\troad\tprefab\tfrom_node\tto_node\ta\tb\tc\td\tupgrade\tupgrade_left\tupgrade_right\tinvert\n");
            bool left = City.Sys<CityConfigurationSystem>().leftHandTraffic; var look = AgentToolSystem.Instance.GetComponentLookup<NetGeometryData>(true);
            Func<float3, string> at = p => FormattableString.Invariant($"{p.x:0.00},{p.y:0.00},{p.z:0.00}");
            int others = 0;
            foreach (var info in City.Prefabs().Where(p => p.category == "stamp" && words.Any(w => (p.name + " " + p.title).IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)))
            {
                if (!EM.HasBuffer<Game.Prefabs.SubNet>(info.entity)) continue;
                if (!info.name.StartsWith("Intersection ", StringComparison.Ordinal)) others++; // the game's own are named "Intersection <n> ..."
                var nets = EM.GetBuffer<Game.Prefabs.SubNet>(info.entity, true);
                for (int i = 0; i < nets.Length; i++)
                {
                    var n = NetUtils.GetSubNet(nets, i, left, ref look); if (n.m_Prefab == Entity.Null) continue; var u = n.m_Upgrades;
                    b.Append(string.Join("\t", info.name, i, City.PrefabName(n.m_Prefab), n.m_NodeIndex.x, n.m_NodeIndex.y, at(n.m_Curve.a), at(n.m_Curve.b), at(n.m_Curve.c), at(n.m_Curve.d), u.m_General, u.m_Left, u.m_Right, nets[i].m_InvertMode)).Append('\n');
                }
            }
            if (others == 0) Mod.log.Info("interchange batch: no ready-made SPUI found besides the game's own");
            return b.ToString();
        }

        private static bool Whole(Design r) => r.layout.loose.Count == 0 && r.layout.arms.Count >= 3 && r.layout.arms.Count <= 4;

        internal static void Kind(string joins, out bool both, out bool fast)
        {
            both = joins == "road_crosses" || joins == "highway_crosses"; fast = joins == "highway_crosses" || joins == "highway_ends";
            if (!both && joins != "road_ends" && joins != "highway_ends") throw new ToolError("\"joins\" is road_crosses, road_ends, highway_crosses or highway_ends.");
        }

        /// <summary>The ways to lay a highway through it that leave the right kind of road over.</summary>
        internal static List<Layout.Through> Ways(Design d, bool twin, bool fast) => d.layout.Throughs(twin).Where(x => x.others.Count > 0 && x.others.All(o => o.Fast == fast)).ToList();

        /// <summary>
        /// Every ready-made interchange and blueprint for what meets here: whole, unlocked and not larger than maxSize. words: the name must have
        /// all of them, or null. prefab: only this one, or null. twin: the highway has two carriageways. locked: how many more there would be.
        /// Those made to measure are not here, because they need to know the highway: see MadeRoads.For.
        /// </summary>
        internal static List<Design> Designs(string joins, string words, string prefab, float maxSize, bool twin, out int locked)
        {
            Kind(joins, out _, out bool fast);
            var must = (words ?? "").ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            bool left = City.Sys<CityConfigurationSystem>().leftHandTraffic;
            var r = new List<Design>();
            locked = 0;
            if (MadeRoads.Is(prefab)) return r;
            if (prefab == null || !prefab.StartsWith(Blueprint.Prefix, StringComparison.Ordinal))
                foreach (var info in prefab != null ? new[] { City.Find(prefab, "stamp") } : City.Prefabs().Where(p => p.category == "stamp"))
                {
                    if (info.name == Shapes.Name || !must.All((info.name + " " + info.title).ToLowerInvariant().Contains)) continue;
                    if (!s_Read.TryGetValue((info.entity, left), out var d))
                    {
                        s_Read[(info.entity, left)] = d = Read(info);
                        // Real layouts can only be read in the game: the log shows how each was understood.
                        if (Mod.Diagnostics && d != null)
                        {
                            float bend = 0f, ramp = 0f; var way = d.layout.Throughs(true).Concat(d.layout.Throughs(false)).FirstOrDefault();
                            if (way != null) d.layout.Bends(way, out bend, out ramp, out _);
                            Mod.log.Info($"Interchange {info.name}: {d.size:0} m, {d.layout.pieces.Count} roads, arms {string.Join(" ", d.layout.arms.Select(x => (x.Fast ? "highway" : x.highway ? "two-way highway" : "road") + " " + x.lanes))}, loose ends {d.layout.loose.Count}, ways through {d.layout.Throughs(twin).Count}, highway bends {math.min(bend, 9999f):0} m, ramps {math.min(ramp, 9999f):0} m, weaves {(d.weave == null ? "no" : $"over {d.weave:0} m")}{(d.ring ? ", roundabout" : "")}, missing directions {d.missing}");
                        }
                    }
                    if (d == null || !Whole(d) || d.size > maxSize || Ways(d, twin, fast).Count == 0) continue;
                    if (City.Locked(info.entity)) { locked++; continue; }
                    r.Add(d);
                }
            if (prefab == null || prefab.StartsWith(Blueprint.Prefix, StringComparison.Ordinal))
                foreach (var d in BlueprintRoads.All(out var bad))
                {
                    if (prefab != null && !string.Equals(d.name, prefab, StringComparison.OrdinalIgnoreCase) || !must.All(d.name.ToLowerInvariant().Contains)) continue;
                    if (!Whole(d) || d.size > maxSize || Ways(d, twin, fast).Count == 0) continue;
                    if (Roads(d).Any(x => City.Locked(x.prefab))) { locked++; continue; }
                    r.Add(d);
                }
            if (prefab != null && prefab.StartsWith(Blueprint.Prefix, StringComparison.Ordinal) && r.Count == 0 && locked == 0) BlueprintRoads.Explain(prefab);
            return r;
        }

        /// <summary>
        /// What comes first: 0 no weaving, 1 with a roundabout (traffic crosses there by design, but agents undid such picks as weaving, at the full
        /// price), 2 and 3 the same with a compact join, 4 made to measure, 5 ready-made but far larger than needed, 6 weaving. When the player named
        /// a type, only the join and the size of its bends count.
        /// </summary>
        private static int Rank(Placed p, bool named, float made)
        {
            if (p.past != null) return 7;
            if (named) return p.design.made ? 4 : p.Tight ? 2 : 0;
            if (p.design.made) return 4;
            if (p.design.weave != null) return 6;
            if (p.design.size > kLarge && p.design.size > made * kFarLarger) return 5;
            return (p.Tight ? 2 : 0) + (p.design.ring ? 1 : 0);
        }

        /// <summary>
        /// Lays every design on an existing highway in its best way round. Those that fit come first, the best at the top; after them those that do
        /// not, with the reason in why. Nothing is built or previewed. named: the player asked for this type, so tight bends are his choice. made:
        /// also offers those made to measure, when nothing ready-made fits without weaving or only something far larger than needed.
        /// </summary>
        internal static List<Placed> On(Mainline m, string joins, float2? toward, List<Design> from, bool named, bool made = true, float maxSize = 3000f, string crossing = null)
        {
            Kind(joins, out bool both, out bool fast);
            if (!both && toward == null) throw new ToolError($"{joins} needs \"toward\": [x,z], a place on the side where the other road comes from.");
            var fits = new List<Placed>(); var no = new List<Placed>();
            var own = m.twin == null ? new List<Design>() : MadeRoads.For(joins, m.mine.kind, m.Gap, crossing, out _).Where(d => d.size <= maxSize).ToList();
            float least = own.Count > 0 ? own.Min(d => d.size) : float.MaxValue;
            Action<IEnumerable<Design>> lay = all =>
            {
                foreach (var d in all)
                {
                    Placed best = null, bad = null;
                    foreach (var w in Ways(d, m.twin != null, fast))
                        foreach (float sign in new[] { 1f, -1f })
                        {
                            var f = Try(d, w, m, sign, both, toward, named);
                            if (f == null) continue;
                            if (f.why != null) { bad = f; continue; }
                            f.rank = Rank(f, named, least);
                            if (best == null || f.rank < best.rank || f.rank == best.rank && f.score < best.score) best = f;
                        }
                    if (best != null) fits.Add(best); else if (bad != null) no.Add(bad);
                }
            };
            lay(from);
            if (made && !fits.Any(f => f.rank < 4 && !f.design.made)) lay(own);
            return fits.OrderBy(f => f.rank).ThenBy(f => f.score).Concat(no.OrderBy(f => f.design.size)).ToList();
        }

        /// <summary>One interchange on the highway one way round: laid out, or with the reason why not. Null: the other road would leave on the wrong side.</summary>
        private static Placed Try(Design r, Layout.Through t, Mainline m, float sign, bool both, float2? toward, bool named)
        {
            var f = new Placed { design = r, through = t, at = m.centre, dir = m.dir * sign };
            r.layout.Bends(t, out float bend, out float ramp, out float steep);
            if (bend == 0f) { f.why = "the highway does not run straight through it"; return f; }
            if (!named && (bend < Highway.kLastFloor || ramp < kRamp)) { f.why = $"too compact to be realistic: {(bend < Highway.kLastFloor ? $"its highway bends at {bend:0} m" : $"its ramps bend at {ramp:0} m")}"; return f; }
            // Tighter than the target, within the last resort: only when nothing else fits (R, 2026-12-24).
            if (!named && bend < kHighway) f.past = $"highway bend of {bend:0} m in the interchange at {m.centre.x:0},{m.centre.y:0} (target {kHighway:0} m)";
            float2 dir = f.dir;
            float sa = math.dot(t.a.At - t.centre, t.Axis), sb = -math.dot(t.b.At - t.centre, t.Axis);
            // Where the other roads leave. The turn alone is enough for that.
            var turn = new Layout.Pose(t, m.centre, dir, 0f, 0f);
            var outs = t.others.Select(o => turn.Dir(o.Dir)).ToList();
            float Side(float2 d) => math.dot(d, Layout.Right(m.dir));
            if (both) { if (!outs.Any(o => Side(o) > 0.3f) || !outs.Any(o => Side(o) < -0.3f)) return null; f.spare = outs.Count > 2; }
            else
            {
                float2 want = math.normalizesafe(toward.Value - m.centre, dir);
                if (!outs.Any(o => math.dot(o, want) > 0.3f)) return null;
                f.spare = outs.Count > 1;
            }

            var ends = new[] { (arm: t.a, way: dir, far: sa), (arm: t.b, way: -dir, far: sb) };
            var y = new float[2];
            for (int i = 0; i < 2; i++)
            {
                int n = 0;
                foreach (var w in m.Ways)
                {
                    var h = m.HeightAt(w, ends[i].way, ends[i].far);
                    if (h == null) { f.why = m.Follow(w, ends[i].way, ends[i].far).why; return f; }
                    y[i] += h.Value; n++;
                }
                y[i] /= n;
            }
            var pose = f.pose = new Layout.Pose(t, m.centre, dir, y[0], y[1]);
            if (math.abs(pose.grade) > kLastGrade) { f.why = $"the highway climbs {math.abs(pose.grade) * 100f:0.0}% here (at most {kLastGrade * 100f:0}%)"; return f; }
            if (math.abs(pose.grade) > kGrade) f.past = (f.past == null ? "" : f.past + "; ") + $"highway {math.abs(pose.grade) * 100f:0.0}% through the interchange at {m.centre.x:0},{m.centre.y:0} (target {kGrade * 100f:0}%)";

            float land = 0f;
            foreach (var p in r.layout.nodes)
            {
                var q = pose.At(p);
                land += math.abs(pose.Zero(p) - City.Ground(q.xz));
                var water = Site.Water(q.xz);
                if (water != null && q.y < water.Value + 1f) { f.why = $"it would stand in the water at {q.x:0},{q.z:0}"; return f; }
            }
            land /= r.layout.nodes.Count;
            var roads = Roads(r);
            for (int i = 0; i < r.layout.pieces.Count; i++)
            {
                var c = new Course { prefab = roads[i].prefab, upgrades = roads[i].upgrades, curve = r.layout.Placed(r.layout.pieces[i], pose), nodeA = r.layout.NodeOf(r.layout.pieces[i], pose, true), nodeB = r.layout.NodeOf(r.layout.pieces[i], pose, false) };
                f.courses.Add(c); f.check.Add((c, default, r.layout.pieces[i].width));
            }

            float side = 0f; // on which side the traffic away from the middle runs, in the interchange and on the highway
            foreach (var (arm, way, far) in ends)
                foreach (var w in m.Ways)
                {
                    bool leaves = m.twin == null || (w.forward ? 1f : -1f) * math.dot(m.dir, way) > 0f;
                    var e = leaves ? arm.leave : arm.enter;
                    float3 at = pose.At(e.at);
                    float2 along = pose.Dir(e.dir);
                    if (m.twin != null && leaves)
                    {
                        side = math.dot(at.xz - pose.At(arm.enter.at).xz, Layout.Right(way));
                        float old = math.dot(w.at.xz - (w == m.mine ? m.twin : m.mine).at.xz, Layout.Right(way));
                        if (side * old < 0f) { f.why = "the two carriageways of this highway run on the wrong sides"; return f; }
                    }
                    Mainline.Cut cut = null;
                    List<Bezier4x3> join = null;
                    float best = 0f;
                    foreach (float length in s_Joins)
                    {
                        var c = m.Follow(w, way, far + length);
                        if (c.why != null) { if (cut == null) { f.why = c.why; return f; } break; }
                        if (c.open && c.along < far + length) { if (cut == null) cut = c; break; } // the highway ends here: this arm stays open
                        if (cut != null && cut.node == c.node) continue; // the same place again
                        if (cut == null) cut = c;
                        // One curve where that is wide enough, otherwise two exact arcs with a straight part between them.
                        float3 from = leaves ? at : c.at, to = leaves ? c.at : at; float2 u = leaves ? along : -c.away, v = leaves ? c.away : -along;
                        float climb = math.abs(from.y - to.y);
                        var one = Layout.Join(from, u, to, v);
                        float radius = climb > MathUtils.Length(one.xz) * kGrade ? 1f : Layout.Radius(one);
                        if (join == null || radius > best) { best = math.max(radius, 1f); cut = c; join = new List<Bezier4x3> { one }; }
                        if (radius < 600f)
                        {
                            var two = Layout.Arcs(from, u, to, v, kCompact, out float wide);
                            if (two != null && wide > best * 1.05f && climb <= two.Sum(x => MathUtils.Length(x.xz)) * kGrade) { best = wide; cut = c; join = two; }
                        }
                        if (best >= 600f) break; // comfortable at highway speed
                    }
                    f.gone.UnionWith(cut.gone);
                    if (join == null) continue;
                    if (best < (named ? 60f : kCompact)) { f.why = $"the highway bends or climbs too much to join it at {cut.at.x:0},{cut.at.z:0}{(best > 1f ? $" (a bend of {best:0} m, at least {kCompact:0} m)" : "")}"; return f; }
                    f.bend = math.min(f.bend, best);
                    if (cut.node != Entity.Null) foreach (var x in Courses.Ends(cut.node)) f.keep.Add(x);
                    for (int i = 0; i < join.Count; i++)
                    {
                        bool first = i == 0, last = i == join.Count - 1;
                        var course = new Course { prefab = w.kind.entity, curve = join[i], from = !leaves && first ? cut.node : Entity.Null, to = leaves && last ? cut.node : Entity.Null };
                        f.courses.Add(course); f.check.Add((course, new float2(!leaves && first ? 20f : 0f, leaves && last ? 20f : 0f), w.kind.width));
                    }
                }
            f.mouths = Layout.Mouths(t, pose).Skip(2).ToList();
            // Roads whose lanes could not be read say nothing about how well they match.
            int Lanes(Layout.Arm x) => x.lanes == 0 || m.mine.kind.lanes == 0 ? 0 : math.abs(x.lanes - m.mine.kind.lanes);
            f.score = r.missing * 30f + (Lanes(t.a) + Lanes(t.b)) * 8f + (f.spare ? 25f : 0f) + r.size / 20f + land * 3f + math.max(0f, kEasy - ramp) / 3f + math.max(0f, steep - 0.06f) * 1000f + r.cost / 2000f + (f.Tight ? (kHighway - f.bend) / 5f : 0f);
            return f;
        }

        /// <summary>A road that is there already and would meet the interchange at the same height, as a text, or null.</summary>
        internal static string Blocked(Placed f)
        {
            float2 lo = f.courses[0].curve.a.xz, hi = lo;
            foreach (var c in f.courses) { var b = MathUtils.Bounds(c.curve.xz); lo = math.min(lo, b.min); hi = math.max(hi, b.max); }
            var without = new HashSet<Entity>(f.gone); without.UnionWith(f.keep);
            var roads = Site.Roads(new Bounds2(lo - 40f, hi + 40f), without);
            foreach (var (course, skip, width) in f.check)
            {
                var e = Site.Meets(course.curve, width, skip, roads, out var at);
                if (e != Entity.Null) return $"{City.PrefabOf(e)} {Fmt.Id(e)} at {at.x:0},{at.z:0} is in the way";
            }
            return null;
        }

        /// <summary>
        /// What Instachange is asked for an interchange on a highway that is there, or null when that is nothing for it. side: where the other road
        /// comes from, or its direction where it crosses. Main thread.
        /// </summary>
        internal static JObject Question(Mainline m, string id, float t, string joins, float2 side, string type, string crossing)
        {
            if (joins == "road_ends" || m.twin == null) return null;
            var q = new JObject { ["junction"] = joins, ["highway"] = id, ["t"] = t, ["second_heading_deg"] = NetPlan.Compass(side) };
            if (type != null) q["type"] = type;
            if (joins == "road_crosses" && crossing != null) q["crossing_road"] = crossing;
            if (Selection.Limit != null) q["inside"] = SolveInterchange.Outline(Selection.Limit);
            return q;
        }

        /// <summary>The same for place_interchange: toward only says the side, so the other road comes from there at 60 degrees to the highway or more.</summary>
        private static JObject Question(string id, float t, string joins, float2? toward, string type, string crossing)
        {
            var m = Mainline.Find(id, t); float2 right = Layout.Right(m.dir), side = toward == null ? right : math.normalizesafe(toward.Value - m.centre, right);
            float across = math.dot(side, right), along = math.clamp(math.dot(side, m.dir), -0.5f, 0.5f);
            return Question(m, id, t, joins, m.dir * along + right * ((across < 0f ? -1f : 1f) * math.sqrt(1f - along * along)), type, crossing);
        }

        public static async Task<object> Place(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run");
            string id = Fmt.Req(a, "highway"), joins = Fmt.Req(a, "joins"), type = Fmt.S(a, "type"), prefab = Fmt.S(a, "prefab"), crossing = Fmt.S(a, "crossing_road");
            Kind(joins, out bool both, out _);
            float2? toward = a["toward"] is JArray v ? Fmt.Pos(v) : (float2?)null;
            if (!both && toward == null) throw new ToolError($"{joins} needs \"toward\": [x,z], a place on the side where the other road comes from.");
            bool exact = Fmt.B(a, "exact_place"), asked = prefab != null || type != null, onlyMade = MadeRoads.Is(prefab);
            float max = Fmt.In(a, "max_size", 50f, 3000f, 3000f), t0 = math.saturate(Fmt.F(a, "t", 0.5f));
            var words = (type ?? "").ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var refused = new List<string>();
            string first = null; // why it did not fit where it was asked for
            string whyNoMade = null;

            // Everything that fits so far along the highway, ready-made or made to measure.
            Func<float, bool, List<Placed>> look = (by, made) =>
            {
                var m = Mainline.Find(id, t0);
                if (by != 0f) { m = m.Shifted(by); if (m == null) return new List<Placed>(); }
                int locked = 0;
                List<Design> from;
                if (made)
                {
                    if (m.twin == null) { whyNoMade = "An interchange is made to measure only on a highway with two carriageways."; return new List<Placed>(); }
                    from = MadeRoads.For(joins, m.mine.kind, m.Gap, crossing, out whyNoMade).Where(d => d.size <= max && (MadeRoads.Any(prefab) || prefab == null || d.name.Equals(prefab, StringComparison.OrdinalIgnoreCase)) && words.All(d.name.ToLowerInvariant().Contains)).ToList();
                    if (from.Count == 0 && whyNoMade == null && onlyMade) whyNoMade = $"No interchange made to measure is at most {max:0} m large{(MadeRoads.Any(prefab) ? "" : $" and named \"{prefab}\"")} for this.";
                }
                else from = Designs(joins, type, prefab, max, m.twin != null, out locked);
                var all = On(m, joins, toward, from, asked && !made, false);
                var fits = all.Where(f => f.why == null).ToList();
                if (fits.Count > 0 || made && !onlyMade) return fits;
                if (all.Count > 0) throw new ToolError(kNone + (exact ? "" : ", nor up to 600 m along the highway") + ". " + string.Join("; ", all.Select(f => $"{f.design.name} ({f.design.size:0} m): {f.why}").Take(4)) + ". Try another highway, a simpler type (road_crosses instead of a highway), or a plain bridge without ramps. Otherwise tell the player rather than squeezing one in.");
                if (made) throw new ToolError(whyNoMade ?? kNone + ".");
                throw new ToolError((locked > 0 ? $"The {locked} ready-made interchanges for this are not unlocked yet in this city." : "The game and the player's downloads have no ready-made interchange for this" + (type != null ? $" with \"{type}\" in its name" : "") + $" and a highway {(m.twin != null ? "with two carriageways" : "of one two-way road")}.") + " Build it by hand, or use a bridge without ramps.");
            };

            await MainThreadSystem.City(() => Mainline.Find(id, t0)); // a wrong id is said at once
            if (!dry) await Saves.BeforeWrite();
            // One exact ready-made one was named: then only that. A type is for Instachange first too.
            string instead = ""; // said when Instachange was asked and it is not its own: the agent could not tell the player
            var question = prefab != null ? null : await MainThreadSystem.City(() => Question(id, t0, joins, toward, type, crossing));
            if (question != null)
            {
                var found = await SolveInterchange.Ask(question, true); found.plans.RemoveAll(p => p.Size > max);
                var made = await SolveInterchange.Build(found, dry, true, refused); if (made != null) return made;
                if (refused.Count == 0) refused.AddRange(found.Why.Take(2));
                instead = "Instachange had none that could be built here" + (refused.Count > 0 ? $" ({refused[0]})" : "") + ", so this one is not from it: tell the player. ";
            }
            else if (prefab == null) instead = "Instachange has none for this kind of junction, so this one is not from it. ";
            // Each choice at the place that was asked for first, then further along the highway both ways: ready-made without weaving, the same with a
            // compact join, one made to measure, a very large ready-made one, and one that weaves only when nothing else can be built.
            var passes = onlyMade ? new[] { (0, 9, true) } : prefab != null ? new[] { (0, 9, false) } : asked ? new[] { (0, 9, false), (0, 9, true) }
                : new[] { (0, 1, false), (2, 3, false), (4, 4, true), (5, 5, false), (6, 9, false) };
            var seen = new Dictionary<(float, bool), List<Placed>>();
            int previews = 0, pass = 0;
            foreach (var (low, high, made) in passes)
            {
                int most = kPreviews + kMorePreviews * pass++;
                foreach (float by in exact ? new[] { 0f } : s_Along)
                {
                    if (previews >= most) break;
                    if (!seen.TryGetValue((by, made), out var fits))
                        seen[(by, made)] = fits = await MainThreadSystem.City(() =>
                        {
                            try { return look(by, made); }
                            catch (ToolError e) when (by != 0f || !exact && e.Message.StartsWith(kNone) || !made && passes.Length > 1) { if (by == 0f && first == null) first = e.Message; return new List<Placed>(); }
                        });
                    int tried = 0;
                    foreach (var f in fits)
                    {
                        if (f.rank < low || f.rank > high) continue;
                        if (previews >= most || tried >= (by == 0f ? kTries : kFurther)) break;
                        string stop = await MainThreadSystem.City(() => Blocked(f));
                        if (stop != null) { if (by == 0f) refused.Add($"{f.design.name}: {stop}"); continue; }
                        // A job of a plan rebuilds only highway that its plan built or lists for demolition.
                        string notOurs = Plans.Replaces(Work.Here, await MainThreadSystem.City(() => f.gone.Where(e => City.EM.Exists(e)).Select(e => Fmt.Id(e)).ToList()), "This interchange");
                        // The next candidate may stand on highway that is the plan's own: this one is only left out, with its reason.
                        if (notOurs != null) { if (!refused.Contains(notOurs)) refused.Add(notOurs); continue; }
                        tried++; previews++;
                        var r = await Tools.Build(new BuildOp
                        {
                            kind = OpKind.Courses, courses = f.courses, dryRun = dry,
                            prepare = op =>
                            {
                                if (f.gone.Concat(f.keep).Any(e => !Courses.Alive(e))) throw new ToolError("The highway changed meanwhile. Call this again.");
                                op.entities = f.gone.ToList();
                            }
                        });
                        if (!r.ok) { if (by == 0f || refused.Count < 3) refused.Add($"{f.design.name}: {string.Join(", ", (r.errors ?? new List<string>()).Take(3))}{AtCentre(f, r.errors)}"); continue; }
                        var d = f.design; bool weaves = d.weave != null;
                        return new
                        {
                            ok = true, dry_run = dry ? true : (bool?)null, prefab = d.name, made_by = d.made ? "the mod" : "ready-made", untrusted_title = d.title == null ? null : Fmt.Untrusted(d.title), size_m = Math.Round(d.size), made_to_measure = d.made ? true : (bool?)null, r.cost,
                            weaves_over_m = weaves ? Math.Round(d.weave.Value) : (double?)null, roundabout = d.ring ? true : (bool?)null, steepest_ramp_percent = Math.Round(Steepest(f) * 100f, 1),
                            tightest_highway_bend_m = f.Tight ? Math.Round(f.bend) : (double?)null, past_targets = f.past, others = Others(fits, f), missing_directions = d.missing > 0 ? d.missing : (int?)null,
                            moved_along_the_highway_m = by == 0f ? (float?)null : math.abs(by), replaced_segments = f.gone.Count, ends = r.ends, created = r.created, warnings = r.warnings,
                            note = (dry ? "Nothing was built. To take one of the others, call again with its prefab. " : "") + instead + (by == 0f ? "" : "It did not fit at the place given, so it stands further along the highway. ")
                                + (d.made && !asked ? "No ready-made one without weaving could be built here, or only a far larger one, so this one is made to measure. " : "")
                                + (f.Tight ? $"The highway bends at {f.bend:0} m where it joins, tighter than the usual {kHighway:0} m: nothing with a wider bend fitted. " : "")
                                + (weaves && !asked ? "Every type without weaving was refused here, so this one weaves: tell the player. " : "") + (f.spare ? "It has one more open arm than was asked for. " : "") + "Ends with roads 1 are open: build the other road from them, by id.",
                            refused = refused.Count > 0 ? refused.Take(5).ToArray() : null
                        };
                    }
                }
            }
            throw new ToolError(refused.Count == 0 && first != null ? first : refused.Count == 0 && whyNoMade != null ? whyNoMade : kNone + ", nothing was built. " + string.Join("; ", refused.Take(5)) + ". Clear what is in the way, try another place on the highway, or use a plain bridge without ramps. Otherwise tell the player why and ask: do not piece one together by hand.");
        }
    }
}
