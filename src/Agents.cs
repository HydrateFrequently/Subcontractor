using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// Which agent the chat reaches through the Subcontractor app: a new one, or a copy of an earlier Claude Code conversation that the player chose.
    /// The app reads the list only when the player opens it. No game types, so it can be tested outside the game.
    /// </summary>
    public static class Agents
    {
        private const int MaxList = 40, MaxTitle = 120;
        public sealed class Talk { public string id, title, folder; public long at; }
        private static readonly object s_Lock = new object();
        private static List<Talk> s_List = new List<Talk>();
        private static string s_Who = ""; // app: the Subcontractor app. session: an open Claude Code session that joined. codex: the same with Codex. Empty: nobody, or an older app
        private static string s_Join = ""; // what the player tells an open Claude Code session, so that it joins
        private static bool s_Loading;

        /// <summary>The chosen conversation, or "" for a new agent.</summary>
        public static string Chosen => Guid.TryParseExact(Mod.config.agent, "D", out _) ? Mod.config.agent : "";
        public static string JoinText { get { lock (s_Lock) return s_Join; } }

        /// <summary>The player opened the list.</summary>
        public static void Look()
        {
            lock (s_Lock) { if (s_Who != "app" || s_Loading) return; s_Loading = true; }
            Chat.AskAgents();
        }

        public static void Choose(string id)
        {
            lock (s_Lock)
            {
                var t = s_List.FirstOrDefault(x => x.id == id);
                if (t == null && id != "") return;
                Mod.config.agent = id;
                Mod.config.agentTitle = t?.title ?? "";
            }
            Mod.config.Save();
            Chat.Touch();
        }

        // ---- from the companion
        public static void Who(string who) { lock (s_Lock) s_Who = who == "app" || who == "session" || who == "codex" ? who : ""; }
        public static void Gone() { lock (s_Lock) { s_Who = ""; s_Loading = false; } }

        public static void Listed(JObject e)
        {
            var list = new List<Talk>();
            if (e["list"] is JArray a)
                foreach (var x in a.OfType<JObject>().Take(MaxList))
                    if (Guid.TryParseExact(Json.Str(x["id"]), "D", out _) && x["at"]?.Type == JTokenType.Integer && x["at"] is JValue v && v.Value is long at)
                        list.Add(new Talk { id = Json.Str(x["id"]), title = Line(Json.Str(x["title"])), folder = Line(Json.Str(x["folder"])), at = at });
            lock (s_Lock) { s_List = list; s_Loading = false; s_Join = Line(Json.Str(e["join"]), 600); }
        }

        private static string Line(string s, int max = MaxTitle)
        {
            s = new string((s ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            return s.Length > max ? s.Substring(0, max) + "..." : s;
        }

        public static object Snapshot()
        {
            lock (s_Lock) return new { who = Direct.On ? "" : s_Who, now = Chosen, name = Chosen == "" ? "" : Mod.config.agentTitle, list = s_List, loading = s_Loading, join = s_Join };
        }
    }
}
