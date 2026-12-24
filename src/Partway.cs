using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// A ramp that leaves or joins a highway partway, as the owner builds them and as the game's own interchanges have them: a stretch with
    /// one lane more, and where the highway goes back to its old number of lanes, the outer lane runs straight on as the ramp. No angle at the
    /// joint, so nothing folds. The ramp then runs beside the highway until it is clear of it. No game types, so it is tested outside the game.
    /// </summary>
    internal static class Partway
    {
        public const float kLane = 4f, kExtra = 140f, kBeside = 100f, kLongest = 150f, kShortest = 30f, kClear = 2f;

        /// <summary>
        /// How far along the highway other places for a joint are tried, the nearest first. The game cuts a road into pieces where it goes into
        /// or out of a cutting or onto a bridge (CourseSplitSystem.CheckHeightRange), and refuses a joint with such a cut in the about 60 m
        /// before the two roads are apart. A place a few tens of metres on often has none, so the steps are small.
        /// </summary>
        public static readonly float[] Shifts = new[] { 20f, 40f, 60f, 80f, 100f, 120f, 140f, 160f, 200f, 250f, 300f, 450f }.SelectMany(x => new[] { x, -x }).ToArray();
        /// <summary>So many of them are asked of the game, a fraction of a second each.</summary>
        public const int kAsk = 14;

        /// <summary>One carriageway as a line in the direction of its traffic, made of the segments that are there.</summary>
        public sealed class Strip
        {
            public readonly List<Bezier4x3> curves = new List<Bezier4x3>();
            public readonly List<float> starts = new List<float> { 0f };
            public float Length => starts[starts.Count - 1];
            public void Add(Bezier4x3 c) { curves.Add(c); starts.Add(Length + MathUtils.Length(c.xz)); }
            public float3 At(float s, out float2 dir)
            {
                int i = 0; while (i < curves.Count - 1 && s > starts[i + 1]) i++;
                var c = curves[i];
                float want = math.clamp(s - starts[i], 0f, starts[i + 1] - starts[i]), lo = 0f, hi = 1f;
                for (int k = 0; k < 18; k++) { float m = (lo + hi) / 2f; if (MathUtils.Length(c.xz, new Bounds1(0f, m)) < want) lo = m; else hi = m; }
                float t = (lo + hi) / 2f;
                dir = Layout.Tangent(c, t);
                return MathUtils.Position(c, t);
            }
        }

        /// <summary>
        /// The game's kind of height above the ground at one side of a road (CourseSplitSystem.GetElevationType): 0 near the ground, 1 from half
        /// the elevation limit up, 2 from the whole limit up; -1, -2, -3 below it at half, one and three times the limit.
        /// </summary>
        public static int HeightKind(float above, float lift) =>
            (above >= lift * 0.5f ? 1 : 0) + (above >= lift ? 1 : 0) + (above <= -lift * 0.5f ? -1 : 0) + (above <= -lift ? -1 : 0) + (above <= -lift * 3f ? -1 : 0);

        /// <summary>
        /// Null, or where the game would cut the highway between from and to because one of its sides changes its kind of height above the ground
        /// there (CourseSplitSystem.CheckHeightRange, which also drops changes shorter than the road is wide). A joint with such a cut in the
        /// stretch where ramp and highway are one surface is refused with InvalidShape (standard test, 2026-12-24: all 15 places on a highway
        /// 0 to 17 m above the ground). ground: the height of the land at a point.
        /// </summary>
        public static string Cut(Strip strip, float from, float to, float width, float lift, Func<float2, float> ground)
        {
            if (lift <= 0f || ground == null) return null;
            float lo = math.max(0f, math.min(from, to)), hi = math.min(strip.Length, math.max(from, to));
            var kinds = new List<int2>(); var above = new List<float>(); var where = new List<float3>();
            for (float x = lo; x <= hi + 0.01f; x += 4f)
            {
                float2 d; var p = strip.At(x, out d); float2 side = Layout.Right(d) * (width / 2f);
                float l = p.y - ground(p.xz - side), r = p.y - ground(p.xz + side);
                kinds.Add(new int2(HeightKind(l, lift), HeightKind(r, lift))); above.Add(math.min(l, r)); where.Add(p);
            }
            int keep = math.max(1, (int)math.ceil(width / 4f)); // a change that holds for less than the road's width does not count
            var runs = new List<(int2 kind, int first, int count)>();
            for (int i = 0; i < kinds.Count; i++)
                if (runs.Count > 0 && runs[runs.Count - 1].kind.Equals(kinds[i])) { var r = runs[runs.Count - 1]; runs[runs.Count - 1] = (r.kind, r.first, r.count + 1); }
                else runs.Add((kinds[i], i, 1));
            for (int i = 1; i + 1 < runs.Count; i++)
                if (runs[i].count < keep) { var r = runs[i - 1]; runs[i - 1] = (r.kind, r.first, r.count + runs[i].count); runs.RemoveAt(i); i--; if (i + 1 < runs.Count && runs[i + 1].kind.Equals(runs[i].kind)) { r = runs[i]; runs[i] = (r.kind, r.first, r.count + runs[i + 1].count); runs.RemoveAt(i + 1); } }
            if (runs.Count > 1)
            {
                int at = runs[1].first;
                return $"the highway goes onto a bridge or into a cutting there (at {where[at].x:0},{where[at].z:0}, {above[at]:0} m above the ground), and the game does not join a ramp at such a place";
            }
            return null;
        }

        /// <summary>lanes: 0 for the ramp, otherwise how many. first and last: it begins or ends on the node where the replaced highway began or ended.</summary>
        public sealed class Piece { public Bezier4x3 curve; public float3 a, b; public int lanes; public bool first, last; }

        public sealed class Joint
        {
            public List<Piece> pieces = new List<Piece>();
            /// <summary>Where the highway changes from road to bridge or cutting near the joint (Cut), or null: such places are tried last.</summary>
            public string cut;
            /// <summary>Where the ramp goes on by itself, and the direction of its traffic there.</summary>
            public float3 at;
            public float2 dir;
            public float extra;
            public string why;
        }

        /// <summary>
        /// strip: whole segments, all of them replaced. s: where the ramp parts from the highway or meets it. leaves: traffic goes off here.
        /// more: there is a road type with ramp lanes more. hand: 1 where traffic keeps right.
        /// </summary>
        public static Joint Make(Strip strip, float s, bool leaves, int lanes, int ramp, bool more, float hand, float width, float rampWidth)
        {
            var j = new Joint();
            float way = leaves ? 1f : -1f; // from the joint to where the ramp is by itself
            float far = more ? s - way * kExtra : s, beside = s + way * kBeside;
            if (more && math.min(far, strip.Length - far) < kShortest) far = far < strip.Length / 2f ? 0f : strip.Length; // near a node: begin there
            j.extra = math.abs(s - far);
            if (math.min(s, beside) < 0f || math.max(s, beside) > strip.Length || more && j.extra < 80f || s < kShortest || strip.Length - s < kShortest) { j.why = "there is not enough highway without a junction"; return j; }

            float big = more ? ramp * kLane / 2f : 0f, off = (more ? lanes + ramp : lanes - ramp) * kLane / 2f, clear = math.max(off + 1f, (width + rampWidth) / 2f + kClear);
            Func<float, float, float3> At = (x, o) => { float2 d; var p = strip.At(x, out d); p.xz += Layout.Right(d) * o * hand; return p; };
            Func<float, float2> Dir = x => { float2 d; strip.At(x, out d); return d; };
            // The node is in the middle of the ends that meet there.
            Func<float, float3> Node = x => more && x == s ? At(x, (big + off) / 3f) : more && x == far && far > 0f && far < strip.Length ? At(x, big / 2f) : At(x, 0f);

            var cuts = new List<float> { 0f };
            // Beside the ramp the highway is one piece until the two are apart: the game makes the joint one surface up to there (about 60 m),
            // and refused shorter pieces with InvalidShape (standard test, 2026-12-24).
            float near = math.min(s, beside), apart = math.max(s, beside);
            foreach (float x in strip.starts.Concat(new[] { s, far }).OrderBy(x => x))
            {
                bool must = x == s || x == far || x == strip.Length;
                float last = cuts[cuts.Count - 1];
                if (x - last < 0.5f || !must && (x > near && x < apart || x - last < kShortest || math.abs(x - s) < kShortest || math.abs(x - far) < kShortest || strip.Length - x < kShortest)) continue;
                int n = math.max(1, (int)math.ceil((x - last) / kLongest - 0.01f));
                for (int i = 1; i <= n; i++) cuts.Add(i == n ? x : last + (x - last) * i / n);
            }
            for (int i = 0; i + 1 < cuts.Count; i++)
            {
                float x = cuts[i], z = cuts[i + 1], mid = (x + z) / 2f;
                bool wide = more && mid > math.min(s, far) && mid < math.max(s, far);
                float o = wide ? big : 0f;
                j.pieces.Add(new Piece { curve = Layout.Join(At(x, o), Dir(x), At(z, o), Dir(z)), a = Node(x), b = Node(z), lanes = wide ? lanes + ramp : lanes, first = i == 0, last = i + 2 == cuts.Count });
            }
            // The ramp beside the highway. Without a lane more it parts from the outer lane at a small angle, as in the game's smaller ones.
            float turn = more ? 0f : math.radians(6f) * way * hand;
            Func<float2, float2> Turn = d => d * math.cos(turn) + Layout.Right(d) * math.sin(turn);
            var at = At(s, off); var end = At(beside, clear);
            var r = leaves ? Layout.Join(at, Turn(Dir(s)), end, Dir(beside)) : Layout.Join(end, Dir(beside), at, Turn(Dir(s)));
            j.pieces.Add(new Piece { curve = r, a = leaves ? Node(s) : end, b = leaves ? end : Node(s) });
            j.at = end; j.dir = Dir(beside);
            return j;
        }
    }
}
