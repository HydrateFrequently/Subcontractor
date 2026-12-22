using System;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>Hardmode: what the AI costs is paid from the city's money, at a flat rate. No game types, so it can be tested outside the game.</summary>
    public static class Fee
    {
        private const double MaxUsd = 1000;
        private const long MaxFee = 1000000000;
        private static readonly object s_Lock = new object();
        private static long s_Pending;
        private static string s_LastId;

        public static long Price(double usd, int perCent) => Math.Min(MaxFee, (long)Math.Ceiling(Math.Round(usd * 100 * perCent, 3)));

        /// <summary>Takes a report from the bridge. A repeated id is the same report sent twice.</summary>
        public static void Bill(JObject e)
        {
            if (!Mod.config.hardmode) return;
            var t = e["calls"] != null ? new JValue(Models.CodexCost(Json.Str(e["model"]), e["calls"])) : e["usd"]; // Codex tells no price
            string id = Json.Str(e["id"]);
            if (t == null || t.Type != JTokenType.Float && t.Type != JTokenType.Integer || id == null || id.Length > 64) return;
            double usd;
            try { usd = (double)t; } catch (OverflowException) { return; }
            if (!(usd > 0 && usd <= MaxUsd)) return;
            lock (s_Lock)
            {
                if (id == s_LastId) return;
                s_LastId = id;
                s_Pending += Price(usd, Mod.config.hardmodeRate);
            }
        }

        public static bool Any { get { lock (s_Lock) return s_Pending > 0; } }
        public static long Take() { lock (s_Lock) { long p = s_Pending; s_Pending = 0; return p; } }
    }
}
