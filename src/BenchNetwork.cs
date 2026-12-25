using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using Node = Game.Net.Node;

namespace CityMcp
{
    /// <summary>
    /// The parts of the standard test for whole highway networks: build_network, the interchanges that are made to measure, the survey, and what
    /// build_highway does when a line does not fit. A tool that is not there is told as not run. A tool that refuses is one failed check, and the
    /// rest of its part is left out.
    /// </summary>
    internal sealed partial class BenchTasks
    {
        private async Task Networks()
        {
            // First, because it needs the most room.
            await Part("Network", default, NetworkTask, null, () => Spot(s_Sketch));
            await Part("Interchanges to measure", new float2(1700f, 600f), c => MeasuredTask(c, true), c => new[] { new Bounds2(c + new float2(-1600f, -80f), c + new float2(1600f, 80f)) });
            // On a highway of its own, level and near the ground, as a ready-made one is drawn: not after the diamond and its undo on the same highway.
            await Part("SPUI on level land", new float2(1700f, 600f), c => MeasuredTask(c, false), c => new[] { new Bounds2(c + new float2(-1600f, -80f), c + new float2(1600f, 80f)) });
            await Part("Nearest fit", new float2(1000f, 800f), NearestTask);
        }

        // ---- single tools ----

        private static bool Has(string tool) => Mcp.Find(tool) != null;

        /// <summary>A diamond that the mod makes itself and a SPUI by its name, both on one straight highway.</summary>
        private async Task MeasuredTask(float2 c, bool which)
        {
            var (main, at0) = await Start(c, x => new JObject { ["prefab"] = kHighway, ["points"] = Points(x, -1600, 0, 1600, 0) },
                which ? (Func<Said, string>)null : x => x.Number("steepest_percent") > 1.5 || x.Number("highest_above_ground_m") > 4 || x.Number("deepest_below_ground_m") > 4 ? FormattableString.Invariant($"the highway would climb {x.Number("steepest_percent")} % and stand {x.Number("highest_above_ground_m")} m above and {x.Number("deepest_below_ground_m")} m below the ground") : null);
            c = at0;
            if (!main.Ok) { m_Report.Skip(which ? "made.built" : "spui.built", which ? "An interchange made to measure is built" : "The SPUI on a straight highway is built", "the highway for it was not built: " + main.Told); return; }
            await Settle();
            foreach (bool made in new[] { which })
            {
                string id = made ? "made" : "spui", what = made ? "The diamond made to measure" : "The SPUI on a straight highway";
                var at = c;
                var box = Around(at, 780f, 580f);
                var before = await Roads(box, null);
                int openBefore = await Main(() => Open(before));
                string on = await Main(() => before.Where(s => City.EM.Exists(s.e)).OrderBy(s => math.distance((s.a.xz + s.b.xz) / 2f, at)).Select(s => s.id).FirstOrDefault());
                if (on == null) { m_Report.Skip(id + ".built", what + " is built", "no piece of the highway was found"); continue; }
                var ask = new JObject { ["highway"] = on, ["joins"] = "road_crosses", ["exact_place"] = false };
                if (made) ask["prefab"] = "made"; else ask["type"] = "SPUI";
                var dry = await Call("place_interchange", With(ask, "dry_run", true));
                if (!dry.ok && dry.text != null && (dry.text.Contains("No placeable prefab") || dry.text.Contains("have no ready-made interchange") || dry.text.Contains("not unlocked")))
                {
                    m_Report.Skip(id + ".built", what + " is built", dry.Told);
                    continue;
                }
                var built = await Paid(id, what, "place_interchange", ask, dry.ok ? dry.Number("cost") : null);
                if (!built.ok) continue;
                var old = new HashSet<string>(before.Select(s => s.id));
                var now = (await Roads(box, null)).Where(s => !old.Contains(s.id)).ToList();
                // Its highway stays straight and its ramps are ramps. The crossing road may be steeper.
                await Shape(id + ".highway", what + ": its highway", await Main(() => now.Where(s => s.e != Entity.Null && Highway(s.e)).ToList()), kMeasuredNear);
                await Shape(id + ".ramps", what + ": its ramps", await Main(() => now.Where(s => City.PrefabOf(s.e) == kRamp).ToList()), built.data["type"] != null ? 23f : kRampRadius, kRampSlope, (float?)built.Number("steepest_ramp_percent"));
                m_Report.Add(id + ".weave", what + " has every direction and does not weave", built.data["weaves_over_m"] == null && built.data["weaves"] == null && built.data["missing_directions"] == null, FormattableString.Invariant($"{built.data["prefab"] ?? built.data["type"]}, weaves over: {built.data["weaves_over_m"] ?? built.data["weaves"] ?? "nothing"}, missing directions: {built.data["missing_directions"] ?? "none"}"));
                await Reached(id, what, now, 4);
                await Picture(id, at, 500f, what + ": do the ramps look right?");
                var undone = await Call("undo_last", new JObject());
                await Settle();
                var after = await Roads(box, null);
                // The same length and no gap: the game may cut the highway that is built again at another place than before, so the number of
                // pieces is only told (standard test, 2026-12-24: 52 pieces before, 53 after, 3278 m both).
                int openAfter = await Main(() => Open(after));
                m_Report.Add(id + ".undo", "Undo of it puts the plain highway back, as long and without a gap", undone.Ok && math.abs(Length(after) - Length(before)) < 5f && openAfter == openBefore,
                    undone.Ok ? FormattableString.Invariant($"{before.Count} pieces, {Length(before):0} m and {openBefore} open ends before, {after.Count}, {Length(after):0} m and {openAfter} after") : undone.Told);
            }
        }

