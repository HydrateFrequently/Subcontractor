using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>A post of a pillar as the game is expected to put it.</summary>
    public sealed class Post
    {
        /// <summary>The road that it carries, and the height of that road there.</summary>
        public string track;
        public P at;
        /// <summary>In the middle of a piece that is too long for a bridge, which the game cuts itself.</summary>
        public bool between;
        /// <summary>The road below that is nearest to it, how high that is above the land, and how many metres are between its edge and the post: under 0 it stands on the road.</summary>
        public string on;
        public double low, room = 99;
        public override string ToString() => FormattableString.Invariant($"{track} at {at.Flat}{(between ? ", between two nodes" : "")}, {-room:0.0} m on {on}");
    }

    /// <summary>
    /// Where the game will put the posts of the finished pieces: under each node of a bridge, and wherever it cuts a piece itself because that is longer
    /// than a bridge piece may be. On rc7 (2026-12-25) the second kind were the pillars on roads: 125 m of bridge became two pieces of 62 m.
    /// </summary>
    public static class PostList
    {
        /// <summary>What the game lets a piece be longer than its limit.</summary>
        public const double kSlack = 0.1;
        /// <summary>Half of a post.</summary>
        private const double kPost = 1.5;

        /// <summary>In how many equal pieces the game cuts a bridge of this length.</summary>
        public static int Cuts(double length, double bridge) => Math.Max(1, (int)Math.Ceiling((length - kSlack) / bridge));

        public static List<Post> Of(Pieces cut)
        {
            var plan = cut.plan; var r = new List<Post>(); var ends = new Dictionary<int, List<Tuple<Bit, bool>>>();
            foreach (var b in cut.bits)
                foreach (bool start in new[] { true, false }) { int n = start ? b.from : b.to; if (!ends.TryGetValue(n, out var l)) ends[n] = l = new List<Tuple<Bit, bool>>(); l.Add(Tuple.Create(b, start)); }
            var lines = cut.bits.Select(b => Enumerable.Range(0, (int)Math.Ceiling(b.length / 3) + 1).Select(i => { double t = i / Math.Ceiling(b.length / 3); return new P(b.At(t), b.Height(t)); }).ToArray()).ToList();
            foreach (var e in ends)
            {
                var node = cut.nodes[e.Key]; if (node.y - plan.Ground(node.Flat) <= Pieces.kHigh) continue; int first = r.Count;
                // Which of the roads there gives the pillar its shape is the game's choice: the posts of all of them.
                foreach (var x in e.Value.Where(x => !x.Item1.ring))
                {
                    var b = x.Item1; V way = x.Item2 ? b.b.Flat - b.a.Flat : b.d.Flat - b.c.Flat;
                    Add(r, plan, b, node, Math.Atan2(way.z, way.x), false, first);
                }
            }
            foreach (var b in cut.bits)
            {
                int n = Cuts(b.Run(), plan.limits.bridge); if (n < 2) continue; double run = b.Run(), gone = 0, high = 0; for (int i = 0; i <= 8; i++) high = Math.Max(high, b.Height(i / 8.0) - plan.Ground(b.At(i / 8.0)));
                if (high <= Pieces.kHigh) continue; V was = b.a.Flat; int next = 1;
                for (int i = 1; i <= 200 && next < n; i++)
                {
                    double t = i / 200.0; V q = b.At(t); gone += (q - was).Length; if (gone < run * next / n) { was = q; continue; }
                    double y = b.Height(t); V way = q - was; was = q; next++;
                    if (y - plan.Ground(q) > Pieces.kHigh) Add(r, plan, b, new P(q, y), Math.Atan2(way.z, way.x), true, r.Count);
                }
            }
            foreach (var p in r)
                for (int j = 0; j < cut.bits.Count; j++)
                {
                    var b = cut.bits[j]; double half = b.width / 2 + kPost;
                    foreach (var q in lines[j])
                    {
                        if (q.y > p.at.y - 4) continue; double room = (q.Flat - p.at.Flat).Length - half; if (room >= p.room) continue;
                        p.room = room; p.on = b.track; p.low = q.y - plan.Ground(q.Flat);
                    }
                }
            return r;
        }

        private static void Add(List<Post> to, Plan plan, Bit b, P at, double heading, bool between, int first)
        {
            double off = plan.limits.Post(b);
            foreach (double x in off == 0 ? new[] { 0.0 } : new[] { -off, off })
            {
                V q = at.Flat + V.Right(heading) * x; if (to.Skip(first).Any(p => (p.at.Flat - q).Length < 0.5)) continue;
                to.Add(new Post { track = b.track, at = new P(q, at.y), between = between });
            }
        }
    }
}
