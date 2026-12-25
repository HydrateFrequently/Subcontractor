using System.Collections.Generic;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Tools;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;

namespace CityMcp
{
    /// <summary>
    /// Build tools where the mod or the game works out the coordinates, so that the agent does not: parallel roads, street grids and
    /// curves that flow on (all three are modes of the game's own road tool), and points given from an existing road. Main thread
    /// only, except Grid. The plane geometry itself is in Geo.
    /// </summary>
    public static class GeoBuild
    {
        /// <summary>Sides of a grid, in metres. Larger grids are too many roads for one step.</summary>
        private const float kGridMin = 16f, kGridMax = 1500f;
        /// <summary>Parallel copies do not join at a corner sharper than this, in degrees.</summary>
        public const double Corner = 10;

        private static Geo.V V(float2 p) => new Geo.V(p.x, p.y);
        private static float2 F(Geo.V v) => new float2((float)v.x, (float)v.z);

        /// <summary>even_slope as an option of build_road: off, not right in the game. The tool even_slope is there with diagnostics on, to be tried.</summary>
        public const bool EvenSlope = false;
        public const string ParallelSchema = "'parallel':{'type':'object','description':'evenly spaced copies beside the road, with the game\\u0027s parallel option: for parallel streets too, joined by cross streets afterwards; a one-way road alternates its direction. Not around sharp corners','properties':{'left':{'type':'integer','description':'copies on the left, seen along the points'},'right':{'type':'integer'},'gap':{'type':'number','description':'metres between the roads, edge to edge'}},'required':['gap']},";

        public const string RelSchema = "'rel':{'type':'object','description':'instead of x/z: a place measured from an existing road','properties':{'from':{'type':'string','description':'node or segment id'},'t':{'type':'number','description':'position 0..1 when from is a segment, default 0.5'},'along':{'type':'string','description':'the segment that gives the direction, from its start_node to its end_node; default from itself, or the only road at a node'},'forward':{'type':'number','description':'metres on in that direction'},'left':{'type':'number','description':'metres to its left; negative is right'}},'required':['from']}";

        /// <summary>Copies to the left and right of a road and the gap between them, or null when none are asked for.</summary>
        public static (int2 count, float gap)? Parallel(JObject a)
        {
            if (!(a["parallel"] is JObject p)) return null;
            var count = new int2(Fmt.I(p, "left", 0, 0, 8), Fmt.I(p, "right", 0, 0, 8));
            if (math.all(count == 0)) throw new ToolError("\"parallel\" needs left or right: how many copies on that side.");
            return (count, Fmt.In(p, "gap", 0f, 500f));
        }

        private static Bezier4x3 CurveOf(Entity segment, string id)
        {
            var em = City.EM;
            if (!em.HasComponent<Edge>(segment) || !em.HasComponent<Curve>(segment)) throw new ToolError($"{id} is not a road segment.");
            return em.GetComponentData<Curve>(segment).m_Bezier;
        }

        /// <summary>The direction of a segment at a place on it, from its start node to its end node, with length 1.</summary>
        private static float2 Direction(Bezier4x3 curve, float t)
        {
            float2 d = MathUtils.Tangent(curve, t).xz;
            if (math.lengthsq(d) < 1e-6f) d = curve.d.xz - curve.a.xz; // a curve whose bend points lie on its ends
            if (math.lengthsq(d) < 1e-6f) throw new ToolError("This segment has no length, so it gives no direction.");
            return math.normalize(d);
        }

        /// <summary>The roads at a node that are not parts of a building, and not previews or removed.</summary>
        private static List<Entity> RoadsAt(Entity node)
        {
            var em = City.EM;
            var l = new List<Entity>();
            if (!em.HasBuffer<ConnectedEdge>(node)) return l;
            foreach (var c in em.GetBuffer<ConnectedEdge>(node, true))
                if (em.Exists(c.m_Edge) && em.HasComponent<Curve>(c.m_Edge) && !em.HasComponent<Owner>(c.m_Edge) && !em.HasComponent<Temp>(c.m_Edge) && !em.HasComponent<Deleted>(c.m_Edge)) l.Add(c.m_Edge);
            return l;
        }

