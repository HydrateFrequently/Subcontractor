using System.Collections.Generic;
using System.Linq;

namespace CityMcp
{
    /// <summary>
    /// Roads that undo has built again have new ids and new numbers. This remembers which old road each one stands for, so that undoing an
    /// older change still finds them. It only says who a road is: the place is checked by whoever asks. No game types, so it can be tested outside the game.
    /// </summary>
    internal static class Heirs
    {
        /// <summary>A road segment: its id, and the numbers the game gave it, which pieces of it keep a part of. first over last: it has none.</summary>
        public struct Id
        {
            public long id; public uint first, last;
            public bool Same(Id o) => id == o.id || first <= last && o.first <= o.last && first <= o.last && last >= o.first;
        }

        private static readonly List<KeyValuePair<Id, Id>> s_All = new List<KeyValuePair<Id, Id>>();

        /// <summary>Another city.</summary>
        public static void Clear() { lock (s_All) s_All.Clear(); }

        /// <summary>now was built in the place of old, and of all that old itself stood for.</summary>
        public static void Add(Id old, Id now)
        {
            lock (s_All)
            {
                var before = s_All.Where(x => x.Value.Same(old)).Select(x => x.Key).ToList();
                foreach (var k in before) s_All.Add(new KeyValuePair<Id, Id>(k, now));
                s_All.Add(new KeyValuePair<Id, Id>(old, now));
            }
        }

        /// <summary>True when this road, or a piece of it, was built again for old.</summary>
        public static bool Of(Id old, Id now) { lock (s_All) return s_All.Any(x => x.Value.Same(now) && x.Key.Same(old)); }
    }
}
