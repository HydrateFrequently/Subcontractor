using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;

namespace CityMcp
{
    /// <summary>
    /// The tasks of the standard test. Each has its own empty place, found by a fixed rule on a fixed map, so every run builds in the same spot.
    /// The tools are called as an agent calls them, and what they say is checked against what really stands in the city afterwards.
    /// A task that breaks off is a failed check, and the next task goes on.
    /// </summary>
    internal sealed partial class BenchTasks
    {
        private const string kHighway = "Highway Oneway - 2 lanes", kWide = "Highway Oneway - 3 lanes", kRamp = "Highway Oneway - 1 lane", kRoad = "Medium Road";
        private const int kMoney = 200000000;
        private const float kSteepLook = 8f;
        /// <summary>The last resort as measured, with the same leeway as the targets: highways 150 m and 8 %.</summary>
        private const float kLastMeasured = 135f, kLastSlope = 8.5f;
        private const float kRampRadius = 30f, kRampSlope = 6.5f; // the least ramp bend place_interchange accepts, and the guide's "about 6%" with the same leeway as the highway's 4%
        private const float kRadius = 350f, kMeasured = 315f; // the bend that is asked for, and the least that may be measured: the inner carriageway is a little tighter

        private readonly BenchReport m_Report;
        private readonly string m_Dir;
        private readonly CancellationToken m_Stop;
        private readonly List<Bounds2> m_Used = new List<Bounds2>();
        /// <summary>How the running part finds another place, and the places it gave up because its first highway was refused there.</summary>
        private Func<Task<float2?>> m_Next;
        private readonly List<float2> m_Tried = new List<float2>();

        /// <summary>
        /// The highway that a part starts from. When the game refuses it, or bad says that it does not suit the part, the next place is tried, up to
        /// four in all, instead of leaving the part out: where it is built is not the subject of the test (standard test, 2026-12-24: three parts
        /// were not run because their highway would have stood 93 to 397 m above a valley). The answer of the last try and its place.
        /// </summary>
        private async Task<(Said said, float2 c)> Start(float2 c, Func<float2, JObject> args, Func<Said, string> bad = null)
        {
            var notes = new List<string>();
            for (int i = 0; ; i++)
            {
                var said = await Call("build_highway", args(c));
                string why = !said.Ok ? said.Told : bad?.Invoke(said);
                if (why == null || i == 3) { if (notes.Count > 0) m_Report.look.Add(m_Part.name + ": other places were tried first: " + string.Join("; ", notes)); return (said, c); }
                float2? next = m_Next == null ? null : await m_Next.Invoke().ContinueWith(t => t.Status == TaskStatus.RanToCompletion ? t.Result : null);
                if (next == null) return (said, c);
                if (said.Ok) { await Call("undo_last", new JObject()); await Settle(); }
                notes.Add(FormattableString.Invariant($"{c.x:0},{c.y:0}: ") + Fmt.Cut(why, 120));
                m_Tried.Add(c);
                c = next.Value;
                m_Part.place = FormattableString.Invariant($"{c.x:0},{c.y:0}");
            }
        }
        private BenchPart m_Part;

        public BenchTasks(BenchReport report, string dir, CancellationToken stop) { m_Report = report; m_Dir = dir; m_Stop = stop; }

        public async Task All()
        {
            await Part("Highway", new float2(1000f, 700f), HighwayTask);
            await Part("Interchange", new float2(1200f, 900f), InterchangeTask);
            // Where the ramps stood before 0.5.0: the spot near the middle, where a cutting can make the game refuse the joint asked for. The calculator
            // then offers the nearest place that works, so the check is that the joint is where it announced.
            await Part("Ramps at a hard place", new float2(1100f, 500f), c => RampTask(c, true));
            // Flat along both lines, so that the highway stays near the ground and really touches the zoned buildings (the first run stood 93 m up a hill).
            await Part("Clearing the way", new float2(1000f, 800f), ClearingTask, c => new[] { new Bounds2(c + new float2(-950f, 390f), c + new float2(950f, 510f)), new Bounds2(c + new float2(-950f, -410f), c + new float2(950f, -290f)) });
            await Part("High bridge", new float2(700f, 150f), BridgeTask, null, Valley);
            await Part("Even slope", new float2(450f, 250f), SlopeTask);
            // Last, so that the places of the parts before stay as they were. Flat along the highway, so that it has no cuttings: the joint asked for must be accepted.
            await Part("Ramps partway", new float2(1100f, 500f), c => RampTask(c, false), c => new[] { new Bounds2(c + new float2(-1000f, 240f), c + new float2(1000f, 360f)) });
            await Networks();
        }

        // ---- the tasks ----

        /// <summary>A highway with one bend: price, bends, heights, undo.</summary>
        private async Task HighwayTask(float2 c)
        {
            var args = new JObject { ["prefab"] = kHighway, ["points"] = Points(c, -900, -300, 100, -300, 700, 500) };
            var box = Around(c, 1000f, 700f);
            var before = await Roads(box, kHighway);
            var dry = await Call("build_highway", With(args, "dry_run", true));
            m_Report.Add("highway.preview", "Previewing a highway builds nothing", dry.ok && (await Roads(box, kHighway)).Count == before.Count, dry.Told);
            var made = await Paid("highway", "The highway", "build_highway", args, dry.ok ? dry.Number("cost") : null);
            if (!made.ok) return;
            await Shape("highway", "The highway", await Roads(box, kHighway));
            m_Report.Add("highway.heights", "The highway stands at the heights it planned", made.Number("heights_off_by_at_most_m") <= 0.5, FormattableString.Invariant($"off by at most {made.Number("heights_off_by_at_most_m")} m"));
            await Picture("highway", c + new float2(100f, -200f), 900f, "Highway: are the bend and the heights smooth?");
            var undone = await Call("undo_last", new JObject());
            await Settle();
            int left = (await Roads(box, kHighway)).Count - before.Count;
            m_Report.Add("highway.undo", "Undo takes the whole highway away again", undone.Ok && left == 0, undone.Ok ? FormattableString.Invariant($"{left} pieces left") : undone.Told);
        }

