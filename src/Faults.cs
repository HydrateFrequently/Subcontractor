using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    /// <summary>One error or warning of the game in a preview, as its icon shows it: what it stands on, and what that collides with.</summary>
    public sealed class Fault
    {
        /// <summary>A road, a node or an object, such as a pillar, with its middle.</summary>
        public sealed class Thing { public string what, id; public float3 at; public bool planned; }

        public string kind;
        public bool warning;
        public float3 at;
        public Thing on, hit;

        /// <summary>Reads one icon. What it stands on is its Owner, what is in the way its Target.</summary>
        internal static Fault Of(EntityManager em, Entity icon, string kind, float3 at, bool warning) => new Fault
        {
            kind = kind, at = at, warning = warning,
            on = em.HasComponent<Owner>(icon) ? Read(em, em.GetComponentData<Owner>(icon).m_Owner) : null,
            hit = em.HasComponent<Target>(icon) ? Read(em, em.GetComponentData<Target>(icon).m_Target) : null
        };

        private static Thing Read(EntityManager em, Entity e)
        {
            if (e == Entity.Null || !em.Exists(e)) return null;
            bool planned = em.HasComponent<Temp>(e); var r = new Thing { planned = planned, id = planned ? "" : Fmt.Id(e) };
            if (em.HasComponent<Edge>(e) && em.HasComponent<Curve>(e)) { r.what = "road"; r.at = MathUtils.Position(em.GetComponentData<Curve>(e).m_Bezier, 0.5f); }
            else if (em.HasComponent<Node>(e)) { r.what = "node"; r.at = em.GetComponentData<Node>(e).m_Position; }
            else if (em.HasComponent<Transform>(e)) { r.what = "object"; r.at = em.GetComponentData<Transform>(e).m_Position; }
            else return null;
            r.what += " " + City.PrefabOf(e); return r;
        }
    }

    /// <summary>
    /// Every error of every refused variant, one line each, for the scripted test of the interchanges. The answer for the agent stays short.
    /// </summary>
    internal static class Faults
    {
        public const string kHead = "group\tcase\ttry\ttype\tsize_m\terror\tlevel\tx\tz\theight_m\tabove_ground_m\ton\troad\tpiece\tpiece_from_m\tpiece_to_m\tin_the_way\tits_road\tits_piece\tits_id\n";
        private static readonly List<(string line, string kind, bool warning)> s_Lines = new List<(string, string, bool)>();
        private static int s_Tries;

        /// <summary>Notes what the game said about one variant. Errors without a place, such as a limit of the mod, count too. On the main thread.</summary>
        public static void Note(string type, double size, float2 middle, List<Course> roads, BuildResult said)
        {
            lock (s_Lines)
            {
                s_Tries++; if (s_Lines.Count > 20000) return;
                foreach (var f in said.faults ?? new List<Fault>())
                {
                    Course on = On(roads, f.on), hit = On(roads, f.hit); string blank = "\t";
                    Add(type, size, f.kind, f.warning, string.Join("\t", N(f.at.x - middle.x), N(f.at.z - middle.y), N(f.at.y), N(f.at.y - City.Ground(f.at.xz)), f.on?.what ?? "",
                        on == null ? blank + blank + blank : string.Join("\t", on.name, N(on.A.y - City.Ground(on.A.xz)), N(on.B.y - City.Ground(on.B.xz))), f.hit?.what ?? "", hit?.name ?? blank, f.hit?.id ?? ""));
                }
                foreach (string e in said.errors ?? new List<string>()) if (!Placed(e)) Add(type, size, e, false, new string('\t', 12));
            }
        }

        /// <summary>What was noted since the last time, as lines for the file.</summary>
        public static List<(string line, string kind, bool warning)> Take(string group, string name)
        {
            lock (s_Lines) { var r = s_Lines.Select(l => (group + "\t" + Clean(name) + "\t" + l.line + "\n", l.kind, l.warning)).ToList(); s_Lines.Clear(); s_Tries = 0; return r; }
        }

        /// <summary>A few errors that stand for all: one of each kind before a second one of any.</summary>
        public static List<string> Few(List<string> errors, int most)
        {
            var seen = new Dictionary<string, int>();
            return (errors ?? new List<string>()).Select((e, i) => { string k = Kind(e); seen.TryGetValue(k, out int n); seen[k] = n + 1; return (e, n, i); }).OrderBy(x => x.n).ThenBy(x => x.i).Take(most).Select(x => x.e).ToList();
        }

        private static string Kind(string error) { int i = error.IndexOf(" at ", StringComparison.Ordinal); return i < 0 ? error : error.Substring(0, i); }
        private static bool Placed(string error) => System.Text.RegularExpressions.Regex.IsMatch(error, @"^\w+ at -?\d+,-?\d+");

        private static void Add(string type, double size, string kind, bool warning, string rest) =>
            s_Lines.Add((string.Join("\t", s_Tries.ToString(CultureInfo.InvariantCulture), Clean(type), N(size), Clean(kind), warning ? "warning" : "error", rest), Clean(kind), warning));

        /// <summary>The planned road that a part of the preview belongs to: the game may have cut it, so the one that runs through its place.</summary>
        internal static Course On(List<Course> roads, Fault.Thing t)
        {
            if (t == null || !t.planned) return null;
            Course best = null; float near = t.what.StartsWith("object", StringComparison.Ordinal) ? 60f : 15f; bool flat = near > 15f; // a pillar hangs below its road
            foreach (var c in roads) for (int i = 0; i <= 16; i++)
            {
                var d = MathUtils.Position(c.curve, i / 16f) - t.at; if (flat && d.y < -2f) continue; float x = flat ? math.length(d.xz) * 4f + math.abs(d.y) * 0.5f : math.length(d); if (x < near) { near = x; best = c; }
            }
            return best;
        }

        private static string N(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        private static string Clean(string s) => Fmt.Cut((s ?? "").Replace('\t', ' ').Replace('\n', ' '), 300);
    }
}
