using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>Compact table: column names once, then rows. Keeps agent token use low.</summary>
    public sealed class Table
    {
        public string[] cols;
        public List<object[]> rows = new List<object[]>();
        public int total;
        public Table(params string[] c) { cols = c; }
        public void Add(int limit, params object[] row) { total++; if (rows.Count < limit) rows.Add(row); }
    }

    /// <summary>Like Table, with the rows grouped by prefab so that its name is written once. Empty values at the end of a row are left out.</summary>
    public sealed class Grouped
    {
        private readonly int m_Limit;
        private int m_Count, m_Total;
        public string[] cols;
        public Dictionary<string, List<object[]>> by_prefab = new Dictionary<string, List<object[]>>();
        /// <summary>Only when there are more than shown.</summary>
        public int? total => m_Total > m_Count ? m_Total : (int?)null;
        public Grouped(int limit, params string[] c) { m_Limit = limit; cols = c; }
        internal bool Full => m_Count >= m_Limit;
        public void Skip() => m_Total++;
        public void Add(string prefab, params object[] row)
        {
            m_Total++;
            if (Full) return;
            m_Count++;
            int n = row.Length;
            while (n > 1 && row[n - 1] == null) n--;
            Array.Resize(ref row, n);
            if (!by_prefab.TryGetValue(prefab ?? "", out var l)) by_prefab[prefab ?? ""] = l = new List<object[]>();
            l.Add(row);
        }
    }

    public static class Fmt
    {
        private const int MaxEntity = 16384 * 8192; // blocks times block size in Unity.Entities
        /// <summary>The whole map is 57 km wide, so this is outside of it.</summary>
        private const float MaxPos = 30000f;

        public static string Cut(string s, int max) => s != null && s.Length > max ? s.Substring(0, max) + "..." : s;

        /// <summary>Text that players or downloads can set. One line, short, and always in a field whose name starts with untrusted_.</summary>
        public static string Untrusted(string s)
        {
            if (s == null) return null;
            var b = new System.Text.StringBuilder();
            for (int i = 0; i < s.Length && b.Length < 80; i++)
            {
                bool pair = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]);
                if (char.IsSurrogate(s[i]) && !pair) continue;
                int c = pair ? char.ConvertToUtf32(s[i], s[i + 1]) : s[i];
                var k = CharUnicodeInfo.GetUnicodeCategory(s, i);
                if (pair) i++;
                // Invisible text: format characters, variation selectors, tag characters and everything else up there.
                if (k == UnicodeCategory.Format || k == UnicodeCategory.PrivateUse || c >= 0xE0000 || c >= 0xFE00 && c <= 0xFE0F) continue;
                if (k == UnicodeCategory.Control || k == UnicodeCategory.LineSeparator || k == UnicodeCategory.ParagraphSeparator) b.Append(' ');
                else if (pair) b.Append(s[i - 1]).Append(s[i]);
                else b.Append(s[i]);
            }
            return b.ToString();
        }

        public static string Id(Entity e) => e.Index + ":" + e.Version;
        public static double R(float v) => Math.Round(v, 1);
        public static double[] XZ(float3 p) => new[] { R(p.x), R(p.z) };

        public static Entity Entity(string s)
        {
            var p = (s ?? "").Split(':');
            // The game reads a fixed table with this number and does not check it, so the range must be checked here.
            if (p.Length == 2 && int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out int i) && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out int v) && i < MaxEntity) return new Entity { Index = i, Version = v };
            throw new ToolError($"\"{Cut(s, 40)}\" is not an entity id. Expected a form like \"123:4\".");
        }

        public static float F(JObject a, string k, float? def = null)
        {
            var t = a[k];
            if (t == null || t.Type == JTokenType.Null) return def ?? throw new ToolError($"missing \"{k}\"");
            float f;
            try { f = t.Value<float>(); } catch (Exception) { throw new ToolError($"\"{k}\" must be a number"); }
            if (float.IsNaN(f) || float.IsInfinity(f)) throw new ToolError($"\"{k}\" must be a finite number");
            return f;
        }
        /// <summary>A number that must be inside a range.</summary>
        public static float In(JObject a, string k, float min, float max, float? def = null)
        {
            float f = F(a, k, def);
            if (def != null && (a[k] == null || a[k].Type == JTokenType.Null)) return f; // what is there already may be outside the agent's limits
            return f >= min && f <= max ? f : throw new ToolError($"\"{k}\" must be {min} to {max}");
        }
        public static float2 Pos(JObject a, string x = "x", string z = "z") => new float2(In(a, x, -MaxPos, MaxPos), In(a, z, -MaxPos, MaxPos));
        public static float2 Pos(JToken t)
        {
            if (!(t is JArray j) || j.Count != 2) throw new ToolError("Give each point as [x,z].");
            return Pos(new JObject { ["x"] = j[0], ["z"] = j[1] });
        }
        public static float Deg(JObject a, string k, float def) => In(a, k, -3600f, 3600f, def);
        public static int I(JObject a, string k, int def, int min, int max) => (int)math.clamp(F(a, k, def), min, max); // clamp first: a huge number has no int value
        public static bool B(JObject a, string k, bool def = false) => a[k] == null || a[k].Type == JTokenType.Null ? def
            : a[k].Type == JTokenType.Boolean ? (bool)a[k] : throw new ToolError($"\"{k}\" must be true or false"); // a guess could turn a dry run into a real change
        public static string S(JObject a, string k, string def = null) =>
            a[k] != null && a[k].Type != JTokenType.Null ? Convert.ToString(((JValue)a[k]).Value, CultureInfo.InvariantCulture) : def;
        public static string Req(JObject a, string k) => S(a, k) ?? throw new ToolError($"missing \"{k}\"");
        public static T Enum<T>(string s) where T : struct =>
            System.Enum.TryParse<T>(s, true, out var v) && System.Enum.IsDefined(typeof(T), v) ? v
            : throw new ToolError($"\"{s}\" is not valid. Use one of: {string.Join(", ", System.Enum.GetNames(typeof(T)))}");
    }
}
