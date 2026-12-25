using System;
using System.Collections.Generic;
using System.Linq;

namespace CityMcp
{
    /// <summary>
    /// What the interchange batch tries in the test city, one question to solve_interchange each, made from the types that Instachange lists.
    /// </summary>
    internal sealed class BenchCase
    {
        public sealed class Leg { public double heading, gap; }
        /// <summary>A type as Instachange describes it. least and most: the angles that it can have.</summary>
        public sealed class Type { public string name, junction; public double least, most; public List<Size> settings = new List<Size>(); }
        /// <summary>from: where the search begins, which can be above the least that may be asked for.</summary>
        public sealed class Size { public string name; public double from, most; }

        /// <summary>group: what it is about, cases of one group are told together. type: "" for the solver's choice.</summary>
        public string group, name, junction, type;
        /// <summary>The crossing angle as the solver counts it, bends (0 straight, above 0 to the left), and the gap between the two directions, 0 for the usual one.</summary>
        public double angle = 90, bend, secondBend, gap;
        public int lanes = 3;
        public readonly List<Leg> legs = new List<Leg>();
        public readonly SortedDictionary<string, double> settings = new SortedDictionary<string, double>();
        /// <summary>Really built, looked at and undone. Otherwise only checked by the game, as a preview.</summary>
        public bool build;
        /// <summary>At the end of what the type can do: no answer from the solver is no fault.</summary>
        public bool edge;
        /// <summary>What Instachange does when nobody says anything.</summary>
        public const int kTries = 120;
        public int Tries => build ? kTries : kTries / 2;

        /// <summary>The compass direction of the second road, seen from the crossing, when the first one runs north. left: traffic keeps left, which Instachange solves in a mirror.</summary>
        public double Second(bool left) => junction == "highway_ends" != left ? 180 - angle : angle;

        private static BenchCase Of(string group, Type r, string name = null) => new BenchCase { group = group, type = r.name, name = name ?? r.name, junction = r.junction };
        private BenchCase With(string setting, double v) { settings[setting] = v; name += FormattableString.Invariant($", {setting} {v:0.##}"); return this; }
        private BenchCase At(double a) { angle = a; name += FormattableString.Invariant($", {a:0.#} degrees"); return this; }
        private BenchCase Bent(double r) { bend = r; name += FormattableString.Invariant($", bend of {r:0} m"); return this; }
        private BenchCase Lanes(int n) { lanes = n; name += FormattableString.Invariant($", {n} lanes"); return this; }
        private BenchCase Leg_(double heading, double g) { legs.Add(new Leg { heading = heading, gap = g }); name += FormattableString.Invariant($", {g:0} m apart towards {heading:0}"); return this; }
        private BenchCase Built() { build = true; return this; }

        /// <summary>Every type once, for land that is not level.</summary>
        public static List<BenchCase> Hills(List<Type> all) => all.Select(t => Of("Hills", t)).ToList();

        /// <summary>The most telling ones first, for a run that is stopped early.</summary>
        public static List<BenchCase> All(List<Type> all)
        {
            var r = new List<BenchCase>(); Func<string, Type> T = n => all.First(x => x.name == n);
            Type diamond = T("Diamond"), clover = T("Cloverstack"), trumpet = T("Trumpet");
            // The joints, built: one ramp each, two lanes that split and ramps that merge, askew, and on a bend.
            r.Add(Of("Joints", diamond).Built());
            r.Add(Of("Joints", clover).Built());
            r.Add(Of("Joints", clover).At(75).Built());
            r.Add(Of("Joints", trumpet).Bent(900).Built());
            // A long flyover, for the pillars.
            r.Add(Of("Joints", T("Stack")).Built());
            // Some of them built too, for close pictures: where it starts to look bad only a person can say.
            foreach (double a in new[] { 4.0, 6, 8, 10, 12, 15, 20, 25 }) { var c = Of("Joint angle", diamond, "Diamond").With("joint_angle", a); r.Add(a == 8 || a == 12 || a == 20 || a == 25 ? c.Built() : c); }
            foreach (double l in new[] { 12.0, 20, 30, 45, 60 }) r.Add(Of("Joint length", diamond, "Diamond").With("joint_length", l));
            foreach (double a in new[] { 6.0, 20 }) foreach (double l in new[] { 15.0, 60 }) r.Add(Of("Joint angle and length", diamond, "Diamond").With("joint_angle", a).With("joint_length", l));
            foreach (double l in new[] { 40.0, 80, 200 }) r.Add(Of("Extra lane", diamond, "Diamond").With("extra_lane", l));
            for (int n = 2; n <= 5; n++) { r.Add(Of("Lanes", diamond, "Diamond").Lanes(n)); r.Add(Of("Lanes", clover, "Cloverstack").Lanes(n)); }
            // Each leg with a gap of its own.
            var legs = Of("Gap of each leg", trumpet).Leg_(0, 60).Leg_(180, 18).Leg_(90, 40).Built(); r.Add(legs);
            r.Add(Of("Gap of each leg", clover).Leg_(0, 50).Leg_(180, 18).Leg_(90, 18).Leg_(270, 70));
            foreach (double g in new[] { 18.0, 32, 45 }) foreach (var t in new[] { diamond, trumpet, clover }) { var c = Of("Gap", t); c.gap = g; c.name += FormattableString.Invariant($", {g:0} m apart"); r.Add(c); }
            // Askew, the pillars in the middle of its bridge come close to the highway: with the usual gap (under Angles) and with a wider one.
            foreach (double a in new[] { 70.0, 80 }) { var c = Of("Gap", T("Single point (SPUI)")).At(a); c.gap = 32; c.name += ", 32 m apart"; r.Add(c); }
            // Every type: built once, then over its angles and on bends.
            foreach (var t in all) if (t != diamond && t != clover && t.name != "Stack") r.Add(Of("Types", t).Built());
            foreach (var t in all) foreach (double a in new[] { t.least, (t.least + 90) / 2, (t.most + 90) / 2, t.most }) r.Add(Of("Angles", t).At(a));
            foreach (var t in all) foreach (double b in t.name == "Pinavia" ? new[] { 2500.0, -2500 } : new[] { 900.0, -900 }) r.Add(Of("Bends", t).Bent(b));
            // Each size of each type at its least and its most.
            foreach (var t in all) foreach (var k in t.settings) if (k.most > k.from) foreach (double v in new[] { k.from, k.most }) { var c = Of("Sizes", t).With(k.name, v); c.edge = true; r.Add(c); }
            return r;
        }
    }
}