        /// <summary>A point's "rel": the place so far on along an existing road and so far to its left.</summary>
        public static float2 Relative(JObject r)
        {
            var em = City.EM;
            string fromId = Fmt.Req(r, "from"), alongId = Fmt.S(r, "along");
            var from = City.Live(fromId);
            float forward = Fmt.In(r, "forward", -5000f, 5000f, 0f), left = Fmt.In(r, "left", -5000f, 5000f, 0f);
            float2 at;
            Entity segment;
            float t;
            if (em.HasComponent<Edge>(from))
            {
                t = math.saturate(Fmt.F(r, "t", 0.5f));
                at = MathUtils.Position(CurveOf(from, fromId), t).xz;
                segment = alongId != null ? City.Live(alongId) : from;
                if (segment != from) MathUtils.Distance(CurveOf(segment, alongId).xz, at, out t); // the direction of the other road where it is nearest
            }
            else if (em.HasComponent<Node>(from))
            {
                at = em.GetComponentData<Node>(from).m_Position.xz;
                if (alongId != null) segment = City.Live(alongId);
                else
                {
                    var roads = RoadsAt(from);
                    if (roads.Count != 1) throw new ToolError($"{fromId} has {roads.Count} roads, so say which gives the direction: \"along\" with a segment id.");
                    segment = roads[0];
                    alongId = Fmt.Id(segment);
                }
                var curve = CurveOf(segment, alongId);
                var ends = em.GetComponentData<Edge>(segment);
                if (ends.m_Start == from) t = 0f;
                else if (ends.m_End == from) t = 1f;
                else MathUtils.Distance(curve.xz, at, out t);
            }
            else throw new ToolError($"{fromId} is not a road segment or node.");
            return F(Geo.Relative(V(at), V(Direction(CurveOf(segment, alongId ?? fromId), t)), forward, left));
        }

        /// <summary>
        /// The direction in which a road goes on from its open end: for the first piece of a road that flows on from an existing one.
        /// Null when the point is not a node with exactly one road.
        /// </summary>
        public static float2? OpenEnd(ControlPoint start)
        {
            var em = City.EM;
            var node = start.m_OriginalEntity;
            if (node == Entity.Null || !em.Exists(node) || !em.HasComponent<Node>(node)) return null;
            var roads = RoadsAt(node);
            if (roads.Count != 1) return null;
            var curve = em.GetComponentData<Curve>(roads[0]).m_Bezier;
            // Away from the road: against its direction at its start, with it at its end.
            return em.GetComponentData<Edge>(roads[0]).m_Start == node ? -Direction(curve, 0f) : Direction(curve, 1f);
        }

        /// <summary>The direction in which an arc arrives that leaves start in a direction and ends in end.</summary>
        public static float2 Arrive(float2 start, float2 leave, float2 end)
        {
            if (!Geo.ArcEnd(V(start), V(leave), V(end), out var arrive)) throw new ToolError("A smooth piece needs two different places.");
            return F(arrive);
        }

        public static double Angle(float2 a, float2 b) => Geo.Angle(V(a), V(b));

        /// <summary>
        /// A piece that leaves its start in a given direction and reaches its end as one arc: the game's continuous curve mode.
        /// The game reads the leaving direction from the point before the last, and the arriving direction from the last.
        /// </summary>
        public static float2 Smooth(BuildOp op, ControlPoint start, ControlPoint end, float2 leave)
        {
            float2 chord = end.m_Position.xz - start.m_Position.xz;
            if (math.dot(math.normalize(chord), leave) < -0.01f) throw new ToolError("A smooth segment cannot turn back past a half circle: its end lies behind the direction it starts in. Add a point in between.");
            var from = start;
            from.m_OriginalEntity = Entity.Null;
            from.m_Direction = leave;
            // For a half circle the game builds two pieces, and takes the radius from how far this point is from the start.
            from.m_Position.xz = start.m_Position.xz + leave * (math.length(chord) * 0.5f);
            end.m_Direction = Arrive(start.m_Position.xz, leave, end.m_Position.xz);
            op.points = new[] { start, from, end };
            op.mode = NetToolSystem.Mode.Continuous;
            return end.m_Direction;
        }

