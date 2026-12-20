using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// Writes every chat to a file while it happens, so that it survives a crash. One line per message or piece of a reply, on a background thread.
    /// Stays on this computer. Digits and session tokens never pass through here.
    /// </summary>
    public static class ChatLog
    {
        private const int kKeep = 50, kRead = 2 * 1024 * 1024;
        private const long kMaxFile = 20L * 1024 * 1024;
        private static readonly Regex s_Name = new Regex(@"^\d{8}-\d{6}-[0-9a-f]{4}\.jsonl$");
        private static readonly UTF8Encoding s_Utf8 = new UTF8Encoding(false);
        private static readonly object s_Lock = new object();
        private static readonly Queue<KeyValuePair<string, string>> s_Lines = new Queue<KeyValuePair<string, string>>();
        private static bool s_Writing;
        /// <summary>Folder of the logs. Null: nothing is written.</summary>
        public static string Dir;

        public sealed class Old { public string id, label; }

        public static string NewId() => DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
        private static string File(string id) => Path.Combine(Dir, id + ".jsonl");

        /// <summary>Returns at once.</summary>
        public static void Write(string id, JObject line)
        {
            if (Dir == null) return;
            line["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            lock (s_Lock)
            {
                s_Lines.Enqueue(new KeyValuePair<string, string>(id, line.ToString(Formatting.None) + "\n"));
                if (s_Writing) return;
                s_Writing = true;
            }
            ThreadPool.UnsafeQueueUserWorkItem(_ => Drain(), null);
        }

        private static void Drain()
        {
            while (true)
            {
                List<KeyValuePair<string, string>> some;
                lock (s_Lock)
                {
                    if (s_Lines.Count == 0) { s_Writing = false; Monitor.PulseAll(s_Lock); return; }
                    some = s_Lines.ToList();
                    s_Lines.Clear();
                }
                foreach (var g in some.GroupBy(l => l.Key))
                    try
                    {
                        Directory.CreateDirectory(Dir);
                        using (var f = new FileStream(File(g.Key), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
                        {
                            if (f.Length > kMaxFile) continue;
                            var b = s_Utf8.GetBytes(string.Concat(g.Select(l => l.Value)));
                            if (f.Length > 0)
                            {
                                f.Seek(-1, SeekOrigin.End);
                                if (f.ReadByte() != '\n') f.WriteByte((byte)'\n'); // a crash cut the last line off: do not lose the next one too
                            }
                            f.Write(b, 0, b.Length);
                        }
                    }
                    catch (Exception e) { Mod.log.Warn("chat log: " + e.Message); }
            }
        }

        /// <summary>Waits until all is written, at most for this time.</summary>
        public static void Flush(int ms)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            lock (s_Lock) while (s_Writing && DateTime.UtcNow < until) Monitor.Wait(s_Lock, 50);
        }

        /// <summary>The chat that was used last, or null. Deletes the oldest logs when there are too many; nothing with another name is touched.</summary>
        public static Old Last()
        {
            if (Dir == null || !Directory.Exists(Dir)) return null;
            var all = new DirectoryInfo(Dir).GetFiles("*.jsonl").Where(f => s_Name.IsMatch(f.Name) && (f.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            foreach (var f in all.Skip(kKeep))
                try { f.Delete(); } catch (Exception e) { Mod.log.Warn("chat log: " + e.Message); }
            return all.Count == 0 ? null : new Old { id = Path.GetFileNameWithoutExtension(all[0].Name), label = all[0].LastWriteTime.ToString("d MMM HH:mm", System.Globalization.CultureInfo.InvariantCulture) };
        }

        /// <summary>Role and text of each message; of a very large log only the last part. A line that a crash cut off is skipped.</summary>
        public static List<KeyValuePair<string, string>> Read(string id)
        {
            string text;
            using (var f = new FileStream(File(id), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                bool part = f.Length > kRead;
                if (part) f.Seek(-kRead, SeekOrigin.End);
                using (var r = new StreamReader(f, s_Utf8))
                {
                    if (part) r.ReadLine();
                    text = r.ReadToEnd();
                }
            }
            var roles = new List<string>();
            var texts = new List<StringBuilder>();
            foreach (string line in text.Split('\n'))
            {
                JObject o;
                try { if (line.Length == 0) continue; o = JObject.Parse(line); } catch (JsonException) { continue; }
                string add = Json.Str(o["add"]), role = Json.Str(o["role"]);
                if (add != null && roles.Count > 0) texts[texts.Count - 1].Append(add);
                else if (add != null || role == "user" || role == "agent" || role == "error" || role == "fee" || role == "tool")
                {
                    roles.Add(role ?? "agent");
                    texts.Add(new StringBuilder(add ?? Json.Str(o["text"]) ?? ""));
                }
            }
            return roles.Select((r, i) => new KeyValuePair<string, string>(r, texts[i].ToString())).ToList();
        }
    }
}