        /// <summary>A line that cannot be built as asked: the nearest one is built and the answer says so. Then a road on from an open end that is only named by its place.</summary>
        private async Task NearestTask(float2 c)
        {
            var (stub, at0) = await Start(c, x => new JObject { ["prefab"] = kHighway, ["points"] = Points(x, -900, -500, -200, -500) }); c = at0;
            var box = Around(c, 1000f, 800f);
            if (!stub.Ok) { m_Report.Skip("fit.changed", "build_highway builds the nearest road that fits", "the highway for it was not built: " + stub.Told); return; }
            await Settle();
            await SurveyTask(c);

            var before = new HashSet<string>((await Roads(box, kHighway)).Select(s => s.id));
            var end = c + new float2(-200f, -500f);
            // From the open end to the east and round a corner that is too sharp: a wider way round fits without moving the end.
            var tight = new JObject { ["from_ends"] = At(end), ["points"] = new JArray { At(c + new float2(300f, -440f)), At(c + new float2(300f, -40f)) } };
            var near = await Call("build_highway", tight);
            await Settle();
            if (!near.Ok && near.text != null && near.text.Contains("\"from_ends\""))
            {
                m_Report.Skip("fit.place", "build_highway goes on from an open end named by its place", "this build only takes ids there: " + near.Told);
                return;
            }
            string changed = near.ok ? (string)near.data["changed"] : null;
            bool offered = !near.Ok && near.text != null && near.text.Contains("This one fits");
            // Moving an end or taking houses is the player's to decide: then an offer in words is right too.
            if (offered) m_Report.Skip("fit.changed", "build_highway builds the nearest road that fits", "it asks first: " + near.Told);
            else m_Report.Add("fit.changed", "build_highway builds the nearest road that fits, and says what is different", near.Ok && !string.IsNullOrEmpty(changed), near.Ok ? changed ?? "the answer does not say that it was changed" : near.Told);
            if (near.Ok)
            {
                var now = (await Roads(box, kHighway)).Where(s => !before.Contains(s.id)).ToList();
                await Shape("fit", "The nearest road that fits", now, kMeasured);
                await Joined("fit.place", end);
                await Picture("nearest-fit", end, 700f, "Nearest fit: is this road a sensible one instead?");
                await Call("undo_last", new JObject());
                await Settle();
            }
            var on = await Paid("ends", "The highway on from an open end named by its place", "build_highway", new JObject { ["from_ends"] = At(end), ["points"] = new JArray { At(c + new float2(800f, -500f)) } }, null);
            if (on.ok) await Joined("ends.joined", end);
        }

        /// <summary>Whether both carriageways go on at this place.</summary>
        private async Task Joined(string id, float2 place)
        {
            int open = await Main(() => Now(Around(place, 60f, 60f), kHighway).SelectMany(s => new[] { s.from, s.to }).Distinct().Count(n => math.distance(City.EM.GetComponentData<Node>(n).m_Position.xz, place) < 40f && Courses.Ends(n).Count == 1));
            m_Report.Add(id, id == "fit.place" ? "The nearest road joins the open end that was named by its place" : "It joins both carriageways of that end", open == 0, open == 0 ? null : FormattableString.Invariant($"{open} ends are still open there"));
        }

        /// <summary>One answer that holds what the agent needs before it draws a network. Its arguments are read from the tool, because they are not this test's subject.</summary>
        private async Task SurveyTask(float2 c)
        {
            const string what = "The site survey says what is there";
            if (!Has("survey_site")) { m_Report.Skip("survey.points", what, "this build has no survey_site"); return; }
            var known = Mcp.Find("survey_site").schema["properties"] as JObject ?? new JObject();
            var a = c + new float2(-900f, -500f); var b = c + new float2(700f, 500f);
            var args = new JObject();
            if (known["points"] != null) args["points"] = (string)known["points"]["type"] == "array" ? (JToken)new JArray { At(a), At(b) } : new JObject { ["Point A"] = At(a), ["Point B"] = At(b) };
            if (known["x"] != null && known["points"] == null) { args["x"] = math.round(c.x); args["z"] = math.round(c.y); }
            if (known["radius"] != null && known["points"] == null) args["radius"] = 1200;
            var said = await Call("survey_site", args);
            if (!said.ok) { m_Report.Add("survey.points", what, false, said.Told); return; }
            string text = said.data.ToString(Formatting.None);
            m_Report.Add("survey.points", what, text.Contains(kHighway) || text.IndexOf("open", StringComparison.OrdinalIgnoreCase) >= 0, FormattableString.Invariant($"{text.Length} characters in {said.ms} ms: ") + Fmt.Cut(text, 400), text.Length, "characters");
            m_Report.Add("survey.short", "The site survey is short", text.Length <= 6000, FormattableString.Invariant($"{text.Length} characters, about {text.Length / 4} tokens"));
        }

        // ---- the network ----

        /// <summary>
        /// A network to build, around 0,0: where its places are, the highway that is there first, and what the search for a site has to know. The same
        /// for the tools' test and the agent's, each with its own.
        /// </summary>
        private sealed class Sketch
        {
            public Dictionary<string, float2> at;
            /// <summary>The highway that is there before.</summary>
            public float2[] old;
            /// <summary>Straight lines that need room, and the one of them that should cross water, or -1.</summary>
            public float2[][] lines; public int wet = -1;
            /// <summary>Places that need dry and flat land around them.</summary>
            public string[] junctions;
        }

        private static float2 P(float x, float z) => new float2(x, z);

        /// <summary>A through highway W-X-T-E from an existing one, N-X-S that crosses it, T-P that ends on it and crosses water, and a road that crosses at city1.</summary>
        private static readonly Sketch s_Sketch = new Sketch
        {
            at = new Dictionary<string, float2> { ["W"] = P(-2100, 0), ["X"] = P(-700, 0), ["T"] = P(800, 0), ["E"] = P(1900, 0), ["N"] = P(-700, 1900), ["S"] = P(-700, -1300), ["city1"] = P(-700, 1150), ["P"] = P(800, -1700) },
            old = new[] { P(-2100, -1100), P(-2100, 1100) },
            lines = new[] { new[] { P(-2100, 0), P(1900, 0) }, new[] { P(-700, 1900), P(-700, -1300) }, new[] { P(800, 0), P(800, -1700) }, new[] { P(-2100, -1100), P(-2100, 1100) } }, wet = 2,
            junctions = new[] { "W", "X", "T", "city1" }
        };

