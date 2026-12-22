using System;
using System.IO;
using System.Linq;

namespace CityMcp
{
    /// <summary>
    /// Puts the companion app in ModsData/CityMcp/app. The mod's own folder gets another name with every update, so an icon could not point there.
    /// Only copies: the player starts the app.
    /// </summary>
    public static class AppFiles
    {
        private static readonly string[] s_Files = { "citymcp_bridge.py", "codex.py", "conversations.py", "join.py", "window.py", "Subcontractor.pyw", "subcontractor.svg" };

        /// <summary>Returns the number of files that were new or different.</summary>
        public static int Copy(string from, string to)
        {
            if (!Directory.Exists(from)) return 0;
            int n = 0;
            Directory.CreateDirectory(to);
            foreach (string name in s_Files)
            {
                string source = Path.Combine(from, name), target = Path.Combine(to, name), part = target + ".new";
                var b = File.ReadAllBytes(source);
                if (File.Exists(target) && File.ReadAllBytes(target).SequenceEqual(b)) continue;
                File.WriteAllBytes(part, b); // a crash here must not leave half an app
                if (File.Exists(target)) File.Delete(target);
                File.Move(part, target);
                n++;
            }
            return n;
        }
    }
}
