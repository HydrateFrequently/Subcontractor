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
        private sealed class Job { public string tool; public Task<object> task; public CancellationToken owner; public object here; public Stopwatch age = Stopwatch.StartNew(); }
        private const int kMax = 50;
        private static readonly Dictionary<string, Job> s_Jobs = new Dictionary<string, Job>();
        private static int s_Next;
        /// <summary>How long one call waits, in ms. The tests shorten it.</summary>
        public static int Patience = 40000;

        public static readonly Tool Wait = new Tool
        {
            name = "wait_for_work", writes = false,
            description = "Wait for building work that answered with pending. Give its work_id. Returns the normal result, or pending again: call it until every work_id is finished, because work still open when you end your answer is cancelled.",
            schema = JObject.Parse("{\"type\":\"object\",\"properties\":{\"work_id\":{\"type\":\"string\"}},\"required\":[\"work_id\"]}")
        };

        /// <summary>Keeps running work under a new id. Null when there is too much of it.</summary>
        public static object Keep(string tool, Task<object> task, CancellationToken owner, object here = null)
        {
            string id;
            lock (s_Jobs)
            {
                foreach (var old in s_Jobs.Where(j => j.Value.task.IsCompleted && (j.Value.owner.IsCancellationRequested || j.Value.age.Elapsed.TotalMinutes > 30)).Select(j => j.Key).ToList()) s_Jobs.Remove(old);
                if (s_Jobs.Count >= kMax) return null;
                s_Jobs[id = "w" + ++s_Next] = new Job { tool = tool, task = task, owner = owner, here = here };
            }
            return Pending(id, tool);
        }

        private static object Pending(string id, string tool)
        {
            string why = Work.Waiting;
            return new { pending = true, work_id = id, tool, waiting_for = string.IsNullOrEmpty(why) ? null : "the player: " + why, next = "call wait_for_work", note = "Queued: it will be built as soon as the player is free, also after your reply ends, unless the player presses Stop. Never report it as not built." };
        }

        /// <summary>The result of the work, its error, or pending once more.</summary>
        public static async Task<object> Result(string id, CancellationToken owner, Func<bool> gone)
        {
            Job j;
            // Only the session that started it: its token is a new one after Stop, Disconnect or the end of a prompt. And of a split build, only the job that started it.
            lock (s_Jobs) if (id == null || !s_Jobs.TryGetValue(id, out j) || j.owner != owner || j.here != Work.Here) throw new ToolError("No open work has this id. Its result was already given, or it was stopped.");
            var t = Stopwatch.StartNew();
            while (!j.task.IsCompleted)
            {
                if (t.ElapsedMilliseconds >= Patience || gone()) return Pending(id, j.tool);
                await Task.WhenAny(j.task, Task.Delay(250));
            }
            lock (s_Jobs) s_Jobs.Remove(id);
            return await j.task;
        }
    }
}
