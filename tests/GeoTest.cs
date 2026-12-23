using System;
using CityMcp;

public static class GeoTest
{
    private static int s_Bad;

    private static void Near(string what, double got, double want)
    {
        if (Math.Abs(got - want) < 1e-6) return;
        s_Bad++;
        Console.WriteLine($"FAIL {what}: {got}, expected {want}");
    }

    public static int Main()
    {
        var north = new Geo.V(0, 1);
        var east = new Geo.V(1, 0);

        // Left of north is west, left of east is north.
        Near("left of north x", Geo.Left(north).x, -1); Near("left of north z", Geo.Left(north).z, 0);
        Near("left of east x", Geo.Left(east).x, 0); Near("left of east z", Geo.Left(east).z, 1);

        // 80 m on along a road that runs east, 30 m to its left (north), from 100,200.
        var p = Geo.Relative(new Geo.V(100, 200), east, 80, 30);
        Near("relative x", p.x, 180); Near("relative z", p.z, 230);
        p = Geo.Relative(new Geo.V(100, 200), north, 0, -12); // 12 m to the right of a road that runs north: east
        Near("right x", p.x, 112); Near("right z", p.z, 200);

        // A quarter circle: leaves north, ends to the north-east, arrives going east.
        if (!Geo.ArcEnd(new Geo.V(0, 0), north, new Geo.V(50, 50), out var a)) { s_Bad++; Console.WriteLine("FAIL quarter arc"); }
        Near("quarter arc x", a.x, 1); Near("quarter arc z", a.z, 0);
        // Straight on: arrives in the same direction.
        Geo.ArcEnd(new Geo.V(0, 0), north, new Geo.V(0, 70), out a);
        Near("straight x", a.x, 0); Near("straight z", a.z, 1);
        // A half circle: the end lies to the side, the arc arrives going back.
        Geo.ArcEnd(new Geo.V(0, 0), north, new Geo.V(60, 0), out a);
        Near("half circle x", a.x, 0); Near("half circle z", a.z, -1);
        // The length of the leaving direction does not matter.
        Geo.ArcEnd(new Geo.V(0, 0), new Geo.V(0, 25), new Geo.V(50, 50), out a);
        Near("long direction x", a.x, 1);
        // No arc between a place and itself, or without a direction.
        if (Geo.ArcEnd(new Geo.V(3, 3), north, new Geo.V(3, 3), out a)) { s_Bad++; Console.WriteLine("FAIL arc to the same place"); }
        if (Geo.ArcEnd(new Geo.V(0, 0), new Geo.V(0, 0), new Geo.V(3, 3), out a)) { s_Bad++; Console.WriteLine("FAIL arc without a direction"); }

        Near("angle 90", Geo.Angle(north, east), 90);
        Near("angle 0", Geo.Angle(north, new Geo.V(0, 9)), 0);
        Near("angle 180", Geo.Angle(north, new Geo.V(0, -2)), 180);
        Near("angle of nothing", Geo.Angle(north, new Geo.V(0, 0)), 0);

        // 0 to 100 m at 10 m: 11 trees. 95 m: the game's count rounds to 11 too. 4 m at 10 m: one at the start only.
        Near("row 100", Geo.RowCount(new Geo.V(0, 0), new Geo.V(100, 0), 10), 11);
        Near("row 95", Geo.RowCount(new Geo.V(0, 0), new Geo.V(95, 0), 10), 11);
        Near("row 4", Geo.RowCount(new Geo.V(0, 0), new Geo.V(4, 0), 10), 1);

        // Even slope: 0 to 300 m from 10 up to 40, with a fixed 20 at 200 m in between.
        var y = Geo.EvenHeights(new double[] { 0, 100, 200, 250, 300 }, new double?[] { 10, null, 20, null, 40 });
        Near("ramp 100", y[1], 15); Near("ramp 200", y[2], 20); Near("ramp 250", y[3], 30); Near("ramp 300", y[4], 40);
        Near("steepest", Geo.Steepest(new double[] { 0, 100, 200, 250, 300 }, y), 20);
        y = Geo.EvenHeights(new double[] { 0, 0, 50 }, new double?[] { 5, null, 5 });
        Near("two points at one place", y[1], 5);

        // A quarter circle of radius 100: the well-known 55.23.
        Near("arc handle", Math.Round(Geo.ArcHandle(100, Math.PI / 2), 2), 55.23);

        // The compass: degrees clockwise from north, with x east and z north, as the agent's coordinates and map images have it.
        Near("compass north", Geo.Heading(0, 1), 0); Near("compass east", Geo.Heading(1, 0), 90); Near("compass south", Geo.Heading(0, -1), 180);
        foreach (var w in new[] { (0.0, 1.0, "N"), (0.275, 0.275, "NE"), (1, 0.1, "E"), (1, -1, "SE"), (0, -1, "S"), (-1, -1, "SW"), (-1, 0, "W"), (-1, 1, "NW"), (-0.1, 1, "N") })
            if (Geo.Point(w.Item1, w.Item2) != w.Item3) { s_Bad++; Console.WriteLine($"FAIL compass point {w}: {Geo.Point(w.Item1, w.Item2)}"); }
        Near("compass west", Geo.Heading(-1, 0), 270); Near("compass north-west", Geo.Heading(-5, 5), 315); Near("compass just before north", Geo.Heading(-0.001, 1), 0);

        Console.WriteLine(s_Bad == 0 ? "geo ok" : $"geo: {s_Bad} failed");
        return s_Bad == 0 ? 0 : 1;
    }
}
