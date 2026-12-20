using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Game.Simulation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// Off unless the player turns it on in config.json. Writes one folder per prompt: pictures before and after, and what was asked, done and answered.
    /// Stays on this computer. Pairing codes and session tokens never pass through here.
    /// </summary>
    public static class JobLog
    {
        private const long kMaxBytes = 500L * 1024 * 1024;
        private const int kMaxText = 8000, kMaxArgs = 4000, kMaxLines = 20 * 1024 * 1024;
        private sealed class Job { public string dir; public JObject area; public Task before; public long size; public bool full; }
        private static readonly object s_Lock = new object();
        private static volatile Job s_Job;

        private static string Root => Path.Combine(Config.Dir, "jobs");

        public static void Start()
        {
            Chat.Started = Begin;
            Chat.Ended = End;
            Mcp.Called = Call;
        }

        private static void Begin(JObject prompt)
        {
            try
            {
                string at = DateTime.Now.ToString("yyyyMMdd-HHmmss"), dir = Path.Combine(Root, at);
                for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(Root, at + "-" + i);
                Directory.CreateDirectory(dir);
                var job = new Job { dir = dir };
                s_Job = job;
                Line(job, new JObject { ["event"] = "prompt", ["text"] = prompt["text"], ["selection"] = prompt["selection"] });
                job.before = Away(async () =>
                {
                    Prune();
                    await Money(job, "money_before");
                    job.area = await Where(prompt["selection"] != null);
                    await Pictures(job, "before");
                });
            }
            catch (Exception e) { Mod.log.Warn("job log: " + e.Message); }
        }

        private static void Call(string tool, JObject args, JObject result, long ms)
        {
            var job = s_Job;
            if (job == null) return;
            string text = string.Join("\n", ((JArray)result["content"]).Select(c => Json.Str(c["text"]) ?? "[picture]"));
            Line(job, new JObject { ["event"] = "tool", ["tool"] = tool, ["args"] = Short(args), ["ms"] = ms, ["error"] = result["isError"] != null, ["result"] = Fmt.Cut(text, kMaxText) });
        }

        private static void End(string how, string reply)
        {
            var job = s_Job;
            if (job == null) return;
            s_Job = null;
            job.full = false; // the end is always written
            Line(job, new JObject { ["event"] = "end", ["how"] = how, ["reply"] = reply });
            Away(async () =>
            {
                try
                {
                    if (job.before != null) await job.before;
                    await Task.Delay(500); // let the last changes appear
                    await Money(job, "money_after");
                    await Pictures(job, "after");
                }
                finally { Prune(); } // also when the city was closed
            });
        }

        private static JToken Short(JObject args)
        {
            string s = args.ToString(Formatting.None);
            return s.Length <= kMaxArgs ? args.DeepClone() : (JToken)Fmt.Cut(s, kMaxArgs);
        }

        /// <summary>Runs on its own, not as part of the tool call or prompt that started it, so Stop does not end it.</summary>
        private static Task Away(Func<Task> f)
        {
            using (ExecutionContext.SuppressFlow())
                return Task.Run(async () => { try { await f(); } catch (Exception e) { Mod.log.Warn("job log: " + e.Message); } });
        }

        /// <summary>The selected area, or what the player looks at. The same place is used for both pictures.</summary>
        private static Task<JObject> Where(bool selected) => MainThreadSystem.City(() =>
        {
            var s = selected ? Selection.Current : null;
            if (s != null)
            {
                Shape.Bounds(s.points, out var lo, out var hi);
                var c = (lo + hi) * 0.5f;
                return new JObject { ["x"] = c.x, ["z"] = c.y, ["radius"] = Unity.Mathematics.math.cmax(hi - lo) * 0.6f, ["size"] = 1280 };
            }
            var cam = City.Sys<Game.Rendering.CameraUpdateSystem>().gamePlayController;
            return cam == null ? null : new JObject { ["x"] = cam.pivot.x, ["z"] = cam.pivot.z, ["radius"] = 600f, ["size"] = 1280 };
        });

        private static Task Money(Job job, string key) => MainThreadSystem.City<object>(() => { Line(job, new JObject { ["event"] = key, ["money"] = City.Sys<CitySystem>().moneyAmount }); return null; });

        private static async Task Pictures(Job job, string when)
        {
            async Task One(string what, Func<Task<object>> f)
            {
                try { File.WriteAllBytes(Path.Combine(job.dir, $"{DateTime.Now:HHmmss}-{when}-{what}.jpg"), ((ImageResult)await f()).jpeg); }
                catch (Exception e) { Line(job, new JObject { ["event"] = "no picture", ["what"] = when + " " + what, ["why"] = e.Message }); }
            }
            await One("view", () => Tools.Screenshot(new JObject { ["width"] = 1600 }));
            if (job.area != null) await One("map", () => MapImage.Draw(job.area));
        }

        private static void Line(Job job, JObject o)
        {
            o.AddFirst(new JProperty("time", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")));
            try
            {
                lock (s_Lock)
                {
                    if (job.full) return;
                    string text = o.ToString(Formatting.None) + "\n";
                    if ((job.size += text.Length) > kMaxLines && (string)o["event"] == "tool") { job.full = true; text = "{\"event\":\"log full, the other tool calls of this prompt are not written\"}\n"; }
                    File.AppendAllText(Path.Combine(job.dir, "job.jsonl"), text);
                }
            }
            catch (Exception e) { Quiet.Warn("job log: " + e.Message); }
        }

        /// <summary>Deletes the oldest folders of this log when they take too much space. Nothing with another name is touched.</summary>
        private static void Prune()
        {
            var all = new DirectoryInfo(Root).GetDirectories().Where(d => Regex.IsMatch(d.Name, @"^\d{8}-\d{6}(-\d+)?$") && (d.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderByDescending(d => d.Name, StringComparer.Ordinal).ToList();
            long sum = 0;
            for (int i = 0; i < all.Count; i++)
            {
                sum += all[i].GetFiles().Sum(f => f.Length);
                if (i > 0 && sum > kMaxBytes) all[i].Delete(true);
            }
        }
    }
}
