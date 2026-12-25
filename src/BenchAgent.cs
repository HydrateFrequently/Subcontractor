using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.City;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// The standard test with a real agent: one fixed prompt, model, effort and no helpers, in the same test city. It uses the player's Claude plan,
    /// so it has its own button that says so, and it stops by itself after kCalls tool calls or kMinutes.
    /// </summary>
    internal sealed partial class BenchTasks
    {
        private const string kModel = "sonnet", kEffort = "medium";
        private const int kCalls = 60, kMinutes = 15;

        public async Task Agent()
        {
            await Part("Agent", new float2(1200f, 900f), AgentTask);
            await Part("Agent network", default, AgentNetworkTask, null, () => Spot(s_AgentSketch));
        }

        private async Task AgentTask(float2 c)
        {
            var main = await Call("build_highway", new JObject { ["prefab"] = kHighway, ["points"] = Points(c, -1150, 400, 1150, 400) });
            if (!main.Ok) { m_Report.Skip("agent.done", "The agent finishes by itself", "the highway for the task was not built: " + main.Told); return; }
            await Settle();
            var south = c + new float2(0f, -700f);
            string prompt = FormattableString.Invariant($"A highway runs from west to east through {c.x:0},{c.y + 400f:0} (x,z). Build a new highway of the same type from {south.x:0},{south.y:0} north to it, and join the two with an interchange, so that traffic can go from each of them to the other in every direction. Leave the south end of the new highway open. Build nothing else.");
            // The interchange's own roads, from the answers of the tools that place one: they are measured as ramps, not as the agent's highway.
            var stamped = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
            double? ownSteep = null; // the steepest ramp of the last interchange type placed, by its own design
            var box = Around(c, 1190f, 880f);
            var there = await Main(() => new HashSet<Entity>(Now(box, kHighway).Select(x => x.e)));
            var ran = await RunAgent("agent", "The agent", prompt, (tool, args, answer) =>
            {
                if (tool == "place_interchange") { foreach (var id in BenchReport.Made(answer)) stamped[id] = true; var own = BenchReport.Steepest(answer); if (own != null) ownSteep = own; }
            });

            var all = await Roads(box, null);
            var highway = await Main(() => all.Where(x => !stamped.ContainsKey(x.id) && !there.Contains(x.e) && City.EM.Exists(x.e) && Highway(x.e)).ToList()); // the game is read on its own thread only
            await Shape("agent", "The agent's highway", highway);
            if (stamped.Count > 0) await Shape("agent.ramps", "The interchange's roads", all.Where(x => stamped.ContainsKey(x.id)).ToList(), kRampRadius, kRampSlope, (float?)ownSteep);
            var (near, reaches, back) = await Main(() => Joined(box, south, c.y + 400f));
            m_Report.Add("agent.south", "The new highway starts where it was asked to", near <= 60f, near < float.MaxValue ? FormattableString.Invariant($"{near:0} m from there") : "there is no road there");
            m_Report.Add("agent.ways", "Traffic can go from the new highway both ways, and from both ways to it", reaches == 2 && back == 2, FormattableString.Invariant($"from the south to {reaches} of 2 ends, from {back} of 2 ends to the south (by the direction of the roads; no cars were driven)"));
            await Picture("agent-interchange", c + new float2(0f, 400f), 700f, "The agent's interchange: does it look right?");
            await Picture("agent-all", c, 1400f, "The agent's whole work: is it what you would have built?");
            m_Report.look.Add("What the agent said at the end: " + ran.reply);
        }

        private sealed class Ran { public int calls, refused; public string reply; public double seconds; }

        /// <summary>
        /// One prompt to the player's own agent with the fixed model and effort, with a limit of calls and minutes. Adds its time, calls and cost to the report
        /// under this id. seen: every tool call that was not refused, on another thread.
        /// </summary>
        private async Task<Ran> RunAgent(string id, string who, string prompt, Action<string, JObject, JObject> seen, Action<string> refusedCall = null)
        {
            m_Report.setup["Agent and helpers"] = FormattableString.Invariant($"{kModel}, effort {kEffort}, no helpers");
            string rules = Rules.Text();
            m_Report.setup["Own instructions"] = rules.Length == 0 ? "none" : rules.Length + " characters";

            var config = Mod.config;
            var mine = (config.appModel, config.appEffort, config.helpersOff, config.agent);
            var ended = new TaskCompletionSource<(string how, string reply)>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0, refused = 0;
            Action<string, JObject, JObject, long, string> count = (tool, args, answer, ms, job) =>
            {
                Interlocked.Increment(ref calls);
                if (answer["isError"] != null) { Interlocked.Increment(ref refused); refusedCall?.Invoke(tool); return; }
                seen(tool, args, answer);
            };
            for (int i = 0; i < 60 && (Chat.Busy || Chat.Queued); i++) await Task.Delay(500, m_Stop); // the part before may have been stopped just now
            Action<string, string> end = (how, reply) => ended.TrySetResult((how, reply));
            int before = await Money();
            var watch = Stopwatch.StartNew();
            string limit = null;
            var stopAt = TimeSpan.Zero;
            (string how, string reply) said = ("it did not end", "");
            try
            {
                await Main<object>(() =>
                {
                    if (Chat.Busy || Chat.Queued) throw new ToolError("the chat is in use");
                    // On disk the player's own choices stay, whatever saves config.json meanwhile: a crash in the test leaves them there.
                    ConfigFile.Kept = new JObject { ["appModel"] = mine.appModel, ["appEffort"] = mine.appEffort, ["helpersOff"] = mine.helpersOff, ["agent"] = mine.agent };
                    config.appModel = kModel; config.appEffort = kEffort; config.helpersOff = true; config.agent = "";
                    Mcp.Called += count; Chat.Ended += end;
                    Mcp.Reserved = null; // the agent has to build; the player's own prompts wait (ChatUISystem)
                    Chat.Clear();
                    Chat.Send(prompt, true); // no office in the test city
                    return null;
                });
                while (!ended.Task.IsCompleted)
                {
                    await Task.WhenAny(ended.Task, Task.Delay(500));
                    Bench.Status(FormattableString.Invariant($"{who}: {Volatile.Read(ref calls)} tool calls, {watch.Elapsed.TotalMinutes:0.0} minutes"));
                    if (limit == null) limit = m_Stop.IsCancellationRequested ? "stopped" : Volatile.Read(ref calls) >= kCalls ? FormattableString.Invariant($"stopped after {kCalls} tool calls") : watch.Elapsed.TotalMinutes >= kMinutes ? FormattableString.Invariant($"stopped after {kMinutes} minutes") : null;
                    else if (watch.Elapsed.TotalMinutes >= kMinutes + 2) break;
                    // From the limit on, the agent changes nothing more, also when Stop does not reach the app at once.
                    if (limit != null) Mcp.Reserved = "The standard test's limit was reached, so nothing more may be built now. Nothing was done. End your reply.";
                    if (limit != null && watch.Elapsed >= stopAt) { Chat.Stop(); stopAt = watch.Elapsed + TimeSpan.FromSeconds(10); } // again if it goes on
                }
                if (ended.Task.IsCompleted) said = ended.Task.Result;
            }
            finally
            {
                watch.Stop();
                Mcp.Called -= count; Chat.Ended -= end;
                (config.appModel, config.appEffort, config.helpersOff, config.agent) = mine;
                ConfigFile.Kept = null;
                Mcp.Reserved = "The standard test is running, so nothing else may change the city now. Nothing was done.";
                Chat.Touch();
            }
            if (m_Stop.IsCancellationRequested) throw Work.Stopped;
            await Settle();

            var used = Usage.Prompt();
            var price = Models.All.First(m => m.line == kModel);
            // What was not read from the cache counts as written to it, which is what nearly all of it is.
            double usd = price.Cost(0, used.input - used.cached, used.cached, used.output);
            m_Part.calls = calls; m_Part.refusals = refused; // the agent's own calls, as under Tool calls: the road for the task is the test's
            m_Report.Add(id + ".done", who + " finishes by itself", limit == null && said.how == "done", limit ?? said.how);
            m_Report.Add(id + ".time", who + ": time it took", true, FormattableString.Invariant($"{watch.Elapsed.TotalMinutes:0.0} minutes"), watch.Elapsed.TotalSeconds, "seconds");
            m_Report.Add(id + ".calls", who + ": tool calls", true, FormattableString.Invariant($"{calls}, of which {refused} were refused"), calls, "calls");
            m_Report.Add(id + ".cost", who + ": cost", true, FormattableString.Invariant($"about ${usd:0.00} at list price: {used.input:N0} tokens in, {used.cached:N0} of them from the cache, {used.output:N0} out"), usd, "dollars");
            int paid = before - await Money();
            m_Report.Add(id + ".money", who + ": the city pays for what it builds", paid > 0, FormattableString.Invariant($"{paid:N0}"), paid, "money");
            // Turns and thinking come from the app, when it tells them. The words that the agent writes are nearly all of its time.
            var t = Usage.Turns();
            m_Report.Add(id + ".tokens", who + ": output tokens", true, FormattableString.Invariant($"{used.output:N0}") + (t.turns == null ? "; the app did not say in how many turns" : FormattableString.Invariant($" in {t.turns} turns, about {used.output / Math.Max(1, t.turns.Value):N0} a turn, the longest {t.longest:N0}")
                + (t.thinking == null ? "; how much of it is thinking was not told" : FormattableString.Invariant($"; {t.thinking:N0} of them thinking"))), used.output, "tokens");
            if (t.turns != null) m_Report.Add(id + ".turns", who + ": turns", true, FormattableString.Invariant($"{t.turns}"), t.turns, "turns");
            if (t.thinking != null) m_Report.Add(id + ".thinking", who + ": thinking tokens", true, FormattableString.Invariant($"{t.thinking:N0}"), t.thinking, "tokens");
            return new Ran { calls = calls, refused = refused, seconds = watch.Elapsed.TotalSeconds, reply = Fmt.Cut((said.reply ?? "").Replace("\r", "").Replace("\n", " "), 1500) };
        }

        private bool Highway(Entity e) => City.PrefabOf(e) == kHighway;

        /// <summary>
        /// How far the nearest highway end is from the place in the south, how many of the main highway's two far ends a car from there can reach,
        /// and from how many of them it can come. By the one-way roads that meet at nodes.
        /// </summary>
        private static (float near, int reaches, int back) Joined(Bounds2 box, float2 south, float z)
        {
            var on = new List<Ways.Link<Entity>>();
            var at = new Dictionary<Entity, float3>();
            using (var nets = City.Nets(box))
                foreach (var e in nets)
                {
                    if (!Courses.Alive(e) || !City.EM.HasComponent<Game.Net.Edge>(e) || City.EM.HasComponent<Game.Common.Owner>(e)) continue;
                    var kind = RoadKind.Of(City.EM.GetComponentData<Game.Prefabs.PrefabRef>(e).m_Prefab);
                    if (!kind.road) continue;
                    var d = City.EM.GetComponentData<Game.Net.Edge>(e);
                    at[d.m_Start] = City.EM.GetComponentData<Game.Net.Node>(d.m_Start).m_Position; at[d.m_End] = City.EM.GetComponentData<Game.Net.Node>(d.m_End).m_Position;
                    on.Add(new Ways.Link<Entity>(d.m_Start, d.m_End));
                    if (!kind.oneway) on.Add(new Ways.Link<Entity>(d.m_End, d.m_Start));
                }
            if (at.Count == 0) return (float.MaxValue, 0, 0);
            float near = at.Values.Min(p => math.distance(p.xz, south));
            var first = at.Where(p => math.distance(p.Value.xz, south) <= math.max(near, 60f) + 40f).Select(p => p.Key).ToList(); // both carriageways
            // The ends of the main highway: one node at each end takes traffic out, the other brings it in.
            float west = at.Values.Where(p => math.abs(p.z - z) < 60f).Select(p => p.x).DefaultIfEmpty(0f).Min(), east = at.Values.Where(p => math.abs(p.z - z) < 60f).Select(p => p.x).DefaultIfEmpty(0f).Max();
            int Ends(IEnumerable<Ways.Link<Entity>> ways)
            {
                var seen = Ways.From(ways, first);
                return new[] { west, east }.Count(x => seen.Any(n => !first.Contains(n) && math.abs(at[n].x - x) < 40f && math.abs(at[n].z - z) < 60f));
            }
            return (near, Ends(on), Ends(on.Select(l => new Ways.Link<Entity>(l.to, l.from))));
        }
    }
}
