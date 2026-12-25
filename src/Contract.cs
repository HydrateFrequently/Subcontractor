using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// A prompt is a contract, and only a working Subcontracting Office signs new ones. No game types, so it can be tested outside the game.
    /// Office sets the state on the main thread; it is read from any thread.
    /// </summary>
    public static class Contract
    {
        /// <summary>The player's decisions, kept in one place so that they are easy to change.</summary>
        public const bool OnePerCity = true, AgentMayTouchOffice = false;
        public const string OfficeName = "Subcontracting Office";

        /// <summary>False when the player switched the requirement off (Config.officeRequired), outside a city, and after a technical failure (the office or its tab could not be made or found): then nobody is locked out.</summary>
        public static volatile bool Required;
        /// <summary>ok, none, building, unpowered, off, destroyed, or locked: the city cannot build one yet (the owner's choice: no AI until then).</summary>
        public static volatile string Office = "none";
        /// <summary>A mod that this one cannot work without and that is not there, for the player, or null. Nothing works until then (R, 2026-12-25).</summary>
        public static volatile string Missing;
        /// <summary>When the office unlocks, for the player. Set when it is made.</summary>
        public static volatile string Unlocks = "the Administration tab";
        /// <summary>Prompts sent in this city, also in earlier sessions (Crowd keeps the count per city): how big the protest is.</summary>
        public static int Signed;

        public static bool Open => Missing == null && (!Required || Office == "ok");

        /// <summary>Why no new contract can start, for the player. Null when one can.</summary>
        public static string Why
        {
            get
            {
                if (Open) return null;
                if (Missing != null) return Missing;
                switch (Office)
                {
                    case "locked": return $"No AI contracts yet: the {OfficeName} unlocks with {Unlocks}. Reads still work.";
                    case "building": return $"The {OfficeName} is still being built.";
                    case "unpowered": return $"The {OfficeName} has no electricity.";
                    case "off": return $"The {OfficeName} is switched off.";
                    case "destroyed": return $"The {OfficeName} is destroyed.";
                    default: return $"There is no {OfficeName}. Build one to sign new contracts with the AI.";
                }
            }
        }

        /// <summary>A toolbar tab that the office could join: its tab, the service whose budget pays the upkeep, and the milestone that opens both.</summary>
        public sealed class Tab { public string Name, Service; public int Milestone; }

        /// <summary>For the fallback: among tabs that open at the same milestone, these services come first.</summary>
        public static readonly string[] HomeServices = { "Police & Administration", "Electricity", "Water & Sewage", "Roads" };

        /// <summary>
        /// The owner's choice: the City Hall's tab (first, given as tab and service). Only when a game update removed it, the earliest tab, then HomeServices, then the name.
        /// -1 when there is none.
        /// </summary>
        public static int ChooseTab(System.Collections.Generic.IList<Tab> tabs, string first = null, string firstService = null)
        {
            for (int i = 0; i < tabs.Count; i++)
                if (first != null && tabs[i].Name == first && tabs[i].Service == firstService) return i;
            int best = -1;
            for (int i = 0; i < tabs.Count; i++)
                if (best < 0 || Earlier(tabs[i], tabs[best])) best = i;
            return best;
        }

        private static bool Earlier(Tab a, Tab b)
        {
            if (a.Milestone != b.Milestone) return a.Milestone < b.Milestone;
            int pa = Preference(a.Service), pb = Preference(b.Service);
            if (pa != pb) return pa < pb;
            return string.CompareOrdinal(a.Name, b.Name) < 0;
        }

        private static int Preference(string service) { int i = System.Array.IndexOf(HomeServices, service); return i < 0 ? HomeServices.Length : i; }

        /// <summary>
        /// For a tool call outside a running contract, such as from --terminal: it can look, but not change the city. Null when allowed.
        /// busy: a prompt from the game is running, so the contract is signed.
        /// </summary>
        public static string Refuse(string tool, bool writes, JObject args, bool busy)
        {
            if (Missing != null) return Missing + " Nothing was done.";
            if (!writes || busy || Open) return null;
            if (args?["dry_run"]?.Type == JTokenType.Boolean && (bool)args["dry_run"]) return null; // changes nothing
            if (tool == "undo_last" && args?["list"]?.Type == JTokenType.Boolean && (bool)args["list"]) return null;
            return Why + " Without it the agent can look at the city but not change it. Nothing was done.";
        }

        private static string s_Key;
        private static int s_Saved = -1;

        /// <summary>
        /// Keeps Signed per city in one small file (not the save). key: the city's own id ("" if unknown, then the name is used);
        /// name: its name, which older versions used as the key. True when another city was loaded.
        /// </summary>
        public static bool Remember(string key, string name, string file)
        {
            if (string.IsNullOrEmpty(key)) key = name ?? "";
            try
            {
                if (key != s_Key)
                {
                    int now = System.Threading.Volatile.Read(ref Signed);
                    if (!string.IsNullOrEmpty(s_Key) && now != s_Saved) Write(Read(file), s_Key, now, file); // the last prompts of the city before
                    var all = Read(file);
                    int had = (int?)all[key] ?? (key != name && !string.IsNullOrEmpty(name) ? (int?)all[name] : null) ?? 0;
                    s_Key = key;
                    System.Threading.Volatile.Write(ref Signed, had); // only this city's count: none of the city before
                    s_Saved = had;
                    if (had > 0 && Mod.Diagnostics) Mod.log.Info($"Protest: {had} prompts in this city before, so a crowd of {Signs(had)} once the agent works");
                    return true;
                }
                int n = System.Threading.Volatile.Read(ref Signed);
                if (n == s_Saved || key == "") return false;
                Write(Read(file), key, n, file);
                s_Saved = n;
            }
            catch (System.Exception e) { s_Saved = System.Threading.Volatile.Read(ref Signed); Mod.log.Warn("Protest count not kept: " + e.Message); }
            return false;
        }

        private static JObject Read(string file) => System.IO.File.Exists(file) ? JObject.Parse(System.IO.File.ReadAllText(file)) : new JObject();

        private static void Write(JObject all, string key, int n, string file)
        {
            all[key] = n;
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
            System.IO.File.WriteAllText(file, all.ToString());
        }

        /// <summary>How many protesters a place wants: none before the first prompt, then 8, 8 more per prompt, at most 96 (owner, 2026-12-22).</summary>
        public static int Signs(int signed) => signed <= 0 ? 0 : (int)System.Math.Min(96L, 8L * signed);

        /// <summary>The protesters' slogans (baked into the sign textures, art/make_signs.py).</summary>
        public static readonly string[] Slogans = { "AI TOOK OUR JOBS", "NO MORE DATA CENTERS!", "HUMANS PLAN CITIES", "WHO SIGNED THIS?", "MY ROADS WERE HAND-DRAWN", "STOP THE SUBCONTRACTOR", "TOKENS ARE NOT TAXES", "BRING BACK THE PLANNING DEPT", "DARIO IS A MEGALOMANIAC", "WE WANT CHEAP RAM" };

        /// <summary>The game's own data centre buildings, where protesters gather too.</summary>
        public static bool IsDataCentre(string prefab) => prefab != null && (prefab.StartsWith("ServerFarm", System.StringComparison.OrdinalIgnoreCase) || prefab.StartsWith("DataCenter", System.StringComparison.OrdinalIgnoreCase)) && !prefab.Contains("_LOD");

        public const string NotYours = "Only you can build or remove the " + OfficeName + ".";
    }
}
