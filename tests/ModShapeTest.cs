using System;
using System.IO;
using System.Linq;
using System.Reflection;
using CityMcp;

/// <summary>Do the installed Traffic and Traffic Manager mods still have what Subcontractor reads? Arguments: the game's Managed folder, then the mods' DLLs.</summary>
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
