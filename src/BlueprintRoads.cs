using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Game.Net;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;

namespace CityMcp
{
    /// <summary>
    /// save_blueprint: keeps an interchange of this city as a file of the mod, and place_interchange builds it again in any city, like a ready-made
    /// one. The files are in ModsData/CityMcp/blueprints.
    /// </summary>
    internal static class BlueprintRoads
    {
        private static EntityManager EM => City.EM;
        private static string Folder => Path.Combine(Config.Dir, "blueprints");
        private static List<Design> s_Known;
        private static readonly List<string> s_Bad = new List<string>();
        private static string s_Stamp;

        private static Layout.Piece Kind(string prefab)
        {
            RoadKind k;
            try { k = RoadKind.Of(Find(prefab)); } catch (ToolError) { return null; }
            return k.road ? new Layout.Piece { highway = k.highway, oneway = k.oneway, lanes = k.lanes, width = k.width } : null;
        }

        /// <summary>Also locked ones: whoever asks sees that by the entity.</summary>
        private static Entity Find(string prefab)
        {
            var p = City.Prefabs().FirstOrDefault(x => x.category == "road" && x.name == prefab);
            return p?.entity ?? throw new ToolError("no such road");
        }

        /// <summary>Changes when a file or the game's list of roads does.</summary>
        private static string Stamp() => !Directory.Exists(Folder) ? "" : City.Prefabs().Count + "|" + string.Join("|", Directory.GetFiles(Folder, "*.json").Take(Blueprint.MaxFiles).Select(f => Path.GetFileName(f) + File.GetLastWriteTimeUtc(f).Ticks));

        /// <summary>The saved interchanges that this game can build. bad: why the others cannot be used.</summary>
        public static List<Design> All(out List<string> bad)
        {
            bad = s_Bad;
            try
            {
                string stamp = Stamp();
                if (s_Known != null && s_Stamp == stamp) return s_Known;
                s_Bad.Clear();
                var r = new List<Design>();
                foreach (var b in Blueprint.Load(Folder, s_Bad))
                {
                    var l = b.Read(Kind, out string why);
                    if (l == null) { s_Bad.Add($"{b.name}: {why}"); continue; }
                    r.Add(Interchange.Of(Blueprint.Prefix + b.name, null, 0f, l, b.roads.Select(x => (Find(x.prefab), Flags(x.upgrades))).ToList()));
                }
                s_Known = r; s_Stamp = stamp;
                if (s_Bad.Count > 0) Mod.log.Info("blueprints left out: " + s_Bad.Count);
                return r;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Mod.log.Warn("blueprints: " + e.GetType().Name); return new List<Design>(); }
        }

        /// <summary>The game keeps only the bits it knows; the ones that say what a piece is at a node are its own business.</summary>
        private static CompositionFlags Flags(uint3 u) => new CompositionFlags((CompositionFlags.General)u.x, (CompositionFlags.Side)u.y, (CompositionFlags.Side)u.z);

        /// <summary>A blueprint was asked for by name and there is none for this: says why.</summary>
        public static void Explain(string prefab)
        {
            var all = All(out var bad);
            if (all.Any(d => string.Equals(d.name, prefab, StringComparison.OrdinalIgnoreCase))) return; // it is there, but for another kind of junction or too large
            string name = prefab.Substring(Blueprint.Prefix.Length), why = bad.FirstOrDefault(b => b.StartsWith(name + ": ", StringComparison.OrdinalIgnoreCase));
            throw new ToolError(why != null ? $"The blueprint cannot be used. {Fmt.Untrusted(why)}." : $"There is no blueprint \"{Fmt.Cut(name, 60)}\". save_blueprint without a name lists them.");
        }

