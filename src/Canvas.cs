using System;
using System.Collections.Generic;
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
    }
}
