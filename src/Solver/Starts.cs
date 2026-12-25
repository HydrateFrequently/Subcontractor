using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RampSolver
{
    /// <summary>
    /// Sizes that gave the best layout of a type at an angle on flat ground, found outside the game with 900 tries each (2026-12-25: two straight highways with
    /// three lanes and a gap of 24 m, or five lanes where that is noted). Good places are rare for these types: from random starts a Turbine came out 600 to 1,770 m wide. The search begins with
    /// these and goes on from there, so other places, bends and wishes still get their own answer.
    /// </summary>
    internal static class Starts
    {
        private static readonly string[] s_All =
        {
            "Cloverstack|60|loop_radius=70.4,loop_stretch=0.8,outer_radius=227.7,flyover_radius=203.8,flyover_lead=211.8,swing=7.2,swing_radius=291.2,split=122.4,corners=0",
            "Cloverstack|75|loop_radius=90,loop_stretch=0,outer_radius=216.7,flyover_radius=196,flyover_lead=117.7,swing=1.5,swing_radius=192.5,split=147.5,corners=0",
            "Cloverstack|90|loop_radius=89.5,loop_stretch=28.2,outer_radius=216.2,flyover_radius=190.2,flyover_lead=28.6,swing=7.3,swing_radius=298.3,split=157.8,corners=1",
            "Cloverstack|90|loop_radius=56,loop_stretch=64.6,outer_radius=231.6,flyover_radius=270.8,flyover_lead=218.2,swing=17.4,swing_radius=218.4,split=146.6,corners=0", // five lanes
            "Cloverstack|105|loop_radius=73,loop_stretch=0,outer_radius=207.9,flyover_radius=174.3,flyover_lead=85.9,swing=10.9,swing_radius=262.5,split=99.3,corners=0",
            "Cloverstack|120|loop_radius=90,loop_stretch=0,outer_radius=216.9,flyover_radius=158.3,flyover_lead=207,swing=6.6,swing_radius=337.9,split=132.7,corners=1",
            "Stack|60|outer_radius=247.9,flyover_radius=181.3,flyover_lead=177.8,swing=6.9,swing_radius=347.1,split=101.6",
            "Stack|75|outer_radius=254.6,flyover_radius=163.7,flyover_lead=278.5,swing=0.7,swing_radius=314.8,split=183.5",
            "Stack|90|outer_radius=126.3,flyover_radius=169.8,flyover_lead=257.8,swing=0,swing_radius=295.2,split=190",
            "Stack|105|outer_radius=199,flyover_radius=161.1,flyover_lead=261.6,swing=0,swing_radius=169.8,split=153",
            "Stack|120|outer_radius=194.9,flyover_radius=181.1,flyover_lead=173.2,swing=4.9,swing_radius=360,split=76.8",
            "Turbine|60|outer_radius=260,sweep_radius=157.9,sweep_lead=105.1,swing=26.1,swing_radius=254.5,split=95.9",
            "Turbine|75|outer_radius=177.1,sweep_radius=185.2,sweep_lead=37.5,swing=30.3,swing_radius=320.1,split=143.3",
            "Turbine|90|outer_radius=231.5,sweep_radius=117.9,sweep_lead=183.9,swing=20,swing_radius=301.9,split=116.3",
            "Turbine|105|outer_radius=189.8,sweep_radius=236.4,sweep_lead=17.9,swing=20,swing_radius=273.8,split=163.2",
            "Turbine|120|outer_radius=260,sweep_radius=200.5,sweep_lead=1.3,swing=20,swing_radius=290.2,split=108.2",
            "Three flyovers and a loop|60|loop_radius=80.1,loop_stretch=0,outer_radius=225.5,flyover_radius=177.3,flyover_lead=182.4,swing=5.9,swing_radius=282.2,split=170.8,corners=1",
            "Three flyovers and a loop|75|loop_radius=90,loop_stretch=11.3,outer_radius=240.6,flyover_radius=164.3,flyover_lead=250,swing=0,swing_radius=237.8,split=157.9,corners=0",
            "Three flyovers and a loop|90|loop_radius=90,loop_stretch=49.8,outer_radius=163.7,flyover_radius=206,flyover_lead=0.8,swing=8.1,swing_radius=334.1,split=154,corners=3",
            "Three flyovers and a loop|105|loop_radius=51.1,loop_stretch=0.8,outer_radius=214.1,flyover_radius=146.3,flyover_lead=215,swing=0,swing_radius=360,split=128.5,corners=3",
            "Three flyovers and a loop|120|loop_radius=90,loop_stretch=0,outer_radius=136.5,flyover_radius=176.1,flyover_lead=212.8,swing=0,swing_radius=219.1,split=150.6,corners=3",
        };

        /// <summary>Values for the sizes of a type, those for the nearest angle first. skip: so many of the nearest are left out, for another variant.</summary>
        public static List<double[]> For(string type, double angle, Knob[] knobs, int skip)
        {
            var all = s_All.Select(l => l.Split('|')).Where(l => l[0] == type).OrderBy(l => Math.Abs(double.Parse(l[1], CultureInfo.InvariantCulture) - angle)).Select(l => l[2].Split(',').Select(p => p.Split('=')).ToDictionary(p => p[0], p => double.Parse(p[1], CultureInfo.InvariantCulture))).ToList();
            return all.Skip(skip % (all.Count + 1)).Select(v => knobs.Select(k => v.TryGetValue(k.name, out double x) ? Math.Max(k.from, Math.Min(k.to, x)) : k.usual).ToArray()).ToList();
        }
    }
}
