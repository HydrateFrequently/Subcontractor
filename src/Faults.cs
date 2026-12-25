using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    /// <summary>One error or warning of the game in a preview, as its icon shows it: what it stands on, and what that collides with.</summary>
    public sealed class Fault
    {
        /// <summary>A road, a node or an object, such as a pillar, with its middle.</summary>
        public sealed class Thing { public string what, id; public float3 at; public bool planned; /** For a road: its borders after the game cut them, see <see cref="Borders"/>. */ public string shape; }

        public string kind;
        public bool warning;
        public float3 at;
        public Thing on, hit;

        /// <summary>Reads one icon. What it stands on is its Owner, what is in the way its Target.</summary>
        internal static Fault Of(EntityManager em, Entity icon, string kind, float3 at, bool warning) => new Fault
        {
            kind = kind, at = at, warning = warning,
            on = em.HasComponent<Owner>(icon) ? Read(em, em.GetComponentData<Owner>(icon).m_Owner, kind == nameof(ErrorType.InvalidShape)) : null,
            hit = em.HasComponent<Target>(icon) ? Read(em, em.GetComponentData<Target>(icon).m_Target) : null
        };

        private static Thing Read(EntityManager em, Entity e, bool shape = false)
        {
            if (e == Entity.Null || !em.Exists(e)) return null;
            bool planned = em.HasComponent<Temp>(e); var r = new Thing { planned = planned, id = planned ? "" : Fmt.Id(e) };
            if (em.HasComponent<Edge>(e) && em.HasComponent<Curve>(e)) { r.what = "road"; r.at = MathUtils.Position(em.GetComponentData<Curve>(e).m_Bezier, 0.5f); if (shape) r.shape = Borders.Of(em, e); }
            else if (em.HasComponent<Node>(e)) { r.what = "node"; r.at = em.GetComponentData<Node>(e).m_Position; }
            else if (em.HasComponent<Transform>(e)) { r.what = "object"; r.at = em.GetComponentData<Transform>(e).m_Position; }
            else return null;
            r.what += " " + City.PrefabOf(e); return r;
        }

        /// <summary>The planned roads that meet three or more at a node, such as where a ramp leaves or joins, with their shapes. Main thread.</summary>
        internal static List<(float3 node, bool start, Thing road)> Joints(EntityManager em, EntityQuery temps)
        {
            var at = new Dictionary<Entity, List<Entity>>(); var r = new List<(float3, bool, Thing)>();
            using (var all = temps.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    if (!em.HasComponent<Edge>(e) || !em.HasComponent<EdgeGeometry>(e) || (em.GetComponentData<Temp>(e).m_Flags & (TempFlags.Delete | TempFlags.Cancel)) != 0) continue;
                    var edge = em.GetComponentData<Edge>(e);
                    foreach (var n in new[] { edge.m_Start, edge.m_End }) { if (!at.TryGetValue(n, out var l)) at[n] = l = new List<Entity>(); l.Add(e); }
                }
            foreach (var kv in at)
                if (kv.Value.Count >= 3 && em.HasComponent<Node>(kv.Key))
                    foreach (var e in kv.Value) { var t = Read(em, e, true); if (t != null) r.Add((em.GetComponentData<Node>(kv.Key).m_Position, em.GetComponentData<Edge>(e).m_Start == kv.Key, t)); }
            return r;
        }
    }

    /// <summary>
    /// How a road of a preview looks after the game cut it at its nodes, for the scripted test: the lengths of the left and right border of both halves of
    /// the road (EdgeGeometry m_Start, m_End) and of the node pieces at its start and end (EdgeNodeGeometry m_Left, m_Right), and where a border runs
    /// backwards, by the game's own test for InvalidShape (Game.Net.ValidationHelpers.CheckSegmentShape: 8 steps, a cross product below 0).
    /// </summary>
    internal static class Borders
    {
        public const string kHead = "edge_start_m\tedge_end_m\tnode_start_m\tnode_end_m\tfolded";
        public static readonly string kBlank = new string('\t', 4);

        /// <summary>Five fields with tabs between them; lengths as left/right, a node as its left piece's then its right piece's.</summary>
        public static string Of(EntityManager em, Entity e)
        {
            if (!em.HasComponent<EdgeGeometry>(e)) return kBlank;
            var g = em.GetComponentData<EdgeGeometry>(e); var folded = new List<string>();
            bool edge = math.any(g.m_Start.m_Length + g.m_End.m_Length > 0.1f);
            if (edge) { Fold(g.m_Start, "edge start", folded); Fold(g.m_End, "edge end", folded); }
            string a = Node(em, e, true, folded), b = Node(em, e, false, folded);
            return string.Join("\t", L(g.m_Start), L(g.m_End), a, b, folded.Count == 0 ? (edge ? "none" : "too short to test") : string.Join(", ", folded));
        }

        private static string Node(EntityManager em, Entity e, bool start, List<string> folded)
        {
            EdgeNodeGeometry n;
            if (start) { if (!em.HasComponent<StartNodeGeometry>(e)) return ""; n = em.GetComponentData<StartNodeGeometry>(e).m_Geometry; }
            else { if (!em.HasComponent<EndNodeGeometry>(e)) return ""; n = em.GetComponentData<EndNodeGeometry>(e).m_Geometry; }
            string w = start ? "node start" : "node end";
            if (math.any(n.m_Left.m_Length > 0.05f) | math.any(n.m_Right.m_Length > 0.05f)) { Fold(n.m_Left, w + " left piece", folded); Fold(n.m_Right, w + " right piece", folded); }
            return L(n.m_Left) + " " + L(n.m_Right);
        }

        /// <summary>The game's test, step by step: a border that runs backwards against the line across the road.</summary>
        private static void Fold(Segment s, string what, List<string> folded)
        {
            float3 a = s.m_Left.a, b = s.m_Right.a, y = b - a;
            for (int i = 1; i <= 8; i++)
            {
                float t = i / 8f; float3 d = MathUtils.Position(s.m_Left, t), c = MathUtils.Position(s.m_Right, t);
                float3 l = d - a, r = c - b, across = c - d;
                if (math.lengthsq(l) < 0.0001f) l = 0f;
                if (math.lengthsq(r) < 0.0001f) r = 0f;
                bool left = math.cross(l, y).y < 0f, right = math.cross(r, across).y < 0f;
                if (left || right) folded.Add(FormattableString.Invariant($"{what} {(left ? right ? "both borders" : "left border" : "right border")} step {i}/8 at {d.x:0},{d.z:0}"));
                a = d; b = c; y = across;
            }
        }

        private static string L(Segment s) => FormattableString.Invariant($"{s.m_Length.x:0.0}/{s.m_Length.y:0.0}");
    }

    /// <summary>
    /// Every error of every refused variant, one line each, for the scripted test of the interchanges. The answer for the agent stays short.
    /// </summary>
    internal static class Faults
    {
        public const string kHead = "group\tcase\ttry\ttype\tsize_m\terror\tlevel\tx\tz\theight_m\tabove_ground_m\ton\troad\tpiece\tpiece_from_m\tpiece_to_m\tin_the_way\tits_road\tits_piece\tits_id\t" + Borders.kHead + "\t" + kLooks + "\t" + kPosts + "\tpicture\n";
        /// <summary>The joint nearest to an error, and how far away that is.</summary>
        private const string kLooks = "joint\tjoint_away_m\tjoint_angle_deg\tangle_after_30_m_deg\tramp_slope_pct\troad_slope_pct\tslopes_apart_pct\theights_apart_m";
        /// <summary>For a pillar on a road: how far away the solver expected a post of the same road, whether the game was to put that between two nodes, how much room
        /// it was to have beside the nearest road (under 0: on it), and how high the road that is hit lies above the land there.</summary>
        private const string kPosts = "expected_post_away_m\texpected_between_nodes\texpected_room_m\thit_road_above_ground_m";
        public const string kAngleHead = "group\tcase\ttry\ttype\tgame\tx\tz\theight_m\tabove_ground_m\tramp\troad\tway\tangle_deg\tangle_after_30_m_deg\tramp_slope_pct\troad_slope_pct\tslopes_apart_pct\theights_apart_m\tramp_piece_m\n";
        public const string kJointHead = "group\tcase\ttype\tsize_m\tnode_x\tnode_z\tnode_height_m\tend\troad\tpiece\tprefab\t" + Borders.kHead + "\n";
        private const int kJointBytes = 1500000;
        private static readonly List<(string line, string kind, bool warning)> s_Lines = new List<(string, string, bool)>();
        private static int s_Tries;

        /// <summary>A place where a ramp leaves or joins, as Instachange measured it on its roads: the names of the two roads, and what makes such a place look good or bad.</summary>
        private sealed class Joint { public string ramp, road; public bool leaves; public double[] at; public double angle_deg, angle_after_30_m_deg, ramp_slope_pct, road_slope_pct, slopes_apart_pct, heights_apart_m, ramp_piece_m; }

        /// <summary>Where Instachange expects a post of a bridge. room_m: to the nearest road below, under 0 it stands on it.</summary>
        private sealed class Post { public string road; public double[] at; public bool between_nodes; public double room_m; }

        /// <summary>Notes what the game said about a plan of Instachange. from: places are told from there, otherwise from the middle of its nodes. On the main thread.</summary>
        public static void Tried(Instachange.Plan plan, float2? from, List<Course> roads, BuildResult said)
        {
            var joints = plan.joints?.ToObject<List<Joint>>() ?? new List<Joint>(); var posts = plan.posts?.ToObject<List<Post>>() ?? new List<Post>();
            var at = plan.nodes.Select(n => new float2((float)n.at[0], (float)n.at[2])).ToList(); float2 middle = from ?? at.Aggregate((a, b) => a + b) / at.Count;
            if (!said.ok) { Note(plan.type, plan.Size, middle, roads, said, joints, posts); return; }
            Taken(plan.type, middle, joints); Joints(plan.type, plan.Size, middle, roads, said);
        }

        /// <summary>Errors without a place, such as a limit of the mod, count too.</summary>
        private static void Note(string type, double size, float2 middle, List<Course> roads, BuildResult said, List<Joint> joints, List<Post> posts)
        {
            lock (s_Lines)
            {
                s_Tries++; Angles(type, "refused", middle, joints); s_Spots.Clear();
                foreach (var f in said.faults ?? new List<Fault>()) if (!f.warning) s_Spots.Add(f.at);
                if (s_Lines.Count > 20000) return;
                foreach (var f in said.faults ?? new List<Fault>())
                {
                    Course on = On(roads, f.on), hit = On(roads, f.hit); string blank = "\t";
                    Add(type, size, f.kind, f.warning, string.Join("\t", N(f.at.x - middle.x), N(f.at.z - middle.y), N(f.at.y), N(f.at.y - City.Ground(f.at.xz)), f.on?.what ?? "",
                        on == null ? blank + blank + blank : string.Join("\t", on.name, N(on.A.y - City.Ground(on.A.xz)), N(on.B.y - City.Ground(on.B.xz))), f.hit?.what ?? "", hit?.name ?? blank, f.hit?.id ?? "", f.on?.shape ?? Borders.kBlank, Nearest(joints, f.at), Expected(posts, f, on, hit)));
                }
                foreach (string e in said.errors ?? new List<string>()) if (!Placed(e)) Add(type, size, e, false, new string('\t', 29));
            }
        }

        private static readonly List<string> s_Angles = new List<string>();
        private static readonly List<float3> s_Spots = new List<float3>();
        private static List<(string name, float3 at, double angle)> s_Built = new List<(string, float3, double)>();

        /// <summary>Notes the joints of a variant that the game took.</summary>
        private static void Taken(string type, float2 middle, List<Joint> joints)
        {
            lock (s_Lines)
            {
                s_Tries++; Angles(type, "taken", middle, joints); s_Spots.Clear();
                s_Built = joints.Select(j => (Name(j), new float3((float)j.at[0], (float)j.at[1], (float)j.at[2]), j.angle_deg)).ToList();
            }
        }

        private static void Angles(string type, string game, float2 middle, List<Joint> joints)
        {
            if (s_Angles.Count > 5000) return;
            foreach (var j in joints)
                s_Angles.Add(string.Join("\t", s_Tries.ToString(CultureInfo.InvariantCulture), Clean(type), game, N(j.at[0] - middle.x), N(j.at[2] - middle.y), N(j.at[1]), N(j.at[1] - City.Ground(new float2((float)j.at[0], (float)j.at[2]))), j.ramp, j.road, j.leaves ? "leaves" : "joins", Look(j), N(j.ramp_piece_m)));
        }

        private static string Name(Joint j) => $"{j.ramp} {(j.leaves ? "leaves" : "joins")} {j.road}";
        private static string Look(Joint j) => string.Join("\t", N(j.angle_deg), N(j.angle_after_30_m_deg), N(j.ramp_slope_pct), N(j.road_slope_pct), N(j.slopes_apart_pct), N(j.heights_apart_m));

        private static string Nearest(List<Joint> joints, float3 at)
        {
            Joint best = null; double near = 1e9;
            foreach (var j in joints) { double x = j.at[0] - at.x, z = j.at[2] - at.z, d = Math.Sqrt(x * x + z * z); if (d < near) { near = d; best = j; } }
            return best == null ? new string('\t', 7) : string.Join("\t", Name(best), N(near), Look(best));
        }

        private static string Expected(List<Post> posts, Fault f, Course on, Course hit)
        {
            if (!(f.on?.what ?? "").Contains("Pillar")) return new string('\t', 3);
            string track = on?.name?.Split('\t')[0]; Post best = null; double near = 1e9;
            foreach (var p in posts ?? new List<Post>()) if (track == null || p.road == track) { double x = p.at[0] - f.at.x, z = p.at[2] - f.at.z, d = Math.Sqrt(x * x + z * z); if (d < near) { near = d; best = p; } }
            float3? low = hit == null ? f.hit?.at : null; float least = 1e9f;
            if (hit != null) for (int i = 0; i <= 32; i++) { var q = MathUtils.Position(hit.curve, i / 32f); float d = math.distance(q.xz, f.at.xz); if (d < least) { least = d; low = q; } }
            return string.Join("\t", best == null ? "none" : N(near), best == null ? "" : best.between_nodes ? "yes" : "no", best == null ? "" : N(best.room_m), low == null ? "" : N(low.Value.y - City.Ground(low.Value.xz)));
        }

        /// <summary>Lines for the file with every joint that was planned, its angle and slopes.</summary>
        public static List<string> TakeAngles(string group, string name)
        {
            lock (s_Lines) { var r = s_Angles.Select(l => group + "\t" + Clean(name) + "\t" + l + "\n").ToList(); s_Angles.Clear(); return r; }
        }

        /// <summary>Where to look at the variant that the game refused last, which is the one that still stands there: the place with the most errors around it. And which try it was.</summary>
        public static (float3 at, int tried)? Worst()
        {
            lock (s_Lines)
            {
                if (s_Spots.Count == 0) return null; float3 best = s_Spots[0]; int most = 0;
                foreach (var p in s_Spots) { int n = s_Spots.Count(q => math.distance(p.xz, q.xz) < 90f); if (n > most) { most = n; best = p; } }
                var near = s_Spots.Where(q => math.distance(best.xz, q.xz) < 90f).ToList(); float3 sum = default; foreach (var q in near) sum += q;
                return (sum / near.Count, s_Tries);
            }
        }

        /// <summary>The joints of the last variant that the game took.</summary>
        public static List<(string name, float3 at, double angle)> Built() { lock (s_Lines) return s_Built; }

        private static readonly List<string> s_Joints = new List<string>();
        private static int s_JointBytes;

        /// <summary>The roads where ramps leave and join in a preview that the game accepted, to compare with the refused ones. A few hundred KB at most. Main thread.</summary>
        private static void Joints(string type, double size, float2 middle, List<Course> roads, BuildResult said)
        {
            lock (s_Lines)
                foreach (var j in said.joints ?? new List<(float3, bool, Fault.Thing)>())
                {
                    if (s_JointBytes > kJointBytes) return;
                    var on = On(roads, j.road); string l = string.Join("\t", Clean(type), N(size), N(j.node.x - middle.x), N(j.node.z - middle.y), N(j.node.y), j.start ? "start" : "end",
                        on == null ? "\t" : on.name, Clean(j.road.what), j.road.shape ?? Borders.kBlank);
                    s_JointBytes += l.Length + 40; s_Joints.Add(l);
                }
        }

        /// <summary>The joint lines since the last time, for the file. An empty group starts a new batch.</summary>
        public static List<string> TakeJoints(string group, string name)
        {
            lock (s_Lines) { if (group == "") s_JointBytes = 0; var r = s_Joints.Select(l => group + "\t" + Clean(name) + "\t" + l + "\n").ToList(); s_Joints.Clear(); return r; }
        }

        private static readonly List<string> s_Cases = new List<string>();

        /// <summary>Keeps a question that had no plan, or a plan that the game refused. The junction is not in the text of the solver, which reads over a line that it does not know.</summary>
        public static void Failed(string junction, string text)
        {
            int head = text?.IndexOf('\n') ?? -1; if (head < 0) return;
            lock (s_Lines) if (s_Cases.Count < 100) s_Cases.Add(text.Insert(head + 1, "junction " + junction + "\n"));
        }

        /// <summary>The questions that failed since the last time, each for a file of its own.</summary>
        public static List<string> TakeCases() { lock (s_Lines) { var r = s_Cases.ToList(); s_Cases.Clear(); return r; } }

        /// <summary>What was noted since the last time, as lines for the file.</summary>
        public static List<(string line, string kind, bool warning)> Take(string group, string name, string picture = "", int pictured = 0)
        {
            string last = pictured.ToString(CultureInfo.InvariantCulture) + "\t";
            lock (s_Lines) { var r = s_Lines.Select(l => (group + "\t" + Clean(name) + "\t" + l.line + "\t" + (picture != "" && l.line.StartsWith(last, StringComparison.Ordinal) ? picture : "") + "\n", l.kind, l.warning)).ToList(); s_Lines.Clear(); s_Tries = 0; return r; }
        }

        private static bool Placed(string error) => System.Text.RegularExpressions.Regex.IsMatch(error, @"^\w+ at -?\d+,-?\d+");

        private static void Add(string type, double size, string kind, bool warning, string rest) =>
            s_Lines.Add((string.Join("\t", s_Tries.ToString(CultureInfo.InvariantCulture), Clean(type), N(size), Clean(kind), warning ? "warning" : "error", rest), Clean(kind), warning));

        /// <summary>The planned road that a part of the preview belongs to: the game may have cut it, so the one that runs through its place.</summary>
        internal static Course On(List<Course> roads, Fault.Thing t)
        {
            if (t == null || !t.planned) return null;
            Course best = null; float near = t.what.StartsWith("object", StringComparison.Ordinal) ? 60f : 15f; bool flat = near > 15f; // a pillar hangs below its road
            foreach (var c in roads) for (int i = 0; i <= 16; i++)
            {
                var d = MathUtils.Position(c.curve, i / 16f) - t.at; if (flat && d.y < -2f) continue; float x = flat ? math.length(d.xz) * 4f + math.abs(d.y) * 0.5f : math.length(d); if (x < near) { near = x; best = c; }
            }
            return best;
        }

        private static string N(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        private static string Clean(string s) => Fmt.Cut((s ?? "").Replace('\t', ' ').Replace('\n', ' '), 300);
    }
}
