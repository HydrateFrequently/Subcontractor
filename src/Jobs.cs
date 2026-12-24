using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// Building work that takes longer than one call should: it goes on, and the agent asks for the result with wait_for_work.
    /// The player's Stop, Disconnect and the end of the prompt still end it. No game types, so it can be tested outside the game.
    /// </summary>
    public static class Jobs
    {
        private sealed class Job { public string tool; public Task<object> task; public CancellationToken owner; public object here; public Work.Teller tell; public Stopwatch age = Stopwatch.StartNew(); }
        private const int kMax = 50;
        private static readonly Dictionary<string, Job> s_Jobs = new Dictionary<string, Job>();
        private static int s_Next;
        /// <summary>How long one call waits, in ms. The tests shorten it.</summary>
        public static int Patience = 40000;
        /// <summary>The same for a tool marked blocking, such as a whole highway network: one call that takes a minute costs the agent less than four that ask again.
        /// Long for callers that are known to wait so long, Safe for others: a command in an open Claude Code session ends after two minutes.</summary>
        public static int Long = 240000, Safe = 100000;

        public static readonly Tool Wait = new Tool
        {
            name = "wait_for_work", writes = false,
            description = "Wait for building work that answered with pending. Give its work_id. Returns the normal result, or pending again: call it until every work_id is finished, because work still open when you end your answer is cancelled.",
            schema = JObject.Parse("{\"type\":\"object\",\"properties\":{\"work_id\":{\"type\":\"string\"}},\"required\":[\"work_id\"]}")
        };

        /// <summary>Keeps running work under a new id. Null when there is too much of it.</summary>
        public static object Keep(string tool, Task<object> task, CancellationToken owner, object here = null, Work.Teller tell = null)
        {
            string id;
            lock (s_Jobs)
            {
                foreach (var old in s_Jobs.Where(j => j.Value.task.IsCompleted && (j.Value.owner.IsCancellationRequested || j.Value.age.Elapsed.TotalMinutes > 30)).Select(j => j.Key).ToList()) s_Jobs.Remove(old);
                if (s_Jobs.Count >= kMax) return null;
                s_Jobs[id = "w" + ++s_Next] = new Job { tool = tool, task = task, owner = owner, here = here, tell = tell };
            }
            return Pending(id, tool, tell);
        }

        /// <summary>What happens to queued work: it is stopped when the agent's reply ends (Pairing.EndWork), so the agent waits for it first.</summary>
        internal const string Queued = "Queued: it is built as soon as the player is free, but only while your reply lasts. Call wait_for_work until it has a result before you end your reply: when your reply ends, work that is not done yet is stopped. Never report it as built before wait_for_work says so.";

        private static object Pending(string id, string tool, Work.Teller tell)
        {
            string why = Work.Waiting;
            return new { pending = true, work_id = id, tool, now = tell?.text, waiting_for = string.IsNullOrEmpty(why) ? null : "the player: " + why, next = "call wait_for_work", note = Queued };
        }

        /// <summary>The result of the work, its error, or pending once more.</summary>
        public static async Task<object> Result(string id, CancellationToken owner, Func<bool> gone, int longest = 0)
        {
            Job j;
            // Only the session that started it: its token is a new one after Stop, Disconnect or the end of a prompt. And of a split build, only the job that started it.
            lock (s_Jobs) if (id == null || !s_Jobs.TryGetValue(id, out j) || j.owner != owner || j.here != Work.Here) throw new ToolError("No open work has this id. Its result was already given, or it was stopped.");
            var t = Stopwatch.StartNew();
            var idle = Stopwatch.StartNew(); // how long the player has been in the way
            while (!j.task.IsCompleted)
            {
                if (string.IsNullOrEmpty(Work.Waiting)) idle.Restart();
                if ((j.tell == null ? t : idle).ElapsedMilliseconds >= Patience || t.ElapsedMilliseconds >= Math.Max(longest, Patience) || gone()) return Pending(id, j.tool, j.tell);
                await Task.WhenAny(j.task, Task.Delay(250));
            }
            lock (s_Jobs) s_Jobs.Remove(id);
            return await j.task;
        }
    }
}