        /// <summary>An interchange on a straight highway, the calculator's yes and no, and a road from the open ends.</summary>
        private async Task InterchangeTask(float2 c)
        {
            var main = await Call("build_highway", new JObject { ["prefab"] = kHighway, ["points"] = Points(c, -1150, 400, 1150, 400) });
            if (!main.Ok) { m_Report.Skip("interchange", "An interchange is placed on a highway", "the highway for it was not built: " + main.Told); return; }
            await Settle();
            var middle = c + new float2(0f, 400f);
            string on = (await Roads(Around(middle, 300f, 60f), kHighway)).OrderBy(s => math.distance((s.a.xz + s.b.xz) / 2f, middle)).Select(s => s.id).FirstOrDefault();
            if (on == null) { m_Report.Skip("interchange", "An interchange is placed on a highway", "no piece of the highway was found"); return; }
            var ask = new JObject { ["highway"] = on, ["joins"] = "highway_ends", ["toward"] = At(c + new float2(0f, -600f)) };
            var dry = await Call("place_interchange", With(ask, "dry_run", true));
            var placed = await Paid("interchange", "The interchange", "place_interchange", ask, dry.ok ? dry.Number("cost") : null);
            if (!placed.ok) return;
            m_Report.Add("interchange.weave", "The interchange has every direction and does not weave", placed.data["weaves_over_m"] == null && placed.data["weaves"] == null && placed.data["missing_directions"] == null, FormattableString.Invariant($"{placed.data["prefab"] ?? placed.data["type"]}, weaves over: {placed.data["weaves_over_m"] ?? placed.data["weaves"] ?? "nothing"}, missing directions: {placed.data["missing_directions"] ?? "none"}"));
            var open = (placed.data["ends"] as JArray ?? new JArray()).Where(e => (int?)e["roads"] == 1).Select(e => (string)e["id"]).ToList();
            m_Report.Add("interchange.ends", "The interchange names its two open ends", open.Count == 2, FormattableString.Invariant($"{open.Count} open ends"));
            await Picture("interchange", middle, 700f, "Interchange: do the ramps look right, and does each get its own lane?");
            if (open.Count != 2) return;

            var (at, away) = await Main(() => Ending(open));
            float2 side = Layout.Right(away), near = at + away * 150f + side * 400f, far = at + away * 650f + side * 200f;
            var ends = new JArray(open.Select(x => (object)x).ToArray());
            // A bend of about 230 m would be needed: it has to say no, and to offer something that can be built.
            var no = await Call("road_calculator", new JObject { ["from_ends"] = ends, ["points"] = new JArray { At(near) } });
            m_Report.Add("calculator.no", "The calculator refuses a road with a bend that is too tight", no.ok && (bool?)no.data["fits"] == false, no.ok ? Fmt.Cut((string)no.data["wrong"] ?? "it said that the road fits", 200) : no.Told);
            var offer = no.ok ? no.data["solution"] as JObject : null;
            int? number = (int?)offer?["number"];
            if (number != null)
            {
                var other = await Paid("calculator.offer", "The way round that the calculator offers", "build_highway", new JObject { ["number"] = number }, (double?)offer["cost"]);
                if (other.ok)
                {
                    var back = await Call("undo_last", new JObject());
                    await Settle();
                    bool free = await Main(() => open.All(Open));
                    m_Report.Add("calculator.undo", "Undo makes the interchange's ends open again", back.Ok && free, back.Ok ? free ? null : "an end is not open" : back.Told);
                    if (!free) return;
                }
            }
            else m_Report.Add("calculator.offer", "The calculator offers a way out", offer != null || no.ok && no.data["note"] != null, offer != null ? "move an end: " + offer["change"] : no.ok ? (string)no.data["note"] : no.Told);

            var yes = await Call("road_calculator", new JObject { ["from_ends"] = ends, ["points"] = new JArray { At(far) } });
            var road = yes.ok ? yes.data["road"] as JObject : null;
            m_Report.Add("calculator.yes", "The calculator finds the road that does fit", road?["number"] != null, yes.ok ? road != null ? FormattableString.Invariant($"{road["length_m"]} m, tightest bend {road["tightest_radius_m"]} m") : Fmt.Cut((string)yes.data["wrong"], 200) : yes.Told);
            if (road?["number"] == null) return;
            var joined = await Paid("calculator.built", "The road the calculator promised", "build_highway", new JObject { ["number"] = road["number"] }, (double?)road["cost"]);
            if (!joined.ok) return;
            bool both = await Main(() => open.All(id => { var n = Fmt.Entity(id); return Courses.Alive(n) && Courses.Ends(n).Count == 2; }));
            m_Report.Add("calculator.joined", "It joins both open ends of the interchange", both, both ? null : "an end is still open");
            m_Report.Add("calculator.bend", "Its bends are as wide as the calculator said", joined.Number("tightest_radius_m") >= kRadius && joined.Number("tightest_radius_m") >= (double?)road["tightest_radius_m"] - 1, FormattableString.Invariant($"{joined.Number("tightest_radius_m")} m"), joined.Number("tightest_radius_m"), "m");
            await Picture("joined-road", at + away * 200f, 600f, "Road from the interchange: does it go on from the ramps without a kink?");
        }

        /// <summary>A ramp that leaves a highway partway and one that joins it, with a lane more on the highway there.</summary>
        private async Task RampTask(float2 c, bool hard)
        {
            var box = Around(c, 1050f, 480f);
            // The ordinary place: the highway near the ground all along, so that the game cuts it nowhere for its height (Partway.Cut).
            var (main, at0) = await Start(c, x => new JObject { ["prefab"] = kHighway, ["points"] = Points(x, -1000, 300, 1000, 300) },
                hard ? (Func<Said, string>)null : x => x.Number("highest_above_ground_m") > 3 || x.Number("deepest_below_ground_m") > 3 ? FormattableString.Invariant($"the highway would stand {x.Number("highest_above_ground_m")} m above and {x.Number("deepest_below_ground_m")} m below the ground") : null);
            c = at0; box = Around(c, 1050f, 480f);
            if (!main.Ok) { m_Report.Skip(hard ? "ramp.hard" : "ramp.off", "A ramp leaves a highway partway", "the highway for it was not built: " + main.Told); return; }
            await Settle();
            float2 east = new float2(1f, 0f);
            foreach (bool leaves in new[] { true, false })
            {
                string id = (hard ? "ramp.hard." : "ramp.") + (leaves ? "off" : "on"), what = (leaves ? "The ramp that leaves the highway partway" : "The ramp that joins the highway partway") + (hard ? ", at a hard place," : "");
                var before = await Roads(box, kHighway);
                int ramps = (await Roads(box, kRamp)).Count, wides = (await Roads(box, kWide)).Count;
                float length = before.Sum(s => MathUtils.Length(s.curve.xz));
                // Traffic keeps right, so the carriageway to the east is the southern one, on the ramps' side.
                var at = c + new float2(leaves ? -550f : 650f, 300f);
                var on = before.Where(s => math.dot(Layout.Tangent(s.curve, 0.5f), east) > 0.9f).OrderBy(s => math.distance((s.a.xz + s.b.xz) / 2f, at)).FirstOrDefault();
                if (on == null) { m_Report.Skip(id, what, "no piece of the highway was found"); continue; }
                var ask = new JObject { [leaves ? "leave_highway" : "join_highway"] = on.id, ["points"] = new JArray { At(c + new float2(leaves ? 0f : 100f, -250f)) } };
                var plan = await Call("road_calculator", ask);
                var road = plan.ok ? plan.data["road"] as JObject ?? plan.data["solution"] as JObject : null;
                if (road?["number"] == null) { m_Report.Add(id + ".built", what + " is built", false, plan.ok ? Fmt.Cut((string)plan.data["wrong"] ?? "no road was offered", 200) : plan.Told); continue; }
                var made = await Paid(id, what, "build_highway", new JObject { ["number"] = road["number"], ["replace_highway"] = true }, (double?)road["cost"]);
                if (!made.ok) continue;
                var (joint, ramp, through, lane) = await Main(() => Links(Now(box, kHighway), Now(box, kWide), Now(box, kRamp), leaves));
                var asked = (MathUtils.Position(on.curve, 0.5f)).xz; // leave_t and join_t were not given: the middle of that piece
                float moved = joint.Equals(default(float2)) ? float.MaxValue : math.distance(joint, asked);
                // At a hard place the calculator may move the joint along the highway and say so ("200 m further along"): then it must be there.
                float shift = BenchReport.Shift((string)road["change"]), off = shift == 0f ? moved : math.abs(moved - math.abs(shift));
                string took = FormattableString.Invariant($"; the calculator took {plan.ms} ms");
                if (!hard || shift == 0f)
                    m_Report.Add(id + ".place", what + " meets the highway where it was asked to", moved <= 40f, moved == float.MaxValue ? "no joint was found" : FormattableString.Invariant($"{moved:0} m from the place asked for ({asked.x:0},{asked.y:0}), at {joint.x:0},{joint.y:0}") + took, moved == float.MaxValue ? (double?)null : moved, "m");
                else
                    m_Report.Add(id + ".place", what + " meets the highway where the calculator said it would", moved != float.MaxValue && off <= 40f, moved == float.MaxValue ? "no joint was found" : FormattableString.Invariant($"it said {(string)road["change"]}; the joint is {moved:0} m from the place asked for ({asked.x:0},{asked.y:0}), at {joint.x:0},{joint.y:0}, {off:0} m from where it said") + took, moved == float.MaxValue ? (double?)null : off, "m");
                string extra = await Main(() => ExtraLane(Now(box, kWide), Now(box, kHighway), joint));
                m_Report.Add(id + ".lane", what + " has a lane of its own on the highway", lane, (lane ? "" : "the highway has no extra lane at the joint. ") + extra);
                m_Report.Add(id + ".links", what + " is connected for traffic, and the highway goes on", ramp > 0 && through >= 2, FormattableString.Invariant($"lanes linked with the ramp: {ramp}, lanes that go on along the highway: {through} (read from the game's lanes; no cars were driven)"), ramp, "lanes");
                await Picture(leaves ? "ramp-off" : "ramp-on", joint.Equals(default(float2)) ? at : joint, 220f, (leaves ? "Ramp off" : "Ramp on") + ": does the extra lane run into the ramp without a kink or a gap?");
                var undone = await Call("undo_last", new JObject());
                await Settle();
                var after = await Roads(box, kHighway);
                float now = after.Sum(s => MathUtils.Length(s.curve.xz));
                bool gone = (await Roads(box, kRamp)).Count == ramps && (await Roads(box, kWide)).Count == wides;
                m_Report.Add(id + ".undo", "Undo of that ramp puts the old highway back", undone.Ok && gone && math.abs(now - length) < 5f, undone.Ok ? FormattableString.Invariant($"{length:0} m of highway before, {now:0} m after, {(gone ? "no" : "still a")} ramp or extra lane left") : undone.Told);
            }
        }

