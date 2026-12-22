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

        /// <summary>False outside a city, and after a technical failure (the office or its tab could not be made or found): then nobody is locked out.</summary>
        public static volatile bool Required;
        /// <summary>ok, none, building, unpowered, off, destroyed, or locked: the city cannot build one yet (the owner's choice: no AI until then).</summary>
        public static volatile string Office = "none";
        /// <summary>When the office unlocks, for the player. Set when it is made.</summary>
        public static volatile string Unlocks = "the Administration tab";
        /// <summary>Prompts sent in this city, also in earlier sessions (Crowd keeps the count per city): how big the protest is.</summary>
        public static int Signed;

        public static bool Open => !Required || Office == "ok";

        /// <summary>Why no new contract can start, for the player. Null when one can.</summary>
        public static string Why
        {
            get
            {
                if (Open) return null;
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
            if (!writes || busy || Open) return null;
            if (args?["dry_run"]?.Type == JTokenType.Boolean && (bool)args["dry_run"]) return null; // changes nothing
            if (tool == "undo_last" && args?["list"]?.Type == JTokenType.Boolean && (bool)args["list"]) return null;
            return Why + " Without it the agent can look at the city but not change it. Nothing was done.";
        }

        /// <summary>Protesters at a working office, for the planned crowd of real citizens: one per three contracts of this game session, at most twelve.</summary>
        /// <summary>How many protesters a place wants: none before the first prompt, then a crowd that one can see (8), one more per prompt, at most 24.</summary>
        public static int Signs(int signed) => signed <= 0 ? 0 : System.Math.Min(24, 7 + signed);

        /// <summary>For the protesters' signs (planned: baked into the sign textures).</summary>
        public static readonly string[] Slogans = { "AI TOOK OUR JOBS", "NO MORE DATA CENTERS!", "HUMANS PLAN CITIES", "WHO SIGNED THIS?", "MY ROADS WERE HAND-DRAWN", "STOP THE SUBCONTRACTOR", "TOKENS ARE NOT TAXES", "BRING BACK THE PLANNING DEPT", "DARIO IS A MEGALOMANIAC", "WE WANT CHEAP RAM" };

        /// <summary>How many protesters to send now: the missing ones, a few at a time so that they arrive one by one.</summary>
        public static int Recruit(int want, int have, int perTick) => System.Math.Max(0, System.Math.Min(perTick, want - have));

        /// <summary>1 for counter-clockwise, -1 for clockwise, 0 for no area: so that a new area turns the same way as the game's own.</summary>
        public static int Winding(float[][] ring)
        {
            double a = 0;
            for (int i = 0; i < ring.Length; i++) { var p = ring[i]; var q = ring[(i + 1) % ring.Length]; a += (double)p[0] * q[1] - (double)q[0] * p[1]; }
            return a > 1e-6 ? 1 : a < -1e-6 ? -1 : 0;
        }

        /// <summary>The game's own data centre buildings, where protesters gather too.</summary>
        public static bool IsDataCentre(string prefab) => prefab != null && (prefab.StartsWith("ServerFarm", System.StringComparison.OrdinalIgnoreCase) || prefab.StartsWith("DataCenter", System.StringComparison.OrdinalIgnoreCase)) && !prefab.Contains("_LOD");

        public const string NotYours = "Only you can build or remove the " + OfficeName + ".";
    }
}
