using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>Small software painter in world metres, north up. No game types, runs on any thread.</summary>
    public sealed class Canvas
    {
        public readonly int size;
        /// <summary>RGBA, first row is the south edge, as Unity's encoder expects.</summary>
        public readonly byte[] px;
        private readonly float2 m_Min;
        private readonly float m_Scale;

        public Canvas(int size, float2 centre, float radius)
        {
            this.size = size;
            px = new byte[size * size * 4];
            m_Min = centre - radius;
            m_Scale = size / (2f * radius);
        }

        public float2 World(int x, int y) => m_Min + (new float2(x, y) + 0.5f) / m_Scale;

        public void Set(int x, int y, int rgb, float alpha = 1f)
        {
            if (x < 0 || y < 0 || x >= size || y >= size) return;
            int i = (y * size + x) * 4;
            px[i] = Mix(px[i], rgb >> 16 & 255, alpha);
            px[i + 1] = Mix(px[i + 1], rgb >> 8 & 255, alpha);
            px[i + 2] = Mix(px[i + 2], rgb & 255, alpha);
            px[i + 3] = 255;
        }

        private static byte Mix(byte a, int b, float t) => (byte)(a + (b - a) * t);

        public void Polygon(IList<float2> world, int rgb, float alpha = 1f)
        {
            int n = world.Count;
            var p = new float2[n];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < n; i++) { p[i] = (world[i] - m_Min) * m_Scale; lo = Math.Min(lo, p[i].y); hi = Math.Max(hi, p[i].y); }
            var xs = new List<float>();
            for (int y = (int)math.clamp(lo, 0, size); y <= math.min(hi, size - 1); y++)
            {
                xs.Clear();
                float v = y + 0.5f;
                for (int i = 0, j = n - 1; i < n; j = i++)
                    if (p[i].y > v != p[j].y > v) xs.Add(p[i].x + (v - p[i].y) / (p[j].y - p[i].y) * (p[j].x - p[i].x));
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                    for (int x = (int)math.clamp(math.ceil(xs[k] - 0.5f), 0, size); x < math.min(xs[k + 1] - 0.5f, size); x++) Set(x, y, rgb, alpha);
            }
        }

        /// <summary>Line with a width in metres, never thinner than minPixels.</summary>
        public void Line(IList<float2> world, float width, int rgb, float minPixels = 1.5f, bool closed = false)
        {
            float r = math.max(width, minPixels / m_Scale) * 0.5f;
            for (int i = closed ? 0 : 1; i < world.Count; i++)
            {
                float2 a = world[(i + world.Count - 1) % world.Count], b = world[i], d = b - a;
                float len = math.length(d);
                if (len < 1e-3f) continue;
                d /= len;
                var s = new float2(-d.y, d.x) * r;
                float2 cap = d * r * 0.4f; // closes the small gaps between curve pieces
                Polygon(new[] { a - cap + s, b + cap + s, b + cap - s, a - cap - s }, rgb);
            }
        }

        // ---- marks and names ----

        public float2 Pixel(float2 world) => (world - m_Min) * m_Scale;

        /// <summary>A line of dashes, both lengths in pixels: what runs under the ground.</summary>
        public void Dashes(IList<float2> world, float width, int rgb, float minPixels, float on, float off)
        {
            on /= m_Scale; off /= m_Scale;
            float at = 0f; // how far into the pattern the line is
            for (int i = 1; i < world.Count; i++)
            {
                float2 a = world[i - 1], d = world[i] - a;
                float length = math.length(d), s = 0f;
                if (length < 1e-3f) continue;
                d /= length;
                while (s < length)
                {
                    bool draw = at < on;
                    float step = math.max(1e-3f, math.min(length - s, (draw ? on : on + off) - at));
                    if (draw) Line(new[] { a + d * s, a + d * (s + step) }, width, rgb, minPixels);
                    s += step; at += step;
                    if (at >= on + off - 1e-3f) at = 0f;
                }
            }
        }

        /// <summary>A ring, or a disc when inner is 0, with both radii in pixels.</summary>
        public void Ring(float2 world, float inner, float outer, int rgb)
        {
            var c = Pixel(world);
            for (int y = (int)math.floor(math.clamp(c.y - outer, 0f, size)); y <= math.min(c.y + outer, size - 1f); y++)
                for (int x = (int)math.floor(math.clamp(c.x - outer, 0f, size)); x <= math.min(c.x + outer, size - 1f); x++)
                {
                    float d = math.distance(new float2(x, y) + 0.5f, c);
                    if (d <= outer && d >= inner) Set(x, y, rgb);
                }
        }

        private const string kLetters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcdefghijklmnopqrstuvwxyz-_.,:'()/+%#?!& ";
        /// <summary>Nine rows of five dots for each letter, a row as one character from '0' on. Drawn for this mod.</summary>
        private const string kDots = ">AAOAAA00NAANAAN00>A@@@A>00NAAAAAN00O@@N@@O00O@@N@@@00>A@GAA?00AAAOAAA00>44444>0072222B<00ABDHDBA00@@@@@@O00AKEEAAA00AIIECCA00>AAAAA>00NAAN@@@00>AAAEB=00NAANDBA00?@@>11N00O44444400AAAAAA>00AAAAA:400AAAEEKA00AA:4:AA00AA:444400O1248@O00>ACEIA>004<4444>00>A1248O00O2421A>0026:BO2200O@N11A>0068@NAA>00O12488800>AA>AA>00>AA?12<0000>1?A?00@@FIAAN0000>@@A>0011=CAA?0000>AO@>00698L8880000?AAA?1>@@FIAAA0040<444>002062222B<@@BDHDB00<44444>0000JEEAA0000FIAAA0000>AAA>0000NAAAN@@00?AAA?1100FI@@@0000>@>1N0088L88960000AAAC=0000AAA:40000AAEE:0000A:4:A0000AAAA?1>00O248O00000O00000000000O0000000<<0000000<<480<<0<<00044800000024888420084222480011248@@00044O44000II248CC00::O:O::00>A1240400444440400<BD8EB=00000000000";

        /// <summary>Accents are left off, and what the font does not have is a question mark.</summary>
        public static string Plain(string s)
        {
            var b = new System.Text.StringBuilder();
            foreach (char c in (s ?? "").Normalize(System.Text.NormalizationForm.FormD))
            {
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                b.Append(kLetters.IndexOf(c) >= 0 ? c : '?');
            }
            return b.Length > 28 ? b.ToString(0, 26) + ".." : b.ToString();
        }

        public static int2 TextSize(string s, int scale) => new int2(math.max(0, s.Length * 6 - 1), 9) * scale;

        /// <summary>Text with its lower left corner at a pixel. Only letters of Plain.</summary>
        public void Text(int x, int y, string s, int scale, int rgb)
        {
            for (int i = 0; i < s.Length; i++)
            {
                int g = kLetters.IndexOf(s[i]);
                if (g < 0) continue;
                for (int row = 0; row < 9; row++)
                {
                    int dots = kDots[g * 9 + row] - '0';
                    for (int col = 0; col < 5; col++)
                        if ((dots >> (4 - col) & 1) != 0)
                            for (int k = 0; k < scale * scale; k++) Set(x + (i * 6 + col) * scale + k % scale, y + (8 - row) * scale + k / scale, rgb);
                }
            }
        }

        private void Box(int4 b, int rgb)
        {
            for (int y = math.max(0, b.y); y < math.min(size, b.w); y++) for (int x = math.max(0, b.x); x < math.min(size, b.z); x++) Set(x, y, rgb);
        }

        public struct Label { public float2 at; public string text; public int rgb; }

        /// <summary>
        /// Where each label goes, as (left, bottom, right, top) in pixels: next to its mark, inside the picture, off the other labels and marks, and off
        /// the planned roads where there is room. In their order, so the important ones come first. A label that has no room anywhere gets an empty box.
        /// </summary>
        public int4[] Spread(IList<Label> labels, IList<float2[]> lines, int scale)
        {
            var boxes = new int4[labels.Count];
            var on = new List<float2>();
            foreach (var l in lines)
                for (int i = 1; i < l.Length; i++)
                {
                    float2 a = Pixel(l[i - 1]), b = Pixel(l[i]);
                    int n = (int)math.clamp(math.distance(a, b) / 6f, 1f, 400f);
                    for (int k = 0; k <= n; k++) { var q = math.lerp(a, b, k / (float)n); if (math.all(q >= 0f & q <= size)) on.Add(q); }
                }
            for (int i = 0; i < labels.Count; i++)
            {
                var c = Pixel(labels[i].at);
                int2 half = (TextSize(labels[i].text, scale) + 8) / 2;
                float best = float.MaxValue;
                foreach (float gap in new[] { 12f, 26f, 44f, 70f, 100f, 140f })
                {
                    if (best < gap) break; // further away is never better than that
                    for (int k = 0; k < 16; k++)
                    {
                        float turn = k * math.PI / 8f;
                        var d = new float2(math.cos(turn), math.sin(turn));
                        // The middle of the box so far out that its edge is the gap away from the mark.
                        float reach = math.min(half.x / math.max(1e-3f, math.abs(d.x)), half.y / math.max(1e-3f, math.abs(d.y)));
                        var m = c + d * (gap + reach);
                        var b = new int4((int)m.x - half.x, (int)m.y - half.y, (int)m.x + half.x, (int)m.y + half.y);
                        if (b.x < 1 || b.y < 1 || b.z > size - 1 || b.w > size - 1) continue;
                        bool taken = false;
                        for (int j = 0; j < i && !taken; j++) taken = b.x < boxes[j].z + 2 && b.z > boxes[j].x - 2 && b.y < boxes[j].w + 2 && b.w > boxes[j].y - 2;
                        for (int j = 0; j < labels.Count && !taken; j++) { var q = Pixel(labels[j].at); taken = q.x > b.x - 6 && q.x < b.z + 6 && q.y > b.y - 6 && q.y < b.w + 6; }
                        if (taken) continue;
                        float score = gap + (k % 4 == 0 ? 0f : 1f);
                        foreach (var q in on) if (q.x > b.x - 3 && q.x < b.z + 3 && q.y > b.y - 3 && q.y < b.w + 3) score += 4f;
                        if (score < best) { best = score; boxes[i] = b; }
                    }
                }
            }
            return boxes;
        }

        /// <summary>Names on light boxes, each with a thin line to its mark when it had to go further away.</summary>
        public void Labels(IList<Label> labels, IList<float2[]> lines, int scale = 2)
        {
            var boxes = Spread(labels, lines, scale);
            for (int i = 0; i < boxes.Length; i++)
            {
                var b = boxes[i];
                if (b.z == 0) continue;
                var c = Pixel(labels[i].at);
                var near = math.clamp(c, new float2(b.x, b.y), new float2(b.z, b.w));
                if (math.distance(c, near) > 16f) Line(new[] { World(c), World(near) }, 0f, labels[i].rgb, 1.5f);
            }
            for (int i = 0; i < boxes.Length; i++)
            {
                var b = boxes[i];
                if (b.z == 0) continue;
                Box(b, labels[i].rgb);
                Box(new int4(b.xy + 1, b.zw - 1), 0xFFFFF4);
                Text(b.x + 4, b.y + 4, labels[i].text, scale, labels[i].rgb);
            }
        }

        private float2 World(float2 pixel) => m_Min + pixel / m_Scale;

        // ---- a plan on top of the map ----

        public const int kPlanned = 0xFF00D8, kBridge = 0x00F0FF, kTunnel = 0xFFFFFF, kProblem = 0xFF1010, kBlack = 0x101010;

        /// <summary>The middle and radius of a picture with all of it.</summary>
        public static void Frame(Overlay o, out float2 centre, out float radius)
        {
            float2 lo = float.MaxValue, hi = float.MinValue;
            foreach (var p in o.lines.SelectMany(l => l.points).Concat(o.outlines.SelectMany(l => l)).Concat(o.marks.Select(m => m.at))) { lo = math.min(lo, p); hi = math.max(hi, p); }
            if (lo.x > hi.x) { centre = default; radius = 500f; return; }
            centre = (lo + hi) / 2f;
            radius = math.clamp(math.cmax(hi - lo) * 0.5f * 1.15f + 80f, 200f, 7168f); // the whole map, edge to edge
        }

        /// <summary>Planned roads, interchanges, marks and names. Each has a dark edge, so that it stands out on any ground.</summary>
        public void Plan(Overlay o)
        {
            float edge = 2.5f / m_Scale;
            foreach (var l in o.lines) if (l.kind != "problem") Line(l.points, math.max(l.width, 3f / m_Scale) + edge, kBlack);
            foreach (var l in o.lines.Where(l => l.kind == "tunnel")) Dashes(l.points, l.width, kTunnel, 3f, 8f, 5f);
            foreach (var l in o.lines.Where(l => l.kind != "tunnel" && l.kind != "problem" && l.kind != "bridge")) Line(l.points, l.width, kPlanned, 3f);
            foreach (var l in o.lines.Where(l => l.kind == "bridge")) Line(l.points, l.width, kBridge, 3f);
            foreach (var l in o.lines.Where(l => l.kind == "problem")) Line(l.points, l.width, kProblem, 4f);
            foreach (var l in o.outlines) Line(l, 0f, kBlack, 2f, true);
            foreach (var m in o.marks)
            {
                if (m.problem) { Ring(m.at, 9f, 14f, 0xFFFFFF); Ring(m.at, 10f, 13f, kProblem); }
                else { Ring(m.at, 0f, 5.5f, kBlack); Ring(m.at, 0f, 3.5f, 0xFFFFFF); }
            }
            var named = o.marks.Where(m => !string.IsNullOrEmpty(m.label)).OrderBy(m => m.problem ? 0 : 1).Select(m => new Label { at = m.at, text = Plain(m.label), rgb = m.problem ? 0xB00000 : kBlack }).ToList();
            Labels(named, o.lines.Select(l => l.points).ToList());
        }

        /// <summary>What the colours of Plan mean, for the note under the picture.</summary>
        public const string Key = "The plan is drawn on top: planned roads bright pink, bridges cyan, tunnels as white dashes, interchanges outlined in black, problem places ringed in red. Every place has its name next to it: answer with these names, not with positions read from the picture. ";
    }
}