        /// <summary>Straight pieces get a point at least this often, so that the slope is even along them too.</summary>
        private const float kGradeStep = 40f;

        /// <summary>
        /// build_road's even_slope. The game lets a road follow the ground between its points; a point is exactly as high as its
        /// elevation says. So an even slope is a matter of points often enough, each with the elevation that puts it on the ramp
        /// (the method of the Anarchy mod's constant slope, by Yenyang, MIT licence). Heights that stay: the first and last point,
        /// points that join an existing road, and points whose elevation was given. Where the ramp is far from the ground the game
        /// makes an embankment, a cutting, a bridge or a tunnel by itself. Returns the points and the steepest slope in percent.
        /// </summary>
        public static (JObject[] points, double steepest) Grade(JObject[] pts, System.Func<JObject, ControlPoint> point)
        {
            var l = new List<JObject> { pts[0] };
            for (int i = 1; i < pts.Length; i++)
            {
                JObject from = pts[i - 1], to = pts[i];
                if (to["cx"] == null && !Fmt.B(to, "smooth"))
                {
                    float2 p = point(from).m_Position.xz, q = point(to).m_Position.xz;
                    int n = (int)math.ceil(math.distance(p, q) / kGradeStep);
                    for (int k = 1; k < n; k++)
                    {
                        var m = math.lerp(p, q, k / (float)n);
                        l.Add(new JObject { ["x"] = m.x, ["z"] = m.y });
                    }
                }
                l.Add(to);
            }
            if (l.Count > 200) throw new ToolError("Too long for an even slope in one call: build it in parts.");
            int count = l.Count;
            double[] along = new double[count];
            var given = new double?[count];
            var ground = new float[count];
            float2 last = default;
            for (int i = 0; i < count; i++)
            {
                var c = point(l[i]);
                float2 xz = c.m_Position.xz;
                along[i] = i == 0 ? 0 : along[i - 1] + math.distance(last, xz);
                last = xz;
                ground[i] = City.Ground(xz);
                if (i == 0 || i == count - 1 || c.m_OriginalEntity != Entity.Null || l[i]["elevation"] != null) given[i] = c.m_Position.y;
            }
            var y = Geo.EvenHeights(along, given);
            for (int i = 0; i < count; i++)
            {
                if (given[i] != null) continue;
                // A raised point stands on the water surface where there is water (City.NetPoint adds the depth), so over a river the
                // elevation counts from the surface. Without that the points over the water came out a water depth too high and the
                // pieces beside them too steep (seen in the game on 2026-12-23, SteepSlope in a valley with a river).
                float2 xz = point(l[i]).m_Position.xz;
                float surface = ground[i] + math.max(0f, City.WaterDepth(xz));
                if (y[i] < surface - 0.05f && y[i] > ground[i] + 0.05f)
                    throw new ToolError($"At {Fmt.R(xz.x)},{Fmt.R(xz.y)} the even slope runs through water ({y[i] - ground[i]:0.#} m above the bottom, {surface - y[i]:0.#} m under the surface). Raise the ends so that it bridges the water, or lower them so that it goes under it. Nothing was built.");
                float wanted = math.round((float)(y[i] - (y[i] >= surface ? surface : ground[i])) * 100f) / 100f;
                l[i]["elevation"] = wanted;
                // A road type can be raised or sunk only so far. A point that cannot reach the ramp breaks it, and the game then calls
                // the piece beside it too steep (seen in the game on 2026-12-23, in a valley), so say here what is wrong.
                var c = point(l[i]);
                if (Mod.Diagnostics) Mod.log.Info($"even_slope point {i} at {c.m_Position.x:0.0},{c.m_Position.z:0.0}: ground {ground[i]:0.00}, wanted y {y[i]:0.00} (elevation {wanted:0.00}), the game's point y {c.m_Position.y:0.00}, elevation {c.m_Elevation:0.00}, water {City.WaterDepth(c.m_Position.xz):0.00}");
                if (c.m_OriginalEntity == Entity.Null && math.abs(c.m_Position.y - (float)y[i]) > 0.5f)
                    throw new ToolError($"At {Fmt.R(c.m_Position.x)},{Fmt.R(c.m_Position.z)} the even slope needs the road {wanted:0.#} m {(wanted > 0 ? "above" : "below")} the ground, and this road type can go only to {c.m_Position.y - ground[i]:0.#} m there. Use a road type that can be a bridge or tunnel that high, or move or raise the ends, or give points with an elevation in between. Nothing was built.");
            }
            return (l.ToArray(), System.Math.Round(Geo.Steepest(along, y), 1));
        }