        /// <summary>Trees, zoned buildings and a placed building where a highway goes.</summary>
        private async Task ClearingTask(float2 c)
        {
            float2 north = c + new float2(0f, 450f), south = c + new float2(0f, -350f);
            string tree = await Main(() => City.Prefabs().Where(p => p.category == "tree" && !City.Locked(p.entity)).OrderBy(p => p.name, StringComparer.Ordinal).Select(p => p.name).FirstOrDefault());
            string placed = await Main(() => { var all = City.Prefabs(); return new[] { "FireHouse02", "MedicalClinic01", "PostOffice01" }.FirstOrDefault(n => all.Any(p => p.name == n && !City.Locked(p.entity))); });
            Said Place(string prefab, float2 at, JObject more = null) { var a = more ?? new JObject(); a["prefab"] = prefab; a["x"] = at.x; a["z"] = at.y; a["rotation"] = 0; return CallNow("place_building", a); }
            // A slanted row, so that it crosses both carriageways.
            if (tree != null) Place(tree, north + new float2(-260f, -40f), new JObject { ["row_to"] = At(north + new float2(-60f, 40f)), ["spacing"] = 5 });
            var zoned = new List<Entity>();
            string why = "the game has no small zoned building";
            var house = await Main(ZonedHouse);
            if (house != Entity.Null)
                foreach (var q in new[] { new float2(200f, 14f), new float2(320f, -14f) })
                {
                    var r = await Raw(new BuildOp { kind = OpKind.Object, prefab = house, points = new[] { Spot(await Main(() => City.Ground(north + q)), north + q) } });
                    if (!r.ok) why = "a zoned building could not be put there: " + string.Join(", ", (r.errors ?? new List<string>()).Take(3));
                }
            await Settle();
            var strip = new Bounds2(north - new float2(900f, 60f), north + new float2(900f, 60f));
            zoned = await Main(() => Houses(strip, true));
            var lots = await Main(() => zoned.Select(Lot).ToList()); // read now: the ones the road removes are gone afterwards
            // One placed building beside the northern line, and one exactly on the southern line.
            if (placed != null) { Place(placed, north + new float2(500f, 90f)); Place(placed, south); }
            await Settle();
            var beside = await Main(() => Houses(new Bounds2(north + new float2(400f, 40f), north + new float2(600f, 140f)), false));
            var inWay = await Main(() => Houses(new Bounds2(south - 60f, south + 60f), false));
            int trees = await Main(() => TreesIn(strip));

            var args = new JObject { ["prefab"] = kHighway, ["points"] = new JArray { At(north + new float2(-900f, 0f)), At(north + new float2(900f, 0f)) } };
            var dry = await Call("build_highway", With(args, "dry_run", true));
            var made = await Paid("clearing", "The highway through trees and houses", "build_highway", args, dry.ok ? dry.Number("cost") : null);
            if (made.ok)
            {
                var roads = await Roads(strip, kHighway);
                int left = await Main(() => TreesOn(roads));
                if (trees == 0) m_Report.Skip("clearing.trees", "No tree stands on the new highway", "no tree could be planted there");
                else m_Report.Add("clearing.trees", "No tree stands on the new highway", left == 0, FormattableString.Invariant($"{trees} trees around it before, {left} on the road after, Anarchy {(m_Report.setup.TryGetValue("Anarchy", out string on) ? on : "unknown")}"), left, "trees");
                if (zoned.Count == 0) m_Report.Skip("clearing.zoned", "Zoned buildings in the way are gone", why);
                else
                {
                    // The game's rule (ValidationHelpers): a zoned building that the road touches is removed; one under a raised road
                    // with room above it stays. So each one is named, with the road's height above it, and only one that the road touches may not stand.
                    string warned = string.Join(" ", made.data["warnings"] as JArray ?? new JArray());
                    var under = await Main(() => lots.Select(l => Under(l, roads, warned)).ToList());
                    var wrong = under.Where(u => BenchReport.ZonedWrong(u.stands, u.touches, u.warned)).ToList();
                    m_Report.Add("clearing.zoned", "Zoned buildings that the highway touches are gone, and ones it passes over stay", wrong.Count == 0, string.Join("; ", under.Select(u => u.text)));
                    int gone = under.Count(u => !u.stands);
                    var told = System.Text.RegularExpressions.Regex.Match(string.Join(" ", made.data["warnings"] as JArray ?? new JArray()), @"demolishes (\d+) zoned building");
                    int said = told.Success ? int.Parse(told.Groups[1].Value) : 0;
                    m_Report.Add("clearing.count", "The build says how many zoned buildings it demolished, as many as are gone", said == gone, FormattableString.Invariant($"it said {said}, gone {gone}"), said, "buildings");
                }
                if (beside.Count == 0) m_Report.Skip("clearing.beside", "A placed building beside the highway stays", "it could not be placed");
                else m_Report.Add("clearing.beside", "A placed building beside the highway stays", await Main(() => beside.All(Courses.Alive)), placed);
                await Picture("clearing", north, 700f, "Cleared way: are trees or houses standing on or in the highway?");
            }

            if (inWay.Count == 0) { m_Report.Skip("placed.no", "A placed building in the way is not demolished", "it could not be placed"); return; }
            var line = new JObject { ["prefab"] = kHighway, ["points"] = new JArray { At(south + new float2(-900f, 0f)), At(south + new float2(900f, 0f)) } };
            var no = await Call("road_calculator", line);
            m_Report.Add("placed.no", "The calculator sees a placed building in the way", no.ok && (bool?)no.data["fits"] == false, no.ok ? Fmt.Cut((string)no.data["wrong"] ?? "it said that the road fits", 200) : no.Told);
            var offer = no.ok ? no.data["solution"] as JObject : null;
            if (offer?["number"] == null) { m_Report.Add("placed.round", "It offers a way round the building", false, no.ok ? Fmt.Cut((string)no.data["note"] ?? "no way round", 200) : no.Told); return; }
            var round = await Paid("placed.round", "The way round the building", "build_highway", new JObject { ["number"] = offer["number"] }, (double?)offer["cost"]);
            if (!round.ok) return;
            m_Report.Add("placed.stays", "The placed building still stands", await Main(() => inWay.All(Courses.Alive)), placed);
            await Picture("way-round", south, 700f, "Way round a building: is the detour sensible?");
        }

