using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RampSolver
{
    /// <summary>
    /// One question to the solver as text, with everything it depends on: a failure in the game becomes a file that gives the same answer outside it.
    /// One thing on each line, a word and then its values.
    /// </summary>
    public static class Case
    {
        private const string kHead = "interchange case 1";

        /// <summary>type: the recipe that was asked for, or empty for all. The heights of the land are taken every cell metres around the crossing.</summary>
        public static string Write(Site site, string type, double cell = 25, double reach = 1000)
        {
            var b = new StringBuilder(kHead + "\n");
            Action<string> Line = s => b.Append(s).Append('\n');
            Line("type " + type);
            Line($"search {site.tries} {site.seed} {N(site.flow)} {N(site.size)} {N(site.height)}");
            foreach (var f in typeof(Limits).GetFields().OrderBy(f => f.Name)) Line($"limit {f.Name} {N((double)f.GetValue(site.limits))}");
            foreach (var g in site.given) Line($"given {g.Key} {string.Join(" ", g.Value.Select(N))}");
            foreach (var h in new[] { site.a, site.b }) if (h != null) { Line($"highway {h.lanes} {N(h.gap)} {(h.stays ? 1 : 0)} {N(h.ahead)} {N(h.behind)}"); Put(h.middle, Line); foreach (var s in h.stumps) Line("stump " + string.Join(" ", new[] { s.at.x, s.at.z, s.heading, s.grade, s.right.x, s.right.z, s.rightY, s.left.x, s.left.z, s.leftY }.Select(N)) + " " + s.id); }
            if (site.road != null) { Line("road " + N(site.roadWidth)); Put(site.road, Line); }
            foreach (var t in site.through) { Line("through"); Put(t, Line); }
            if (site.inside != null) Line($"inside {(site.mustStayInside ? 1 : 0)} {string.Join(" ", site.inside.Select(v => N(v.x) + " " + N(v.z)))}");
            if (site.land != null)
            {
                int n = (int)(reach / cell); Line($"land {N(cell)} {n}");
                for (int z = -n; z <= n; z++) Line("row " + string.Join(" ", Enumerable.Range(-n, 2 * n + 1).Select(x => site.land(new V(x * cell, z * cell)).ToString("0.0", CultureInfo.InvariantCulture))));
            }
            return b.ToString();
        }

        public static Site Read(string text, out string type)
        {
            var site = new Site(); type = ""; var r = new StringReader(text); string line; Action<Track> goes = null; double[][] rows = null; int row = 0;
            if (r.ReadLine() != kHead) throw new FormatException("not an interchange case");
            while ((line = r.ReadLine()) != null)
            {
                int cut = line.IndexOf(' '); string word = cut < 0 ? line : line.Substring(0, cut), rest = cut < 0 ? "" : line.Substring(cut + 1); var w = rest.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                switch (word)
                {
                    case "type": type = rest; break;
                    case "search": site.tries = int.Parse(w[0]); site.seed = int.Parse(w[1]); site.flow = D(w[2]); site.size = D(w[3]); site.height = D(w[4]); break;
                    case "limit": typeof(Limits).GetField(w[0])?.SetValue(site.limits, D(w[1])); break;
                    case "given": site.given[w[0]] = w.Skip(1).Select(D).ToArray(); break;
                    case "highway": var h = new Highway { lanes = int.Parse(w[0]), gap = D(w[1]), stays = w[2] == "1", ahead = w.Length > 3 ? D(w[3]) : 0, behind = w.Length > 4 ? D(w[4]) : 0 }; if (site.a == null) site.a = h; else site.b = h; goes = t => h.middle = t; break;
                    case "stump": var v10 = w.Take(10).Select(D).ToArray(); (site.b ?? site.a).stumps.Add(new Stump { at = new V(v10[0], v10[1]), heading = v10[2], grade = v10[3], right = new V(v10[4], v10[5]), rightY = v10[6], left = new V(v10[7], v10[8]), leftY = v10[9], id = w.Length > 10 ? w[10] : "" }); break;
                    case "road": site.roadWidth = D(w[0]); goes = t => site.road = t; break;
                    case "through": goes = t => site.through.Add(t); break;
                    case "track": goes(Get(w, r.ReadLine(), r.ReadLine(), r.ReadLine())); break;
                    case "inside": site.mustStayInside = w[0] == "1"; site.inside = Enumerable.Range(0, (w.Length - 1) / 2).Select(i => new V(D(w[1 + 2 * i]), D(w[2 + 2 * i]))).ToArray(); break;
                    case "land": double cell = D(w[0]); int n = int.Parse(w[1]); rows = new double[2 * n + 1][]; var all = rows; site.land = v => Height(all, cell, n, v); break;
                    case "row": rows[row++] = w.Select(D).ToArray(); break;
                }
            }
            return site;
        }

        private static double Height(double[][] rows, double cell, int n, V v)
        {
            double x = Math.Max(0, Math.Min(2 * n - 1e-6, v.x / cell + n)), z = Math.Max(0, Math.Min(2 * n - 1e-6, v.z / cell + n)); int i = (int)x, k = (int)z; x -= i; z -= k;
            return (rows[k][i] * (1 - x) + rows[k][i + 1] * x) * (1 - z) + (rows[k + 1][i] * (1 - x) + rows[k + 1][i + 1] * x) * z;
        }

        // A track is four lines: what it is, its places, its headings, and its heights or a dash.
        private static void Put(Track t, Action<string> line)
        {
            line($"track {t.kind} {N(t.width)} {t.lanes} {(t.twoWay ? 1 : 0)} {N(t.first)} {N(t.step)} {N(t.radius)} {(t.name ?? "").Replace(' ', '_')}");
            line(string.Join(" ", t.p.Select(v => N(v.x) + " " + N(v.z)))); line(string.Join(" ", t.heading.Select(N))); line(t.y == null ? "-" : string.Join(" ", t.y.Select(N)));
        }

        private static Track Get(string[] w, string places, string headings, string heights)
        {
            var p = places.Split(' ').Select(D).ToArray();
            return new Track { kind = (Kind)Enum.Parse(typeof(Kind), w[0]), width = D(w[1]), lanes = int.Parse(w[2]), twoWay = w[3] == "1", first = D(w[4]), step = D(w[5]), radius = D(w[6]), name = w[7].Replace('_', ' '),
                p = Enumerable.Range(0, p.Length / 2).Select(i => new V(p[2 * i], p[2 * i + 1])).ToArray(), heading = headings.Split(' ').Select(D).ToArray(), y = heights == "-" ? null : heights.Split(' ').Select(D).ToArray() };
        }

        private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        private static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    }
}
