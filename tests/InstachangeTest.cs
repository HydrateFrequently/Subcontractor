using System; using System.Diagnostics; using System.IO; using System.Linq; using System.Reflection; using System.Threading; using System.Threading.Tasks; using CityMcp; using Newtonsoft.Json.Linq; using Api = CityMcp.Instachange;
// The link to the Instachange mod: found by its name while the game runs, its version, its answers, and what happens without it. InstachangeStandIn.cs stands in for the mod.
static class I { static int bad; static void Ok(string n, bool c, object x=null) { Console.WriteLine((c?"ok   ":"FAIL ")+n+(c?"":" "+x)); if(!c) bad++; }
 static JObject Q(string junction) => new JObject { ["junction"] = junction };
 static string No(Func<Task> f) { try { f().GetAwaiter().GetResult(); return null; } catch (ToolError e) { return e.Message; } }
 static void Again() => typeof(Api).GetField("s_Looked", BindingFlags.NonPublic|BindingFlags.Static).SetValue(null, default(DateTime));
 static Assembly Load(string which) => Assembly.LoadFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, which, "Instachange.dll"));
 static int Main(string[] arg) {
  if (arg.Length == 0) { // two mods of one name do not fit into one process
   var p = Process.Start(new ProcessStartInfo("mono", Assembly.GetExecutingAssembly().Location + " old") { UseShellExecute = false }); p.WaitForExit(); bad += p.ExitCode; }
  Ok("without the mod the player hears which one is missing", Api.Problem != null && Api.Problem.Contains("Add Instachange"), Api.Problem);
  Ok("and nothing can be asked", (No(() => Api.Solve(Q("x"), null, default(CancellationToken))) ?? "").Contains("needs the Instachange mod"));
  if (arg.Length > 0) { Load("old"); Again(); Ok("another version of the interface counts as missing", (Api.Problem ?? "").Contains("Update both mods"), Api.Problem); return bad; }
  var mod = Load("good"); Again(); Ok("a mod that is loaded later is found", Api.Problem == null, Api.Problem);
  Api.Plan seen = null; var r = Api.Solve(Q("highway_ends"), p => seen = p, default(CancellationToken)).GetAwaiter().GetResult(); var one = r.plans[0]; var road = one.roads[0];
  Ok("the question arrives as it was asked", JToken.DeepEquals(JObject.Parse((string)mod.GetType("Instachange.Api").GetField("Asked").GetValue(null)), Q("highway_ends")));
  Ok("the plans in their order", r.ok && string.Join(",", r.plans.Select(p => p.type)) == "Trumpet,Full Y");
  Ok("places are not rounded", road.curve[0].SequenceEqual(new[]{102.25,511.5,-340.125}) && one.nodes[1].at[2] == -260.0);
  Ok("joints, flags, lights and what goes", one.nodes[0].joins == "4711:3" && one.nodes[1].joins == null && road.flags.general == 4 && road.flags.right == 2147483648 && one.lights.Single() == 1 && one.remove.Single() == "4708:1" && road.name == "A+\t1/5" && one.Size == 605);
  Ok("the best so far is shown, and garbage on the way does no harm", seen != null && seen.type == "Trumpet");
  var w = Stopwatch.StartNew(); var stop = new CancellationTokenSource(100); r = Api.Solve(Q("wait"), null, stop.Token).GetAwaiter().GetResult(); Ok("stop ends the search, without an error", r.stopped && r.plans.Count == 0 && w.ElapsedMilliseconds < 2500 && r.Why.Single().Contains("time ran out"), w.ElapsedMilliseconds);
  Api.Grace = TimeSpan.FromSeconds(0.3);
  foreach (string x in new[]{"hangs","blocks","cancels"}) { w.Restart(); r = Api.Solve(Q(x), null, new CancellationTokenSource(100).Token).GetAwaiter().GetResult(); Ok("stop ends the call also when the mod "+x, r.stopped && r.plans.Count == 0 && w.ElapsedMilliseconds < 2500, w.ElapsedMilliseconds); }
  Api.Margin = TimeSpan.FromSeconds(0.2); var short_ = Q("hangs"); short_["seconds"] = 0.2; w.Restart(); Ok("a mod that never answers is a fault, not a wait without end", (No(() => Api.Solve(short_, null, default(CancellationToken))) ?? "").Contains("fault in one of the two mods") && w.ElapsedMilliseconds < 2500, w.ElapsedMilliseconds);
  short_["junction"] = "wait"; w.Restart(); r = Api.Solve(short_, null, default(CancellationToken)).GetAwaiter().GetResult(); Ok("at the limit it is told to stop, and its answer counts", r.stopped && w.ElapsedMilliseconds < 2500, w.ElapsedMilliseconds); Api.Margin = TimeSpan.FromSeconds(60);
  r = Api.Solve(Q("wrong"), null, default(CancellationToken)).GetAwaiter().GetResult(); Ok("all problems of a question", r.Why.SequenceEqual(new[]{"no such junction","no such highway"}));
  r = Api.Solve(Q("none"), null, default(CancellationToken)).GetAwaiter().GetResult(); Ok("why a type does not fit", r.Why.SequenceEqual(new[]{"Full Y: A- is 26 m too short"}));
  foreach (string x in new[]{"nowhere","garbage","breaks","no id","no node"}) Ok("an answer that cannot be right is refused: "+x, (No(() => Api.Solve(Q(x), null, default(CancellationToken))) ?? "").Contains("fault in one of the two mods"));
  var types = Api.Describe(null)["types"].ToObject<System.Collections.Generic.List<BenchCase.Type>>(); var all = BenchCase.All(types);
  Ok("the interchange batch makes its cases from the list of types", all.Count > 60 && all.All(c => c.junction != null) && all.Any(c => c.settings.ContainsKey("loop_radius") && c.settings["loop_radius"] == 40) && BenchCase.Hills(types).Count == types.Count, all.Count);
  var ends = all.First(c => c.junction == "highway_ends" && c.group == "Angles"); var over = all.First(c => c.junction == "highway_crosses" && c.group == "Angles");
  Ok("the angle is the one that Instachange counts, on both sides of the road", ends.Second(false) == 180 - ends.angle && ends.Second(true) == ends.angle && over.Second(false) == over.angle && over.Second(true) == 180 - over.angle);
  Console.WriteLine(bad == 0 ? "all ok" : bad + " bad"); return bad; } }