        /// <summary>A road that goes up and down, made even.</summary>
        private async Task SlopeTask(float2 c)
        {
            var points = new JArray();
            float[] up = { 6f, 14f, 6f, 18f, 10f };
            for (int i = 0; i < up.Length; i++) points.Add(new JObject { ["x"] = math.round(c.x) - 300 + i * 150, ["z"] = math.round(c.y), ["elevation"] = up[i] });
            var args = new JObject { ["prefab"] = kRoad, ["points"] = points };
            var dry = await Call("build_road", With(args, "dry_run", true));
            var made = await Paid("slope.road", "An ordinary road", "build_road", args, dry.ok ? dry.Number("cost") : null);
            if (!made.ok) return;
            var box = Around(c, 340f, 60f);
            var before = (await Roads(box, kRoad)).OrderBy(s => s.a.x + s.b.x).ToList();
            double bumps = await Main(() => Bumps(before));
            if (!(bumps > 1.5)) { m_Report.Skip("slope", "even_slope makes the road one even slope", FormattableString.Invariant($"the test road is already within {bumps:0.0} m of one slope")); return; }
            int money = await Money();
            var even = await Call("even_slope", new JObject { ["ids"] = new JArray(before.Select(s => (object)s.id).ToArray()) });
            await Settle();
            var after = await Roads(box, kRoad);
            double left = await Main(() => Bumps(after));
            m_Report.Add("slope", "even_slope makes the road one even slope", even.Ok && left <= 0.6, even.Ok ? FormattableString.Invariant($"up to {bumps:0.0} m off a straight slope before, {left:0.0} m after") : even.Told, left, "m");
            if (!even.Ok) return;
            int paid = money - await Money();
            m_Report.Add("slope.free", "even_slope costs nothing, as it says", paid == 0, FormattableString.Invariant($"the city paid {paid}"));
            await Picture("even-slope", c, 350f, "Even slope: is the road one steady ramp?");
            var undone = await Call("undo_last", new JObject());
            await Settle();
            double again = await Main(() => Bumps(Now(box, kRoad)));
            m_Report.Add("slope.undo", "Undo gives the road its old heights back", undone.Ok && math.abs(again - bumps) <= 0.5, undone.Ok ? FormattableString.Invariant($"{again:0.0} m off a straight slope again") : undone.Told);
        }

        // ---- checks that several tasks share ----

        /// <summary>Builds something, and checks that it is built, has a price, costs what the preview said, and that the city pays just that.</summary>
        private async Task<Said> Paid(string id, string what, string tool, JObject args, double? told)
        {
            int before = await Money();
            var r = await Call(tool, args);
            await Settle();
            int paid = before - await Money();
            m_Report.Add(id + ".built", what + " is built", r.Ok, r.Ok ? r.Warnings : r.Told);
            if (!r.Ok) { r.ok = false; return r; }
            double? cost = r.Number("cost");
            m_Report.Add(id + ".price", what + " has a price, and the city pays it", cost > 0 && paid == cost, FormattableString.Invariant($"price {cost?.ToString("N0") ?? "none"}, paid {paid:N0}"), cost, "money");
            if (told != null) m_Report.Add(id + ".told", what + " costs what was said before", cost == told, FormattableString.Invariant($"said {told:N0}, then {cost:N0}"));
            return r;
        }