        public static Task<object> Run(JObject a) => MainThreadSystem.City<object>(() =>
        {
            string name = Fmt.S(a, "name");
            if (name == null)
            {
                var t = new Table("prefab", "size_m", "roads", "joins", "weaves");
                var all = All(out var bad);
                foreach (var d in all) t.Add(200, d.name, Math.Round(d.size), d.layout.pieces.Count, d.layout.Throughs(true).Concat(d.layout.Throughs(false)).Where(w => w.others.Count > 0).Select(w => (w.others.All(o => o.Fast) ? "highway" : "road") + (w.others.Count > 1 ? "_crosses" : "_ends")).Distinct().ToArray(), d.weave != null);
                return new { blueprints = t, left_out = bad.Count == 0 ? null : bad.Take(10).Select(Fmt.Untrusted).ToArray(), note = "Build one with place_interchange and its prefab." };
            }
            if (Blueprint.FileName(name) == null) throw new ToolError("Give a \"name\" of at most 60 letters, digits, spaces, - _ ( and ).");
            name = name.Trim();
            try
            {
                if (Fmt.B(a, "remove"))
                {
                    if (!Blueprint.Remove(Folder, name)) throw new ToolError($"There is no blueprint \"{name}\". save_blueprint without a name lists them.");
                    s_Known = null;
                    return new { ok = true, removed = Blueprint.Prefix + name };
                }
                if (!Fmt.B(a, "replace") && Directory.Exists(Folder) && Directory.GetFiles(Folder, "*.json").Any(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase))) throw new ToolError($"There is a blueprint \"{name}\" already. Choose another name, or give replace true if the player wants to overwrite it.");
                if (Directory.Exists(Folder) && Directory.GetFiles(Folder, "*.json").Length >= Blueprint.MaxFiles && !Directory.GetFiles(Folder, "*.json").Any(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase))) throw new ToolError($"There are {Blueprint.MaxFiles} blueprints already. Ask the player which one can go.");
                var b = Take(name, Edges(a));
                string why = b.Straighten(Kind);
                if (why != null) throw new ToolError($"Not saved: {why}. Give every road of one interchange, with a bit of the highway at both ends and of the other road, and nothing else.");
                string text = b.Write();
                // What will be read later is tried now.
                var again = Blueprint.Parse(name, text, out why); var l = again?.Read(Kind, out why);
                if (l == null || text.Length > Blueprint.MaxBytes) throw new ToolError($"Not saved: {why ?? "it is too large"}.");
                Blueprint.Save(Folder, b);
                s_Known = null;
                var d = Interchange.Of(Blueprint.Prefix + name, null, 0f, l, null);
                return new
                {
                    ok = true, saved = d.name, size_m = Math.Round(d.size), roads = b.roads.Count, open_ends = l.arms.Count, weaves_over_m = d.weave != null ? Math.Round(d.weave.Value) : (double?)null, missing_directions = d.missing > 0 ? d.missing : (int?)null,
                    note = "Build it anywhere with place_interchange and this prefab, in other cities too."
                };
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Mod.log.Warn("blueprints: " + e.GetType().Name); throw new ToolError("The file could not be written. Nothing was saved."); }
        });

        /// <summary>The segments that were named, or all that lie wholly in the player's selection.</summary>
        private static List<Entity> Edges(JObject a)
        {
            var r = new List<Entity>();
            if (a["ids"] is JArray ids && ids.Count > 0)
            {
                if (ids.Count > Blueprint.MaxRoads) throw new ToolError($"At most {Blueprint.MaxRoads} roads.");
                foreach (var x in ids)
                {
                    var e = City.Live((string)x);
                    if (!EM.HasComponent<Edge>(e) || !EM.HasComponent<RoadData>(EM.GetComponentData<PrefabRef>(e).m_Prefab)) throw new ToolError($"{(string)x} is not a road segment.");
                    if (!r.Contains(e)) r.Add(e);
                }
                return r;
            }
            if (!Fmt.B(a, "selection")) throw new ToolError("Give the \"ids\" of the interchange's road segments, or selection true for those in the player's selected area.");
            var sel = Selection.Need();
            if (sel.picked.Count > 0 && sel.shape == "picked") return sel.picked.Where(e => Courses.Alive(e) && EM.HasComponent<Edge>(e) && EM.HasComponent<RoadData>(EM.GetComponentData<PrefabRef>(e).m_Prefab)).ToList();
            Shape.Bounds(sel.points, out var lo, out var hi);
            using (var near = City.Nets(new Colossal.Mathematics.Bounds2(lo, hi)))
                foreach (var e in near)
                {
                    if (!Courses.Alive(e) || !EM.HasComponent<Edge>(e) || EM.HasComponent<Game.Common.Owner>(e) || !EM.HasComponent<RoadData>(EM.GetComponentData<PrefabRef>(e).m_Prefab)) continue;
                    var c = EM.GetComponentData<Curve>(e).m_Bezier;
                    if (Shape.Contains(sel.points, c.a.xz) && Shape.Contains(sel.points, c.d.xz)) r.Add(e);
                }
            if (r.Count > Blueprint.MaxRoads) throw new ToolError($"{r.Count} roads are in the selection, and a blueprint takes at most {Blueprint.MaxRoads}. Select only the interchange.");
            return r;
        }

        private static Blueprint Take(string name, List<Entity> edges)
        {
            var b = new Blueprint { name = name };
            var nodes = new Dictionary<Entity, int>();
            int Number(Entity n) { if (!nodes.TryGetValue(n, out int i)) nodes[n] = i = nodes.Count; return i; }
            foreach (var e in edges)
            {
                var d = EM.GetComponentData<Edge>(e);
                var up = EM.HasComponent<Upgraded>(e) ? EM.GetComponentData<Upgraded>(e).m_Flags : default;
                b.roads.Add(new Blueprint.Road { prefab = City.PrefabOf(e), curve = EM.GetComponentData<Curve>(e).m_Bezier, nodes = new int2(Number(d.m_Start), Number(d.m_End)), upgrades = new uint3((uint)up.m_General, (uint)up.m_Left, (uint)up.m_Right) });
            }
            return b;
        }
    }
}
