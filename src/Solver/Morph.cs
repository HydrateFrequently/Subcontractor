using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>
    /// The picture of a plan while it is being worked out: each road as a few places, which move over to those of the next plan instead of jumping.
    /// Roads that are new appear, and those that are gone fade.
    /// </summary>
    public sealed class Morph
    {
        public const int Places = 25;
        public sealed class Line { public string name; public Kind kind; public double width, seen; internal double wants; public readonly P[] at = new P[Places]; internal readonly P[] to = new P[Places]; }
        public readonly List<Line> lines = new List<Line>();
        /// <summary>Seconds in which most of a change is done.</summary>
        public double pace = 0.35;

        public void Show(Plan plan, bool mirrored = false)
        {
            foreach (var l in lines) l.wants = 0;
            if (plan == null) return;
            foreach (var t in plan.tracks)
            {
                if (t.kind == Kind.Fixed) continue;
                var l = lines.FirstOrDefault(x => x.name == t.name); bool fresh = l == null;
                if (fresh) lines.Add(l = new Line { name = t.name });
                l.kind = t.kind; l.width = t.width; l.wants = 1;
                for (int i = 0; i < Places; i++) { double s = t.first + t.Length * i / (Places - 1); var p = t.At(s, out _); l.to[i] = new P(mirrored ? new V(-p.x, p.z) : p, t.y == null ? 0 : t.Height(s)); if (fresh) l.at[i] = l.to[i]; }
            }
        }

        /// <summary>Moves on by so many seconds. False when nothing is left to draw.</summary>
        public bool Step(double seconds)
        {
            double f = 1 - Math.Exp(-Math.Max(0, Math.Min(seconds, 0.2)) / pace);
            foreach (var l in lines)
            {
                l.seen += (l.wants - l.seen) * f;
                if (l.wants > 0) for (int i = 0; i < Places; i++) { P a = l.at[i], b = l.to[i]; l.at[i] = new P(new V(a.x + (b.x - a.x) * f, a.z + (b.z - a.z) * f), a.y + (b.y - a.y) * f); }
            }
            lines.RemoveAll(l => l.wants == 0 && l.seen < 0.02);
            return lines.Count > 0;
        }
    }
}