        /// <summary>Bends, slopes and joints as they stand in the city, not as the tool reports them.</summary>
        private async Task Shape(string id, string what, List<Seg> s, float bend = kMeasured, float steep = 4.5f, float? own = null, float? tight = null, List<Seg> all = null)
        {
            float askedBend = bend == kMeasured ? kRadius : bend, askedSlope = steep - 0.5f; // what was asked; a little more may be measured
            if (s.Count == 0) { m_Report.Add(id + ".bends", what + " has wide bends", false, "no road was found there"); return; }
            var bent = s.OrderBy(x => x.radius).First(); float2 bentAt = (bent.a.xz + bent.b.xz) / 2f; float radius = bent.radius, slope = s.Max(x => x.slope) * 100f;
            float2 kinkAt = default; float kink = await Main(() => Kink(s, out kinkAt, all));
            // Past the target is for the player to judge; it fails only past the last resort that the mod may use by itself (R, 2026-12-24).
            bool highway = bend == kMeasured;
            float lastBend = tight ?? (highway ? kLastMeasured : bend), lastSlope = highway ? kLastSlope : steep;
            m_Report.Add(id + ".bends", what + " has no bend tighter than the last resort", radius >= lastBend, FormattableString.Invariant($"tightest measured {math.min(radius, 9999f):0} m, target {askedBend:0} m, last resort {tight ?? (highway ? CityMcp.Highway.kLastFloor : bend):0} m; it is {math.distance(bent.a.xz, bent.b.xz):0} m long, at {bentAt.x:0},{bentAt.y:0}"), math.min(radius, 9999f), "m");
            if (radius < bend && radius >= lastBend) m_Report.look.Add(FormattableString.Invariant($"{what}: a bend of {radius:0} m, tighter than the target {askedBend:0} m. Did the answer say so, and was it needed?"));
            if (own == null)
            {
                m_Report.Add(id + ".slope", what + " is no steeper than the last resort", slope <= lastSlope, FormattableString.Invariant($"steepest measured {slope:0.0}%, target {askedSlope:0.#}%, last resort {lastSlope - 0.5f:0.#}%"), slope, "%");
                if (slope > steep && slope <= lastSlope) m_Report.look.Add(FormattableString.Invariant($"{what}: steepest {slope:0.0}%, more than the target {askedSlope:0.#}%. Did the answer say so, and was it needed?"));
            }
            else
            {
                // A ready-made interchange is held to its own design: steeper than that means the game bent it onto the ground. Over 8% is for the player to judge.
                float allowed = math.max(steep, own.Value + 0.5f);
                m_Report.Add(id + ".slope", what + " is no steeper than its type's own design", slope <= allowed, FormattableString.Invariant($"steepest measured {slope:0.0}%, the type's own design {own.Value:0.0}%"), slope, "%");
                if (slope > kSteepLook) m_Report.look.Add(FormattableString.Invariant($"{what}: steepest {slope:0.0}%, more than {kSteepLook:0}% (its type's own design {own.Value:0.0}%). Is that acceptable?"));
            }
            m_Report.Add(id + ".joints", what + " has no kinks where its pieces meet", kink <= 3f, FormattableString.Invariant($"largest turn at a joint {kink:0.0} degrees{(kink > 3f ? $" at {kinkAt.x:0},{kinkAt.y:0}" : "")}"), kink, "degrees");
            var lo = s.Aggregate(new float2(float.MaxValue), (m, x) => math.min(m, math.min(x.a.xz, x.b.xz))) - 50f; var hi = s.Aggregate(new float2(float.MinValue), (m, x) => math.max(m, math.max(x.a.xz, x.b.xz))) + 50f;
            var everything = await Roads(new Bounds2(lo, hi), null);
            var standing = await Main(() => PillarsOnRoads(s, everything));
            m_Report.Add(id + ".pillars", what + ": no pillar stands on a road below", standing.Count == 0, standing.Count == 0 ? "none" : string.Join("; ", standing.Take(6)), standing.Count, "pillars");
        }

        // ---- running ----

        private async Task Part(string name, float2 half, Func<float2, Task> task, Func<float2, Bounds2[]> flat = null, Func<Task<float2?>> place = null)
        {
            if (m_Stop.IsCancellationRequested) throw Work.Stopped;
            Bench.Status(name);
            var watch = Stopwatch.StartNew();
            m_Report.parts.Add(m_Part = new BenchPart { name = name });
            try
            {
                float2 c;
                m_Next = place ?? (async () => { try { return await Site(half, flat); } catch (ToolError) { return null; } });
                if (place == null) c = await Site(half, flat);
                else { var found = await place(); if (found == null) { m_Report.Skip(name + ".place", name, "no place for it was found on this map"); return; } c = found.Value; }
                m_Part.place = FormattableString.Invariant($"{c.x:0},{c.y:0}");
                await Main<object>(() => { City.EM.SetComponentData(City.CityEntity, new PlayerMoney(kMoney)); return null; }); // enough for everything, and the same in each run
                await Settle();
                await task(c);
            }
            catch (Exception e) when (!m_Stop.IsCancellationRequested && !(e is ToolError t && t.halt))
            {
                if (!(e is ToolError)) Mod.log.Error(e, "standard test, " + name);
                m_Report.Add(name + ".end", name + ": all its steps ran", false, "it broke off: " + e.Message);
            }
            finally { m_Part.ms = watch.ElapsedMilliseconds; }
        }

        private Task<T> Main<T>(Func<T> f) => Bench.Main(f, m_Stop);

        /// <summary>What a tool answered.</summary>
        private sealed class Said
        {
            /// <summary>ok: it answered with data, and did not refuse. Ok: and it says that it worked.</summary>
            public bool ok; public JObject data; public string text;
            public byte[] picture;
            /// <summary>How long the call took, waits for pending work included.</summary>
            public long ms;
            public bool Ok => ok && (bool?)data["ok"] != false;
            public string Told => Fmt.Cut(ok && data["errors"] is JArray e && e.Count > 0 ? string.Join("; ", e.Take(4)) : text ?? "", 300);
            public string Warnings => ok && data["warnings"] is JArray w && w.Count > 0 ? Fmt.Cut(string.Join("; ", w.Take(3)), 300) : null;
            public double? Number(string key) { var t = ok ? data[key] : null; return t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) ? (double)t : (double?)null; }
        }

        private Task<Said> Call(string tool, JObject args) => Task.FromResult(CallNow(tool, args));

