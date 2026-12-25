using System;
using System.Linq;
using CityMcp; using Newtonsoft.Json.Linq;

// The standard test's report: counting, reading back, and what it says about the run before.
static class BenchTest
{
    static int bad;
    static void Ok(string what, bool good, object x = null) { Console.WriteLine((good ? "ok   " : "FAIL ") + what + " " + x); if (!good) bad++; }

    static BenchReport Run(bool roadOk, double price, long ms)
    {
        var r = new BenchReport { at = "2026-12-24 01:00", finished = true };
        r.setup["Build"] = "A"; r.setup["Anarchy"] = "off";
        r.Add("road", "The road is built", roadOk, "x");
        r.Add("price", "The price", price > 0, "y", price, "money");
        r.Skip("house", "A house", "no house found");
        r.parts.Add(new BenchPart { name = "Highway", ms = ms, calls = 3, refusals = 1, place = "0,0" });
        r.look.Add("The ramp: ramp.jpg");
        return r;
    }

    static int Main()
    {
        var a = Run(true, 1000, 5000);
        Ok("counts", a.Line() == "2 passed, 0 failed, 1 not run", a.Line());
        a.summary = "3 interchanges: 1 built"; Ok("what was tried comes before the checks", a.Line() == "3 interchanges: 1 built. Checks: 2 passed, 0 failed, 1 not run", a.Line()); a.summary = null;
        var back = BenchReport.Read(a.Json());
        Ok("reads its own file", back != null && back.checks.Count == 3 && back.setup["Anarchy"] == "off" && back.checks[1].value == 1000);
        Ok("the same run twice: no change", a.Changes(back).Count == 0, string.Join(" | ", a.Changes(back)));
        Ok("a first run says that there is nothing to compare with", a.Text(null).Contains("no finished run to compare"));

        var b = Run(false, 0, 9000); b.setup["Anarchy"] = "on"; b.parts[0].refusals = 4;
        var c = b.Changes(back);
        Ok("what broke comes first", c[0].StartsWith("WORSE: The road is built") && c[1].StartsWith("WORSE: The price"), c[0]);
        Ok("a price that fell to 0 is told", c.Any(x => x == "The price: was 1,000 money, now 0 money"));
        Ok("Anarchy switched on is told", c.Any(x => x == "Anarchy: was off, now on"));
        Ok("slower is told", c.Any(x => x.StartsWith("Time for Highway: was 5.0 s, now 9.0 s")));
        Ok("more refusals are told", c.Any(x => x.StartsWith("Refused calls in Highway: were 1, now 4")));
        Ok("and the way back is better", back.Changes(b)[0].StartsWith("Better:"));
        Ok("a small difference in time or price is not told", Run(true, 1005, 6000).Changes(back).Count == 0);

        var gone = Run(true, 1000, 5000); gone.checks.RemoveAt(0); gone.Add("new", "Something new", true, null);
        c = gone.Changes(back);
        Ok("a check that is missing is told, and a new one", c[0].StartsWith("Missing now: The road") && c.Any(x => x.StartsWith("New check: Something new")));

        var half = Run(true, 1000, 5000); half.finished = false; half.problem = "Stopped.";
        Ok("a stopped run says so", half.Line().EndsWith("It did not finish: Stopped"), half.Line());
        Ok("and is not compared with", BenchReport.Read(half.Json()) == null);
        Ok("a broken file is not compared with", BenchReport.Read("{\"finished\":tr") == null && BenchReport.Read("[]") == null && BenchReport.Read("") == null);
        var older = Run(true, 1, 1); older.version = 0; Ok("nor a run of other tasks", BenchReport.Read(older.Json()) == null);
        a.Add("road", "The road is built", false, "again"); Ok("a check counts once", a.checks.Count(x => x.id == "road") == 1);
        var nan = new BenchReport { finished = true }; nan.Add("n", "n", true, null, double.NaN); Ok("no number is no value", nan.checks[0].value == null);
        string t = b.Text(back);
        Ok("failures stand before the rest", t.IndexOf("FAILED") > 0 && t.IndexOf("FAILED") < t.IndexOf("SINCE THE LAST RUN") && t.IndexOf("SINCE THE LAST RUN") < t.IndexOf("SETUP"));
        Ok("what the player has to look at is in it", t.Contains("ramp.jpg"));
        // The backup save of the player's city: never a name that a save on disk has.
        var disk = new System.Collections.Generic.HashSet<string> { "Subcontractor backup 1", "Subcontractor backup 1 (2)" };
        Ok("a free name is kept", SaveName.Free("Subcontractor backup 2", disk.Contains) == "Subcontractor backup 2");
        Ok("a name that a save has gets another one", SaveName.Free("Subcontractor backup 1", disk.Contains) == "Subcontractor backup 1 (3)");
        bool stopped = false; try { SaveName.Free("x", n => true); } catch (ToolError) { stopped = true; }
        Ok("when every name is taken, nothing is saved: it stops", stopped);
        Console.WriteLine(bad == 0 ? "all ok" : bad + " bad");
        var placed = JObject.Parse("{\"content\":[{\"type\":\"text\",\"text\":\"{\\\"ok\\\":true,\\\"created\\\":[\\\"1:7\\\",\\\"2:7\\\"]}\"}]}");
        Ok("the interchange's own roads are read from its answer", string.Join(",", BenchReport.Made(placed)) == "1:7,2:7");
        Ok("  an answer without them, or not in JSON, gives none", !BenchReport.Made(JObject.Parse("{\"content\":[{\"type\":\"text\",\"text\":\"not built\"}]}")).Any() && !BenchReport.Made(new JObject()).Any());
        var was = System.Threading.Thread.CurrentThread.CurrentCulture;
        System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("sv-SE");
        Ok("numbers in the report have a point, whatever the language", FormattableString.Invariant($"{6.6:0.0}% {0.09:0.00} {139229:N0}") == "6.6% 0.09 139,229");
        System.Threading.Thread.CurrentThread.CurrentCulture = was;
        Ok("zoned: one the road touches must be gone, one under a raised road with room may stay", BenchReport.ZonedWrong(true, true, false) && BenchReport.ZonedWrong(true, false, true) && !BenchReport.ZonedWrong(true, false, false) && !BenchReport.ZonedWrong(false, true, true));
        Ok("the calculator's move of a joint is read: further along, earlier, none", BenchReport.Shift("the ramp joins the highway 200 m further along") == 200f && BenchReport.Shift("the ramp leaves the highway 40 m earlier") == -40f && BenchReport.Shift(null) == 0f && BenchReport.Shift("by way of 1,2") == 0f);
        Func<string, JObject> answer = txt => new JObject { ["content"] = new JArray { new JObject { ["type"] = "text", ["text"] = txt } } };
        Ok("an interchange's own steepest ramp is read from its answer, not from a preview", BenchReport.Steepest(answer("{\"ok\":true,\"steepest_ramp_percent\":10.2}")) == 10.2 && BenchReport.Steepest(answer("{\"ok\":true,\"dry_run\":true,\"steepest_ramp_percent\":7}")) == null && BenchReport.Steepest(answer("not json")) == null);
        var pic = BenchReport.Answer(JObject.Parse("{\"content\":[{\"type\":\"image\",\"data\":\"AQI=\"},{\"type\":\"text\",\"text\":\"The plan is drawn\"},{\"type\":\"text\",\"text\":\"{\\\"number\\\":7}\"},{\"type\":\"text\",\"text\":\"{\\\"number\\\":8}\"}]}"));
        Ok("an answer with a picture: picture, data and words", (int)pic.data["number"] == 7 && pic.picture.Length == 2 && pic.text == "{\"number\":7}");
        var err = BenchReport.Answer(answer("Nothing was built.")); Ok("  a refusal in words has no data", err.data == null && err.text == "Nothing was built." && err.picture == null && BenchReport.Answer(new JObject()).data == null);
        Ok("the network's targets", BenchReport.Targets(200, 9000, 9, 2) == "every target is met" && BenchReport.Targets(300, 12000, 11, 3).Contains("300 s") && BenchReport.Targets(300, 12000, 11, 3).Contains("12,000"), BenchReport.Targets(300, 12000, 11, 3));
        Ok("change of slope at a node: 80 m pieces may have about 3 points, short ones at least 1.5", Math.Abs(BenchReport.Crest(80, 80) - 3.17) < 0.01 && BenchReport.Crest(10, 10) == 1.5);
        return bad == 0 ? 0 : 1;
    }
}

namespace CityMcp { public sealed class ToolError : Exception { public ToolError(string m) : base(m) { } } }