        /// <summary>A through highway A-B, a second one C-D that ends on it and goes back to the existing one, and an exit at E.</summary>
        private static readonly Sketch s_AgentSketch = new Sketch
        {
            at = new Dictionary<string, float2> { ["Point A"] = P(-1900, 800), ["Point B"] = P(1900, 800), ["Point C"] = P(700, 800), ["Point D"] = P(-1900, -1000), ["Point E"] = P(-600, -1000) },
            old = new[] { P(-1900, -1900), P(-1900, 1700) },
            lines = new[] { new[] { P(-1900, 800), P(1900, 800) }, new[] { P(700, 800), P(700, -1000) }, new[] { P(700, -1000), P(-1900, -1000) }, new[] { P(-1900, -1900), P(-1900, 1700) } }, wet = 1,
            junctions = new[] { "Point A", "Point C", "Point D", "Point E" }
        };

        private int m_Turn; // quarter turns of the sketch that Spot chose
        private bool m_Wet, m_Over; // it crosses water; it may pass over other roads
        private static float2 Turned(float2 p, int turn) { for (int i = 0; i < turn; i++) p = new float2(p.y, -p.x); return p; }

        /// <summary>
        /// The place and turn for a sketch: free of roads and rails along its lines, dry and rather flat at its junctions, with water only across the
        /// line that should have some. The best on the map, so always the same one. Null when there is none.
        /// </summary>
        private async Task<float2?> Spot(Sketch s)
        {
            const float kEdge = 6300f, kStep = 300f;
            float2? best = null; float least = float.MaxValue;
            // The map's own roads and what the parts before built may leave no room. Then a line may pass over other roads, but no junction may stand on them.
            foreach (bool over in new[] { false, true })
            {
                if (best != null) break;
                for (float x = -4800f; x <= 4800f; x += kStep)
                {
                    float at = x;
                    Bench.Status(FormattableString.Invariant($"{m_Part.name}: looking for a place"));
                    for (float z = -4800f; z <= 4800f; z += kStep * 4f)
                    {
                        float first = z;
                        await Main<object>(() =>
                        {
                            for (int i = 0; i < 4; i++)
                                for (int k = 0; k < 4; k++)
                                {
                                    var c = new float2(at, first + i * kStep);
                                    if (m_Tried.Any(t => math.distance(t, c) < 1500f)) continue;
                                    float v = Judge(s, c, k, kEdge, over, out bool wet);
                                    if (v < least) { least = v; best = c; m_Turn = k; m_Wet = wet; }
                                }
                            return null;
                        });
                    }
                }
                m_Over = over;
            }
            return best;
        }

        /// <summary>Lower is better: metres of height difference at the junctions and along the lines, and a lot when no water is crossed where it should be.</summary>
        private static float Judge(Sketch s, float2 c, int turn, float edge, bool over, out bool wet)
        {
            wet = false;
            var lines = s.lines.Select(l => l.Select(p => c + Turned(p, turn)).ToArray()).ToList();
            if (lines.Any(l => l.Any(p => math.any(math.abs(p) > edge)))) return float.MaxValue;
            var places = s.junctions.Select(n => c + Turned(s.at[n], turn)).ToList();
            if (places.Any(p => City.WaterDepth(p) > 0.1f)) return float.MaxValue; // the cheap look first
            var free = places.Select(p => new Bounds2(p - 500f, p + 500f));
            if (!over) free = free.Concat(lines.Select(l => new Bounds2(math.min(l[0], l[1]) - 200f, math.max(l[0], l[1]) + 200f)));
            foreach (var b in free)
                using (var nets = City.Nets(b)) foreach (var e in nets) if (Courses.Alive(e) && City.EM.HasComponent<Game.Net.Edge>(e)) return float.MaxValue;
            // The highway that is there first is one steady line between its ends: no place where it would stand more than 30 m above or below the
            // ground, nor steeper than 4 % (standard test, 2026-12-24: 248 and 397 m above a valley, so the part was not run).
            {
                var o = s.old.Select(p => c + Turned(p, turn)).ToArray();
                float ha = City.Ground(o[0]), hb = City.Ground(o[o.Length - 1]), along = math.distance(o[0], o[o.Length - 1]);
                if (math.abs(hb - ha) > along * 0.04f) return float.MaxValue;
                for (int k = 1; k < 40; k++) { var q = math.lerp(o[0], o[o.Length - 1], k / 40f); if (math.abs(City.Ground(q) - math.lerp(ha, hb, k / 40f)) > 30f) return float.MaxValue; }
            }
            float score = 0f;
            foreach (var p in places)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                for (int i = -2; i <= 2; i++)
                    for (int k = -2; k <= 2; k++)
                    {
                        var q = p + new float2(i, k) * 180f;
                        if (City.WaterDepth(q) > 0.1f) return float.MaxValue;
                        float h = City.Ground(q); lo = math.min(lo, h); hi = math.max(hi, h);
                    }
                score += math.max(0f, hi - lo - 10f);
            }
            for (int i = 0; i < lines.Count; i++)
            {
                float2 a = lines[i][0], b = lines[i][1];
                int n = (int)(math.distance(a, b) / 50f), water = 0;
                float last = City.Ground(a), up = 0f;
                if (City.WaterDepth(b) > 0.1f || City.WaterDepth(a) > 0.1f) return float.MaxValue;
                for (int k = 1; k <= n; k++)
                {
                    var q = math.lerp(a, b, k / (float)n);
                    if (City.WaterDepth(q) > 0.3f) { water++; continue; } // the bank after it is measured against the bank before
                    float h = City.Ground(q); up += math.abs(h - last); last = h;
                }
                if (water > 0 && (i != s.wet || water > 14)) return float.MaxValue; // up to about 700 m of bridge
                if (i == s.wet) wet = water > 0;
                score += up * 0.3f;
                // Each line can be driven at the usual grades: its ends no further apart in height than 5 % of its length, and no ridge or valley
                // of more than 40 m across it (2026-12-24: the open end B lay 380 m above C, and was built in a tunnel). A lot, not a refusal:
                // on a map with no such place the best one is still taken.
                float ga = City.Ground(a), gb = City.Ground(b), len = math.distance(a, b), off = 0f;
                for (int k = 1; k < 20; k++) off = math.max(off, math.abs(City.Ground(math.lerp(a, b, k / 20f)) - math.lerp(ga, gb, k / 20f)));
                score += 50f * (math.max(0f, math.abs(gb - ga) - len * 0.05f) + math.max(0f, off - 40f));
            }
            return score + (s.wet >= 0 && !wet ? 1000f : 0f);
        }