        /// <summary>build_grid: a rectangle of streets, laid out by the game's own grid mode. One preview and one undo step for all of it.</summary>
        public static async Task<object> Grid(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run");
            float snap = math.clamp(Fmt.F(a, "snap", 10f), 0f, 50f);
            var prefab = await MainThreadSystem.City(() => City.Find(Fmt.Req(a, "prefab"), "road").entity);
            if (!dry) await Saves.BeforeWrite();
            var r = await Tools.Build(new BuildOp
            {
                kind = OpKind.Net, prefab = prefab, dryRun = dry, mode = NetToolSystem.Mode.Grid, brief = true,
                prepare = op =>
                {
                    float2 corner, along, opposite;
                    if (Fmt.B(a, "selection"))
                    {
                        var s = Selection.Need();
                        if (s.shape != "box" || s.points.Count != 4) throw new ToolError("The selected area is not a box. Give corner, along and opposite instead.");
                        corner = s.points[0]; along = s.points[1]; opposite = s.points[2];
                    }
                    else
                    {
                        if (a["corner"] == null || a["opposite"] == null) throw new ToolError("Give corner, along and opposite as [x,z], or selection for the player's box.");
                        corner = Fmt.Pos(a["corner"]); opposite = Fmt.Pos(a["opposite"]);
                        // Two corners alone are a box along the map axes: five of twelve helpers left "along" out.
                        along = a["along"] == null ? new float2(opposite.x, corner.y) : Fmt.Pos(a["along"]);
                    }
                    float2 side = along - corner;
                    float width = math.length(side);
                    if (width < 1f) throw new ToolError("\"along\" must be another place than \"corner\": it gives the direction of the first side.");
                    float2 dir = side / width;
                    // The game measures the first side as far as the opposite corner reaches along it, and the second side across it.
                    float first = math.abs(math.dot(opposite - corner, dir)), second = math.abs(math.dot(opposite - corner, new float2(-dir.y, dir.x)));
                    if (first < kGridMin || second < kGridMin) throw new ToolError($"The grid is {first:0} by {second:0} m. Each side needs at least {kGridMin:0} m: \"opposite\" is the corner across from \"corner\".");
                    if (first > kGridMax || second > kGridMax) throw new ToolError($"The grid is {first:0} by {second:0} m. Build at most {kGridMax:0} m a side in one call.");
                    var p0 = City.NetPoint(prefab, corner, 0f, snap, null, 0.5f);
                    var p1 = p0;
                    p1.m_OriginalEntity = Entity.Null;
                    p1.m_Direction = dir;
                    var p2 = City.NetPoint(prefab, opposite, 0f, snap, null, 0.5f);
                    op.points = new[] { p0, p1, p2 };
                }
            });
            return new { r.ok, r.dry_run, r.overlap_allowed, r.cost, roads = r.created_count, r.errors, r.warnings };
        }
    }
}
