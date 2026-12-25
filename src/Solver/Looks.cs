using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>
    /// A place where a ramp leaves or joins, measured on the roads as they are built. It looks good when the ramp and the road beside it meet at one
    /// height and with one slope: a sloped road that meets a level one gives an ugly surface.
    /// </summary>
    public sealed class Looks
    {
        public string ramp, host;
        public bool leaves;
        public P at;
        /// <summary>Degrees between the ramp and the road beside it: at the node, and after 30 m of the ramp.</summary>
        public double angle, later;
        /// <summary>Slopes in percent, up in the direction of the traffic, and the most by which the ramp's is another than that of the road before or after it.</summary>
        public double rampSlope, hostSlope, slopeOff;
        /// <summary>Metres between the heights at which the roads end at the node.</summary>
        public double step;
        /// <summary>Length of the ramp's piece at the node.</summary>
        public double length;

        public static List<Looks> Of(Plan plan, Pieces cut)
        {
            var r = new List<Looks>();
            foreach (var m in plan.mouths)
            {
                if (m.side == Side.On || m.ramp.level || m.host.level) continue;
                var ramp = m.leaves ? cut.bits.FirstOrDefault(b => b.track == m.ramp.name) : cut.bits.LastOrDefault(b => b.track == m.ramp.name); if (ramp == null) continue;
                int node = m.leaves ? ramp.from : ramp.to; Bit into = cut.bits.FirstOrDefault(b => b.track == m.host.name && b.to == node), on = cut.bits.FirstOrDefault(b => b.track == m.host.name && b.from == node), beside = m.leaves ? on ?? into : into ?? on;
                if (beside == null) continue;
                var ends = new List<P> { m.leaves ? ramp.a : ramp.d }; if (into != null) ends.Add(into.d); if (on != null) ends.Add(on.a);
                var j = new Looks { ramp = m.ramp.name, host = m.host.name, leaves = m.leaves, at = cut.nodes[node], length = ramp.length, step = ends.Max(p => p.y) - ends.Min(p => p.y), rampSlope = Slope(ramp, m.leaves), hostSlope = Slope(beside, beside == on) };
                foreach (var b in new[] { into, on }) if (b != null) j.slopeOff = Math.Max(j.slopeOff, Math.Abs(j.rampSlope - Slope(b, b == on)));
                double line = Heading(beside, beside == on ? 0 : 1), t = Math.Min(1, 30 / Math.Max(1, ramp.length));
                j.angle = Math.Abs(Track.Wrap(Heading(ramp, m.leaves ? 0 : 1) - line)) * 180 / Math.PI; j.later = Math.Abs(Track.Wrap(Heading(ramp, m.leaves ? t : 1 - t) - line)) * 180 / Math.PI;
                r.Add(j);
            }
            return r;
        }

        private static double Slope(Bit b, bool start) => start ? 100 * (b.b.y - b.a.y) / Math.Max(0.01, (b.b.Flat - b.a.Flat).Length) : 100 * (b.d.y - b.c.y) / Math.Max(0.01, (b.d.Flat - b.c.Flat).Length);

        private static double Heading(Bit b, double t)
        {
            double u = 1 - t; V d = (b.b.Flat - b.a.Flat) * (u * u) + (b.c.Flat - b.b.Flat) * (2 * u * t) + (b.d.Flat - b.c.Flat) * (t * t);
            return Math.Atan2(d.z, d.x);
        }
    }
}
