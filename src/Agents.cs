using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// Which agent the chat reaches through the Subcontractor app: a new one, a copy of an earlier conversation that the player chose,
    /// each from Claude Code or from OpenAI's Codex (experimental). The app says which of the two programs it found.
    /// The app reads the list only when the player opens it. No game types, so it can be tested outside the game.
    /// </summary>
    public static class Agents
    {
        private const int MaxList = 40, MaxTitle = 120;
        public sealed class Talk { public string id, title, folder, last; public long at; public bool codex; }
        private static readonly object s_Lock = new object();
        private static List<Talk> s_List = new List<Talk>();
        private static string s_Who = ""; // app: the Subcontractor app. session: an open Claude Code session that joined. codex: the same with Codex. Empty: nobody, or an older app
        private static string s_Join = ""; // what the player tells an open Claude Code session, so that it joins
        private static bool s_Loading;
        private static bool s_Claude, s_Codex; // what the app found on this computer
        private static string s_Note = ""; // what the player should know about Codex, for example that it is not signed in

        /// <summary>Codex answers: the player chose it, or there is nothing else.</summary>
        /// <summary>Who answers the chat: app, session (a joined Claude Code session), codex (a joined Codex session) or empty.</summary>
        public static string Kind { get { lock (s_Lock) return s_Who; } }
        public static bool Codex { get { lock (s_Lock) return s_Codex && (Mod.config.codex || !s_Claude); } }
        /// <summary>The chosen conversation, or "" for a new agent.</summary>
        public static string Chosen => Codex != Mod.config.codex ? "" : Guid.TryParseExact(Mod.config.agent, "D", out _) ? Mod.config.agent : "";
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
                bool codex = t?.codex ?? id == "codex";
                if (t == null) { if (id != "" && !codex) return; id = ""; }
                if (codex ? !s_Codex : !s_Claude) return;
                Mod.config.codex = codex;
                Mod.config.agent = id;
                Mod.config.agentTitle = t?.title ?? "";
            }
            Mod.config.Save();
            if (Codex) Chat.AskCodex();
            Chat.Touch();
        }

        // ---- from the companion
        public static void Who(string who, JToken can)
        {
            lock (s_Lock)
            {
                s_Who = who == "app" || who == "session" || who == "codex" ? who : "";
                s_Codex = s_Who == "app" && can is JArray a && a.Any(x => Json.Str(x) == "codex");
                s_Claude = !s_Codex || can.Any(x => Json.Str(x) == "claude"); // an older app says nothing and has only Claude Code
                s_Note = "";
            }
            if (Codex) Chat.AskCodex();
        }

        /// <summary>The app looked at Codex: its models, and what the player should know.</summary>
        public static void Looked(string note, JObject e) { lock (s_Lock) s_Note = Line(note, 400); Models.Codex(e["models"]); }
        public static void Gone() { lock (s_Lock) { s_Who = ""; s_Loading = s_Claude = s_Codex = false; s_Note = ""; } }

        public static void Listed(JObject e)
        {
            var list = new List<Talk>();
            if (e["list"] is JArray a)
                foreach (var x in a.OfType<JObject>().Take(MaxList))
                    if (Guid.TryParseExact(Json.Str(x["id"]), "D", out _) && x["at"]?.Type == JTokenType.Integer && x["at"] is JValue v && v.Value is long at)
                        list.Add(new Talk { id = Json.Str(x["id"]), title = Line(Json.Str(x["title"])), folder = Line(Json.Str(x["folder"])), last = Line(Json.Str(x["last"]) ?? ""), at = at, codex = Json.Str(x["by"]) == "codex" });
            lock (s_Lock) { s_List = list; s_Loading = false; s_Join = Line(Json.Str(e["join"]), 600); }
        }

        private static string Line(string s, int max = MaxTitle)
        {
            s = new string((s ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            return s.Length > max ? s.Substring(0, max) + "..." : s;
        }

        public static object Snapshot()
        {
            lock (s_Lock) return new { who = Direct.On ? "" : s_Who, now = Chosen, name = Chosen == "" ? "" : Mod.config.agentTitle, claude = s_Claude, hasCodex = s_Codex, codex = Codex, note = s_Note, list = s_List, loading = s_Loading, join = s_Join };
        }
    }
}
