using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Colossal.Mathematics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// A good interchange, kept as a list of its roads, so that it can be built again elsewhere. One small JSON file each. The highway runs along z
    /// through the origin at height 0, so a file says nothing about the place or the city it came from. Files can be edited or shared, so
    /// reading trusts nothing in them. No game types here, so it is tested outside the game; BlueprintRoads is the game's side.
    /// </summary>
    internal sealed class Blueprint
    {
        public sealed class Road
        {
            public string prefab;
            public Bezier4x3 curve;
            public int2 nodes;
            /// <summary>Road services such as walls or lighting: for the road itself, its left and its right side.</summary>
            public uint3 upgrades;
        }

        public const string Prefix = "Blueprint: ";
        public const int MaxRoads = 400, MaxBytes = 400000, MaxFiles = 200;
        private const float kReach = 4000f, kHeight = 300f;
        public string name;
        public readonly List<Road> roads = new List<Road>();

        /// <summary>The name as a file name, or null when it is none: letters, digits, spaces and - _ ( ) only, so that it can lead nowhere else.</summary>
        public static string FileName(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || name.Length > 60 || name.Any(c => !(char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' || c == '(' || c == ')'))) return null;
            string first = name.Split(' ')[0].ToLowerInvariant();
            // Names that Windows keeps for devices.
            if (new[] { "con", "prn", "aux", "nul" }.Contains(first) || first.Length == 4 && (first.StartsWith("com") || first.StartsWith("lpt")) && char.IsDigit(first[3])) return null;
            return name + ".json";
        }

        /// <summary>The pieces for Layout. kind tells what a road type is, or null when the game does not have it.</summary>
        public Layout Read(Func<string, Layout.Piece> kind, out string why)
        {
            why = null;
            var pieces = new List<Layout.Piece>();
            foreach (var r in roads)
            {
                var k = kind(r.prefab);
                if (k == null) { why = $"this game has no road type \"{Short(r.prefab)}\""; return null; }
                pieces.Add(new Layout.Piece { curve = r.curve, nodes = r.nodes, highway = k.highway, oneway = k.oneway, lanes = k.lanes, width = k.width });
            }
            var l = new Layout(pieces);
            why = Wrong(l);
            return why == null ? l : null;
        }

        private static string Short(string s) => s.Length > 60 ? s.Substring(0, 60) + "..." : s;

        /// <summary>Why these roads are no whole interchange, or null.</summary>
        public static string Wrong(Layout l)
        {
            if (l.loose.Count > 0) return $"one carriageway ends alone at {l.loose[0].at.x:0},{l.loose[0].at.z:0}: both carriageways of each highway must end at about the same place";
            if (l.arms.Count < 3 || l.arms.Count > 4) return $"it has {l.arms.Count} open ends, and an interchange has 3 or 4";
            return Way(l) == null ? "no highway runs straight through it" : null;
        }

        /// <summary>The way that the highway runs through: with two carriageways first, then the wider one.</summary>
        private static Layout.Through Way(Layout l) => l.Throughs(true).Where(t => Runs(l, t)).OrderByDescending(t => l.pieces[t.a.leave.piece].width).ThenByDescending(t => math.distance(t.a.At, t.b.At))
            .Concat(l.Throughs(false).Where(t => Runs(l, t))).FirstOrDefault();

        /// <summary>The highway goes through on its own road both ways, not up one ramp and down the next.</summary>
        private static bool Runs(Layout l, Layout.Through t)
        {
            float wide = l.pieces[t.a.leave.piece].width * 0.7f;
            Func<int, int, bool> on = (from, to) => { var w = l.Highway(from, to, wide); return w != null && w.All(i => l.pieces[i].width >= wide); };
            return t.others.Count > 0 && on(t.b.enter.node, t.a.leave.node) && on(t.a.enter.node, t.b.leave.node);
        }

        /// <summary>Moves, turns and levels the roads so that the highway runs along z through the origin at height 0. Says why when they are no interchange.</summary>
        public string Straighten(Func<string, Layout.Piece> kind)
        {
            // Near the origin first: far out on the map the numbers are too coarse for turning.
            var far = roads.Aggregate(default(float3), (s, r) => s + r.curve.a) / math.max(1, roads.Count);
            foreach (var r in roads) r.curve = new Bezier4x3(r.curve.a - far, r.curve.b - far, r.curve.c - far, r.curve.d - far);
            string why; var l = Read(kind, out why);
            if (l == null) return why;
            var t = Way(l); float2 axis = t.Axis;
            float from = math.dot(t.b.At - t.centre, axis), to = math.dot(t.a.At - t.centre, axis), slope = (t.a.Y - t.b.Y) / (to - from);
            Func<float3, float3> move = p =>
            {
                float2 q = p.xz - t.centre; float along = math.dot(q, axis);
                return new float3(math.dot(q, Layout.Right(axis)), p.y - t.b.Y - slope * (along - from), along);
            };
            foreach (var r in roads) r.curve = new Bezier4x3(move(r.curve.a), move(r.curve.b), move(r.curve.c), move(r.curve.d));
            return null;
        }

        public string Write()
        {
            Func<float3, IEnumerable<object>> p = v => new object[] { Math.Round(v.x, 2), Math.Round(v.y, 2), Math.Round(v.z, 2) };
            var j = new JObject
            {
                ["format"] = 1, ["name"] = name,
                ["roads"] = new JArray(roads.Select(r => new JObject
                {
                    ["prefab"] = r.prefab, ["nodes"] = new JArray(r.nodes.x, r.nodes.y), ["curve"] = new JArray(p(r.curve.a).Concat(p(r.curve.b)).Concat(p(r.curve.c)).Concat(p(r.curve.d))),
                    ["upgrades"] = r.upgrades.Equals(default(uint3)) ? null : new JArray(r.upgrades.x, r.upgrades.y, r.upgrades.z)
                }))
            };
            foreach (var r in (JArray)j["roads"]) if (r["upgrades"].Type == JTokenType.Null) ((JObject)r).Remove("upgrades");
            return j.ToString(Formatting.None);
        }

        /// <summary>A file's text as a blueprint. The name is that of the file. Null with a reason when anything in it is not as it must be.</summary>
        public static Blueprint Parse(string name, string text, out string why)
        {
            why = null;
            try
            {
                if (text.Length > MaxBytes) { why = "the file is too large"; return null; }
                JObject j;
                using (var r = new JsonTextReader(new StringReader(text)) { MaxDepth = 8, DateParseHandling = DateParseHandling.None }) j = JObject.Load(r);
                if (!(j["roads"] is JArray list) || list.Count < 4) { why = "it lists no roads"; return null; }
                if (list.Count > MaxRoads) { why = $"it has more than {MaxRoads} roads"; return null; }
                var b = new Blueprint { name = name };
                foreach (var x in list)
                {
                    var c = (x["curve"] as JArray)?.Select(v => v.Value<float>()).ToArray(); var n = (x["nodes"] as JArray)?.Select(v => v.Value<int>()).ToArray(); var u = (x["upgrades"] as JArray)?.Select(v => v.Value<uint>()).ToArray();
                    string prefab = x["prefab"]?.Type == JTokenType.String ? (string)x["prefab"] : null;
                    if (string.IsNullOrEmpty(prefab) || prefab.Length > 200 || c == null || c.Length != 12 || n == null || n.Length != 2 || x["upgrades"] != null && (u == null || u.Length != 3)) { why = "a road in it is incomplete"; return null; }
                    if (c.Any(v => float.IsNaN(v) || float.IsInfinity(v) || math.abs(v) > kReach) || math.abs(c[1]) > kHeight || math.abs(c[4]) > kHeight || math.abs(c[7]) > kHeight || math.abs(c[10]) > kHeight || n.Any(v => v < 0 || v > 10000)) { why = "a road in it is out of range"; return null; }
                    var road = new Road { prefab = prefab, nodes = new int2(n[0], n[1]), upgrades = u == null ? default(uint3) : new uint3(u[0], u[1], u[2]), curve = new Bezier4x3(new float3(c[0], c[1], c[2]), new float3(c[3], c[4], c[5]), new float3(c[6], c[7], c[8]), new float3(c[9], c[10], c[11])) };
                    if (n[0] == n[1] || math.distance(road.curve.a.xz, road.curve.d.xz) < 0.5f) { why = "a road in it has no length"; return null; }
                    b.roads.Add(road);
                }
                return b;
            }
            catch (Exception e) when (e is JsonException || e is FormatException || e is InvalidCastException || e is OverflowException || e is ArgumentException || e is InvalidOperationException) { why = "the file is broken"; return null; }
        }

        // ---- the folder ----

        /// <summary>Writes the file whole or not at all.</summary>
        public static void Save(string folder, Blueprint b)
        {
            string file = FileName(b.name) ?? throw new ArgumentException("name"), path = Path.Combine(folder, file), part = path + ".new";
            Directory.CreateDirectory(folder);
            File.WriteAllText(part, b.Write(), new UTF8Encoding(false));
            if (File.Exists(path)) Aside(folder, path);
            File.Move(part, path);
        }

        /// <summary>All that can be read, and why each other file cannot.</summary>
        public static List<Blueprint> Load(string folder, List<string> bad)
        {
            var r = new List<Blueprint>();
            if (!Directory.Exists(folder)) return r;
            foreach (string path in Directory.GetFiles(folder, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Take(MaxFiles))
            {
                string name = Path.GetFileNameWithoutExtension(path), why;
                if (FileName(name) == null) { bad.Add("a file with a name that is not allowed was left out"); continue; }
                try
                {
                    if (new FileInfo(path).Length > MaxBytes) { bad.Add($"{name}: the file is too large"); continue; }
                    var b = Parse(name, File.ReadAllText(path), out why);
                    if (b != null) r.Add(b); else bad.Add($"{name}: {why}");
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { bad.Add($"{name}: the file cannot be opened"); }
            }
            return r;
        }

        public static bool Remove(string folder, string name)
        {
            string file = FileName(name);
            if (file == null || !File.Exists(Path.Combine(folder, file))) return false;
            Aside(folder, Path.Combine(folder, file));
            return true;
        }

        /// <summary>A blueprint that is removed or replaced goes to the folder "removed" beside it, never deleted: it may be the player's own.</summary>
        private static void Aside(string folder, string path)
        {
            string away = Path.Combine(folder, "removed");
            Directory.CreateDirectory(away);
            string to = Path.Combine(away, Path.GetFileNameWithoutExtension(path) + " " + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
            for (int i = 2; File.Exists(to); i++) to = Path.Combine(away, Path.GetFileNameWithoutExtension(path) + " " + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + i + ".json");
            File.Move(path, to);
        }
    }
}
