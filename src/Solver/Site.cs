using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>A highway: its middle line with distance 0 at the interchange, and what its two carriageways are like.</summary>
    public sealed class Highway
    {
        public Track middle;
        public int lanes = 3;
        /// <summary>From the middle of one carriageway to the middle of the other.</summary>
        public double gap = 24;
        /// <summary>The same where its legs end, the one it runs to and the one it comes from, or 0 for no change: what should join there may lie wider or closer.</summary>
        public double ahead, behind;
        /// <summary>It is there already and keeps its heights.</summary>
        public bool stays;
        /// <summary>Highways that are there and that its legs run into, at most one for each leg. See Stumps.</summary>
        public readonly List<Stump> stumps = new List<Stump>();
        public static Highway Bent(string name, V at, double heading, double radius = 0, double half = 1500, int lanes = 3, double gap = 24) => new Highway { middle = Track.Arc(name, at, heading, radius, half), lanes = lanes, gap = gap };
    }

    /// <summary>One thing that can be set: a number, or a range to look in. Metres, degrees or counts, as people say them.</summary>
    public sealed class Knob
    {
        public string name, about;
        public double from, to, usual;
        /// <summary>Only whole numbers: a choice, not a size.</summary>
        public bool whole;
        /// <summary>The bend of a turn at a junction: the least radius of ramps is not for it.</summary>
        public bool street;
        /// <summary>The smallest value that may be asked for, where the search itself does not go that low.</summary>
        public double least;
        public Knob(string name, double from, double usual, double to, string about) { this.name = name; this.from = from; this.usual = usual; this.to = to; this.about = about; least = from; }
    }

    /// <summary>The place, and everything that was asked for.</summary>
    public sealed class Site
    {
        public Highway a, b;
        /// <summary>The road that crosses or ends at the highway, for the types with a normal road.</summary>
        public Track road;
        public double roadWidth = 16;
        public Limits limits = new Limits();
        public Func<V, double> land;
        /// <summary>The land as roads would like it, or null for as it is. See Grade.</summary>
        public Func<V, double> graded;
        /// <summary>Railways and roads that pass through without joining. They keep their place and height.</summary>
        public readonly List<Track> through = new List<Track>();
        /// <summary>An outline that ramps should stay inside, and whether they must.</summary>
        public V[] inside;
        public bool mustStayInside;
        /// <summary>Values that were given: name to a value, or to a range.</summary>
        public readonly Dictionary<string, double[]> given = new Dictionary<string, double[]>();
        public int tries = 160, seed = 1;
        public double flow = 1, size = 1, height = 1;

        /// <summary>From the first highway's direction to the right, to the second one's: 90 crosses it squarely.</summary>
        public double Angle { get { a.middle.At(0, out double x); double y; if (b != null) b.middle.At(0, out y); else road.At(0, out y); return ((x - y) % (2 * Math.PI) + 2 * Math.PI) % (2 * Math.PI); } }

        /// <summary>The same place with slopes that are only taken when nothing fits with the usual ones, or null when other slopes were asked for.</summary>
        public Site Steeper()
        {
            var usual = new Limits(); if (limits.rampSlope != usual.rampSlope || limits.highwaySlope != usual.highwaySlope) return null;
            var r = (Site)MemberwiseClone(); r.limits = limits.Copy(); r.limits.rampSlope = 0.09; r.limits.highwaySlope = 0.06; r.limits.roadSlope = Math.Max(limits.roadSlope, 0.08); r.graded = null; return r;
        }

        /// <summary>The leg that lies in a direction from the crossing ends with another gap. Gives its highway, or null when none goes there.</summary>
        public Highway Leg(double heading, double gap)
        {
            Highway best = null; bool on = false; double near = 0.7; // 45 degrees
            foreach (var h in new[] { a, b }) foreach (int way in new[] { 1, -1 })
            {
                if (h == null || h == b && way > 0 && ends) continue;
                var v = h.middle.At(way * 400, out _) - h.middle.At(0, out _); double c = v.Dot(V.Along(heading)) / v.Length; if (c > near) { near = c; best = h; on = way > 0; }
            }
            if (best == null) return null;
            if (on) best.ahead = gap; else best.behind = gap; return best;
        }
        /// <summary>The second highway comes from behind and ends at the first.</summary>
        public bool ends;

        /// <summary>The two carriageways of a highway, each in the direction of its traffic.</summary>
        public Track[] Carriageways(Highway h, Plan plan, double rank)
        {
            var r = new[] { h.middle.Beside(h.middle.name + "+", h.gap / 2, false), h.middle.Beside(h.middle.name + "-", -h.gap / 2, true) };
            foreach (var t in r) { t.kind = Kind.Main; t.lanes = h.lanes; t.width = limits.Width(h.lanes); if (h.stays && t.y != null) t.floor = t.y.ToArray(); else t.y = null; plan.Add(t, rank); }
            return r;
        }

        /// <summary>The same place in a mirror: how a place with traffic on the left looks to the solver, which knows only the right.</summary>
        public Site Mirrored()
        {
            var r = new Site { a = Mirrored(a), b = Mirrored(b), road = road?.Mirrored(), roadWidth = roadWidth, limits = limits, mustStayInside = mustStayInside, ends = ends, tries = tries, seed = seed, flow = flow, size = size, height = height };
            if (land != null) { var l = land; r.land = v => l(new V(-v.x, v.z)); }
            foreach (var t in through) r.through.Add(t.Mirrored());
            foreach (var g in given) r.given[g.Key] = g.Value;
            r.inside = inside?.Select(v => new V(-v.x, v.z)).ToArray();
            return r;
        }
        private static Highway Mirrored(Highway h)
        {
            if (h == null) return null; var r = new Highway { middle = h.middle.Mirrored(), lanes = h.lanes, gap = h.gap, ahead = h.ahead, behind = h.behind, stays = h.stays };
            foreach (var s in h.stumps) r.stumps.Add(s.Mirrored()); return r;
        }

        public Plan Begin(string type)
        {
            var p = new Plan(limits) { type = type, land = land, graded = graded };
            foreach (var t in through) { var c = t.Part(t.first, t.Last); c.kind = Kind.Fixed; p.tracks.Add(c); }
            return p;
        }
    }

    /// <summary>A way to build an interchange: what it is called, what can be set, and how its roads run for given values.</summary>
    public sealed class Recipe
    {
        public string name, about;
        /// <summary>cross: two highways. end: the second highway ends at the first. road: a normal road crosses.</summary>
        public string joins;
        public double least = 60, most = 120;
        public Knob[] knobs = new Knob[0];
        public Func<Site, Func<string, double>, Built> build;
        /// <summary>Directions it leaves out on purpose.</summary>
        public int missing;
        public bool weaves;
        /// <summary>Its crossings on one level cannot be cut into roads yet, so it is only drawn.</summary>
        public bool drawn;
    }

    /// <summary>A plan, or why there is none.</summary>
    public struct Built
    {
        public Plan plan; public string why;
        public static implicit operator Built(Plan p) => new Built { plan = p };
        public static implicit operator Built(string why) => new Built { why = why };
    }
}
