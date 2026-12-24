using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CityMcp
{
    /// <summary>What one undo step did. done false: the change is still there, and why says the reason.</summary>
    public sealed class UndoResult
    {
        public bool done = true;
        public string why;
        public bool left;
        public int cost;
        /// <summary>The player changed it after the agent did, so it is not the agent's any more.</summary>
        public static UndoResult Theirs => new UndoResult { left = true, why = "it was changed again since" };
        public static UndoResult Gone => new UndoResult { why = "already gone" };
    }

    /// <summary>
    /// Remembers how to take back what the agent changed, one entry per tool call, newest last.
    /// Forgotten when another city is loaded. No game types, so it can be tested outside the game.
    /// </summary>
    public static class Undo
    {
        internal sealed class Step { public string what; public Func<Task<UndoResult>> run; }

        public sealed class Entry
        {
            internal string tool;
            /// <summary>The area of a split build that made it, such as "plan 3 area 2", or null.</summary>
            internal string tag;
            internal int city;
            internal bool listed;
            internal volatile bool open = true;
            internal readonly List<Step> steps = new List<Step>();
            internal readonly SortedDictionary<string, int> lost = new SortedDictionary<string, int>();
        }

        public sealed class Report { public List<string> undone, failed, left; public int cost; }

        private const int kMax = 100;
        private static readonly object s_Lock = new object();
        private static readonly List<Entry> s_All = new List<Entry>();
        private static readonly AsyncLocal<Entry> s_Current = new AsyncLocal<Entry>();
        private static int s_City, s_Open;
        private static volatile int s_Made;
        /// <summary>How many calls have changed the city so far.</summary>
        public static int Made => s_Made;
        private static bool s_Busy;
        private static readonly Dictionary<string, int> s_OpenTag = new Dictionary<string, int>();
        /// <summary>The tag of the split build's job that the running call belongs to: its undo_last takes back only that job's changes.</summary>
        private static string Mine => (Work.Here as Plans.Job)?.Tag;

        /// <summary>The entry of the tool call that runs now, or null. It follows awaits, but not into queued main-thread work.</summary>
        public static Entry Current => s_Current.Value;
        /// <summary>Set while an area of a split build is being built: its tool calls carry it, and entries of the running plan are kept past the limit.</summary>
        public static volatile string Tag;
        /// <summary>Tags kept past the limit (the running plan's).</summary>
        public static volatile string Keep;

        public static async Task<object> Track(string tool, Func<Task<object>> run)
        {
            Entry e;
            lock (s_Lock)
            {
                e = new Entry { tool = tool, city = s_City, tag = Mine ?? Tag };
                s_Open++;
                if (e.tag != null) { s_OpenTag.TryGetValue(e.tag, out int n); s_OpenTag[e.tag] = n + 1; }
            }
            s_Current.Value = e;
            try { return await run(); }
            finally
            {
                e.open = false;
                lock (s_Lock) { s_Open--; if (e.tag != null && s_OpenTag.TryGetValue(e.tag, out int n)) { if (n <= 1) s_OpenTag.Remove(e.tag); else s_OpenTag[e.tag] = n - 1; } }
            }
        }

        private static bool List(Entry e)
        {
            if (e == null || e.city != s_City) return false;
            if (e.listed) return true;
            e.listed = true;
            s_Made++;
            s_All.Add(e);
            if (s_All.Count > kMax)
            {
                string keep = Keep;
                // The oldest that is not the running plan's, and never the one that was just added. When all are the plan's, all stay: undoing an area needs them.
                int i = s_All.FindIndex(0, s_All.Count - 1, x => keep == null || x.tag == null || !x.tag.StartsWith(keep));
                if (i >= 0) s_All.RemoveAt(i);
            }
            return true;
        }

        /// <summary>Adds a step. Steps are taken back in the opposite order.</summary>
        public static void Add(Entry e, string what, Func<Task<UndoResult>> run) { lock (s_Lock) if (List(e)) e.steps.Add(new Step { what = what, run = run }); }

        /// <summary>Notes something that undo cannot bring back.</summary>
        public static void Lost(Entry e, string what, int count) { lock (s_Lock) if (count > 0 && List(e)) { e.lost.TryGetValue(what, out int n); e.lost[what] = n + count; } }

        /// <summary>True when this call has noted anything.</summary>
        public static bool Noted(Entry e) { lock (s_Lock) return e == null || e.listed; }

        public static void Clear() { lock (s_Lock) { s_City++; s_All.Clear(); } }

        /// <summary>Takes back one entry. Steps that fail stay in it, so that they can be tried again.</summary>
        /// <summary>How many steps an entry holds now: what is added after that can be taken back alone (Revert with from).</summary>
        public static int Mark(Entry e) { lock (s_Lock) return e?.steps.Count ?? 0; }

        /// <summary>from: only the steps from that number on, for one item of a list that shares its entry with the items before it.</summary>
        public static async Task<Report> Revert(Entry e, int from = 0)
        {
            var undone = new List<string>();
            var failed = new List<string>();
            var left = new List<string>();
            int cost = 0;
            s_Current.Value = null; // taking back is not a change of its own
            Step[] steps;
            lock (s_Lock) steps = e.steps.Skip(from).Reverse().ToArray();
            foreach (var s in steps)
            {
                UndoResult r;
                bool halt = false;
                try { Work.Check(); r = await s.run(); }
                catch (ToolError x) { r = new UndoResult { done = false, why = x.Message }; halt = x.halt; }
                cost += r.cost;
                if (r.done) { (r.left ? left : undone).Add(r.why == null ? s.what : s.what + " (" + r.why + ")"); lock (s_Lock) e.steps.Remove(s); }
                else failed.Add(s.what + ": " + r.why);
                if (halt) break;
            }
            // Not listed any more: a step that is added later, by the rest of the same call, lists it again.
            lock (s_Lock) if (e.steps.Count == 0) { s_All.Remove(e); e.listed = false; }
            return new Report { undone = undone, failed = failed, left = left, cost = cost };
        }

        private static string[] Gone(Entry e) => e.lost.Count == 0 ? null : e.lost.Select(x => x.Value + " " + x.Key).ToArray();

        /// <summary>Takes back the newest changes of the agent.</summary>
        public static async Task<object> Last(int count, bool forget)
        {
            string mine = Mine; // a job of a split build undoes only its own work, even when other helpers built in between
            lock (s_Lock) { if (s_Busy) throw new ToolError("Another undo is still running."); s_Busy = true; }
            try
            {
                var report = new List<object>();
                bool ok = true;
                for (int i = 0; i < count && ok; i++)
                {
                    Entry e;
                    lock (s_Lock)
                    {
                        // Also a change that is not in the list yet: otherwise an older one would be taken back instead.
                        bool open = mine == null ? s_Open > 0 : s_OpenTag.ContainsKey(mine);
                        if (open) { if (i == 0) throw new ToolError("A change is still running. Call wait_for_work first."); break; }
                        e = mine == null ? s_All.LastOrDefault() : s_All.LastOrDefault(x => x.tag == mine);
                        if (e == null) { if (i == 0) throw new ToolError("There is nothing to undo. Only changes made by the agent since the city was loaded can be undone."); break; }
                        if (forget) s_All.Remove(e);
                    }
                    if (forget) { report.Add(new { e.tool, forgotten = true }); continue; }
                    string[] gone;
                    lock (s_Lock) gone = Gone(e);
                    var r = await Revert(e);
                    ok = r.failed.Count == 0;
                    report.Add(new { e.tool, r.undone, failed = ok ? null : r.failed, left_as_is = r.left.Count == 0 ? null : r.left, r.cost, not_restored = gone });
                }
                int left;
                lock (s_Lock) left = mine == null ? s_All.Count : s_All.Count(x => x.tag == mine);
                return new { ok, changes = report, earlier_changes = left };
            }
            finally { lock (s_Lock) s_Busy = false; }
        }

        /// <summary>Takes back every change with this tag, newest first. Changes made after them stay.</summary>
        public static async Task<Report> Area(string tag)
        {
            lock (s_Lock) { if (s_Busy) throw new ToolError("Another undo is still running."); if (s_Open > 0) throw new ToolError("A change is still running."); s_Busy = true; }
            try
            {
                List<Entry> mine;
                lock (s_Lock) mine = s_All.Where(e => e.tag == tag).Reverse().ToList();
                var all = new Report { undone = new List<string>(), failed = new List<string>(), left = new List<string>() };
                if (mine.Count == 0) { all.failed.Add("nothing of it is left to undo"); return all; }
                foreach (var e in mine)
                {
                    var r = await Revert(e);
                    all.undone.AddRange(r.undone); all.failed.AddRange(r.failed); all.left.AddRange(r.left); all.cost += r.cost;
                    if (r.failed.Count > 0) break;
                }
                return all;
            }
            finally { lock (s_Lock) s_Busy = false; }
        }

        /// <summary>The changes that can be taken back, newest first.</summary>
        public static object Show()
        {
            string mine = Mine;
            lock (s_Lock) return s_All.AsEnumerable().Reverse().Where(e => mine == null || e.tag == mine).Take(20).Select(e => new { e.tool, can_undo = e.steps.Select(s => s.what).Take(20).ToArray(), cannot_restore = Gone(e), running = e.open ? true : (bool?)null }).ToArray();
        }
    }
}
