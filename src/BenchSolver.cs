using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Newtonsoft.Json.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// The interchange batch: many questions to solve_interchange in the test city, without AI (BenchCases). Most are only checked by the game as a
    /// preview; the telling ones are built, looked at and undone. Each result goes into cases.tsv at once, so that a crash or a stop keeps them.
    /// </summary>
    internal sealed partial class BenchTasks
    {
        private const string kLines = "No type fits";
        private float2? m_Field, m_Level;
        private float m_Half;
        private int m_Fields, m_Clears, m_Built, m_Shown, m_No, m_None;
        private const float kUneven = 25f;

        private sealed class Tally { public int n, good, none; public readonly Dictionary<string, List<string>> refused = new Dictionary<string, List<string>>(); }
        private readonly Dictionary<string, Tally> m_Tally = new Dictionary<string, Tally>();

        public async Task Interchanges()
        {
            await Part("Level ground", default, Level, null, Field);
            var types = Instachange.Describe(null)["types"].ToObject<List<BenchCase.Type>>(); var all = BenchCase.All(types); int first = all.FindIndex(c => c.group == "Types");
            File.WriteAllText(Path.Combine(m_Dir, "cases.tsv"), "group\tcase\tresult\tseconds\ttype\tsize_m\tsaid\n");
            File.WriteAllText(Path.Combine(m_Dir, "errors.tsv"), Faults.kHead); Faults.Take("", "");
            File.WriteAllText(Path.Combine(m_Dir, "joints.tsv"), Faults.kJointHead); Faults.TakeJoints("", "");
            File.WriteAllText(Path.Combine(m_Dir, "angles.tsv"), Faults.kAngleHead); Faults.TakeAngles("", ""); Faults.TakeCases();
            await Part("Interchanges, joints", default, Leveled(c => Cases(c, all, 0, first)), null, Field);
            // First what needs no building: how the SPUIs that this player has are drawn.
            try { File.WriteAllText(Path.Combine(m_Dir, "spui-prefabs.tsv"), await Main(() => Interchange.Dump("single point", "single-point", "spui"))); m_Report.setup["Ready-made SPUIs"] = "spui-prefabs.tsv"; }
            catch (Exception e) when (!m_Stop.IsCancellationRequested) { m_Report.setup["Ready-made SPUIs"] = "not read: " + e.Message; }
            await Part("Single point interchange, first tests", default, Leveled(Spui), null, Field);
            await Part("Interchange on a highway", default, Leveled(c => There(c, false)), null, Field);
            await Part("Interchange on a curved highway", default, Leveled(c => There(c, true)), null, Field);
            await Part("Interchange that meets a highway", default, Leveled(Stump), null, Field);
            await Part("Interchanges, types and sizes", default, Leveled(c => Cases(c, all, first, all.Count)), null, Field);
            // As the map has it: what the player's own land asks.
            var hills = BenchCase.Hills(types);
            await Part("Interchanges on hills", new float2(700f, 700f), c => Cases(c, hills, 0, hills.Count));
        }

        /// <summary>The joints and types are tested on level ground, so that a refusal is about them. The test city is thrown away afterwards.</summary>
        private async Task Level(float2 c)
        {
            m_Level = c;
            float before = await Main(() => Range(Around(c, 900f, 900f)));
            Bench.Status("Levelling the ground for the interchanges"); await Look(c, 1500f);
            float after = before < 3f ? before : await Land.Flatten(c, 1700f, () => Range(Around(c, 900f, 900f)), m_Stop);
            bool level = after <= kUneven;
            string said = FormattableString.Invariant($"at {c.x:0},{c.y:0}, {before:0} m between the lowest and the highest place before, {(after == float.MaxValue ? "water or roads in it" : FormattableString.Invariant($"{after:0.0} m"))} now");
            m_Report.setup["Ground of the batch, " + ++m_Fields] = said;
            m_Report.Add("solver.ground." + m_Fields, "The ground for the interchanges is level enough", level, said + (level ? "" : ". Refusals below can come from the ground"), after < float.MaxValue ? after : (double?)null, "m");
            if (Mod.Diagnostics && !m_Report.setup.ContainsKey("Pillars"))
                try
                {
                    var pillars = await Main(() => GameLimits.PillarSizes(new[] { "Highway Oneway - 1 lane", "Highway Oneway - 2 lanes", "Highway Oneway - 3 lanes", "Highway Oneway - 4 lanes", "Highway Oneway - 5 lanes", "Medium Road", "Medium Road Oneway" }));
                    File.WriteAllText(Path.Combine(m_Dir, "pillars.txt"), pillars + "\n");
                    m_Report.setup["Pillars"] = "pillars.txt";
                }
                catch (Exception e) { m_Report.setup["Pillars"] = "not read: " + e.Message; }
        }

        /// <summary>A part on ground that is levelled first, when it is not the same as before.</summary>
        private Func<float2, Task> Leveled(Func<float2, Task> part) => async c => { if (m_Level == null || !m_Level.Value.Equals(c)) await Level(c); await part(c); };

        /// <summary>Takes away what an undo has left on the field, which was empty when it was chosen. Only in the test city.</summary>
        private async Task Clear()
        {
            if (!Bench.TestCity) return;
            var left = (await Roads(Around(m_Field.Value, m_Half, m_Half), null)).Select(s => s.id).ToList(); if (left.Count == 0) return;
            for (int i = 0; i < left.Count; i += 50) await Call("bulldoze", new JObject { ["ids"] = new JArray(left.Skip(i).Take(50).ToArray()), ["player_agreed"] = true });
            await Settle(); int still = (await Roads(Around(m_Field.Value, m_Half, m_Half), null)).Count;
            m_Report.setup["Cleared from the field, " + ++m_Clears] = FormattableString.Invariant($"{left.Count} roads that an undo had left, {still} are still there");
        }

        /// <summary>One large, empty and level place for all of it: what is built there is undone. What is left is cleared, and when that fails there is another place.</summary>
        private async Task<float2?> Field()
        {
            if (m_Field != null) { await Clear(); if (await Main(() => Range(Around(m_Field.Value, 900f, 900f))) < float.MaxValue) return m_Field; }
            foreach (float half in new[] { 1100f, 900f, 700f })
                try
                {
                    var c = await Site(new float2(half, half));
                    m_Half = half; return m_Field = c;
                }
                catch (ToolError) { }
            return null;
        }

        private async Task Look(float2 at, float zoom) => await Main<object>(() =>
        {
            var cam = City.Sys<Game.Rendering.CameraUpdateSystem>().gamePlayController;
            if (cam != null) { cam.pivot = new UnityEngine.Vector3(at.x, City.Ground(at), at.y); cam.angle = new float2(20f, 50f); cam.zoom = zoom; }
            return null;
        });

        private async Task Cases(float2 c, List<BenchCase> all, int from, int to)
        {
            await Look(c, 1100f); bool left = await Main(() => City.Sys<Game.City.CityConfigurationSystem>().leftHandTraffic);
            for (int i = from; i < to; i++)
            {
                var k = all[i]; await Held(); Bench.Status(FormattableString.Invariant($"Interchange {i + 1} of {all.Count}: {k.name}"));
                var set = new JObject { ["tries"] = k.Tries }; foreach (var s in k.settings) set[s.Key] = s.Value;
                var a = new JObject { ["junction"] = k.junction, ["type"] = string.IsNullOrEmpty(k.type) ? "" : "=" + k.type, ["at"] = At(c), ["heading_deg"] = 0, ["second_heading_deg"] = k.Second(left), ["prefab"] = FormattableString.Invariant($"Highway Oneway - {k.lanes} lanes"), ["settings"] = set };
                if (k.bend != 0) a["bend_radius"] = k.bend; if (k.secondBend != 0) a["second_bend_radius"] = k.secondBend; if (k.gap > 0) a["carriageway_gap"] = k.gap;
                if (k.legs.Count > 0) a["legs"] = new JArray(k.legs.Select(l => (object)new JObject { ["heading_deg"] = l.heading, ["gap"] = l.gap }).ToArray());
                try
                {
                    var dry = await Call("solve_interchange", With(a, "dry_run", true));
                    // Half of the usual tries is enough for most. Where nothing fits it counts only with all of them, as an agent gets it.
                    if (!dry.ok && k.Tries < BenchCase.kTries && (dry.text ?? "").Contains(kLines)) { Faults.TakeCases(); set["tries"] = BenchCase.kTries; dry = await Call("solve_interchange", With(a, "dry_run", true)); }
                    string picture = await Refusal(k.group, k.name, i + 1, dry);
                    Note(k.group, k.name, dry, k.edge, picture);
                    await Seen(k.name, dry);
                    if (picture != "") await Look(c, 1100f);
                    if (k.build && dry.ok && !await Build(c, FormattableString.Invariant($"solver.{i}"), k.name, a, dry, k.junction == "highway_ends" ? 3 : 4))
                    {
                        var next = await Field(); if (next == null) return;
                        if (!next.Value.Equals(c)) { c = next.Value; await Level(c); await Look(c, 1100f); }
                    }
                }
                // One that goes wrong does not end the batch.
                catch (Exception e) when (!m_Stop.IsCancellationRequested && Bench.TestCity && !(e is ToolError t && t.halt)) { Note(k.group, k.name, new Said { text = "it broke off: " + e.Message }, false); }
            }
        }

        private readonly Dictionary<string, int> m_Seen = new Dictionary<string, int>();

        /// <summary>Leaves the game's preview up for the player: a moment when it is fine, longer when the game refuses it for a reason that is still new. Hold stops there.</summary>
        private async Task Seen(string name, Said said)
        {
            int ms = 500;
            if (!said.ok)
            {
                if ((said.text ?? "").Contains(kLines)) return; // no roads to look at
                string kind = System.Text.RegularExpressions.Regex.Replace(said.text ?? "", @"-?\d+(\.\d+)?", "#"); m_Seen.TryGetValue(kind, out int n); m_Seen[kind] = n + 1; ms = n < 4 ? 3000 : 300;
                Bench.Status(name + ", refused: " + Fmt.Cut((said.text ?? "").Replace("Nothing was built. ", ""), 160));
            }
            await Task.Delay(ms, m_Stop); await Held();
        }

        private async Task Held()
        {
            if (!Bench.Hold) return;
            Bench.Held = true; Chat.Touch();
            try { while (Bench.Hold) await Task.Delay(200, m_Stop); }
            finally { Bench.Held = false; Chat.Touch(); }
        }

        private int m_Pictured, m_Pictures, m_Cases;

        /// <summary>
        /// A picture of the preview that the game refused, with its red segments and error icons, close to where most of them are. Its name stands in
        /// errors.tsv behind the errors of that variant. "" when there is none.
        /// </summary>
        private async Task<string> Refusal(string group, string name, int number, Said said)
        {
            m_Pictured = 0; if (said.ok || (said.text ?? "").Contains(kLines)) return "";
            var spot = Faults.Worst(); if (spot == null) return ""; var (at, tried) = spot.Value;
            await Held(); // before the camera moves
            string file = FormattableString.Invariant($"refused-{number:000}-{FileName(name)}-try{tried}.jpg"); if (group == "Hills") file = "hills-" + file;
            Bench.Status("Picture of " + name + ", refused");
            if (!await Shot(file, at, 230f, 1100)) return "";
            m_Pictured = tried; m_Report.setup["Pictures of refused interchanges"] = ++m_Pictures + ", named in errors.tsv"; return file;
        }

        private static string FileName(string s) { s = System.Text.RegularExpressions.Regex.Replace(s, "[^A-Za-z0-9.-]+", "-").Trim('-', '.'); return s.Length > 60 ? s.Substring(0, 60).Trim('-', '.') : s; }

        /// <summary>What the screen shows of a place, from close by. The game's window is in it too: the errors are only on the screen, not on the map.</summary>
        private async Task<bool> Shot(string file, float3 at, float zoom, int wait)
        {
            try
            {
                await Main<object>(() =>
                {
                    var cam = City.Sys<Game.Rendering.CameraUpdateSystem>().gamePlayController ?? throw new ToolError("no camera");
                    cam.pivot = new UnityEngine.Vector3(at.x, at.y, at.z); cam.angle = new float2(20f, 55f); cam.zoom = zoom; return null;
                });
                await Task.Delay(wait, m_Stop); // the details of a new view come in after a moment
                File.WriteAllBytes(Path.Combine(m_Dir, file), ((ImageResult)await Tools.Screenshot(new JObject { ["width"] = 1600 })).jpeg); return true;
            }
            catch (Exception e) when (!m_Stop.IsCancellationRequested) { Quiet.Warn("interchange batch, picture: " + e.Message); return false; }
        }

        private readonly Dictionary<string, int> m_Errors = new Dictionary<string, int>();

        /// <summary>Every error that the game showed for the variants of a case, one line each, with the road it stands on. The report has the sums.</summary>
        private void Errors(string group, string name, string picture)
        {
            foreach (string text in Faults.TakeCases())
                try { File.WriteAllText(Path.Combine(m_Dir, FormattableString.Invariant($"case-{++m_Cases:000}-{FileName(name)}.txt")), text); m_Report.setup["Questions that failed"] = m_Cases + ", in the case files, for Instachange. They hold the land around the place"; } catch (IOException e) { Quiet.Warn("interchange batch: " + e.Message); }
            var angles = Faults.TakeAngles(group, name);
            if (angles.Count > 0) try { File.AppendAllText(Path.Combine(m_Dir, "angles.tsv"), string.Concat(angles)); } catch (IOException e) { Quiet.Warn("interchange batch: " + e.Message); }
            var j = Faults.TakeJoints(group, name);
            if (j.Count > 0) try { File.AppendAllText(Path.Combine(m_Dir, "joints.tsv"), string.Concat(j)); } catch (IOException e) { Quiet.Warn("interchange batch: " + e.Message); }
            var l = Faults.Take(group, name, picture, m_Pictured); if (l.Count == 0) return;
            try { File.AppendAllText(Path.Combine(m_Dir, "errors.tsv"), string.Concat(l.Select(x => x.line))); } catch (IOException e) { Quiet.Warn("interchange batch: " + e.Message); }
            foreach (var x in l) if (!x.warning) { m_Errors.TryGetValue(x.kind, out int n); m_Errors[x.kind] = n + 1; }
            m_Report.setup["Road errors, all in errors.tsv"] = string.Join(", ", m_Errors.OrderByDescending(x => x.Value).Take(12).Select(x => FormattableString.Invariant($"{Fmt.Cut(x.Key, 80)} {x.Value}")));
        }

        /// <summary>Writes one result down, and counts it for its group.</summary>
        private void Note(string group, string name, Said said, bool edge, string picture = "")
        {
            // What the game refused before the answer that it took counts too: the solver's first choice should be right.
            var before = said.ok ? (said.data["refused"] as JArray ?? new JArray()).Select(x => (string)x).ToList() : new List<string>();
            string text = said.ok ? string.Join("; ", before) : said.text ?? "", result = said.Ok ? before.Count > 0 ? "taken at a later try" : "taken" : text.Contains(kLines) ? "no lines fit" : "refused";
            try
            {
                Func<string, string> clean = s => Fmt.Cut((s ?? "").Replace('\t', ' ').Replace('\n', ' '), 900);
                string size = said.ok && said.data["size_m"] is JArray m && m.Count == 2 ? m[0] + "x" + m[1] : "";
                File.AppendAllText(Path.Combine(m_Dir, "cases.tsv"), string.Join("\t", group, clean(name), result, FormattableString.Invariant($"{said.ms / 1000.0:0.0}"), said.ok ? (string)said.data["type"] : "", size, clean(text)) + "\n");
            }
            catch (IOException e) { Quiet.Warn("interchange batch: " + e.Message); }
            Errors(group, name, picture);
            // Each interchange counts once: a built one was a preview before.
            if (group == "Built") { if (said.Ok) { m_Built++; m_Shown--; } } else if (said.Ok) m_Shown++; else if (result == "no lines fit") m_None++; else m_No++;
            m_Report.summary = FormattableString.Invariant($"{m_Built + m_Shown + m_No + m_None} interchanges: {m_Built} built and taken away again, {m_Shown} accepted as a preview only, {m_No} refused by the game, {m_None} without a solution");
            if (!m_Tally.TryGetValue(group, out var g)) m_Tally[group] = g = new Tally();
            g.n++; if (said.Ok) g.good++; else if (result == "no lines fit" && edge) g.none++;
            else { string why = Fmt.Cut(System.Text.RegularExpressions.Regex.Replace(text, @"-?\d+(\.\d+)?", "#"), 160); if (!g.refused.TryGetValue(why, out var l)) g.refused[why] = l = new List<string>(); l.Add(name); }
            int bad = g.n - g.good - g.none;
            m_Report.Add("solver.group." + group, group + ": the game takes every interchange", bad == 0, FormattableString.Invariant($"{g.good} of {g.n} taken") + (g.none > 0 ? FormattableString.Invariant($", {g.none} at the end of a range where no lines fit") : "")
                + (bad == 0 ? "" : ". Not: " + string.Join("; ", g.refused.OrderByDescending(x => x.Value.Count).Take(4).Select(x => FormattableString.Invariant($"{x.Value.Count} x {x.Key} ({string.Join(" / ", x.Value.Take(3))})")))), g.good, "taken");
        }

        /// <summary>Builds one, looks at its roads, pillars and ways, and takes it away again. False when something is left.</summary>
        private async Task<bool> Build(float2 c, string id, string name, JObject args, Said dry, int ends)
        {
            string what = "Built: " + name; var box = Around(c, 1500f, 1500f);
            var before = await Roads(box, null); var old = new HashSet<string>(before.Select(s => s.id));
            var made = await Paid(id, what, "solve_interchange", args, dry.Number("cost")); var joints = Faults.Built();
            if (!made.ok) { Note("Built", name, made, false); return true; }
            try { await Measure(c, id, what, name, made, box, before, old, ends, joints); }
            // Whatever broke while it was looked at, it is taken away again before the next case.
            catch (Exception e) when (!m_Stop.IsCancellationRequested && Bench.TestCity && !(e is ToolError t && t.halt)) { m_Report.Add(id + ".end", what + ": all its checks ran", false, "it broke off: " + Fmt.Cut(e.Message, 300)); }
            var undone = await Call("undo_last", new JObject());
            await Settle();
            var after = await Roads(box, null); bool clean = undone.Ok && math.abs(Length(after) - Length(before)) < 5f;
            m_Report.Add(id + ".undo", what + ": undo puts everything back", clean, undone.Ok ? FormattableString.Invariant($"{Length(before):0} m of road before, {Length(after):0} m after") : undone.Told);
            Note("Built", name, clean ? made : new Said { text = "undo left something: " + undone.Told, ms = made.ms }, false);
            return clean;
        }

        /// <summary>The rings of roundabouts: one-way roads, all the same way round as traffic goes in this city.</summary>
        private async Task Circles(string id, string what, List<Seg> now)
        {
            if (what.IndexOf("oundabout", StringComparison.Ordinal) < 0) return;
            bool between = what.Contains("three levels"); // of two highways: a highway road, otherwise a street
            var (ring, kinds, left) = await Main(() =>
            {
                var l = now.Where(s => { var k = RoadKind.Of(City.EM.GetComponentData<Game.Prefabs.PrefabRef>(s.e).m_Prefab); return k.oneway && (between ? k.highway && k.lanes == 2 : !k.highway); }).ToList();
                return (l, string.Join(", ", l.Select(s => City.PrefabOf(s.e)).Distinct()), City.Sys<Game.City.CityConfigurationSystem>().leftHandTraffic);
            });
            // Pieces that hang together are one ring, and its middle is that of its nodes.
            var rest = new List<Seg>(ring); int rings = 0, wrong = 0;
            while (rest.Count > 0)
            {
                var one = new List<Seg> { rest[0] }; rest.RemoveAt(0); rings++;
                for (int i = 0; i < one.Count; i++) { var near = rest.Where(s => s.from == one[i].to || s.to == one[i].from || s.from == one[i].from || s.to == one[i].to).ToList(); foreach (var s in near) { one.Add(s); rest.Remove(s); } }
                float2 middle = default; foreach (var s in one) middle += (s.a.xz + s.b.xz) / (2f * one.Count);
                foreach (var s in one) { float2 a = s.a.xz - middle, b = s.b.xz - middle; if (a.x * b.y - a.y * b.x > 0f == left) wrong++; }
            }
            m_Report.Add(id + ".ring", what + ": the ring is a one-way road that runs the right way round", ring.Count > 0 && wrong == 0, ring.Count == 0 ? "no such road in it" : FormattableString.Invariant($"{ring.Count} pieces of {kinds} in {rings} rings, {wrong} run the wrong way"));
        }

        private async Task Measure(float2 c, string id, string what, string name, Said made, Bounds2 box, List<Seg> before, HashSet<string> old, int ends, List<(string name, float3 at, double angle)> joints)
        {
            var now = (await Roads(box, null)).Where(s => !old.Contains(s.id)).ToList();
            m_Report.Add(id + ".heights", what + " stands at the heights it planned", made.Number("heights_off_by_at_most_m") <= 0.5 && made.data["nodes_missing"] == null, FormattableString.Invariant($"off by at most {made.Number("heights_off_by_at_most_m")} m, nodes missing: {made.data["nodes_missing"] ?? 0}"));
            bool ring = what.Contains("Roundabout, three levels"); // a highway road of two lanes, and as round as it should be: Circles looks at it
            var main = await Main(() => now.Where(s => { var k = RoadKind.Of(City.EM.GetComponentData<Game.Prefabs.PrefabRef>(s.e).m_Prefab); return k.highway && k.lanes > (ring ? 2 : 1); }).ToList());
            var ramps = await Main(() => now.Where(s => City.PrefabOf(s.e) == kRamp).ToList());
            // The ring of a Pinavia and the roads to it are tight by design (ring_radius from 100 m).
            if (main.Count > 0) await Shape(id + ".highway", what + ", its highways", main, tight: what.Contains("Pinavia") ? 80f : (float?)null, all: now);
            // The left turns of a single point interchange end at traffic lights and may be as tight as a street corner (turn_radius from 28 m, slip_radius from 25 m).
            bool spui = what.Contains("SPUI"); if (spui) m_Report.Add(id + ".lights", what + ": its middle has traffic lights", (string)made.data["traffic_lights"] == "set", (string)made.data["traffic_lights"] ?? "nothing said about them");
            if (ramps.Count > 0) await Shape(id + ".ramps", what + ", its ramps", ramps, spui ? 23f : 40f, made.data["steeper_than_usual"] != null ? 10.5f : 8f, all: now);
            await Circles(id, what, now);
            if (made.data["weaves"] == null && !name.StartsWith("Half")) await Reached(id, what, await Main(() => Connected(now, before)), ends);
            await Picture(id.Replace('.', '-'), c, 1000f, what + ": do the joints, bends and pillars look right?");
            // Joints from close by, one where a ramp leaves and one where it joins: whether an angle looks good only a person can say.
            foreach (string way in new[] { " leaves ", " joins " })
            {
                var j = joints.FirstOrDefault(x => x.name.Contains(way)); if (j.name == null) continue;
                string file = FormattableString.Invariant($"joint-{id.Replace('.', '-')}-{FileName(name)}-{way.Trim()}-{j.angle:0}deg.jpg");
                if (await Shot(file, j.at, 110f, 1500)) m_Report.look.Add(FormattableString.Invariant($"{what}: {j.name} at {j.angle:0.0} degrees, does it look good? ({file})"));
            }
            await Look(c, 1100f);
        }

        /// <summary>A trumpet in the middle of a highway that is there, and a cloverstack across it as a preview.</summary>
        private async Task There(float2 c, bool curved)
        {
            string on = curved ? "on a curved highway that is there" : "on a highway that is there";
            var main = await Call("build_highway", new JObject { ["prefab"] = kHighway, ["points"] = curved ? Points(c, -850, -150, 0, 150, 850, -150) : Points(c, -850, 0, 850, 0) });
            if (!main.Ok) { m_Report.Skip("solver.there." + curved, "A trumpet " + on, "the highway for it was not built: " + main.Told); return; }
            await Settle();
            var middle = c + new float2(0f, curved ? 100f : 0f);
            string id = (await Roads(Around(c, 300f, 300f), kHighway)).OrderBy(s => math.distance((s.a.xz + s.b.xz) / 2f, middle)).Select(s => s.id).FirstOrDefault();
            if (id != null)
            {
                await Look(c, 1100f);
                var a = new JObject { ["junction"] = "highway_ends", ["type"] = "Trumpet", ["highway"] = id, ["second_heading_deg"] = 180, ["replace_highway"] = true, ["prefab"] = kHighway };
                var dry = await Call("solve_interchange", With(a, "dry_run", true)); Note("Existing highway", "Trumpet " + on, dry, false, await Refusal("", "Trumpet " + on, 900, dry));
                bool clean = !dry.ok || await Build(c, "solver.there." + curved, "Trumpet " + on, a, dry, 3);
                if (clean)
                {
                    var b = new JObject { ["junction"] = "highway_crosses", ["type"] = "Cloverstack", ["highway"] = (await Roads(Around(c, 300f, 300f), kHighway)).OrderBy(s => math.distance((s.a.xz + s.b.xz) / 2f, middle)).Select(s => s.id).FirstOrDefault(), ["second_heading_deg"] = 170, ["prefab"] = kHighway, ["dry_run"] = true };
                    var over = await Call("solve_interchange", b); Note("Existing highway", "Cloverstack " + on, over, false, await Refusal("", "Cloverstack " + on, 901, over));
                }
            }
            await Call("undo_last", new JObject()); await Settle();
        }

        /// <summary>
        /// Legs that run into highways that are there: one wider than usual, straight ahead; then three, off the line and turned.
        /// Nothing says the directions, the ends of the highways do.
        /// </summary>
        private async Task Stump(float2 c)
        {
            foreach (bool all in new[] { false, true })
            {
                string key = "solver.stump" + (all ? ".three" : ""), what = all ? "Trumpet between three highways that end there" : "Trumpet whose leg runs into a wider highway"; int built = 0; var ids = new List<string>();
                // The first one gives the first highway's direction.
                var ends = new List<(float2 a, float2 b, float gap)>(); if (all) { ends.Add((new float2(950, 80), new float2(1090, 110), 24f)); ends.Add((new float2(-950, 40), new float2(-1090, 90), 36f)); }
                ends.Add(all ? (new float2(-90, -900), new float2(-130, -1040), 30f) : (new float2(0, -1000), new float2(0, -1140), 44f));
                foreach (var e in ends)
                {
                    var stump = await Call("build_highway", new JObject { ["prefab"] = kHighway, ["points"] = Points(c, e.a.x, e.a.y, e.b.x, e.b.y), ["gap"] = e.gap });
                    if (!stump.Ok) { m_Report.Skip(key, what, "a highway for it was not built: " + stump.Told); break; }
                    built++; await Settle(); var near = c + e.a; string id = (await Roads(Around(c + (e.a + e.b) / 2f, 120f, 120f), kHighway)).OrderBy(s => math.distance((s.a.xz + s.b.xz) / 2f, near)).Select(s => s.id).FirstOrDefault(); if (id != null) ids.Add(id);
                }
                if (ids.Count == ends.Count)
                {
                    var a = new JObject { ["junction"] = "highway_ends", ["type"] = "Trumpet", ["at"] = At(c), ["legs"] = new JArray(ids.Select(i => (object)new JObject { ["highway"] = i }).ToArray()) };
                    if (!all) a["heading_deg"] = 90;
                    var dry = await Call("solve_interchange", With(a, "dry_run", true)); Note("Legs into highways that are there", what, dry, false, await Refusal("", what, 910, dry));
                    if (dry.ok) await Build(c, key, what, a, dry, 3);
                }
                for (int i = 0; i < built; i++) { await Call("undo_last", new JObject()); await Settle(); }
            }
        }
    }
}
