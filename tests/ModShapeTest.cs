using System;
using System.IO;
using System.Linq;
using System.Reflection;
using CityMcp;

/// <summary>Do the installed Traffic and Traffic Manager mods still have what Subcontractor reads and writes? Arguments: the game's Managed folder, then the mods' DLLs.</summary>
static class ModShapeTest
{
    static int Main(string[] a)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => { var f = Path.Combine(a[0], new AssemblyName(e.Name).Name + ".dll"); return File.Exists(f) ? Assembly.LoadFrom(f) : null; };
        int bad = 0;
        foreach (var shape in new[] { ModShape.Traffic, ModShape.TrafficManager })
        {
            var file = a.Skip(1).LastOrDefault(f => Path.GetFileNameWithoutExtension(f) == shape.assembly);
            if (file == null) { Console.WriteLine("skip " + shape.title + " is not installed"); continue; }
            try
            {
                var types = shape.Find(Assembly.LoadFrom(file));
                foreach (var name in new[] { "master", "slave" })
                {
                    if (!types.TryGetValue(name, out var t)) continue;
                    if (ModShape.VehicleRules(Activator.CreateInstance(t)).Count != 0) throw new Exception("an empty " + name + " rule is not empty");
                    if (Set(t, 1)["Taxi"] == Set(t, 2)["Taxi"]) throw new Exception(name + " rules look the same");
                }
                // Everything that a change writes, with the names it uses.
                Action<string, string, object> write = (kind, path, value) =>
                {
                    var o = Activator.CreateInstance(types[kind]);
                    string before = ModShape.Text(o);
                    ModShape.Set(o, path, value);
                    if (ModShape.Text(o) == before) throw new Exception("writing " + path + " of " + kind + " changed nothing");
                };
                if (shape == ModShape.Traffic)
                {
                    foreach (var p in new[] { "RightOfWay", "Yield", "Stop" }) write("priorities", "priority", p);
                    write("connections", "laneIndex", 3); write("generated", "method", 0x4012); write("generated", "isUnsafe", true);
                    foreach (var f in new[] { "connections laneIndex Int32", "connections carriagewayAndGroup int2", "connections lanePosition float3", "connections edgeEntity Entity", "connections modifiedConnections Entity",
                        "generated sourceEntity Entity", "generated targetEntity Entity", "generated laneIndexMap int2", "generated carriagewayAndGroupIndexMap int4", "generated lanePositionMap float3x2", "owner entity Entity", "priorities laneIndex int3", "priorities isEnd Boolean" })
                    {
                        var w = f.Split(' ');
                        if (types[w[0]].GetField(w[1]).FieldType.Name != w[2]) throw new Exception(f + " has another type");
                    }
                }
                else
                {
                    foreach (var kind in new[] { "master", "slave" })
                        foreach (var rule in new[] { "Prefer", "Forbidden", "Disallow" }) write(kind, "m_VehicleRules.m_DeliveryTruck.m_Option", rule);
                    write("slave", "m_Options", "KeepInLane"); write("speed", "m_Options", "ResetToDefault"); write("speed", "m_SpeedLimit", 27.7f);
                    foreach (var kind in new[] { "edges", "lanes" })
                    {
                        foreach (var t in ModShape.Turns) { write(kind, "m_GroupMasks.m_Car.m_" + t + ".m_GroupMask", 0x8000); write(kind, "m_GroupMasks.m_Track.m_" + t + ".m_GroupMask", 1); }
                        write(kind, "m_GroupMasks.m_Pedestrian.m_GroupMask", 5);
                    }
                    write("edges", "m_Options", 1); write("phases", "m_Options", 1); write("phases", "m_MinimumDuration", 3); write("phases", "m_WeightedWaitingMultiplier", 2f); write("group", "m_Options", 1);
                    if (types["phases"].GetField("m_Name").FieldType.Name != "FixedString64Bytes") throw new Exception("the phase name has another type");
                }
                Console.WriteLine("ok " + shape.title);
            }
            catch (Exception e) { bad++; Console.WriteLine("FAIL " + shape.title + ": " + e.Message); }
        }
        return bad;
    }

    static System.Collections.Generic.Dictionary<string, string> Set(Type t, byte v)
    {
        var rules = Activator.CreateInstance(t); var f = t.GetField("m_VehicleRules"); var all = f.GetValue(rules);
        var g = all.GetType().GetField("m_Taxi"); var rule = g.GetValue(all); var o = rule.GetType().GetField("m_Option");
        o.SetValue(rule, Enum.ToObject(o.FieldType, v)); g.SetValue(all, rule); f.SetValue(rules, all);
        return ModShape.VehicleRules(rules);
    }
}
