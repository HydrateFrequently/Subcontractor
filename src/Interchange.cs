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
    /// place_interchange: the agent says where on an existing highway and what for, and the mod does the rest. It reads every ready-made
    /// interchange that the player has (the game's and downloads), picks one that fits, turns it onto the highway, and in one step takes
    /// the old stretch away and builds the interchange with smooth joins to what is left. The other roads stay open ends.
    /// R's rule (2026-12-23): no weaving where it can be avoided, so types that weave come last.
    /// </summary>
    internal static class Interchange
    {
        private static EntityManager EM => City.EM;
        /// <summary>How many the game is asked to check before giving up: at the place given, at each place further along, and in all.</summary>
        private const int kTries = 4, kFurther = 2, kPreviews = 10;
        private const string kNone = "No ready-made interchange fits here";
        /// <summary>How far along the highway it looks for a better place, in metres.</summary>
        private static readonly float[] s_Along = { 0f, 150f, -150f, 300f, -300f, 450f, -450f, 600f, -600f };
        /// <summary>What was read of each ready-made one, by the side traffic drives on: reading all takes about a tenth of a second.</summary>
        private static readonly Dictionary<(Entity, bool), Ready> s_Read = new Dictionary<(Entity, bool), Ready>();
        private const float kGrade = 0.05f;
        /// <summary>
        /// Tighter than this is not realistic (R, 2026-12-23), so it is left out unless the player asks for that type. Ramps: the tightest of the
        /// game's own are the loops of its Trumpet (31 m), T (34) and Cloverleaf (36), its Stack has 92; a higher floor would leave none of them.
        /// Wider ones are preferred up to kEasy.
        /// </summary>
        private const float kHighway = 350f, kRamp = 30f, kEasy = 65f;
        private static readonly float[] s_Joins = { 60f, 100f, 150f, 220f, 300f };

        private sealed class Ready { public PrefabInfo info; public Layout layout; public List<(Entity prefab, CompositionFlags upgrades)> roads; public float? weave; public int missing; public float size; public bool ring; }

        private sealed class Fit
        {
            public Ready ready;
            public List<Course> courses = new List<Course>();
            public HashSet<Entity> gone = new HashSet<Entity>(), keep = new HashSet<Entity>();
            public List<(Course course, float2 skip, float width)> check = new List<(Course, float2, float)>();
            public float score;
            public bool spare; // it has an arm that nothing was asked for
            public string why;
        }

        /// <summary>The steepest of the layout's own roads as they would be placed, as a fraction: the type's own design, not the ground's.</summary>
        private static float Steepest(Fit f)
        {
            float most = 0f;
            for (int i = 0; i < f.ready.layout.pieces.Count && i < f.courses.Count; i++) most = math.max(most, Slope(f.courses[i].curve));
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
        private static string[] Others(List<Fit> fits, Fit chosen)
        {
            var r = fits.Where(o => o != chosen).Take(2).Select(o => FormattableString.Invariant($"{o.ready.info.name} ({o.ready.size:0} m): {(o.ready.weave != null ? $"weaves over {o.ready.weave:0} m" : "no weaving")}{(o.ready.ring ? ", roundabout" : "")}, steepest ramp {Steepest(o) * 100f:0.0}%")).ToArray();
            return r.Length == 0 ? null : r;
        }

        /// <summary>The roads of a ready-made layout as the game would build them in this city.</summary>
        private static Ready Read(PrefabInfo info)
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
            if (pieces.Count < 4) return null;
            var l = new Layout(pieces);
            float2 lo = l.nodes[0].xz, hi = lo;
            foreach (var p in l.nodes) { lo = math.min(lo, p.xz); hi = math.max(hi, p.xz); }
            return new Ready { info = info, layout = l, roads = roads, weave = l.Weave(), missing = l.Missing().Count, ring = l.pieces.Any(p => p.ring), size = math.cmax(hi - lo) };
        }

        /// <summary>One interchange on the highway one way round, or a fit with the reason why not.</summary>
        private static Fit Try(Ready r, Layout.Through t, Mainline m, float sign, bool both, float2? toward, bool named)
        {
            var f = new Fit { ready = r };
            r.layout.Bends(t, out float bend, out float ramp, out float steep);
            if (!named && (bend < kHighway || ramp < kRamp)) { f.why = $"too compact to be realistic: {(bend < kHighway ? $"its highway bends at {bend:0} m" : $"its ramps bend at {ramp:0} m")}"; return f; }
            float2 dir = m.dir * sign;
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
            var pose = new Layout.Pose(t, m.centre, dir, y[0], y[1]);
            if (math.abs(pose.grade) > kGrade) { f.why = $"the highway climbs {math.abs(pose.grade) * 100f:0.0}% here (at most {kGrade * 100f:0}%)"; return f; }

            float land = 0f;
            foreach (var p in r.layout.nodes)
            {
                var q = pose.At(p);
                land += math.abs(pose.Zero(p) - City.Ground(q.xz));
                var water = Site.Water(q.xz);
                if (water != null && q.y < water.Value + 1f) { f.why = $"it would stand in the water at {q.x:0},{q.z:0}"; return f; }
            }
            land /= r.layout.nodes.Count;
            for (int i = 0; i < r.layout.pieces.Count; i++)
            {
                var c = new Course { prefab = r.roads[i].prefab, upgrades = r.roads[i].upgrades, curve = r.layout.Placed(r.layout.pieces[i], pose), nodeA = r.layout.NodeOf(r.layout.pieces[i], pose, true), nodeB = r.layout.NodeOf(r.layout.pieces[i], pose, false) };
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
                    Bezier4x3 join = default;
                    float best = 0f;
                    foreach (float length in s_Joins)
                    {
                        var c = m.Follow(w, way, far + length);
                        if (c.why != null) { if (cut == null) { f.why = c.why; return f; } break; }
                        if (c.open && c.along < far + length) { if (cut == null) cut = c; break; } // the highway ends here: this arm stays open
                        var j = leaves ? Layout.Join(at, along, c.at, c.away) : Layout.Join(c.at, -c.away, at, -along);
                        float radius = math.abs(j.a.y - j.d.y) > MathUtils.Length(j.xz) * kGrade ? 1f : Layout.Radius(j);
                        if (radius > best) { best = radius; cut = c; join = j; }
                        if (best > 600f) break; // comfortable at highway speed
                    }
                    f.gone.UnionWith(cut.gone);
                    if (best == 0f) continue;
                    if (best < (named ? 60f : kHighway)) { f.why = $"the highway bends or climbs too much to join it at {cut.at.x:0},{cut.at.z:0}"; return f; }
                    if (cut.node != Entity.Null) foreach (var x in Courses.Ends(cut.node)) f.keep.Add(x);
                    var course = new Course { prefab = w.kind.entity, curve = join, from = leaves ? Entity.Null : cut.node, to = leaves ? cut.node : Entity.Null };
                    f.courses.Add(course); f.check.Add((course, leaves ? new float2(0f, 20f) : new float2(20f, 0f), w.kind.width));
                }
            int lanes = math.abs(t.a.lanes - m.mine.kind.lanes) + math.abs(t.b.lanes - m.mine.kind.lanes);
            f.score = r.missing * 30f + lanes * 8f + (f.spare ? 25f : 0f) + r.size / 20f + land * 3f + math.max(0f, kEasy - ramp) / 3f + math.max(0f, steep - 0.06f) * 1000f + r.info.cost / 2000f;
            return f;
        }

        /// <summary>A road that is there already and would meet the interchange at the same height, as a text, or null.</summary>
        private static string Blocked(Fit f)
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

        private static bool Whole(Ready r) => r.layout.loose.Count == 0 && r.layout.arms.Count >= 3 && r.layout.arms.Count <= 4;

        public static async Task<object> Place(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run");
            string id = Fmt.Req(a, "highway"), joins = Fmt.Req(a, "joins"), type = Fmt.S(a, "type"), prefab = Fmt.S(a, "prefab");
            bool both = joins == "road_crosses" || joins == "highway_crosses", fast = joins == "highway_crosses" || joins == "highway_ends";
            if (!both && joins != "road_ends" && joins != "highway_ends") throw new ToolError("\"joins\" is road_crosses, road_ends, highway_crosses or highway_ends.");
            float2? toward = a["toward"] is JArray v ? Fmt.Pos(v) : (float2?)null;
            if (!both && toward == null) throw new ToolError($"{joins} needs \"toward\": [x,z], a place on the side where the other road comes from.");
            bool exact = Fmt.B(a, "exact_place"), asked = prefab != null || type != null;
            float max = Fmt.In(a, "max_size", 50f, 3000f, 3000f), t0 = math.saturate(Fmt.F(a, "t", 0.5f));
            var words = (type ?? "").ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var refused = new List<string>();
            int lockedOnes = 0;
            string title = null;

            string first = null; // why it did not fit where it was asked for
            Func<float, List<Fit>> look = by =>
            {
                var m = Mainline.Find(id, t0);
                if (by != 0f) { m = m.Shifted(by); if (m == null) return new List<Fit>(); }
                bool named = asked, left = City.Sys<CityConfigurationSystem>().leftHandTraffic;
                var all = new List<Fit>();
                var no = new List<Fit>();
                IEnumerable<PrefabInfo> from = prefab != null ? new[] { City.Find(prefab, "stamp") } : City.Prefabs().Where(p => p.category == "stamp");
                foreach (var info in from)
                {
                    if (info.name == Shapes.Name || words.Length > 0 && !words.All((info.name + " " + info.title).ToLowerInvariant().Contains)) continue;
                    if (!s_Read.TryGetValue((info.entity, left), out var r))
                    {
                        s_Read[(info.entity, left)] = r = Read(info);
                        // Real layouts can only be read in the game: the log shows how each was understood.
                        if (Mod.Diagnostics && r != null) Mod.log.Info($"Interchange {info.name}: {r.size:0} m, {r.layout.pieces.Count} roads, arms {string.Join(" ", r.layout.arms.Select(x => (x.Fast ? "highway" : x.highway ? "two-way highway" : "road") + " " + x.lanes))}, loose ends {r.layout.loose.Count}, ways through {r.layout.Throughs(m.twin != null).Count}, weaves {(r.weave == null ? "no" : $"over {r.weave:0} m")}, missing directions {r.missing}");
                    }
                    if (r == null || !Whole(r) || r.size > max) continue;
                    var ways = r.layout.Throughs(m.twin != null).Where(x => x.others.Count > 0 && x.others.All(o => o.Fast == fast)).ToList();
                    if (ways.Count == 0) continue;
                    if (City.Locked(info.entity)) { lockedOnes++; continue; }
                    Fit best = null, bad = null;
                    foreach (var w in ways)
                        foreach (float sign in new[] { 1f, -1f })
                        {
                            var f = Try(r, w, m, sign, both, toward, named);
                            if (f == null) continue;
                            if (f.why != null) bad = f; else if (best == null || f.score < best.score) best = f;
                        }
                    if (best != null) all.Add(best); else if (bad != null) no.Add(bad);
                }
                if (all.Count == 0)
                {
                    if (no.Count > 0) throw new ToolError(kNone + (exact ? "" : ", nor up to 600 m along the highway") + ". " + string.Join("; ", no.OrderBy(f => f.ready.size).Select(f => $"{f.ready.info.name} ({f.ready.size:0} m): {f.why}").Take(4)) + ". Try another highway, a simpler type (road_crosses instead of a highway), or a plain bridge without ramps. Tell the player rather than squeezing one in.");
                    throw new ToolError((lockedOnes > 0 ? $"The {lockedOnes} ready-made interchanges for this are not unlocked yet in this city." : "The game and the player's downloads have no ready-made interchange for this" + (type != null ? $" with \"{type}\" in its name" : "") + $" and a highway {(m.twin != null ? "with two carriageways" : "of one two-way road")}.") + " Build it by hand, or use a bridge without ramps.");
                }
                // No weaving comes first, unless the player asked for a type. A roundabout in it counts as no weaving (traffic crosses there by design),
                // but agents undid such picks as weaving, at the full price: so it comes after a type without one.
                return all.OrderBy(f => !named && f.ready.weave != null ? 1 : 0).ThenBy(f => !named && f.ready.ring ? 1 : 0).ThenBy(f => f.score).ToList();
            };

            if (!dry) await Saves.BeforeWrite();
            // The place that was asked for first, then further along the highway both ways; all of that without weaving before any that weaves.
            var seen = new Dictionary<float, List<Fit>>();
            int previews = 0;
            foreach (bool weaves in asked ? new[] { false } : new[] { false, true })
            foreach (float by in exact ? new[] { 0f } : s_Along)
            {
                if (!seen.TryGetValue(by, out var fits))
                    seen[by] = fits = await MainThreadSystem.City(() =>
                    {
                        try { return look(by); }
                        catch (ToolError e) when (by != 0f || !exact && e.Message.StartsWith(kNone)) { if (by == 0f) first = e.Message; return new List<Fit>(); }
                    });
                int tried = 0;
                foreach (var f in fits)
                {
                    if (!asked && f.ready.weave != null != weaves) continue;
                    if (previews >= kPreviews || tried >= (by == 0f ? kTries : kFurther)) break;
                    string stop = await MainThreadSystem.City(() => Blocked(f));
                    if (stop != null) { if (by == 0f) refused.Add($"{f.ready.info.name}: {stop}"); continue; }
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
                    if (!r.ok) { if (by == 0f || refused.Count < 3) refused.Add($"{f.ready.info.name}: {string.Join(", ", (r.errors ?? new List<string>()).Take(3))}"); continue; }
                    title = f.ready.info.title;
                    return new
                    {
                        ok = true, dry_run = dry ? true : (bool?)null, prefab = f.ready.info.name, untrusted_title = title == null ? null : Fmt.Untrusted(title), size_m = Math.Round(f.ready.size), r.cost,
                        weaves_over_m = f.ready.weave != null ? Math.Round(f.ready.weave.Value) : (double?)null, roundabout = f.ready.ring ? true : (bool?)null, steepest_ramp_percent = Math.Round(Steepest(f) * 100f, 1),
                        others = Others(fits, f), missing_directions = f.ready.missing > 0 ? f.ready.missing : (int?)null,
                        moved_along_the_highway_m = by == 0f ? (float?)null : math.abs(by), replaced_segments = f.gone.Count, ends = r.ends, created = r.created, warnings = r.warnings,
                        note = (dry ? "Nothing was built. To take one of the others, call again with its prefab. " : "") + (by == 0f ? "" : "It did not fit at the place given, so it stands further along the highway. ") + (weaves && !asked ? "Every type without weaving was refused here, so this one weaves: tell the player. " : "") + (f.spare ? "It has one more open arm than was asked for. " : "") + "Ends with roads 1 are open: build the other road from them, by id.",
                        refused = refused.Count > 0 ? refused.Take(5).ToArray() : null
                    };
                }
            }
            throw new ToolError(refused.Count == 0 && first != null ? first : kNone + ", nothing was built. " + string.Join("; ", refused.Take(5)) + ". Clear what is in the way, try another place on the highway, or use a plain bridge without ramps.");
        }
    }
}
