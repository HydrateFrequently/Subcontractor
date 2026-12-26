using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>Chat state shared by the in-game window and the companion script.</summary>
    public static class Chat
    {
        private const int MaxMessages = 500, MaxText = 20000, MaxAll = 200000, MaxPrompt = 4000, MaxStatus = 80, MaxOut = 20, MaxQueue = 5, MaxPast = 12000, MaxTool = 240;
        private sealed class Msg { public string role, text; }
        private static readonly object s_Lock = new object();
        private static readonly List<Msg> s_Messages = new List<Msg>();
        private static readonly Queue<JObject> s_Out = new Queue<JObject>();
        private static string s_Status = "";
        private static volatile string s_Doing; // where a long tool call is, see Doing
        private static bool s_Busy;
        private static bool s_PlanBusy; // a split build runs: its helpers work, so the chat waits as for a reply
        private static JObject s_Selection;
        private static string s_Label = "", s_Picking = "";
        private static bool s_Stay;
        private static string s_Backup = "";
        private static readonly Stopwatch s_Watch = Stopwatch.StartNew(); // not changed by the system clock
        private static double s_LastPoll = double.MinValue;
        private static CancellationToken s_Bridge; // session of the companion
        private static int s_Version = 1;
        private static int s_Sent; // prompts accepted: the window keeps its text until this goes up
        private static bool s_Trimmed; // older messages were removed
        private sealed class Waiting { public string id, text; }
        private static readonly List<Waiting> s_Queue = new List<Waiting>(); // prompts typed while the agent works
        private static readonly List<string> s_Marked = new List<string>(); // prompts with map points that are not finished: see Marks
        private static readonly HashSet<string> s_Cleared = new HashSet<string>(); // waiting prompts whose markers the player cleared
        private static int s_MadeBefore; // Undo.Made when the last prompt was sent
        private static bool s_Hold; // the queue waits for the player, after Stop or an error
        private static bool s_Ending; // the last prompt is being closed, so the next one must wait
        private static string s_Id = ChatLog.NewId(); // of this conversation, also the name of its log
        private static bool s_Logged; // it has a prompt, so it is written to the log
        private static ChatLog.Old s_Old; // the chat that the history button loads
        /// <summary>Name of the loaded city, for the log.</summary>
        public static volatile string CityName = "";
        private static long s_LastN; // newest numbered event of this companion

        /// <summary>For the job log: a prompt was sent, and it ended (how, reply).</summary>
        public static Action<JObject> Started;
        public static Action<string, string> Ended;
        /// <summary>A job of a split build ended: its id and how.</summary>
        public static Action<string, string> JobDone;
        /// <summary>What can be built now, see City.Catalog. Null when it is not known.</summary>
        public static Func<JObject> Catalog;

        private static string Reply() // all that the agent wrote since the last prompt
        {
            int i = s_Messages.FindLastIndex(m => m.role == "user");
            return string.Join("\n", s_Messages.GetRange(i + 1, s_Messages.Count - i - 1).FindAll(m => m.role == "agent").ConvertAll(m => m.text));
        }

        public static int Version => Volatile.Read(ref s_Version);
        public static bool Connected { get { lock (s_Lock) return s_Watch.Elapsed.TotalSeconds - s_LastPoll < 35; } }

        /// <summary>Asks the companion for the player's earlier conversations.</summary>
        public static void AskAgents() { lock (s_Lock) Push(new JObject { ["type"] = "agents" }); }
        public static void AskCodex() { lock (s_Lock) Push(new JObject { ["type"] = "codex" }); }

        /// <summary>The standard test's state for the settings page. Null unless diagnostics is on.</summary>
        public static Func<object> Bench;

        public static void Touch() => Changed();
        private static void Changed() { Interlocked.Increment(ref s_Version); }

        /// <summary>goOn: the same contract goes on, so no working office is needed for it.</summary>
        public static void Send(string text, bool goOn = false)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return;
            // Before anything is stored, logged or sent.
            if (Direct.HasKey(text)) { Note("That prompt holds an API key, so it was not sent. Click Connect to enter a key."); return; }
            if (text.Length > MaxPrompt) text = text.Substring(0, MaxPrompt);
            JObject sent, prefabs = null;
            if (!Busy) try { prefabs = Catalog?.Invoke(); } catch (Exception e) { Mod.log.Warn("prefab list: " + e.Message); } // the agent can still search
            string rules = Busy ? "" : Rules.Text(); // a prompt that has to wait comes here again
            bool plan = Plans.Open; // before the chat's lock: the plan's lock is never taken inside it
            lock (s_Lock)
            {
                if (Contract.Missing != null) { Add("error", Contract.Why); Changed(); return; } // it takes a new start of the game, so waiting would lose the prompt
                bool closed = !goOn && !Contract.Open; // it waits until the office works
                if (s_Busy || s_PlanBusy || s_Ending || closed)
                {
                    if (s_Queue.Count >= MaxQueue) return;
                    if (closed && s_Queue.Count == 0) Add("error", Contract.Why + " Your prompt waits until it works.");
                    s_Queue.Add(new Waiting { id = Guid.NewGuid().ToString("N"), text = text });
                    s_Sent++;
                    Changed();
                    return;
                }
                Pairing.ResumeWork();
                s_Sent++;
                if (!goOn) Interlocked.Increment(ref Contract.Signed);
                Usage.Start();
                Guides.NewPrompt();
                string past = Past();
                bool keep = plan || Asked(); // no fresh start now: the player answers the agent's questions, or a plan is open
                if (!s_Logged) { s_Logged = true; ChatLog.Write(s_Id, new JObject { ["city"] = CityName }); }
                Expire(plan); // the last prompt's points, if it is finished: before this one counts as running
                Add("user", text);
                if (!s_Cleared.Remove(text) && MapMarks.Any(text)) s_Marked.Add(text);
                s_MadeBefore = Undo.Made;
                s_Busy = true;
                s_Status = "Thinking";
                var o = new JObject { ["type"] = "prompt", ["text"] = text };
                if (s_Selection != null)
                {
                    var sel = (JObject)s_Selection.DeepClone();
                    // What is inside goes along once per area and chat: the agent keeps it. Stay inside on or off is not a new area.
                    var key = (JObject)s_Selection.DeepClone(); key.Remove("changes_outside_allowed");
                    string k = s_Id + key.ToString(Formatting.None);
                    if (k == s_ContentsFor) { if (Mod.Diagnostics) Mod.log.Info("Selection contents: not sent again, same area and chat"); }
                    else if (Contents == null) Mod.log.Warn("Selection contents: no way to read them");
                    else
                    {
                        try
                        {
                            var c = Contents();
                            if (c == null) Mod.log.Warn("Selection contents: nothing read (no city or no selection)");
                            else { var t = JToken.FromObject(c); sel["contents"] = t; s_ContentsFor = k; if (Mod.Diagnostics) Mod.log.Info($"Selection contents: sent, {t.ToString(Formatting.None).Length} characters"); }
                        }
                        catch (Exception e) { Mod.log.Warn("Selection contents: " + e); }
                    }
                    o["selection"] = sel;
                }
                sent = (JObject)o.DeepClone();
                // The companion uses the earlier text only when it does not have this conversation any more.
                o["chat"] = s_Id;
                if (past != "") o["past"] = past;
                if (keep) o["keep"] = true;
                if (prefabs != null) o["prefabs"] = prefabs;
                if (rules != "") o["rules"] = rules;
                if (Agents.Codex) o["by"] = "codex";
                if (Agents.Chosen != "") o["agent"] = Agents.Chosen; // this too
                if (Models.App != "") o["model"] = Models.App; // only the companion reads it
                if (Models.AppEffort != "") o["effort"] = Models.AppEffort; // this too
                o["cache"] = Direct.CacheMinutes;
                Push(o);
            }
            Started?.Invoke(sent);
        }

        /// <summary>
        /// One job of a split build (Plans): a fresh helper conversation with the Helpers model, or (planner) the planner's model mending something.
        /// Several run at once in the app; the job id goes with it, and the app adds it to the job's tool calls and events. Same contract, so no
        /// protesters and no office check; the token bar counts all jobs of the plan together.
        /// </summary>
        public static void SendJob(string job, string shown, string text, bool planner, int area)
        {
            lock (s_Lock)
            {
                if (!Connected) { Task.Run(() => Plans.JobEnded(job, "error: the app is not connected")); return; }
                if (!s_Logged) { s_Logged = true; ChatLog.Write(s_Id, new JObject { ["city"] = CityName }); }
                Add("cost", shown);
                var o = new JObject { ["type"] = "prompt", ["text"] = text, ["chat"] = s_Id, ["helper"] = !planner, ["area"] = area, ["job"] = job, ["cache"] = Direct.CacheMinutes };
                if (planner) { o["fresh"] = false; if (Models.App != "") o["model"] = Models.App; if (Models.AppEffort != "") o["effort"] = Models.AppEffort; }
                else { if (Models.Helper != "") o["model"] = Models.Helper; if (Models.HelperEffort != "") o["effort"] = Models.HelperEffort; }
                if (Agents.Chosen != "" && planner) o["agent"] = Agents.Chosen;
                string rules = Rules.Text();
                if (rules != "") o["rules"] = rules;
                Push(o);
            }
            Started?.Invoke(new JObject { ["type"] = "prompt", ["text"] = shown, ["helper"] = !planner, ["job"] = job });
        }

        /// <summary>Tells the app to end one job's conversation.</summary>
        public static void StopJob(string job) { if (job == null) return; lock (s_Lock) Push(new JObject { ["type"] = "stop", ["job"] = job }); }

        /// <summary>A split build runs (its helpers work) or not: the window shows Stop, and prompts wait.</summary>
        public static void PlanBusy(bool on) { lock (s_Lock) { if (s_PlanBusy == on) return; s_PlanBusy = on; if (on) s_Status = "Building the plan"; else if (!s_Busy) s_Status = ""; Changed(); } }

        /// <summary>The end of the conversation as plain text. Much shorter than what Claude Code keeps, which has every tool result.</summary>
        /// <summary>
        /// The chat's text for a fresh start: the last exchange (the player's last message and all the agent answered) word for word, however long,
        /// and before it as much as fits in MaxPast.
        /// </summary>
        internal static string Past()
        {
            int last = s_Messages.FindLastIndex(m => m.role == "user");
            string whole = "", all = "";
            for (int i = Math.Max(0, last); i < s_Messages.Count; i++)
                if (s_Messages[i].role == "user" || s_Messages[i].role == "agent") whole += Line(s_Messages[i]);
            for (int i = last - 1; i >= 0 && all.Length < MaxPast; i--)
                if (s_Messages[i].role == "user" || s_Messages[i].role == "agent") all = Line(s_Messages[i]) + all;
            if (all.Length > MaxPast) all = "..." + all.Substring(all.Length - MaxPast);
            return all + whole;
        }

        private static string Line(Msg m) => (m.role == "user" ? "Player: " : "Agent: ") + m.text.Trim() + "\n";

        /// <summary>The agent's last answer asks the player something: a line of it ends with a question mark.</summary>
        internal static bool Asked()
        {
            int last = s_Messages.FindLastIndex(m => m.role == "user");
            for (int i = last + 1; i < s_Messages.Count; i++)
                if (s_Messages[i].role == "agent" && s_Messages[i].text.Split('\n').Any(l => l.TrimEnd(' ', '\r', '*', '_', ')', '"').EndsWith("?"))) return true;
            return false;
        }

        /// <summary>The next waiting prompt when it can start, else null. Main thread; the caller passes it to Send.</summary>
        public static string NextQueued()
        {
            lock (s_Lock)
            {
                if (s_Queue.Count == 0 || s_Hold || s_Busy || s_PlanBusy || s_Ending || !Connected || !Contract.Open) return null;
                string text = s_Queue[0].text;
                s_Queue.RemoveAt(0);
                s_Sent--; // Send counts it again
                return text;
            }
        }

        /// <summary>
        /// The points to mark on the map. Those of a prompt stay until the agent has finished it, and with a plan until the plan is built or ended.
        /// When the agent only answered with a question ("Shall I build this?"), they stay for the player's answer.
        /// </summary>
        public static List<MapMarks.Mark> Marks()
        {
            bool plan = Plans.Open; // before the chat's lock
            lock (s_Lock)
            {
                Expire(plan);
                return MapMarks.All(s_Marked, s_Queue.FindAll(w => !s_Cleared.Contains(w.text)).ConvertAll(w => w.text));
            }
        }

        /// <summary>Drops the points of prompts that are finished. Under the chat's lock; also when a prompt is sent, because the next one can start before the window asks again.</summary>
        private static void Expire(bool plan)
        {
            if (s_Marked.Count > 0 && !(s_Busy || s_PlanBusy || s_Ending || plan || Undo.Made == s_MadeBefore && Asked())) s_Marked.Clear();
        }

        /// <summary>The player's Clear markers: the prompts themselves stay as they are, also the waiting ones.</summary>
        public static void ClearMarks() { MapMarks.Draft = ""; lock (s_Lock) { s_Marked.Clear(); foreach (var w in s_Queue) s_Cleared.Add(w.text); } }

        /// <summary>Another city: the points of old prompts are not in it.</summary>
        public static void Unmark() { lock (s_Lock) { s_Marked.Clear(); s_Cleared.Clear(); } }

        /// <summary>Puts a prompt back that could not start. The queue then waits for the player.</summary>
        public static void Requeue(string text) { lock (s_Lock) { s_Queue.Insert(0, new Waiting { id = Guid.NewGuid().ToString("N"), text = text }); s_Sent++; s_Hold = true; Changed(); } }

        public static void Unqueue(string id) { lock (s_Lock) { foreach (var w in s_Queue) if (w.id == id) s_Cleared.Remove(w.text); s_Queue.RemoveAll(w => w.id == id); if (s_Queue.Count == 0) s_Hold = false; Changed(); } }
        public static void Continue() { lock (s_Lock) { s_Hold = false; Changed(); } }

        /// <summary>Looks for the last chat on disk.</summary>
        public static void FindOld()
        {
            Task.Run(() =>
            {
                try { var old = ChatLog.Last(); lock (s_Lock) { if (old != null && (!s_Logged || old.id != s_Id)) s_Old = old; Changed(); } }
                catch (Exception e) { Mod.log.Warn("chat log: " + e.Message); }
            });
        }

        /// <summary>Shows the last chat again and goes on with it, also in the same log.</summary>
        public static void LoadOld()
        {
            ChatLog.Old old;
            lock (s_Lock) { old = s_Old; if (old == null || s_Logged || s_Busy || s_PlanBusy) return; }
            Task.Run(() =>
            {
                try
                {
                    ChatLog.Flush(2000);
                    var read = ChatLog.Read(old.id);
                    lock (s_Lock)
                    {
                        if (s_Logged || s_Busy || s_Old != old) return; // a new chat began meanwhile
                        s_Messages.Clear();
                        s_Trimmed = false;
                        foreach (var m in read) s_Messages.Add(new Msg { role = m.Key, text = Cut(m.Value, MaxText) });
                        Trim();
                        s_Id = old.id;
                        Guides.NewTalk();
                        s_Logged = true;
                        s_Old = null;
                        Changed();
                    }
                }
                catch (Exception e) { Mod.log.Warn("chat log: " + e.Message); lock (s_Lock) if (s_Old == old) s_Old = null; Note("The last chat could not be read."); }
            });
        }

        /// <summary>What is in the selection now (set in the game), or null.</summary>
        public static Func<object> Contents;
        private static string s_ContentsFor; // the chat and area whose contents went last

        public static void SetSelection(JObject s, string label, bool stay) { lock (s_Lock) { s_Selection = s; s_Label = label; s_Stay = stay; Changed(); } }
        /// <summary>The save that the Restore backup button loads, or "".</summary>
        public static void SetBackup(string name) { lock (s_Lock) { if (s_Backup == name) return; s_Backup = name; Changed(); } }
        public static string Backup { get { lock (s_Lock) return s_Backup; } }
        public static bool Busy { get { lock (s_Lock) return s_Busy || s_PlanBusy; } }
        public static void SetPicking(string mode) { lock (s_Lock) { s_Picking = mode; Changed(); } }

        /// <summary>Ends running tool calls here at once, then tells the companion to stop the agent.</summary>
        public static void Stop()
        {
            bool plan;
            lock (s_Lock) { if (!s_Busy && !s_PlanBusy) return; plan = s_PlanBusy; s_Hold = s_Queue.Count > 0; Push(new JObject { ["type"] = "stop" }); }
            Pairing.StopWork();
            if (plan) Plans.StopAll(); // one Stop ends every helper
        }

        /// <summary>A line from the mod itself.</summary>
        public static void Note(string text, string role = "error") { lock (s_Lock) { Add(role, text); Changed(); } }

        public static bool Queued { get { lock (s_Lock) return s_Queue.Count > 0; } }

        public static void Clear()
        {
            lock (s_Lock)
            {
                if (s_Busy || s_PlanBusy) return;
                s_Messages.Clear();
                s_Trimmed = false;
                s_Queue.Clear();
                s_Cleared.Clear();
                s_Hold = false;
                if (s_Logged) s_Old = new ChatLog.Old { id = s_Id, label = DateTime.Now.ToString("d MMM HH:mm", System.Globalization.CultureInfo.InvariantCulture) };
                s_Id = ChatLog.NewId();
                Guides.NewTalk();
                s_Logged = false;
                Push(new JObject { ["type"] = "reset" });
                Changed();
            }
        }

        /// <summary>Forgets the companion and any work it had.</summary>
        public static void Drop()
        {
            CancellationToken bridge;
            string reply = null;
            lock (s_Lock)
            {
                s_Out.Clear();
                s_LastPoll = double.MinValue;
                Agents.Gone();
                bridge = s_Bridge;
                s_Bridge = default;
                s_Polling = false;
                s_Hold = s_Queue.Count > 0;
                if (s_Busy) { reply = Reply(); Add("error", "Disconnected."); s_Busy = false; s_Status = ""; }
                Monitor.PulseAll(s_Lock);
                Changed();
            }
            Pairing.EndWork(bridge);
            if (reply != null) Ended?.Invoke("disconnected", reply);
            Plans.Ended("disconnected");
        }

        private static void Push(JObject o) { if (s_Out.Count >= MaxOut) s_Out.Dequeue(); s_Out.Enqueue(o); Monitor.PulseAll(s_Lock); Changed(); }

        private static void Add(string role, string text)
        {
            s_Messages.Add(new Msg { role = role, text = Cut(text, MaxText) });
            if (s_Logged) ChatLog.Write(s_Id, new JObject { ["role"] = role, ["text"] = text });
            Trim();
        }

        private static string Cut(string s, int max) => s.Length > max ? s.Substring(0, max) + "..." : s;

        private static void Trim()
        {
            int all = 0, i = s_Messages.Count;
            while (i > 0 && s_Messages.Count - i < MaxMessages && (all += s_Messages[i - 1].text.Length) <= MaxAll) i--;
            if (i > 0) { s_Messages.RemoveRange(0, i); s_Trimmed = true; }
        }

        private static bool s_Polling; // the companion's long poll is open now
        private static double s_PollEnd = double.MinValue;

        /// <summary>
        /// True when life is the session of the companion that runs the chat. A session becomes it with its first poll or event when there is none,
        /// or when the one before has gone: its session ended, it left its poll (the app closed), or it has not polled for 35 s, when the window counts it as disconnected. So another paired program cannot take the chat
        /// (its prompts, its events, a split build's jobs) while the app is connected, and the app gets it back at once when it connects again.
        /// </summary>
        private static bool Claim(CancellationToken life)
        {
            if (life == default || life.IsCancellationRequested) return false;
            if (s_Bridge == life) return true;
            bool free = s_Bridge == default || s_Bridge.IsCancellationRequested || !s_Polling && (s_PollEnd == double.MinValue || s_Watch.Elapsed.TotalSeconds - s_PollEnd > 35);
            if (!free) return false;
            s_Bridge = life;
            s_LastN = 0;
            s_Polling = false;
            s_PollEnd = s_Watch.Elapsed.TotalSeconds; // as if it had just polled
            return true;
        }

        /// <summary>For tool calls: from the companion that runs the chat.</summary>
        public static bool IsApp(CancellationToken life) { lock (s_Lock) return life != default && !life.IsCancellationRequested && s_Bridge == life; }

        /// <summary>Long poll used by the companion script. Null when its session ended.</summary>
        public static string Next(int waitMs, CancellationToken life, Func<bool> gone)
        {
            lock (s_Lock)
            {
                if (life.IsCancellationRequested) return null;
                // While another program runs the chat this one gets nothing: it waits, and takes over if that one goes.
                var until = s_Watch.Elapsed.TotalMilliseconds + Math.Min(waitMs, 5000);
                while (!Claim(life))
                {
                    double left = until - s_Watch.Elapsed.TotalMilliseconds;
                    if (left <= 0 || gone()) return life.IsCancellationRequested ? null : "{}";
                    Monitor.Wait(s_Lock, (int)Math.Min(left, 1000));
                    if (life.IsCancellationRequested) return null;
                }
                s_LastPoll = s_Watch.Elapsed.TotalSeconds;
                s_Polling = true;
                try
                {
                    // Looks every second whether the app is still there, so that a closed app frees the chat at once.
                    var end = s_Watch.Elapsed.TotalMilliseconds + waitMs;
                    while (s_Out.Count == 0 && s_Bridge == life && !life.IsCancellationRequested && !gone())
                    {
                        double left = end - s_Watch.Elapsed.TotalMilliseconds;
                        if (left <= 0) break;
                        Monitor.Wait(s_Lock, (int)Math.Min(left, 1000));
                    }
                    if (life.IsCancellationRequested || gone() || s_Bridge != life) return null; // leave the message for the next poll
                    s_LastPoll = s_Watch.Elapsed.TotalSeconds;
                    return s_Out.Count > 0 ? s_Out.Dequeue().ToString(Formatting.None) : "{}";
                }
                finally
                {
                    // An app never leaves its poll: a poll that was left means the app has gone, and the chat is free at once.
                    if (s_Bridge == life) { s_Polling = false; s_PollEnd = gone() ? double.MinValue : s_Watch.Elapsed.TotalSeconds; }
                }
            }
        }

        public static void Event(JObject e, CancellationToken life)
        {
            string text = Json.Str(e["text"]) ?? "";
            bool ended = false, jobRetry = false, jobLimit = false;
            string jobAction = null, jobEnd = null;
            string how = null, reply = null;
            lock (s_Lock)
            {
                if (life.IsCancellationRequested) return;
                if (!Claim(life)) return; // only the companion that runs the chat speaks for it
                // The companion sends a piece again when it got no answer. It may have arrived the first time.
                if (e["n"]?.Type == JTokenType.Integer)
                {
                    long n;
                    try { n = (long)e["n"]; } catch (OverflowException) { return; }
                    if (n <= s_LastN) return;
                    s_LastN = n;
                }
                bool busy = s_Busy;
                string job = Json.Str(e["job"]);
                if (job != null)
                {
                    // A job of a split build: it has its own line in the plan list, and its end goes to the plan, not to the chat's prompt.
                    switch (Json.Str(e["type"]))
                    {
                        case "tool": case "status": jobAction = text; break;
                        case "tokens": Usage.Tokens(e); break;
                        case "fee": Fee.Bill(e); break;
                        case "limits": Usage.Limits(e["windows"]); break;
                        case "jobend": jobEnd = Json.Str(e["how"]) ?? "error"; jobRetry = e["retry"]?.Type == JTokenType.Boolean && (bool)e["retry"]; jobLimit = e["limit"]?.Type == JTokenType.Boolean && (bool)e["limit"]; break;
                    }
                    Changed();
                }
                else switch (Json.Str(e["type"]))
                {
                    case "delta":
                        var last = s_Messages.Count > 0 ? s_Messages[s_Messages.Count - 1] : null;
                        if (last != null && last.role == "agent") { if (s_Logged && text != "") ChatLog.Write(s_Id, new JObject { ["add"] = text }); if (last.text.Length < MaxText) last.text = Cut(last.text + text, MaxText); Trim(); } else Add("agent", text);
                        s_Status = "";
                        break;
                    case "tool": if (s_Busy) Add("tool", Cut(text.Replace("\r", " ").Replace("\n", " "), MaxTool)); break; // one line per tool call
                    case "fee": Fee.Bill(e); break;
                    case "tokens": Usage.Tokens(e); break;
                    case "model": Models.Used(Json.Str(e["text"]), Json.Str(e["choice"]), Json.Str(e["by"]) == "codex"); break;
                    case "who": Agents.Who(text, e["can"]); break;
                    case "codex": Agents.Looked(text, e); break;
                    case "agents": Agents.Listed(e); break;
                    case "limits": Usage.Limits(e["windows"]); break;
                    case "status": s_Status = Cut(text, MaxStatus); break;
                    case "note": Add("cost", Cut(text, 400)); break; // a quiet line from the app, such as a fresh start of a long conversation
                    case "fresh": Guides.NewTalk(); break; // the app started a new conversation: what the old one had read is gone
                    case "error": if (s_Busy) Add("error", text); s_Busy = false; s_Status = ""; ended = true; break;
                    case "done": s_Busy = false; s_Status = ""; ended = true; break;
                }
                if (ended) s_Ending = true;
                if (ended && Json.Str(e["type"]) != "done") s_Hold = s_Queue.Count > 0;
                if (ended && busy) { how = Json.Str(e["type"]) == "done" ? "done" : "error: " + Cut(text, 500); reply = Reply(); }
                Changed();
            }
            string jid = Json.Str(e["job"]);
            if (jid != null)
            {
                if (jobAction != null) Plans.Action(jid, jobAction);
                if (Json.Str(e["type"]) == "tokens") Plans.Tokens(jid, e); // outside the chat's lock: the plan's lock is never taken inside it
                if (jobEnd != null) { JobDone?.Invoke(jid, jobEnd); Plans.JobEnded(jid, jobEnd, jobRetry, jobLimit); }
                return;
            }
            try
            {
                if (ended) Pairing.EndWork(life);
                if (how != null) Ended?.Invoke(how, reply);
                if (how != null) Plans.Ended(how);
                if (how != null) { var u = Usage.Prompt(); Plans.PlannerEnded(how, Models.App + " " + Models.AppEffort, u.input, u.cached, u.output); }
            }
            finally { if (ended) lock (s_Lock) s_Ending = false; }
        }

        /// <summary>Where a long call is (Work.Progress), shown in place of the tool's name; null when it has ended.</summary>
        public static void Doing(string text) { s_Doing = text == null ? null : text.Length > MaxStatus ? text.Substring(0, MaxStatus) : text; Touch(); }

        public static string Snapshot(bool connected) => Snapshot(connected, true);

        /// <summary>All messages but the last, as JSON, or null when they are as they were at sig (which it updates).</summary>
        public static string Earlier(ref long sig)
        {
            lock (s_Lock)
            {
                int n = Math.Max(0, s_Messages.Count - 1);
                long len = 0;
                for (int i = 0; i < n; i++) len += s_Messages[i].text?.Length ?? 0;
                // The earlier messages change only by being added, trimmed away or cleared: their count, ends and length show it.
                long now = ((long)n * 1000003L) ^ (len * 7919L) ^ (n > 0 ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s_Messages[0]) * 31L + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s_Messages[n - 1]) : 17L);
                if (now == sig) return null;
                sig = now;
                return JsonConvert.SerializeObject(s_Messages.GetRange(0, n));
            }
        }

        /// <summary>all false: messages holds only the last message, and from is its index. The window gets the earlier ones from Earlier,
        /// only when they change: while an answer comes in, only its last message grows, so a long chat is not sent again many times a second.</summary>
        public static string Snapshot(bool connected, bool all)
        {
            var plan = Plans.Snapshot(); // before the chat's lock: the plan's lock is taken first everywhere, and the plan calls the chat
            lock (s_Lock)
                return JsonConvert.SerializeObject(new { from = all ? 0 : Math.Max(0, s_Messages.Count - 1), connected, api = Direct.State, model = Models.Snapshot(), effort = Models.EffortSnapshot(), agent = Agents.Snapshot(), clients = Pairing.Active, pairing = Pairing.Open, digits = Pairing.Digits, busy = s_Busy || s_PlanBusy, status = s_Busy && s_Doing != null ? s_Doing : s_Status, waiting = Work.Waiting, selection = s_Label, stay = s_Stay, backup = s_Backup, sent = s_Sent, trimmed = s_Trimmed, queue = s_Queue, hold = s_Hold, office = Contract.Why, missing = Contract.Missing != null, usage = Usage.Snapshot(), signed = Volatile.Read(ref Contract.Signed), history = s_Old != null && !s_Logged && !s_Busy ? s_Old.label : "", picking = s_Picking, plan, helpers = Models.HelperSnapshot(), bench = Bench?.Invoke(), messages = all ? s_Messages : s_Messages.GetRange(Math.Max(0, s_Messages.Count - 1), Math.Min(1, s_Messages.Count)) });
        }
    }
}