        /// <summary>The sketch as build_network takes it. What the tool is asked for is written here and nowhere else.</summary>
        private static JObject Ask(Func<string, JArray> at) => new JObject
        {
            ["prefab"] = kHighway,
            ["nodes"] = new JObject
            {
                ["W"] = new JObject { ["at"] = at("W"), ["meets"] = "existing" },
                ["X"] = new JObject { ["at"] = at("X"), ["junction"] = "highway_crosses" },
                ["T"] = new JObject { ["at"] = at("T"), ["junction"] = "highway_ends" },
                ["E"] = new JObject { ["at"] = at("E"), ["end"] = "open" },
                ["N"] = new JObject { ["at"] = at("N"), ["end"] = "open" },
                ["S"] = new JObject { ["at"] = at("S"), ["end"] = "open" },
                ["P"] = new JObject { ["at"] = at("P"), ["end"] = "open" },
                ["city1"] = new JObject { ["on"] = new JArray("N", "X"), ["at"] = at("city1"), ["junction"] = "road_crosses" }
            },
            ["links"] = new JArray { new JArray("W", "X", "T", "E"), new JArray("N", "X", "S"), new JArray("T", "P") }
        };

        private async Task NetworkTask(float2 c)
        {
            const string what = "The network";
            if (!Has("build_network")) { m_Report.Skip("network.preview", "Previewing a network builds nothing", "this build has no build_network"); return; }
            Func<string, float2> place = n => c + Turned(s_Sketch.at[n], m_Turn);
            var (old, at0) = await Start(c, x => new JObject { ["prefab"] = kHighway, ["points"] = new JArray(s_Sketch.old.Select(p => At(x + Turned(p, m_Turn))).ToArray<object>()) }); c = at0;
            if (!old.Ok) { m_Report.Skip("network.preview", "Previewing a network builds nothing", "the existing highway for it was not built: " + old.Told); return; }
            await Settle();
            var box = Around(c, 2700f, 2700f);
            var before = await Roads(box, null);

            var args = Ask(n => At(place(n)));
            int money = await Money();
            var dry = await Call("build_network", With(args, "dry_run", true));
            await Settle();
            if (dry.picture != null) File.WriteAllBytes(Path.Combine(m_Dir, "network-plan.jpg"), dry.picture);
            int? number = dry.ok ? (int?)dry.data["number"] : null;
            m_Report.Add("network.preview", "Previewing a network builds nothing and gives a number", dry.ok && number != null && Same(before, await Roads(box, null)) && await Money() == money, dry.ok ? FormattableString.Invariant($"number {number}, {dry.ms / 1000.0:0.0} s") : dry.Told, dry.ms / 1000.0, "seconds");
            if (number == null) return;
            m_Report.Add("network.picture", "The preview has a picture of the plan", dry.picture != null, null);
            if (dry.picture != null) m_Report.look.Add("Network, the plan: does the picture show it clearly, with a name at every place? (network-plan.jpg)");
            var junctions = Junctions(dry.data, place);
            m_Report.look.Add("Network, what the plan says of its junctions: " + string.Join("; ", junctions.Select(j => j.text)));
            var offers = junctions.Where(j => j.offer != null).Select(j => j.name).ToList();
            var stuck = junctions.Where(j => j.problem != null && j.offer == null).ToList();
            m_Report.Add("network.junctions", "The plan finds an interchange for every junction", stuck.Count == 0 && junctions.Count >= 4, FormattableString.Invariant($"{junctions.Count} junctions of 4, {offers.Count} by an offer") + (stuck.Count == 0 ? "" : "; " + string.Join("; ", stuck.Select(j => j.name + ": " + j.problem))));
            m_Report.Add("network.checks", "The plan says that every end reaches every other", (bool?)dry.data["checks"]?["all_ends_reach_each_other"] == true, "missing: " + ((dry.data["checks"]?["missing"] as JArray)?.Count > 0 ? string.Join(", ", dry.data["checks"]["missing"]) : "none"));

            var build = new JObject { ["number"] = number };
            if (offers.Count > 0) build["accept"] = new JArray(offers.ToArray<object>());
            // The highway that it rebuilds is the test's own, built for this part: the player would agree.
            if (dry.data["replaces_existing_highway_segments"] is JArray re && re.Count > 0) build["replace_highway"] = true;
            var made = await Paid("network", what, "build_network", build, offers.Count == 0 ? dry.Number("cost") : null);
            if (!made.ok) return;
            m_Report.Add("network.time", "Building the network by its number", true, FormattableString.Invariant($"{made.ms / 1000.0:0.0} s"), made.ms / 1000.0, "seconds");
            var built = made.data["junctions"] is JArray list && list.Count > 0 ? Junctions(made.data, place) : junctions;
            await Measure("network", what, before, box, built, made, new[] { "E", "N", "S", "P" }.Select(place).ToList(), 8, m_Wet ? (float2?)place("T") : null, m_Wet ? place("P") : default);
            if (!m_Wet) m_Report.Skip("network.water", what + " crosses water on a bridge", "no place with water across that line was found on this map");
            await Picture("network", c, 2450f, "Network: is it what you would have built from this sketch?");
            foreach (var j in built.Take(5)) await Picture("network-" + Name(j.name), j.at, 600f, FormattableString.Invariant($"Network, junction {j.name} ({j.prefab}): do its roads look right?"));

            if (m_Over) m_Report.look.Add("Network: no free place was found, so its roads pass over older roads. Do they cross them without touching?");

            var undone = await Call("undo_last", new JObject());
            await Settle();
            var after = await Roads(box, null);
            m_Report.Add("network.undo", "One undo takes the whole network away and puts the old highway back", undone.Ok && Same(before, after), undone.Ok ? FormattableString.Invariant($"{before.Count} pieces and {Length(before):0} m before, {after.Count} and {Length(after):0} m after") : undone.Told);
        }

