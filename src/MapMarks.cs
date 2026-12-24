using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CityMcp
{
    /// <summary>
    /// The points to mark on the map: those in the text box, and those of prompts that are not finished yet. The text is the only source, so a
    /// line that the player deletes or changes takes its marker along. No game types, so it can be tested outside the game.
    /// </summary>
    public static class MapMarks
    {
        public sealed class Mark { public string name; public int x, z; public bool sent; }

        private const int kMax = 60;
        private static readonly Regex s_Point = new Regex(@"\bPoint ([A-Z]{1,2}) (-?\d{1,5}), (-?\d{1,5})\b", RegexOptions.CultureInvariant);

        /// <summary>The points of the text box, as the window last told them.</summary>
        public static string Draft = "";

        public static bool Any(string text) => s_Point.IsMatch(text ?? "");

        private static IEnumerable<Mark> Read(string text, bool sent) => s_Point.Matches(text ?? "").Cast<Match>().Select(m => new Mark
        {
            name = "Point " + m.Groups[1].Value, sent = sent,
            x = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), z = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture),
        });

        /// <summary>running: prompts that the agent has, oldest first: a later Point A takes the place of an earlier one. waiting: those in the queue.</summary>
        public static List<Mark> All(List<string> running, List<string> waiting)
        {
            var all = running.SelectMany(t => Read(t, true)).GroupBy(m => m.name).Select(g => g.Last()).ToList();
            foreach (var m in waiting.SelectMany(t => Read(t, true)).Concat(Read(Draft, false)))
                if (!all.Any(o => o.name == m.name && o.x == m.x && o.z == m.z)) all.Add(m);
            return all.Take(kMax).ToList();
        }
    }
}
