using System;
using Colossal.Mathematics;
using Unity.Mathematics;
using CityMcp;

static class TreesTest
{
    static int bad;
    static void Ok(string what, bool good) { Console.WriteLine((good ? "ok   " : "FAIL ") + what); if (!good) bad++; }

    static int Main()
    {
        // A straight road 16 m wide from (0,100,0) to (100,100,0); a bridge 20 m up from (0,120,50) to (100,120,50).
        var road = new Bezier4x3(new float3(0, 100, 0), new float3(33, 100, 0), new float3(66, 100, 0), new float3(100, 100, 0));
        var bridge = new Bezier4x3(new float3(0, 120, 50), new float3(33, 120, 50), new float3(66, 120, 50), new float3(100, 120, 50));
        Ok("a tree in the middle of the road is on it", TreeSpot.OnRoad(road, 16, new float3(50, 100, 0)));
        Ok("a tree 7 m to the side of a 16 m road is on it", TreeSpot.OnRoad(road, 16, new float3(50, 100, 7)));
        Ok("a tree 9 m to the side is beside it, and stays", !TreeSpot.OnRoad(road, 16, new float3(50, 100, 9)));
        Ok("a tree past the road's end stays", !TreeSpot.OnRoad(road, 16, new float3(110, 100, 0)));
        Ok("a tree 20 m below a bridge stays", !TreeSpot.OnRoad(bridge, 16, new float3(50, 100, 50)));
        Ok("a tree on a hill above a road in a cutting stays", !TreeSpot.OnRoad(road, 16, new float3(50, 110, 0)));
        Ok("a tree a little below the road, as on a low embankment, is on it", TreeSpot.OnRoad(road, 16, new float3(50, 96, 0)));
        return bad;
    }
}