        private static string Name(string s) => new string((s ?? "").Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').Take(24).ToArray());

        // ---- the same network, built by an agent ----

        private async Task AgentNetworkTask(float2 c)
        {
            const string id = "agentnet", who = "The agent on a network";
            Func<string, float2> place = n => c + Turned(s_AgentSketch.at[n], m_Turn);
            var (old, at0) = await Start(c, x => new JObject { ["prefab"] = kHighway, ["points"] = new JArray(s_AgentSketch.old.Select(p => At(x + Turned(p, m_Turn))).ToArray<object>()) }); c = at0;
            if (!old.Ok) { m_Report.Skip(id + ".done", who + " finishes by itself", "the existing highway for it was not built: " + old.Told); return; }
            await Settle();
            var box = Around(c, 2700f, 2700f);
            var before = await Roads(box, null);
            Func<string, string> named = n => { var p = place(n); return FormattableString.Invariant($"{n} {p.x:0}, {p.y:0}"); }; // as the window writes a point that the player clicked
            string prompt = $"Build a highway network of \"{kHighway}\". There is a highway at {named("Point A")} and {named("Point D")} already. A new through highway goes from it at Point A to {named("Point B")}, where it stays open. "
                + $"A second new highway ends on the through highway at {named("Point C")} and goes to Point D, where it joins the existing highway. On the second highway, at {named("Point E")}, comes an exit for a city road that crosses it later. Join everything with interchanges, so that traffic gets from every end to every other. Build nothing else.";
            JObject last = null; int networks = 0, networksRefused = 0;
            // Interchanges that the agent places by itself: their own pieces are ramps, and the ends they bring along are expected.
            var placed = new System.Collections.Concurrent.ConcurrentQueue<Junction>();
            var ran = await RunAgent(id, who, prompt, (tool, args, answer) =>
            {
                if (tool == "place_interchange")
                {
                    var d = BenchReport.Answer(answer).data;
                    if (d == null || (bool?)d["dry_run"] == true || !(d["ends"] is JArray pe) || pe.Count == 0) return;
                    var mid = pe.OfType<JObject>().Select(e => e["pos"] as JArray).Where(q => q != null && q.Count == 2).Select(q => new float2((float)q[0], (float)q[1])).ToList();
                    if (mid.Count == 0) return;
                    var at = mid.Aggregate((x, y) => x + y) / mid.Count;
                    placed.Enqueue(new Junction { name = "placed", prefab = (string)(d["prefab"] ?? d["type"]), at = at, size = d["size_m"] is JArray xz ? math.max((float)xz[0], (float)xz[1]) : (float?)d["size_m"] ?? 700f, ids = new HashSet<string>(BenchReport.Made(answer)), text = FormattableString.Invariant($"placed: {(string)d["prefab"]} at {at.x:0},{at.y:0}") });
                    return;
                }
                if (tool != "build_network") return;
                System.Threading.Interlocked.Increment(ref networks);
                var data = BenchReport.Answer(answer).data;
                if (data?["junctions"] is JArray j && j.Count > 0) System.Threading.Volatile.Write(ref last, data);
            }, tool => { if (tool == "build_network") System.Threading.Interlocked.Increment(ref networksRefused); });
            var used = Usage.Prompt(); var turns = Usage.Turns();
            m_Report.Add(id + ".targets", who + ": compared with the targets", true, BenchReport.Targets(ran.seconds, used.output, turns.turns ?? 0, ran.refused) + FormattableString.Invariant($"; build_network was called {networks + networksRefused} times, {networksRefused} refused"));
            var junctions = last != null ? Junctions(last, place) : new[] { "Point A", "Point C", "Point D", "Point E" }.Select(n => new Junction { name = n, at = place(n), size = 700f, prefab = "not named", text = n }).ToList();
            junctions.AddRange(placed);
            await Measure(id, "The agent's network", before, box, junctions, null, new List<float2> { place("Point B") }, 5, m_Wet ? (float2?)place("Point C") : null, m_Wet ? c + Turned(s_AgentSketch.lines[1][1], m_Turn) : default);
            await Picture("agent-network", c, 2450f, "The agent's network: is it what you would have built?");
            foreach (var j in junctions.Take(4)) await Picture("agent-network-" + Name(j.name), j.at, 600f, "The agent's network at " + j.name + ": does it look right?");
            m_Report.look.Add("What the agent said at the end of the network: " + ran.reply);
        }

        // ---- measuring a network ----

        private sealed class Junction
        {
            public string name, prefab, problem, offer, text; public float2 at; public float size, moved;
            /// <summary>The pieces that place_interchange made, or null.</summary>
            public HashSet<string> ids;
            /// <summary>A ready-made interchange of the game: its own ramps and pillars are its design.</summary>
            public bool Ready => prefab != null && !prefab.StartsWith("Made");
        }

        /// <summary>The junctions of an answer. A place that the answer does not give is the sketch's own.</summary>
        private static List<Junction> Junctions(JObject data, Func<string, float2> place)
        {
            var r = new List<Junction>();
            foreach (var o in (data["junctions"] as JArray ?? new JArray()).OfType<JObject>())
            {
                string n = (string)o["node"];
                var j = new Junction { name = n, prefab = (string)(o["prefab"] ?? o["made_to_measure"]), problem = (string)o["problem"], offer = (string)o["offer"], size = (float?)o["size_m"] ?? 700f, moved = math.abs((float?)o["moved_m"] ?? 0f) };
                if (o["at"] is JArray at && at.Count == 2) { j.at = new float2((float)at[0], (float)at[1]); j.moved = 0f; }
                else try { j.at = place(n ?? ""); } catch (KeyNotFoundException) { continue; }
                j.text = FormattableString.Invariant($"{n}: {j.prefab ?? "nothing"}, {j.size:0} m") + (j.moved > 0f ? FormattableString.Invariant($", moved {j.moved:0} m") : "") + ((bool?)o["weaves"] == true ? ", weaves" : "") + (j.problem == null ? "" : ", " + j.problem) + (j.offer == null ? "" : ", offer: " + j.offer);
                r.Add(j);
            }
            return r;
        }

        /// <summary>Ends of these roads where nothing goes on. Main thread.</summary>
        private static int Open(List<Seg> s) => s.Where(x => x.e != Entity.Null && City.EM.Exists(x.e)).SelectMany(x => new[] { x.from, x.to }).Distinct().Count(n => City.EM.Exists(n) && Courses.Ends(n).Count == 1);

        private static float Length(List<Seg> s) => s.Sum(x => MathUtils.Length(x.curve.xz));
        /// <summary>The same roads by their number and length: undo builds the replaced ones again, so their ids are new.</summary>
        private static bool Same(List<Seg> a, List<Seg> b) => a.Count == b.Count && math.abs(Length(a) - Length(b)) < 5f;

        private const float kMeasuredNear = 225f, kBeside = 300f; // 250 m is allowed beside an interchange; the inner carriageway is a little tighter

        /// <summary>
        /// A finished network by what stands in the city: bends, slopes, crests, joints, water, open ends, and whether traffic gets from every end to every
        /// other. open: where it should end openly. from, to: the stretch that crosses water.
        /// </summary>
        private async Task Measure(string id, string what, List<Seg> before, Bounds2 box, List<Junction> junctions, Said made, List<float2> open, int ends, float2? from, float2 to)
        {
            var old = new HashSet<string>(before.Select(s => s.id));
            var now = (await Roads(box, null)).Where(s => !old.Contains(s.id)).ToList();
            if (now.Count == 0) { m_Report.Add(id + ".bends", what + " has wide bends", false, "no new road was found"); return; }
            // How far a piece is from the edge of the nearest interchange. Inside one its own ramps and bends count.
            Func<Seg, float> beyond = s => junctions.Count == 0 ? float.MaxValue : junctions.Any(j => j.ids != null && j.ids.Contains(s.id)) ? -1f : junctions.Min(j => math.distance(MathUtils.Position(s.curve.xz, 0.5f), j.at) - j.size / 2f - j.moved);
            // The junction a piece belongs to, for whether its ramps are of the game's own design.
            Func<Seg, Junction> of = s => junctions.FirstOrDefault(j => j.ids != null && j.ids.Contains(s.id)) ?? junctions.OrderBy(j => math.distance(MathUtils.Position(s.curve.xz, 0.5f), j.at) - j.size / 2f).FirstOrDefault();
            var fast = await Main(() => now.Where(s => { var k = RoadKind.Of(City.EM.GetComponentData<PrefabRef>(s.e).m_Prefab); return k.highway && k.oneway; }).ToList());
            var line = fast.Where(s => beyond(s) > 0f).ToList(); var inside = fast.Where(s => beyond(s) <= 0f).ToList();
            var far = line.Where(s => beyond(s) > kBeside).ToList(); var close = line.Where(s => beyond(s) <= kBeside).ToList();

            Func<List<Seg>, string> tightest = l => { var s = l.OrderBy(x => x.radius).First(); return FormattableString.Invariant($"{math.min(s.radius, 9999f):0} m at {s.a.x:0},{s.a.z:0}"); };
            // Past the targets is for the player to judge; only past the last resort (150 m, 8 %) is a failure (R, 2026-12-24).
            if (far.Count > 0) m_Report.Add(id + ".bends", what + " has no bend tighter than the last resort on open stretches", far.Min(s => s.radius) >= kLastMeasured, "tightest " + tightest(far) + ", target 350 m, last resort 150 m", math.min(far.Min(s => s.radius), 9999f), "m");
            if (far.Count > 0 && far.Min(s => s.radius) < kMeasured && far.Min(s => s.radius) >= kLastMeasured) m_Report.look.Add(what + ": a bend tighter than the target 350 m on an open stretch, " + tightest(far) + ". Did the answer say so?");
            if (close.Count > 0) m_Report.Add(id + ".bends.near", what + " has no bend tighter than the last resort beside its interchanges", close.Min(s => s.radius) >= kLastMeasured, "tightest " + tightest(close) + ", target 250 m, last resort 150 m", math.min(close.Min(s => s.radius), 9999f), "m");
            if (close.Count > 0 && close.Min(s => s.radius) < kMeasuredNear && close.Min(s => s.radius) >= kLastMeasured) m_Report.look.Add(what + ": a bend tighter than the target 250 m beside an interchange, " + tightest(close) + ". Did the answer say so?");
            // Ramps of a ready-made interchange are its own design: the player judges them.
            var mine = inside.Where(s => of(s)?.Ready != true).ToList(); var ready = inside.Where(s => of(s)?.Ready == true).ToList();
            if (mine.Count > 0) m_Report.Add(id + ".ramps", what + ": the ramps of its interchanges are not too tight", mine.Min(s => s.radius) >= kRampRadius, "tightest " + tightest(mine) + ", at least 30 m", math.min(mine.Min(s => s.radius), 9999f), "m");
            if (ready.Count > 0 && ready.Min(s => s.radius) < kRampRadius) m_Report.look.Add(what + ": a ready-made interchange has a ramp of " + tightest(ready) + " by its own design. Does it drive well?");
            if (line.Count > 0) { var s = line.OrderByDescending(x => x.slope).First(); m_Report.Add(id + ".slope", what + " is no steeper than the last resort", s.slope <= kLastSlope / 100f, FormattableString.Invariant($"steepest {s.slope * 100f:0.0}% at {s.a.x:0},{s.a.z:0}, target 4% (6% when needed), last resort 8%"), s.slope * 100f, "%");
                if (s.slope > 0.065f && s.slope <= kLastSlope / 100f) m_Report.look.Add(FormattableString.Invariant($"{what}: {s.slope * 100f:0.0}% at {s.a.x:0},{s.a.z:0}, past the target. Did the answer say so?")); }
            if (inside.Count > 0)
            {
                // A ready-made interchange can be steep by its own design, so between 8 and 11% the player judges.
                var s = inside.OrderByDescending(x => x.slope).First();
                m_Report.Add(id + ".ramps.slope", what + ": the ramps are not too steep", s.slope <= 0.115f, FormattableString.Invariant($"steepest {s.slope * 100f:0.0}% at {s.a.x:0},{s.a.z:0}"), s.slope * 100f, "%");
                if (s.slope * 100f > kSteepLook) m_Report.look.Add(FormattableString.Invariant($"{what}: a ramp of {s.slope * 100f:0.0}% at {s.a.x:0},{s.a.z:0}. Is that acceptable?"));
            }
            float2 kinkAt = default; float kink = await Main(() => Kink(now, out kinkAt));
            m_Report.Add(id + ".joints", what + " has no kinks where its pieces meet", kink <= 3f, FormattableString.Invariant($"largest turn at a joint {kink:0.0} degrees{(kink > 3f ? $" at {kinkAt.x:0},{kinkAt.y:0}" : "")}"), kink, "degrees");
            // No pillar of the new roads on a road below (R's run on 2026-12-24): read back from the game after building.
            var everything = await Roads(box, null);
            // Pillars of a ready-made interchange's own pieces are the game's design, left out of 0.5.0 (R, 2026-12-24): the player looks at them.
            var standing = await Main(() => PillarsOnRoads(now.Where(s => !(beyond(s) <= 0f && of(s)?.Ready == true)).ToList(), everything));
            var readyStanding = await Main(() => PillarsOnRoads(now.Where(s => beyond(s) <= 0f && of(s)?.Ready == true).ToList(), everything));
            m_Report.Add(id + ".pillars", what + ": no pillar stands on a road below", standing.Count == 0, standing.Count == 0 ? "none" : string.Join("; ", standing.Take(6)), standing.Count, "pillars");
            if (readyStanding.Count > 0) m_Report.look.Add(what + ", in a ready-made interchange: " + string.Join("; ", readyStanding.Take(4)) + ". Does it stand on a lane, or beside it?");
            var crest = Crest(line);
            m_Report.Add(id + ".crests", what + " changes its slope gently", crest.over <= 0.0, crest.text, crest.change, "% points");
            double? off = made?.Number("heights_off_by_at_most_m");
            if (off != null) m_Report.Add(id + ".heights", what + " stands at the heights that were planned", off <= 0.5, FormattableString.Invariant($"off by at most {off} m"), off, "m");
            else if (made != null) m_Report.Skip(id + ".heights", what + " stands at the heights that were planned", "the answer does not say how far off they are");

            var level = await Main(() => Level(now));
            m_Report.Add(id + ".level", what + " has no road across a highway at the same height", level.Count == 0, level.Count == 0 ? null : string.Join("; ", level.Take(4)));
            var loose = await Main(() => Loose(now, open, junctions));
            m_Report.Add(id + ".ends", what + " has no end that stops short or that nobody asked for", loose.Count == 0, loose.Count == 0 ? null : string.Join("; ", loose.Take(5)));
            await Reached(id, what, await Main(() => Connected(now, before)), ends);
            var narrow = await Main(() => Traffic.Short(now.Select(s => s.e).Where(Courses.Alive)));
            if (narrow.Count > 0) m_Report.look.Add(what + ", for driving: " + string.Join("; ", narrow));

            if (from != null)
            {
                var water = await Main(() => OverWater(line, from.Value, to));
                if (water.places == 0) m_Report.Skip(id + ".water", what + " crosses water on a bridge", "its road took a way without water");
                else m_Report.Add(id + ".water", what + " crosses water on a bridge", water.least >= 1f, FormattableString.Invariant($"at least {water.least:0.0} m between the road and the water, over about {water.places * 20} m of road"), water.least, "m");
            }
        }

        /// <summary>The new roads and the older ones that they are joined to, and not the roads that only pass by.</summary>
        private static List<Seg> Connected(List<Seg> now, List<Seg> before)
        {
            var left = before.Where(s => Courses.Alive(s.e)).ToList(); var all = now.ToList();
            var nodes = new HashSet<Entity>(now.SelectMany(s => new[] { s.from, s.to }));
            for (bool more = true; more;)
            {
                var next = left.Where(s => nodes.Contains(s.from) || nodes.Contains(s.to)).ToList();
                more = next.Count > 0;
                foreach (var s in next) { left.Remove(s); all.Add(s); nodes.Add(s.from); nodes.Add(s.to); }
            }
            return all;
        }

        /// <summary>Asks the game's own path finder between all ends of these roads, and looks at the direction of the roads.</summary>
        private async Task Reached(string id, string what, List<Seg> roads, int least)
        {
            var ends = await Main(() => Traffic.Ends(new HashSet<Entity>(roads.Select(s => s.e).Where(Courses.Alive))));
            var r = await Traffic.Check(ends);
            string told = r.missing.Count == 0 ? "" : ", no way: " + string.Join(", ", r.missing.Take(8));
            m_Report.Add(id + ".ways", what + ": the roads lead from every end to every other", r.byRoads.Count == 0 && ends.Count >= least, FormattableString.Invariant($"{ends.Count} ends, at least {least} expected") + (r.byRoads.Count == 0 ? "" : ", no way: " + string.Join(", ", Ways.Told(r.byRoads, ends).Take(8))), r.byRoads.Count, "gaps");
            if (!r.lanes) m_Report.Skip(id + ".cars", what + ": cars find a way from every end to every other", r.How);
            else m_Report.Add(id + ".cars", what + ": cars find a way from every end to every other", r.All && ends.Count >= least, FormattableString.Invariant($"{r.pairs} ways asked for") + told + "; by " + r.How + ", no game time was needed", r.gaps.Count, "gaps");
            if (r.detours.Count > 0) m_Report.Add(id + ".detours", what + ": no way is a long detour", false, string.Join("; ", r.detours.Take(5)));
        }

        /// <summary>The largest change of slope at a node between two pieces of a highway, in percent points, and by how much one is over what its place allows.</summary>
        private static (double change, double over, string text) Crest(List<Seg> line)
        {
            var into = line.ToLookup(s => s.to); double most = 0, over = double.MinValue; string at = "nowhere";
            Func<Seg, float, float> slope = (s, t) => { var d = MathUtils.Tangent(s.curve, t); return d.y / math.max(0.01f, math.length(d.xz)) * 100f; };
            foreach (var b in line)
                foreach (var a in into[b.from])
                {
                    double change = math.abs(slope(b, 0f) - slope(a, 1f)), may = BenchReport.Crest(MathUtils.Length(a.curve.xz), MathUtils.Length(b.curve.xz));
                    // Pieces that are curved upwards share the change along their length, so what counts is from the middle of one to the middle of the next.
                    change = Math.Max(change, math.abs(slope(b, 0.5f) - slope(a, 0.5f)));
                    if (change - may > over) { over = change - may; at = FormattableString.Invariant($"{b.a.x:0},{b.a.z:0}, where {may:0.0} is allowed"); most = change; }
                }
            return (most, over == double.MinValue ? 0 : over, FormattableString.Invariant($"{most:0.0} percent points at {at}"));
        }

        /// <summary>Nodes where a highway goes through and another road meets it.</summary>
        private static List<string> Level(List<Seg> now)
        {
            var r = new List<string>();
            foreach (var n in now.SelectMany(s => new[] { s.from, s.to }).Distinct())
            {
                int into = 0, on = 0, other = 0;
                foreach (var e in Courses.Ends(n))
                {
                    var k = RoadKind.Of(City.EM.GetComponentData<PrefabRef>(e).m_Prefab);
                    if (!k.road) continue;
                    if (!k.highway || !k.oneway) { other++; continue; }
                    if (k.lanes < 2) continue; // ramps end on roads
                    if (City.EM.GetComponentData<Game.Net.Edge>(e).m_End == n) into++; else on++;
                }
                if (into > 0 && on > 0 && other > 0) { var p = City.EM.GetComponentData<Node>(n).m_Position; r.Add(FormattableString.Invariant($"{p.x:0},{p.z:0}")); }
            }
            return r;
        }

        /// <summary>Open ends that face another one across a gap, and open highway ends far from every place where the sketch has one.</summary>
        private static List<string> Loose(List<Seg> now, List<float2> open, List<Junction> junctions)
        {
            var ends = new List<(float2 at, float2 away, bool fast)>();
            foreach (var s in now)
                foreach (bool last in new[] { false, true })
                    if (Courses.Ends(last ? s.to : s.from).Count == 1)
                        ends.Add(((last ? s.b : s.a).xz, Layout.Tangent(s.curve, last ? 1f : 0f) * (last ? 1f : -1f), RoadKind.Of(City.EM.GetComponentData<PrefabRef>(s.e).m_Prefab).highway));
            var r = new List<string>();
            foreach (var a in ends)
            {
                if (ends.Any(b => math.distance(a.at, b.at) is float d && d > 0.5f && d < 150f && math.dot(a.away, b.away) < -0.5f && math.dot(b.at - a.at, a.away) > 0f)) r.Add(FormattableString.Invariant($"{a.at.x:0},{a.at.y:0} stops just short of another end"));
                // An open end may be left out further back or on, when the land asks for it. A road's own open ends belong to its junction.
                else if (a.fast && !open.Any(p => math.distance(p, a.at) < 400f) && !junctions.Any(j => j.Ready && math.distance(j.at, a.at) < j.size / 2f + j.moved + 50f)) r.Add(FormattableString.Invariant($"{a.at.x:0},{a.at.y:0} is open and nobody asked for it"));
                else if (!a.fast && !junctions.Any(j => math.distance(j.at, a.at) < j.size / 2f + j.moved + 200f)) r.Add(FormattableString.Invariant($"{a.at.x:0},{a.at.y:0} is the open end of a road away from every junction"));
            }
            return r;
        }

        /// <summary>The least height of these roads above water along a stretch, and at how many places, 20 m apart, there is water below.</summary>
        private static (float least, int places) OverWater(List<Seg> line, float2 from, float2 to)
        {
            float least = float.MaxValue; int places = 0;
            foreach (var s in line)
            {
                if (MathUtils.Distance(new Line2.Segment(from, to), MathUtils.Position(s.curve.xz, 0.5f), out float _) > 800f) continue;
                int n = math.max(1, (int)(MathUtils.Length(s.curve.xz) / 20f));
                for (int i = 0; i < n; i++)
                {
                    var p = MathUtils.Position(s.curve, (i + 0.5f) / n);
                    float? top = CityMcp.Site.Water(p.xz);
                    if (top == null) continue;
                    places++; least = math.min(least, p.y - top.Value);
                }
            }
            return (least, places);
        }
            /// <summary>The pillars of these roads (objects with PillarData under their edges and nodes) that stand on another road.</summary>
        private static List<string> PillarsOnRoads(List<Seg> mine, List<Seg> all)
        {
            var r = new List<string>(); var em = City.EM; var seen = new HashSet<Entity>();
            foreach (var s in mine)
                foreach (var owner in new[] { s.e, s.from, s.to })
                {
                    if (!em.Exists(owner) || !em.HasBuffer<Game.Objects.SubObject>(owner)) continue;
                    foreach (var so in em.GetBuffer<Game.Objects.SubObject>(owner, true))
                    {
                        var o = so.m_SubObject;
                        if (!seen.Add(o) || !em.HasComponent<PrefabRef>(o) || !em.HasComponent<Game.Objects.Transform>(o)) continue;
                        var prefab = em.GetComponentData<PrefabRef>(o).m_Prefab;
                        if (!em.HasComponent<PillarData>(prefab) || em.GetComponentData<PillarData>(prefab).m_Type == PillarType.Horizontal) continue; // a frame's beam spans the road; its legs are checked
                        var at = em.GetComponentData<Game.Objects.Transform>(o).m_Position;
                        float half = em.HasComponent<ObjectGeometryData>(prefab) ? math.cmax(em.GetComponentData<ObjectGeometryData>(prefab).m_Size.xz) / 2f : 1f;
                        foreach (var x in all)
                        {
                            if (x.e == s.e || x.from == owner || x.to == owner || x.from == s.from || x.from == s.to || x.to == s.from || x.to == s.to) continue;
                            float t; float d = MathUtils.Distance(x.curve.xz, at.xz, out t);
                            var p = em.GetComponentData<PrefabRef>(x.e).m_Prefab; float w = em.HasComponent<NetGeometryData>(p) ? em.GetComponentData<NetGeometryData>(p).m_DefaultWidth : 8f;
                            // Only a road lower than the road the pillar holds up: one higher is passed beside or under.
                            if (d < w / 2f + half - 0.3f && MathUtils.Position(x.curve, t).y < math.max(s.a.y, s.b.y) - 3f) { r.Add(FormattableString.Invariant($"a pillar at {at.x:0},{at.z:0} on {x.id}")); break; }
                        }
                    }
                }
            return r;
        }
    }
}