        /// <summary>One tool call through the same door as an agent's, with its checks of the arguments, and at most 5 minutes long.</summary>
        private Said CallNow(string tool, JObject args)
        {
            if (m_Stop.IsCancellationRequested || !Bench.TestCity) throw Work.Stopped;
            var watch = Stopwatch.StartNew();
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(m_Stop))
            {
                stop.CancelAfter(TimeSpan.FromMinutes(5));
                var who = new Caller { bench = true };
                string name = tool; var a = args;
                for (; ; )
                {
                    var r = Mcp.Run(name, a, stop.Token, () => false, who);
                    var parts = BenchReport.Answer(r);
                    var said = new Said { ok = r["isError"] == null && parts.data != null, text = parts.text, data = parts.data, picture = parts.picture };
                    if (said.ok && (bool?)said.data["pending"] == true) { name = "wait_for_work"; a = new JObject { ["work_id"] = said.data["work_id"] }; continue; }
                    said.ms = watch.ElapsedMilliseconds;
                    m_Part.calls++;
                    if (!said.ok) m_Part.refusals++;
                    try { File.AppendAllText(Path.Combine(m_Dir, "calls.jsonl"), new JObject { ["part"] = m_Part.name, ["tool"] = tool, ["args"] = args, ["ms"] = watch.ElapsedMilliseconds, ["error"] = !said.ok, ["result"] = Fmt.Cut(said.text ?? "", 8000) }.ToString(Formatting.None) + "\n"); }
                    catch (IOException e) { Quiet.Warn("standard test: " + e.Message); }
                    if (m_Stop.IsCancellationRequested) throw Work.Stopped;
                    return said;
                }
            }
        }

        /// <summary>For what no tool places, such as a zoned building.</summary>
        private async Task<BuildResult> Raw(BuildOp op)
        {
            if (!Bench.TestCity) throw Work.Stopped;
            Work.Token = m_Stop;
            try { return await Tools.Build(op); }
            catch (ToolError e) when (!e.halt) { return new BuildResult { errors = new List<string> { e.Message } }; }
            finally { Work.Token = default; }
        }

        /// <summary>Some frames, so that the search trees and the money know about the last change.</summary>
        private async Task Settle()
        {
            int start = await Main(() => UnityEngine.Time.frameCount);
            for (int i = 0; i < 100; i++) { await Task.Delay(100, m_Stop); if (i >= 3 && await Main(() => UnityEngine.Time.frameCount - start >= 8)) return; }
        }

        private Task<int> Money() => Main(() => City.EM.GetComponentData<PlayerMoney>(City.CityEntity).money);

        /// <summary>A picture from a fixed direction and height, for the player's own judgement.</summary>
        private async Task Picture(string name, float2 at, float zoom, string look)
        {
            Bench.Status(m_Part.name + ": taking a picture");
            try
            {
                await Main<object>(() =>
                {
                    var cam = City.Sys<Game.Rendering.CameraUpdateSystem>().gamePlayController ?? throw new ToolError("no camera");
                    cam.pivot = new UnityEngine.Vector3(at.x, City.Ground(at), at.y); cam.angle = new float2(20f, 45f); cam.zoom = zoom;
                    return null;
                });
                await Task.Delay(2500, m_Stop); // the details of a new view come in after a moment
                // Only the map: a screenshot would hold the game's window too, with the chat in it.
                File.WriteAllBytes(Path.Combine(m_Dir, name + "-map.jpg"), ((ImageResult)await MapImage.Draw(new JObject { ["x"] = at.x, ["z"] = at.y, ["radius"] = zoom, ["size"] = 768 })).jpeg);
                m_Report.look.Add(FormattableString.Invariant($"{look} ({name}-map.jpg, or in the city at {at.x:0},{at.y:0})"));
            }
            catch (Exception e) when (!m_Stop.IsCancellationRequested) { m_Report.look.Add(FormattableString.Invariant($"{look} (no picture: {e.Message}; in the city at {at.x:0},{at.y:0})")); }
            Bench.Status(m_Part.name);
        }

        // ---- the place ----

        /// <summary>
        /// The empty, dry and flat place nearest to the middle of the map; when no place is flat, the flattest one. The same on every run, as the map is.
        /// </summary>
        private async Task<float2> Site(float2 half, Func<float2, Bounds2[]> flat = null)
        {
            const float kReach = 5400f, kWhole = 6900f, kStep = 300f, kFlat = 25f;
            float2 best = default; float least = float.MaxValue;
            // First near the middle with the flat lines asked for; when nothing is found there (the mountain map of 2026-12-24), the whole map,
            // flat or not: where a part stands is not what it tests.
            for (int pass = 0; pass < 2 && least == float.MaxValue; pass++)
            {
            float reach = pass == 0 ? kReach : kWhole; if (pass == 1) flat = null;
            var all = new List<float2>();
            for (float x = -reach; x <= reach; x += kStep) for (float z = -reach; z <= reach; z += kStep) all.Add(new float2(x, z));
            foreach (var c in all.OrderBy(q => math.lengthsq(q)).ThenBy(q => q.x).ThenBy(q => q.y))
            {
                var box = Around(c, half.x + 100f, half.y + 100f);
                if (m_Used.Any(u => MathUtils.Intersect(u, box))) continue;
                float range = await Main(() => flat == null ? Range(box) : flat(c).Max(Range));
                if (flat != null && range < float.MaxValue && await Main(() => Range(box)) == float.MaxValue) continue; // still dry everywhere
                if (range < least) { least = range; best = c; }
                if (least <= kFlat) break;
            }
            }
            if (least == float.MaxValue) throw new ToolError("no empty and dry place was found on the map");
            m_Used.Add(Around(best, half.x + 100f, half.y + 100f));
            return best;
        }

        /// <summary>How much the ground goes up and down there; too much to use when there is water, a road or a building.</summary>
        private static float Range(Bounds2 b)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            for (float x = b.min.x; x <= b.max.x; x += 100f)
                for (float z = b.min.y; z <= b.max.y; z += 100f)
                {
                    var q = new float2(x, z);
                    if (City.WaterDepth(q) > 0.1f) return float.MaxValue;
                    float h = City.Ground(q);
                    lo = math.min(lo, h); hi = math.max(hi, h);
                }
            using (var nets = City.Nets(b)) foreach (var e in nets) if (Courses.Alive(e) && City.EM.HasComponent<Edge>(e)) return float.MaxValue;
            using (var objects = City.Objects(b)) foreach (var e in objects) if (Courses.Alive(e) && City.EM.HasComponent<Game.Buildings.Building>(e)) return float.MaxValue;
            return hi - lo;
        }

        // ---- measuring, on the main thread ----

        private sealed class Seg { public Entity e, from, to; public string id; public float3 a, b; public Bezier4x3 curve; public float radius, slope; }

        private Task<List<Seg>> Roads(Bounds2 box, string prefab) => Main(() => Now(box, prefab));

        private static List<Seg> Now(Bounds2 box, string prefab)
        {
            var r = new List<Seg>();
            using (var nets = City.Nets(box))
                foreach (var e in nets)
                {
                    if (!Courses.Alive(e) || !City.EM.HasComponent<Edge>(e) || !City.EM.HasComponent<Curve>(e) || City.EM.HasComponent<Owner>(e) || prefab != null && City.PrefabOf(e) != prefab) continue;
                    var c = City.EM.GetComponentData<Curve>(e).m_Bezier; var d = City.EM.GetComponentData<Edge>(e);
                    float length = math.max(1f, MathUtils.Length(c.xz));
                    r.Add(new Seg { e = e, id = Fmt.Id(e), from = d.m_Start, to = d.m_End, a = c.a, b = c.d, curve = c, radius = Layout.Radius(c), slope = math.abs(c.d.y - c.a.y) / length });
                }
            return r;
        }

        /// <summary>The largest turn, in degrees, where two of these pieces meet.</summary>
        private static float Kink(List<Seg> s, out float2 at, List<Seg> all = null)
        {
            float worst = 0f; at = default;
            foreach (var n in s.SelectMany(x => new[] { (node: x.from, away: Layout.Tangent(x.curve, 0f), p: x.curve.a.xz, start: true), (node: x.to, away: -Layout.Tangent(x.curve, 1f), p: x.curve.d.xz, start: false) }).GroupBy(x => x.node))
            {
                var two = n.ToList();
                if (two.Count != 2) continue;
                // Two one-way roads that both leave here, or both arrive: a fork, not a road that goes on.
                if (two[0].start == two[1].start && math.dot(two[0].away, two[1].away) > 0f) continue;
                float k = math.degrees(math.acos(math.clamp(-math.dot(math.normalizesafe(two[0].away), math.normalizesafe(two[1].away)), -1f, 1f)));
                // Where a third road ends too it is a joint, and one of the two may be the branch: it turns by the angle of the joint (15 degrees).
                if (k <= 16f && all != null && all.Count(x => x.from == n.Key || x.to == n.Key) > 2) continue;
                // Four and more are a crossing with turns, such as the middle of a single point interchange.
                if (all != null && all.Count(x => x.from == n.Key || x.to == n.Key) > 3) continue;
                if (k > worst) { worst = k; at = two[0].p; }
            }
            return worst;
        }

        /// <summary>How far a road along x is from one straight slope between its two ends, in metres. Also looks between the nodes.</summary>
        private static double Bumps(List<Seg> s)
        {
            if (s.Count == 0) return double.NaN;
            var p = s.SelectMany(x => Enumerable.Range(0, 5).Select(i => MathUtils.Position(x.curve, i / 4f))).OrderBy(q => q.x).ToList();
            var a = p[0]; var b = p[p.Count - 1];
            return p.Max(q => math.abs(q.y - math.lerp(a.y, b.y, (q.x - a.x) / math.max(1f, b.x - a.x))));
        }

        /// <summary>A deep valley between two places at about the same height: a highway at 4% straight across would stand far above its floor.</summary>
        private async Task<float2?> Valley()
        {
            const float kReach = 5400f, kStep = 300f, kHalf = 600f;
            float2? best = null; float deepest = kDeep;
            for (float x = -kReach + kHalf; x <= kReach - kHalf; x += kStep)
            {
                float2? row = await Main(() =>
                {
                    float2? r = null; float d = deepest;
                    for (float z = -kReach; z <= kReach; z += kStep)
                    {
                        var c = new float2(x, z);
                        if (m_Used.Any(u => math.all(c >= u.min & c <= u.max))) continue;
                        float a = City.Ground(c - new float2(kHalf, 0f)), b = City.Ground(c + new float2(kHalf, 0f));
                        if (math.abs(a - b) > 20f) continue;
                        float low = float.MaxValue; bool wet = false;
                        for (float t = -kHalf; t <= kHalf; t += 50f) { var q = c + new float2(t, 0f); if (City.WaterDepth(q) > 0.1f) wet = true; low = math.min(low, City.Ground(q)); }
                        if (!wet && math.min(a, b) - low > d) { d = math.min(a, b) - low; r = c; }
                    }
                    if (r != null) deepest = d;
                    return r;
                });
                if (row != null) best = row;
            }
            return best;
        }

        private const float kDeep = 70f;

        /// <summary>A highway across a deep valley: kept under 40 m or taken another way, and allowed higher with max_height_m. Builds nothing.</summary>
        private async Task BridgeTask(float2 c)
        {
            var line = new JObject { ["prefab"] = kHighway, ["points"] = new JArray { At(c - new float2(600f, 0f)), At(c + new float2(600f, 0f)) }, ["may_move"] = "none" };
            float depth = await Main(() => math.min(City.Ground(c - new float2(600f, 0f)), City.Ground(c + new float2(600f, 0f))) - Enumerable.Range(0, 25).Min(i => City.Ground(c + new float2(-600f + 50f * i, 0f))));
            var low = await Call("road_calculator", line);
            var road = low.ok ? low.data["road"] as JObject : null;
            var other = low.ok ? low.data["solution"] as JObject : null;
            double? high = (double?)road?["highest_above_ground_m"] ?? (double?)other?["highest_above_ground_m"];
            bool kept = low.ok && (road == null || high <= 40) && (other == null || high <= 40);
            m_Report.Add("bridge.limit", "A highway across a deep valley stays under 40 m, or is refused or taken another way", kept,
                low.ok ? FormattableString.Invariant($"valley {depth:0} m deep; ") + (road != null ? FormattableString.Invariant($"it fits, highest {high} m above the ground") : Fmt.Cut((string)low.data["wrong"] ?? "", 200) + (other != null ? FormattableString.Invariant($"; offered instead: {(string)other["change"] ?? "another way"}, highest {high} m") : "")) : low.Told);
            var tall = With(line, "max_height_m", math.ceil(depth + 30f));
            var allowed = await Call("road_calculator", tall);
            var built = allowed.ok ? allowed.data["road"] as JObject : null;
            double? up = (double?)built?["highest_above_ground_m"];
            m_Report.Add("bridge.allowed", "With max_height_m the high bridge is allowed", built != null && up > 40,
                allowed.ok ? (built != null ? FormattableString.Invariant($"it fits, highest {up} m above the ground") : Fmt.Cut((string)allowed.data["wrong"] ?? "it does not fit", 200)) : allowed.Told);
        }

        /// <summary>What the game's own roads say about the extra lane: where the wider pieces run and where the lane count changes.</summary>
        private static string ExtraLane(List<Seg> wide, List<Seg> normal, float2 joint)
        {
            if (wide.Count == 0) return "lane data: no wider piece";
            float length = wide.Sum(w => MathUtils.Length(w.curve.xz));
            var ends = wide.SelectMany(w => new[] { w.from, w.to }).GroupBy(n => n).Where(g => g.Count() == 1).Select(g => g.Key).ToList();
            var changes = ends.Where(n => normal.Any(x => x.from == n || x.to == n)).Select(n => City.EM.GetComponentData<Node>(n).m_Position.xz).ToList();
            string at = changes.Count == 0 ? "nowhere next to a normal piece" : string.Join(" and ", changes.Select(q => FormattableString.Invariant($"{q.x:0},{q.y:0} ({math.distance(q, joint):0} m from the joint)")));
            return FormattableString.Invariant($"lane data: the 3-lane pieces are {length:0} m long, {wide.Count} pieces; the lane count changes at the junction at {at}. The map draws each piece at its own width, so a step there in the picture is the drawing.");
        }

        /// <summary>
        /// The node where a new ramp meets the highway, how many of the game's own lanes lead between the highway and the ramp there, how many go on
        /// along the highway, and whether the highway has its lane more on that side.
        /// </summary>
        private static (float2 at, int ramp, int through, bool wide) Links(List<Seg> highway, List<Seg> wide, List<Seg> ramps, bool leaves)
        {
            var roads = highway.Concat(wide).ToList();
            foreach (var r in ramps)
            {
                var node = leaves ? r.from : r.to;
                var into = roads.FirstOrDefault(s => s.to == node); var on = roads.FirstOrDefault(s => s.from == node);
                if (into == null || on == null) continue;
                bool more = wide.Contains(leaves ? into : on);
                return (City.EM.GetComponentData<Node>(node).m_Position.xz, leaves ? Lanes(node, into.e, r.e) : Lanes(node, r.e, on.e), Lanes(node, into.e, on.e), more);
            }
            return default;
        }

        /// <summary>How many lanes of one road lead over a node into another, for all cars and without breaking a rule.</summary>
        private static int Lanes(Entity node, Entity from, Entity to)
        {
            var starts = new HashSet<int>();
            if (!City.EM.HasBuffer<Game.Net.SubLane>(node)) return 0;
            foreach (var s in City.EM.GetBuffer<Game.Net.SubLane>(node, true))
            {
                var l = s.m_SubLane;
                if (!City.EM.HasComponent<Lane>(l) || !City.EM.HasComponent<Game.Net.CarLane>(l) || City.EM.HasComponent<MasterLane>(l)) continue;
                if ((City.EM.GetComponentData<Game.Net.CarLane>(l).m_Flags & (Game.Net.CarLaneFlags.Unsafe | Game.Net.CarLaneFlags.Forbidden)) != 0) continue;
                var d = City.EM.GetComponentData<Lane>(l);
                if (d.m_StartNode.GetOwnerIndex() == from.Index && d.m_EndNode.GetOwnerIndex() == to.Index) starts.Add(d.m_StartNode.GetLaneIndex() & 0xFF);
            }
            return starts.Count;
        }

        private static bool Open(string id) { var n = Fmt.Entity(id); return Courses.Alive(n) && Courses.Ends(n).Count == 1; }

        /// <summary>The middle between open ends, and the way that a road goes on from them.</summary>
        private static (float2 at, float2 away) Ending(List<string> ids)
        {
            float2 at = default, away = default;
            foreach (string id in ids)
            {
                var n = City.Live(id);
                var e = Courses.Ends(n).First();
                bool end = City.EM.GetComponentData<Edge>(e).m_End == n;
                at += City.EM.GetComponentData<Node>(n).m_Position.xz / ids.Count;
                away += Layout.Tangent(City.EM.GetComponentData<Curve>(e).m_Bezier, end ? 1f : 0f) * (end ? 1f : -1f);
            }
            return (at, math.normalizesafe(away, new float2(0f, -1f)));
        }

        /// <summary>A small building that zoning would grow, always the same one.</summary>
        private static Entity ZonedHouse()
        {
            using (var q = City.EM.CreateEntityQuery(ComponentType.ReadOnly<BuildingData>(), ComponentType.ReadOnly<SpawnableBuildingData>(), ComponentType.ReadOnly<PrefabData>(), ComponentType.Exclude<SignatureBuildingData>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                return all.ToArray().Where(e => City.EM.GetComponentData<SpawnableBuildingData>(e).m_Level == 1 && math.cmax(City.EM.GetComponentData<BuildingData>(e).m_LotSize) <= 4)
                    .OrderBy(City.PrefabName, StringComparer.Ordinal).FirstOrDefault();
        }

        private static ControlPoint Spot(float ground, float2 at)
        {
            var p = new float3(at.x, ground, at.y);
            return new ControlPoint { m_Position = p, m_HitPosition = p, m_Rotation = quaternion.identity, m_ElementIndex = new int2(-1, -1) };
        }

        /// <summary>zoned: the buildings that zoning grows; else those that somebody placed.</summary>
private struct Below { public bool stands, touches, warned; public string text; }

        /// <summary>
        /// A zoned building near the new highway: whether it stands, whether the game named it in the build's warnings, and how the
        /// road passes it: the room between the road's underside and the building's roof, where the road is above its lot.
        /// </summary>
        private sealed class House { public Entity e; public string id, name; public float3 at; public float roof, reach; }

        private static House Lot(Entity e)
        {
            var em = City.EM;
            var t = em.GetComponentData<Game.Objects.Transform>(e);
            var prefab = em.GetComponentData<PrefabRef>(e).m_Prefab;
            return new House
            {
                e = e, id = Fmt.Id(e), name = City.PrefabName(prefab), at = t.m_Position,
                roof = t.m_Position.y + (em.HasComponent<ObjectGeometryData>(prefab) ? em.GetComponentData<ObjectGeometryData>(prefab).m_Bounds.max.y : 10f),
                reach = em.HasComponent<BuildingData>(prefab) ? math.cmax((float2)em.GetComponentData<BuildingData>(prefab).m_LotSize) * 4f : 8f
            };
        }

        private static Below Under(House h, List<Seg> roads, string warnings)
        {
            var em = City.EM;
            bool stands = Courses.Alive(h.e);
            string id = h.id;
            var t = new { m_Position = h.at };
            float roof = h.roof, reach = h.reach;
            float? room = null;
            foreach (var r in roads)
            {
                if (!em.Exists(r.e) || !em.HasComponent<Composition>(r.e)) continue;
                var comp = em.GetComponentData<Composition>(r.e).m_Edge;
                if (!em.HasComponent<NetCompositionData>(comp)) continue;
                var c = em.GetComponentData<NetCompositionData>(comp);
                float far = MathUtils.Distance(r.curve.xz, t.m_Position.xz, out float at);
                if (far > c.m_Width / 2f + reach) continue;
                float below = MathUtils.Position(r.curve, at).y + c.m_HeightRange.min - roof;
                room = room == null ? below : math.min(room.Value, below);
            }
            bool touches = room != null && room.Value <= 0f;
            bool warned = warnings.Contains(id);
            string how = room == null ? "the road is not above its lot" : room.Value > 0f ? FormattableString.Invariant($"the road passes {room.Value:0.0} m above its roof") : FormattableString.Invariant($"the road reaches {-room.Value:0.0} m below its roof");
            return new Below
            {
                stands = stands, touches = touches, warned = warned,
                text = FormattableString.Invariant($"{h.name} {id} at {t.m_Position.x:0},{t.m_Position.z:0}: {(stands ? "stands" : "gone")}, {how}, {(warned ? "the game named it in the way" : "the game did not name it")}")
            };
        }

        private static List<Entity> Houses(Bounds2 b, bool zoned)
        {
            var r = new List<Entity>();
            using (var all = City.Objects(b))
                foreach (var e in all)
                {
                    if (!Courses.Alive(e) || !City.EM.HasComponent<Game.Buildings.Building>(e) || City.EM.HasComponent<Owner>(e)) continue;
                    if (!MathUtils.Intersect(b, City.EM.GetComponentData<Game.Objects.Transform>(e).m_Position.xz)) continue;
                    if (City.EM.HasComponent<SpawnableBuildingData>(City.EM.GetComponentData<PrefabRef>(e).m_Prefab) == zoned) r.Add(e);
                }
            return r;
        }

        private static bool Standing(Entity e) => Courses.Alive(e) && !City.EM.HasComponent<Overridden>(e) && Trees.IsPlant(City.EM, e);

        private static int TreesIn(Bounds2 b)
        {
            int n = 0;
            using (var all = City.Objects(b)) foreach (var e in all) if (Standing(e)) n++;
            return n;
        }

        /// <summary>Trees on the surface of these roads.</summary>
        private static int TreesOn(List<Seg> roads)
        {
            var seen = new HashSet<Entity>();
            foreach (var s in roads)
            {
                if (!Courses.Alive(s.e) || !City.EM.HasComponent<Composition>(s.e)) continue;
                var part = City.EM.GetComponentData<Composition>(s.e).m_Edge;
                if (!City.EM.HasComponent<NetCompositionData>(part)) continue;
                float width = City.EM.GetComponentData<NetCompositionData>(part).m_Width;
                var b = MathUtils.Bounds(s.curve.xz);
                b.min -= width / 2f; b.max += width / 2f;
                using (var all = City.Objects(b))
                    foreach (var e in all) if (Standing(e) && TreeSpot.OnRoad(s.curve, width, City.EM.GetComponentData<Game.Objects.Transform>(e).m_Position)) seen.Add(e);
            }
            return seen.Count;
        }

        // ---- small ----

        private static Bounds2 Around(float2 c, float x, float z) => new Bounds2(c - new float2(x, z), c + new float2(x, z));
        private static JArray At(float2 q) => new JArray { math.round(q.x), math.round(q.y) };
        private static JArray Points(float2 c, params float[] xz) { var r = new JArray(); for (int i = 0; i + 1 < xz.Length; i += 2) r.Add(At(c + new float2(xz[i], xz[i + 1]))); return r; }
        private static JObject With(JObject a, string key, JToken v) { var r = (JObject)a.DeepClone(); r[key] = v; return r; }
    }
}
