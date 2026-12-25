using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>One thing that the standard test looked at. status: pass, fail, or not run (what it needs was not there).</summary>
    public sealed class BenchCheck
    {
        public string id, name, status, detail;
        /// <summary>A number to compare between runs, such as a price, and its unit.</summary>
        public double? value;
        public string unit;
    }

    /// <summary>How long a group of checks took, and how often a tool refused in it.</summary>
    public sealed class BenchPart { public string name, place; public long ms; public int calls, refusals; }

    /// <summary>The result of one run of the standard test, its text for the player, and what changed since the run before. No game types, so it can be tested outside the game.</summary>
    public sealed class BenchReport
    {
        /// <summary>
        /// The game's rule for a zoned building near a new road: if the road touches it (the game names it in the way), it is removed;
        /// under a raised road with room above its roof it stays. Wrong is one that still stands although the road touches it.
        /// </summary>
        public static bool ZonedWrong(bool stands, bool touches, bool warned) => stands && (touches || warned);

        /// <summary>How far the calculator moved a ramp's joint along the highway, from its "change" ("the ramp joins the highway 200 m further along"), or 0.</summary>
        public static float Shift(string change)
        {
            var m = change == null ? null : System.Text.RegularExpressions.Regex.Match(change, @"the highway (\d+) m (further along|earlier)");
            return m == null || !m.Success ? 0f : float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * (m.Groups[2].Value == "earlier" ? -1f : 1f);
        }

        /// <summary>
        /// A tool's answer in parts: its data, its words, and its picture when it has one. An answer with a picture has the picture first, and a hint
        /// from the guides can follow the data, so the data is the first part that is an object in JSON.
        /// </summary>
        public static (JObject data, string text, byte[] picture) Answer(JObject answer)
        {
            JObject data = null; string text = null, said = null; byte[] picture = null;
            foreach (var c in answer?["content"] as JArray ?? new JArray())
            {
                if (picture == null && (string)c["type"] == "image") try { picture = Convert.FromBase64String((string)c["data"] ?? ""); } catch (FormatException) { }
                string t = (string)c["text"];
                if (t == null) continue;
                text = text ?? t;
                if (data == null && t.TrimStart().StartsWith("{")) try { data = JObject.Parse(t); said = t; } catch (JsonException) { }
            }
            return (data, said ?? text, picture);
        }

        /// <summary>
        /// For the change of slope at the nodes: the most that one node may have, in percent points. A crest needs 30 m of length for each percent
        /// (the UK's value for 85 km/h one step below the desirable one), and a node stands for half the pieces at both its sides.
        /// </summary>
        public static double Crest(double before, double after) => Math.Max(1.0, (before + after) / 2.0 / 30.0) + 0.5;

        /// <summary>The targets of the design for a network that an agent builds. For information: missing one is not a failure.</summary>
        public static string Targets(double seconds, long tokens, int turns, int refused)
        {
            var bad = new List<string>();
            if (seconds >= 210) bad.Add(FormattableString.Invariant($"{seconds:0} s, target under 210"));
            if (tokens >= 10000) bad.Add(FormattableString.Invariant($"{tokens:N0} output tokens, target under 10,000"));
            if (turns > 10) bad.Add(FormattableString.Invariant($"{turns} turns, target 7 to 10"));
            if (refused > 2) bad.Add(FormattableString.Invariant($"{refused} refused calls, target 2 or fewer"));
            return bad.Count == 0 ? "every target is met" : "not met yet: " + string.Join("; ", bad);
        }

        /// <summary>steepest_ramp_percent of a place_interchange answer, or null.</summary>
        public static double? Steepest(JObject answer)
        {
            try
            {
                var text = (string)answer?["content"]?[0]?["text"];
                var o = text == null ? null : JObject.Parse(text);
                if (o == null || (bool?)o["dry_run"] == true) return null; // a preview may show another type than the one built
                var t = o["steepest_ramp_percent"];
                return t != null && (t.Type == JTokenType.Float || t.Type == JTokenType.Integer) ? (double)t : (double?)null;
            }
            catch (Newtonsoft.Json.JsonException) { return null; }
        }

        /// <summary>The ids in an answer's "created" list.</summary>
        public static IEnumerable<string> Made(JObject answer)
        {
            var found = new List<string>();
            foreach (var c in answer["content"] as JArray ?? new JArray())
            {
                try { if (JObject.Parse((string)c["text"] ?? "")["created"] is JArray ids) found.AddRange(ids.Select(x => (string)x)); }
                catch (Newtonsoft.Json.JsonException) { }
            }
            return found;
        }

        public const string Pass = "pass", Fail = "fail", NotRun = "not run";
        /// <summary>Goes up when the tasks change so much that older runs cannot be compared.</summary>
        public const int Version = 1;

        public int version = Version;
        /// <summary>tools: without AI. solver: many interchanges. agent: a real agent with a fixed prompt. Only runs of the same kind are compared.</summary>
        public string kind = "tools";
        public string at;
        /// <summary>False when it was stopped or broke off: it is then not used for the comparison with the next run.</summary>
        public bool finished;
        public string problem;
        /// <summary>What can make two runs differ: the build, the map, other mods.</summary>
        public Dictionary<string, string> setup = new Dictionary<string, string>();
        public List<BenchCheck> checks = new List<BenchCheck>();
        public List<BenchPart> parts = new List<BenchPart>();
        /// <summary>What only the player can judge.</summary>
        public List<string> look = new List<string>();

        public BenchCheck Add(string id, string name, bool ok, string detail, double? value = null, string unit = null) => Put(id, name, ok ? Pass : Fail, detail, value, unit);
        public BenchCheck Skip(string id, string name, string why) => Put(id, name, NotRun, why, null, null);

        private BenchCheck Put(string id, string name, string status, string detail, double? value, string unit)
        {
            if (value != null && (double.IsNaN(value.Value) || double.IsInfinity(value.Value))) value = null;
            var c = new BenchCheck { id = id, name = name, status = status, detail = detail, value = value, unit = unit };
            checks.RemoveAll(x => x.id == id);
            checks.Add(c);
            return c;
        }

        public int Count(string status) => checks.Count(c => c.status == status);

        public string Json() => JsonConvert.SerializeObject(this, Formatting.Indented);

        /// <summary>An earlier report, or null when the file is not one that can be compared.</summary>
        public static BenchReport Read(string json)
        {
            try
            {
                var r = JsonConvert.DeserializeObject<BenchReport>(json, new JsonSerializerSettings { MaxDepth = 32 });
                if (r == null || !r.finished || r.version != Version || r.checks == null || r.setup == null || r.parts == null) return null;
                r.checks.RemoveAll(c => c?.id == null);
                r.parts.RemoveAll(p => p?.name == null);
                return r;
            }
            catch (JsonException) { return null; }
        }

        private static string N(double d) => d.ToString(Math.Abs(d) >= 100 || d == Math.Floor(d) ? "N0" : "0.##", CultureInfo.InvariantCulture);
        private static string Seconds(long ms) => (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s";

        /// <summary>What is different from the run before, the worst first. Empty when nothing is.</summary>
        public List<string> Changes(BenchReport old)
        {
            var bad = new List<string>(); var good = new List<string>(); var other = new List<string>();
            foreach (var key in setup.Keys.Union(old.setup.Keys))
            {
                setup.TryGetValue(key, out string now); old.setup.TryGetValue(key, out string was);
                if (now != was) other.Add(FormattableString.Invariant($"{key}: was {was ?? "not recorded"}, now {now ?? "not recorded"}"));
            }
            foreach (var c in checks)
            {
                var o = old.checks.FirstOrDefault(x => x.id == c.id);
                if (o == null) { other.Add(FormattableString.Invariant($"New check: {c.name} ({c.status})")); continue; }
                if (c.status != o.status) (c.status == Pass ? good : bad).Add(FormattableString.Invariant($"{(c.status == Pass ? "Better" : c.status == Fail ? "WORSE" : "Not run now")}: {c.name} (was {o.status}, now {c.status})"));
                if (c.value != null && o.value != null && c.unit == o.unit && Math.Abs(c.value.Value - o.value.Value) > Math.Max(0.05, Math.Abs(o.value.Value) * 0.01))
                    other.Add(FormattableString.Invariant($"{c.name}: was {N(o.value.Value)} {c.unit}, now {N(c.value.Value)} {c.unit}").Replace(" ,", ","));
            }
            foreach (var o in old.checks) if (checks.All(c => c.id != o.id)) bad.Add(FormattableString.Invariant($"Missing now: {o.name} (was {o.status})"));
            foreach (var p in parts)
            {
                var o = old.parts.FirstOrDefault(x => x.name == p.name);
                if (o == null) continue;
                // Small differences are only the computer being busy.
                if (Math.Abs(p.ms - o.ms) > 2000 && (p.ms > o.ms * 1.5 || o.ms > p.ms * 1.5)) other.Add(FormattableString.Invariant($"Time for {p.name}: was {Seconds(o.ms)}, now {Seconds(p.ms)}"));
                if (p.refusals != o.refusals) other.Add(FormattableString.Invariant($"Refused calls in {p.name}: were {o.refusals}, now {p.refusals}"));
            }
            return bad.Concat(good).Concat(other).ToList();
        }

        /// <summary>What came of the things that were tried, when the number of checks does not say it: the interchanges of the batch.</summary>
        public string summary;

        /// <summary>One line for the chat.</summary>
        public string Line()
        {
            string s = (string.IsNullOrEmpty(summary) ? "" : summary + ". Checks: ") + FormattableString.Invariant($"{Count(Pass)} passed, {Count(Fail)} failed");
            if (Count(NotRun) > 0) s += FormattableString.Invariant($", {Count(NotRun)} not run");
            return s + (finished ? "" : ". It did not finish: " + (problem ?? "unknown reason").TrimEnd('.'));
        }

        private static void Block(StringBuilder b, string title, IEnumerable<string> lines)
        {
            var all = lines.ToList();
            if (all.Count == 0) return;
            b.Append('\n').Append(title).Append('\n');
            foreach (var l in all) b.Append("  ").Append(l).Append('\n');
        }

        private static string One(BenchCheck c) => c.name + (string.IsNullOrEmpty(c.detail) ? "" : ": " + c.detail);

        public string Text(BenchReport old)
        {
            var b = new StringBuilder();
            b.Append(kind == "agent" ? "Standard test with an agent, " : kind == "solver" ? "Interchange batch without AI, " : "Standard test without AI, ").Append(at).Append('\n').Append(Line()).Append(".\n");
            Block(b, "FAILED", checks.Where(c => c.status == Fail).Select(One));
            Block(b, "NOT RUN", checks.Where(c => c.status == NotRun).Select(One));
            if (old == null) Block(b, "SINCE THE LAST RUN", new[] { "There is no finished run to compare with." });
            else
            {
                var changes = Changes(old);
                Block(b, "SINCE THE LAST RUN (" + old.at + ")", changes.Count > 0 ? changes : new List<string> { "Nothing changed." });
            }
            Block(b, "LOOK AT THIS YOURSELF", look);
            Block(b, "PASSED", checks.Where(c => c.status == Pass).Select(One));
            Block(b, "SETUP", setup.Select(s => s.Key + ": " + s.Value));
            Block(b, "TIME AND PLACES", parts.Select(p => FormattableString.Invariant($"{p.name}: {Seconds(p.ms)}, {p.calls} calls, {p.refusals} refused") + (p.place == null ? "" : ", at " + p.place)));
            return b.ToString();
        }
    }
}
