using System.Collections.Generic;
using Unity.Mathematics;

namespace CityMcp
{
    // What the parts of the highway network tools hand to each other. No game types here, so all of it is tested outside the game.

    /// <summary>Within reach metres of at, bends down to floor are fine.</summary>
    public struct Near { public float2 at; public float reach, floor; }

    /// <summary>Within half metres of at (along the line), no steeper than slope (a fraction).</summary>
    public struct Flat { public float2 at; public float half, slope; }

    /// <summary>One part of a line: straight (radius 0) or an arc. radius above 0 bends to the right (Layout.Right), below 0 to the left.</summary>
    public struct Leg { public float2 at, dir; public float length, radius; }

    /// <summary>What a road of a home-made interchange is for.</summary>
    public enum Role { None, Highway, HighwayWide, Ramp, Crossing }

    /// <summary>An interchange as roads, whoever made it: a stamp of the game or a download, one that the mod makes to measure, or a saved blueprint.</summary>
    public sealed class Design
    {
        public string name, title;
        public Layout layout;
        /// <summary>Shortest weaving stretch in metres, or null for none.</summary>
        public float? weave;
        /// <summary>Directions that it does not offer.</summary>
        public int missing;
        public float size, cost;
        public bool ring;
        /// <summary>Made to measure by the mod, not a ready-made one.</summary>
        public bool made;
        /// <summary>From Instachange, for one place only: it does not stand anywhere else.</summary>
        public bool solved;
        /// <summary>The road type and upgrades of each piece, in the order of layout.pieces. The game side knows the type of this.</summary>
        public object roads;
    }

    /// <summary>
    /// An open road end that another road can go on from, on the map. leave: traffic leaves the interchange there; enter: it comes in. The same
    /// place for a two-way road. dir: away from the interchange. key: the game's nodes (Entity of leave, Entity of enter) when they exist already.
    /// </summary>
    public sealed class Mouth
    {
        public float3 leave, enter;
        public float2 dir;
        public bool highway, pair;
        public int lanes;
        public object keyLeave, keyEnter;
        public float2 At => (leave.xz + enter.xz) / 2f;
        public float Y => (leave.y + enter.y) / 2f;
        public float Gap => math.distance(leave.xz, enter.xz);
    }

    /// <summary>What map_image draws on top of the map for a plan. kind: road, bridge, tunnel or problem.</summary>
    public sealed class Overlay
    {
        public sealed class Line { public float2[] points; public string kind; public float width; }
        public sealed class Mark { public float2 at; public string label; public bool problem; }
        public readonly List<Line> lines = new List<Line>();
        /// <summary>Closed outlines, such as of interchanges.</summary>
        public readonly List<float2[]> outlines = new List<float2[]>();
        public readonly List<Mark> marks = new List<Mark>();
    }
}
