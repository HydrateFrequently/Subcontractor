using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>Reads config.json so that one mistake costs only that setting: a typo must not reset the player's other settings.</summary>
    public static class ConfigFile
    {
        /// <summary>
        /// The player's own values of settings that the standard test with an agent changes while it runs. Whatever saves config.json meanwhile
        /// writes these instead, so a crash in the middle leaves the player's choices on disk. Null when the test does not run.
        /// </summary>
        public static volatile JObject Kept;

        /// <summary>The text of config.json for these settings, with the player's own values where the test holds others.</summary>
        public static string Text(object config)
        {
            var j = JObject.FromObject(config);
            var kept = Kept;
            if (kept != null) foreach (var p in kept.Properties()) if (j.ContainsKey(p.Name)) j[p.Name] = p.Value.DeepClone();
            return j.ToString(Formatting.Indented);
        }

        /// <summary>The settings in text. problem is null when all was read, else what was left out (for the log and the window).</summary>
        public static T Read<T>(string text, out string problem) where T : class, new()
        {
            problem = null;
            JObject o;
            var bad = new List<string>();
            try { o = JObject.Parse(text); }
            catch (JsonException)
            {
                // Broken JSON, such as a missing comma or quote: keep each line that still reads as a setting on its own.
                o = new JObject();
                int n = 0;
                foreach (var raw in text.Split('\n'))
                {
                    n++;
                    string line = raw.Trim().TrimEnd(',').Trim();
                    if (line.Length == 0 || line == "{" || line == "}") continue;
                    try
                    {
                        var one = JObject.Parse("{" + line + "}");
                        foreach (var p in one.Properties()) o[p.Name] = p.Value;
                    }
                    catch (JsonException) { bad.Add("line " + n); }
                }
            }
            var c = new T();
            var known = JObject.FromObject(c);
            foreach (var p in o.Properties())
            {
                if (known[p.Name] == null) continue; // an old or unknown setting: ignored, as before
                try
                {
                    var one = new JObject(new JProperty(p.Name, p.Value));
                    JsonConvert.PopulateObject(one.ToString(), c);
                }
                catch (Exception) { bad.Add(p.Name); }
            }
            if (bad.Count > 0) problem = "could not read " + string.Join(", ", bad.Take(10)) + (bad.Count > 10 ? " and more" : "");
            return c;
        }
    }
}
