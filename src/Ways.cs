using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Which ends of a road network traffic can reach from which others, by the direction of the roads, and places where drivers have too little
    /// room to change lanes. No game types: it works on a plan before anything is built, and on what stands. T names a node.
    /// </summary>
    public static class Ways
    {
        /// <summary>Drivers who come in and drivers who leave cross each other's lanes on a stretch shorter than this, in metres.</summary>
        public const float kWeave = 400f;
        /// <summary>The game's drivers change lanes at the last node before a split. With less than this after it, they do so at the split.</summary>
        public const float kShort = 50f;

        /// <summary>One way along a road. A two-way road is two of these.</summary>
        public struct Link<T> { public T from, to; public float length; public Link(T from, T to, float length = 0f) { this.from = from; this.to = to; this.length = length; } }

        /// <summary>
        /// Where the network meets the rest of the world: a highway with its two carriageways, or one road. enter: traffic comes into the network at
        /// this node; leave: it goes out there. A single carriageway has only one of them.
        /// </summary>
        public sealed class End<T>
        {
            public string name;
            public bool enters, leaves;
            public T enter, leave;
            public float2 at;
        }

        /// <summary>One place where traffic cannot get from one end to another.</summary>
        public sealed class Gap { public int from, to; public string text; }

        /// <summary>The nodes that traffic reaches from these.</summary>
        public static HashSet<T> From<T>(IEnumerable<Link<T>> links, IEnumerable<T> start) => From(Next(links), start);

        private static Dictionary<T, List<T>> Next<T>(IEnumerable<Link<T>> links)
        {
            var next = new Dictionary<T, List<T>>();
            foreach (var l in links) { List<T> to; if (!next.TryGetValue(l.from, out to)) next[l.from] = to = new List<T>(); to.Add(l.to); }
            return next;
        }

        private static HashSet<T> From<T>(Dictionary<T, List<T>> next, IEnumerable<T> start)
        {
            var seen = new HashSet<T>(start);
            var todo = new Queue<T>(seen);
            while (todo.Count > 0) { List<T> to; if (next.TryGetValue(todo.Dequeue(), out to)) foreach (var n in to) if (seen.Add(n)) todo.Enqueue(n); }
            return seen;
        }

        /// <summary>Every pair of ends where traffic that comes in at the first cannot leave at the second. Empty when each reaches every other.</summary>
        public static List<Gap> Missing<T>(IEnumerable<Link<T>> links, IList<End<T>> ends)
        {
            var next = Next(links);
            var r = new List<Gap>();
            for (int i = 0; i < ends.Count; i++)
            {
                if (!ends[i].enters) continue;
                var seen = From(next, new[] { ends[i].enter });
                for (int k = 0; k < ends.Count; k++)
                    if (k != i && ends[k].leaves && !seen.Contains(ends[k].leave)) r.Add(new Gap { from = i, to = k, text = ends[i].name + " to " + ends[k].name });
            }
            return r;
        }

        /// <summary>The gaps in few words: an end that reaches nothing is one line, not one for each other end.</summary>
        public static List<string> Told<T>(IList<Gap> gaps, IList<End<T>> ends)
        {
            var r = new List<string>();
            var said = new HashSet<Gap>();
            for (int i = 0; i < ends.Count; i++)
            {
                int others = 0, sources = 0;
                for (int k = 0; k < ends.Count; k++) if (k != i) { if (ends[k].leaves) others++; if (ends[k].enters) sources++; }
                var from = gaps.Where(g => g.from == i).ToList(); var to = gaps.Where(g => g.to == i).ToList();
                if (others > 1 && from.Count == others) { r.Add(ends[i].name + " to anything"); said.UnionWith(from); }
                if (sources > 1 && to.Count == sources) { r.Add("anything to " + ends[i].name); said.UnionWith(to); }
            }
            r.AddRange(gaps.Where(g => !said.Contains(g)).Select(g => g.text));
            return r;
        }

        /// <summary>An open end of one road. away: out of the network. enters and leaves: both for a two-way road.</summary>
        public sealed class Mouth<T> { public T node; public float2 at, away; public bool enters, leaves; public string name; }

        /// <summary>The two carriageways of one highway become one end: next to each other, pointing the same way, with traffic in opposite directions.</summary>
        public static List<End<T>> Pair<T>(IList<Mouth<T>> mouths, float within = 80f)
        {
            var r = new List<End<T>>();
            var used = new HashSet<int>();
            var pairs = new List<int2>(); var far = new List<float>();
            for (int i = 0; i < mouths.Count; i++)
                for (int k = 0; k < mouths.Count; k++)
                {
                    var a = mouths[i]; var b = mouths[k];
                    if (!a.enters || a.leaves || !b.leaves || b.enters || math.dot(a.away, b.away) < 0.7f) continue;
                    float d = math.distance(a.at, b.at);
                    if (d <= within) { pairs.Add(new int2(i, k)); far.Add(d); }
                }
            foreach (int p in Enumerable.Range(0, pairs.Count).OrderBy(p => far[p]))
            {
                int i = pairs[p].x, k = pairs[p].y;
                if (used.Contains(i) || used.Contains(k)) continue;
                used.Add(i); used.Add(k);
                r.Add(new End<T> { name = mouths[i].name ?? mouths[k].name, enters = true, leaves = true, enter = mouths[i].node, leave = mouths[k].node, at = (mouths[i].at + mouths[k].at) / 2f });
            }
            for (int i = 0; i < mouths.Count; i++)
                if (!used.Contains(i)) r.Add(new End<T> { name = mouths[i].name, enters = mouths[i].enters, leaves = mouths[i].leaves, enter = mouths[i].node, leave = mouths[i].node, at = mouths[i].at });
            return r;
        }

        /// <summary>weave: traffic comes in at from and other traffic leaves at to. Otherwise the last piece before the split at to is short.</summary>
        public sealed class Spot<T> { public bool weave; public T from, to; public float length; }

        /// <summary>
        /// On one-way roads: entries with the next exit less than room metres further on, and very short pieces just before a split, where drivers
        /// change lanes too late. Shortest first. Give only the one-way links, each once.
        /// </summary>
        public static List<Spot<T>> Short<T>(IEnumerable<Link<T>> oneway, float room = kWeave, float piece = kShort)
        {
            var same = EqualityComparer<T>.Default;
            var next = new Dictionary<T, List<Link<T>>>(); var into = new Dictionary<T, List<Link<T>>>();
            foreach (var l in oneway)
            {
                List<Link<T>> a, b;
                if (!next.TryGetValue(l.from, out a)) next[l.from] = a = new List<Link<T>>();
                if (!into.TryGetValue(l.to, out b)) into[l.to] = b = new List<Link<T>>();
                a.Add(l); b.Add(l);
            }
            var r = new List<Spot<T>>();
            foreach (var n in into)
            {
                if (n.Value.Count < 2) continue; // an entry: two roads come together, and one goes on
                float length = 0f; var at = n.Key;
                List<Link<T>> on;
                while (next.TryGetValue(at, out on))
                {
                    if (on.Count > 1) { if (length > 0f) r.Add(new Spot<T> { weave = true, from = n.Key, to = at, length = length }); break; }
                    length += math.max(0.01f, on[0].length); at = on[0].to;
                    if (length >= room || same.Equals(at, n.Key) || into[at].Count > 1) break; // the next entry starts its own count
                }
            }
            foreach (var n in next)
            {
                List<Link<T>> before;
                if (n.Value.Count < 2 || !into.TryGetValue(n.Key, out before) || before.Count != 1 || before[0].length >= piece) continue;
                List<Link<T>> further;
                // Straight after an entry it is weaving, which is told already.
                if (!into.TryGetValue(before[0].from, out further) || further.Count != 1) continue;
                r.Add(new Spot<T> { from = before[0].from, to = n.Key, length = before[0].length });
            }
            return r.OrderBy(s => s.length).ToList();
        }
    }
}
