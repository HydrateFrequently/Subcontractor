using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Where a road that goes over others is cut into pieces, so that no pillar stands on a road below. The game puts the pillars of an
    /// elevated road at its nodes (NetSubObjects placed at the edge ends or the node), and a road that the mod builds keeps the nodes the
    /// mod gives it. Evenly spaced nodes put pillars on the highway below (R's run on 2026-12-24: every ramp of the loop was refused
    /// where it crossed a carriageway or an earlier ramp). So the order is: the line, every road it crosses with its full width, the
    /// places where a pillar can stand (beside a road, or between two carriageways when there is room), the cuts there, and only then the
    /// heights. No game types, so it is tested outside the game.
    /// </summary>
    internal static class Pillars
    {
        /// <summary>Room left between a pillar and the edge of a road below.</summary>
        public const float kMargin = 1.5f;
        /// <summary>A long zone that begins this near an end of the line is where it joins a road, not a crossing.</summary>
        public const float kEnd = 30f;

        /// <summary>A stretch of the line where no node may stand, because a pillar there would stand on the road below.</summary>
        public sealed class Zone { public float from, to; public string what; public float2 at; }

        /// <summary>A crossing as it is told: what is crossed, where, the span over it and where its two pillars stand.</summary>
        public sealed class Span { public string what; public float2 at, a, b; public float length; }

        /// <summary>
        /// The zones of a line: places where a pillar under one of the carriageways (side: metres from the middle to each, 0 for one)
        /// would come nearer than kMargin to a road. pillar: half the width of the road type's pillar. skip: roads that do not count at a
        /// place, such as the one it joins at its end.
        /// </summary>
        public static List<Zone> Zones(Layout.Route route, IList<Fit.Road> roads, float side, float pillar, Func<Fit.Road, float, float2, bool> skip = null)
        {
            var r = new List<Zone>();
            if (pillar <= 0f || roads.Count == 0) return r;
            float step = 1f;
            var offsets = side > 0.5f ? new[] { -side, side } : new[] { 0f };
            Zone open = null; Fit.Road last = null;
            var lo = new float2(float.MaxValue); var hi = new float2(float.MinValue);
            for (float s = 0f; s <= route.Length + 0.01f; s += step)
            {
                float2 d; var c = route.At(s, out d);
                Fit.Road hit = null; float2 where = default;
                foreach (var o in offsets)
                {
                    var p = c + Layout.Right(d) * o;
                    foreach (var road in roads)
                    {
                        float reach = road.width / 2f + pillar + kMargin;
                        if (!Near(road, p, reach)) continue;
                        if (Colossal.Mathematics.MathUtils.Distance(road.curve.xz, p, out float t) >= reach) continue;
                        if (skip != null && skip(road, s, p)) continue;
                        hit = road; where = p; break;
                    }
                    if (hit != null) break;
                }
                if (hit != null)
                {
                    if (open == null || s - open.to > step * 1.5f) { open = new Zone { from = s, to = s, what = Name(hit), at = where }; r.Add(open); }
                    else { open.to = s; if (hit != last && !open.what.Contains(Name(hit))) open.what += " and " + Name(hit); }
                    last = hit;
                }
            }
            // A zone reaches half a step further on both sides than its last samples.
            foreach (var z in r) { z.from = math.max(0f, z.from - step / 2f); z.to = math.min(route.Length, z.to + step / 2f); }
            return r;
        }

        private static string Name(Fit.Road r) => r.name == null ? r.id ?? "a road" : r.id == null ? r.name : $"{r.name} {r.id}";

        private static bool Near(Fit.Road r, float2 p, float reach)
        {
            var c = r.curve;
            float2 lo = math.min(math.min(c.a.xz, c.b.xz), math.min(c.c.xz, c.d.xz)) - reach, hi = math.max(math.max(c.a.xz, c.b.xz), math.max(c.c.xz, c.d.xz)) + reach;
            return math.all(p >= lo & p <= hi);
        }

        /// <summary>
        /// The nodes of the line in metres along it, none in a zone. along: the usual ones, which stay where no zone needs them moved (they
        /// hold the places where the line's arcs meet). length: of the line. most: the usual longest piece. span: the longest piece the game
        /// builds as a bridge. shortest: the shortest piece it builds. A zone at an end of the line does not count: that node is given.
        /// Null with failed set when a zone is longer than span: then no pillar place works there.
        /// </summary>
        public static float[] Place(float[] along, float length, List<Zone> zones, float most, float span, float shortest, out Zone failed, out List<Zone> crossed, bool middle = false)
        {
            failed = null; crossed = new List<Zone>();
            var inner = zones.Where(z => z.to > 0.5f && z.from < length - 0.5f).OrderBy(z => z.from).ToList();
            if (inner.Count == 0) return along;
            if (middle) return Middle(along, length, inner, most, span, shortest, out failed, out crossed);
            // Zones that touch or nearly touch are one: there is no room for a pillar between them.
            var merged = new List<Zone>();
            foreach (var z in inner)
            {
                var prev = merged.Count > 0 ? merged[merged.Count - 1] : null;
                if (prev != null && z.from - prev.to < 0.5f) { prev.to = math.max(prev.to, z.to); if (!prev.what.Contains(z.what)) prev.what += " and " + z.what; }
                else merged.Add(new Zone { from = z.from, to = z.to, what = z.what, at = z.at });
            }
            // A zone at an end: the node there is given, so the first pillar place is the far side of the zone.
            var pins = new List<float>();
            foreach (var z in merged)
            {
                float a = z.from <= 0.5f ? 0f : z.from - 0.25f, b = z.to >= length - 0.5f ? length : z.to + 0.25f;
                if (b - a > span)
                {
                    // Long beside a road at an end of the line: that is where it joins a highway or runs out of an interchange on the
                    // ground, with no bridge to hold up there. The heights still keep it off that road.
                    if (z.from <= kEnd || z.to >= length - kEnd) continue;
                    failed = z; return null;
                }
                crossed.Add(z);
                pins.Add(a); pins.Add(b);
            }
            pins = pins.Distinct().OrderBy(x => x).ToList();
            // Two pillar places closer than the shortest piece become one between them, when that place is free: the gap between two
            // carriageways keeps both spans shorter than one over both. When it is not free, the one span over both must do.
            for (int i = 0; i + 1 < pins.Count; i++)
            {
                if (pins[i + 1] - pins[i] >= shortest) continue;
                float mid = (pins[i] + pins[i + 1]) / 2f;
                bool free = !merged.Any(z => mid > z.from && mid < z.to);
                int left = i - 1, right = i + 2;
                float before = left >= 0 ? pins[left] : 0f, after = right < pins.Count ? pins[right] : length;
                if (free && mid - before <= span && after - mid <= span && pins[i] > 0f && pins[i + 1] < length) { pins[i] = mid; pins.RemoveAt(i + 1); i--; }
                else if (pins[i] > 0f && pins[i + 1] < length)
                {
                    // Drop the one that is not needed for a span within the limit.
                    if (pins[i + 1] - before <= span) { pins.RemoveAt(i); i--; }
                    else if (after - pins[i] <= span) { pins.RemoveAt(i + 1); i--; }
                }
            }
            // The usual nodes that are not in a zone and not too close to a pillar place stay; then long pieces get nodes between.
            Func<float, bool> Free = x => !merged.Any(z => x > z.from && x < z.to);
            var nodes = new List<float> { 0f, length };
            nodes.AddRange(pins.Where(x => x > 0f && x < length));
            foreach (var x in along) if (x > 0f && x < length && Free(x) && nodes.All(n => math.abs(n - x) >= shortest)) nodes.Add(x);
            nodes = nodes.Distinct().OrderBy(x => x).ToList();
            var r = new List<float> { nodes[0] };
            for (int i = 0; i + 1 < nodes.Count; i++)
            {
                float a = nodes[i], b = nodes[i + 1];
                bool over = merged.Any(z => z.from >= a - 0.3f && z.to <= b + 0.3f);
                if (!over && b - a > most)
                {
                    int k = (int)math.ceil((b - a) / most - 0.01f);
                    for (int j = 1; j < k; j++) { float x = a + (b - a) * j / k; if (Free(x)) r.Add(x); }
                }
                r.Add(b);
            }
            return r.ToArray();
        }

        /// <summary>
        /// A road type with its pillars in the middle of each piece and none at the nodes (GeometryFlags.MiddlePillars): as the game's own
        /// tool does (CourseSplitSystem.CheckHeightRange), a node in the middle of each crossing, and the pieces on either side long enough
        /// that their middles are clear of every road below.
        /// </summary>
        private static float[] Middle(float[] along, float length, List<Zone> zones, float most, float span, float shortest, out Zone failed, out List<Zone> crossed)
        {
            failed = null; crossed = zones.ToList();
            Func<float, bool> Free = x => !zones.Any(z => x > z.from && x < z.to);
            var pins = new List<float> { 0f };
            foreach (var z in zones) { float c = (z.from + z.to) / 2f; if (c > shortest && length - c > shortest && c - pins[pins.Count - 1] >= shortest) pins.Add(c); }
            pins.Add(length);
            var r = new List<float> { 0f };
            for (int i = 0; i + 1 < pins.Count; i++)
            {
                float a = pins[i], b = pins[i + 1]; bool done = false;
                for (int k = math.max(1, (int)math.ceil((b - a) / most - 0.01f)); k <= math.max(1, (int)math.ceil((b - a) / most - 0.01f)) + 4 && !done; k++)
                {
                    if ((b - a) / k > span || (b - a) / k < shortest && k > 1) continue;
                    if (!Enumerable.Range(0, k).All(j => Free(a + (b - a) * (j + 0.5f) / k))) continue;
                    for (int j = 1; j <= k; j++) r.Add(a + (b - a) * j / k);
                    done = true;
                }
                if (!done) { failed = zones.FirstOrDefault(z => z.to >= a && z.from <= b) ?? zones[0]; return null; }
            }
            return r.ToArray();
        }

        /// <summary>For the answer: each crossing with its span and the places of its two pillars.</summary>
        public static List<Span> Told(Layout.Route route, float[] along, List<Zone> crossed)
        {
            var r = new List<Span>();
            foreach (var z in crossed)
            {
                float a = along.Where(x => x <= z.from + 0.3f).DefaultIfEmpty(0f).Max(), b = along.Where(x => x >= z.to - 0.3f).DefaultIfEmpty(route.Length).Min();
                float2 d1;
                r.Add(new Span { what = z.what, at = z.at, a = route.At(a, out d1), b = route.At(b, out d1), length = b - a });
            }
            return r;
        }
    }
}
