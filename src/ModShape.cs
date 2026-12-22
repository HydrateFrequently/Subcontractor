using System;
using System.Collections.Generic;
using System.Reflection;

namespace CityMcp
{
    /// <summary>
    /// What Subcontractor reads and changes in the Traffic and Traffic Manager mods. They have no interface for other mods, so their own types are found
    /// by name. Everything is checked before the first use: after an update that changes one of these, the mod counts as unsupported and is left alone.
    /// </summary>
    internal sealed class ModShape
    {
        private const BindingFlags kField = BindingFlags.Public | BindingFlags.Instance, kStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        public readonly string assembly, title;
        private readonly Dictionary<string, (string type, string[] fields)> m_Want;

        private ModShape(string assembly, string title, Dictionary<string, (string, string[])> want) { this.assembly = assembly; this.title = title; m_Want = want; }

        public static readonly ModShape Traffic = new ModShape("Traffic", "Traffic", new Dictionary<string, (string, string[])>
        {
            ["connections"] = ("Traffic.Components.LaneConnections.ModifiedLaneConnections", new[] { "laneIndex", "carriagewayAndGroup", "lanePosition", "edgeEntity", "modifiedConnections" }),
            ["generated"] = ("Traffic.Components.LaneConnections.GeneratedConnection", new[] { "sourceEntity", "targetEntity", "laneIndexMap", "carriagewayAndGroupIndexMap", "lanePositionMap", "method", "isUnsafe" }),
            ["owner"] = ("Traffic.Components.DataOwner", new[] { "entity" }),
            ["has_connections"] = ("Traffic.Components.ModifiedConnections", new string[0]),
            ["priorities"] = ("Traffic.Components.PrioritySigns.LanePriority", new[] { "laneIndex.x", "priority", "isEnd" }),
            ["has_priorities"] = ("Traffic.Components.ModifiedPriorities", new string[0]),
            ["defaults"] = ("Traffic.Systems.ModDefaultsSystem", new[] { "static FakePrefabRef" }),
        });

        private static readonly string[] s_Vehicles = { "PersonalCar", "Taxi", "PublicTransport", "DeliveryTruck", "Maintenance", "Ambulance", "Hearse", "GarbageTruck", "FireTruck", "Police", "PostVan", "Bicycle" };
        private static string[] Rules(params string[] more)
        {
            var l = new List<string>(more);
            foreach (var v in s_Vehicles) l.Add("m_VehicleRules.m_" + v + ".m_Option");
            return l.ToArray();
        }

        /// <summary>Directions as Traffic Manager keeps them for one road. Slight turns count as straight.</summary>
        public static readonly string[] Turns = { "Straight", "Left", "Right", "UTurnLeft", "UTurnRight" };
        private static string[] Masks(params string[] more)
        {
            var l = new List<string>(more) { "m_Edge", "m_GroupMasks.m_Pedestrian.m_GroupMask" };
            foreach (var t in Turns) { l.Add("m_GroupMasks.m_Car.m_" + t + ".m_GroupMask"); l.Add("m_GroupMasks.m_Track.m_" + t + ".m_GroupMask"); }
            return l.ToArray();
        }

        public static readonly ModShape TrafficManager = new ModShape("TrafficManager", "Traffic Manager", new Dictionary<string, (string, string[])>
        {
            ["group"] = ("TrafficManager.Components.TrafficLightGroup", new[] { "m_Options" }),
            ["edges"] = ("TrafficManager.Components.NodeEdgeGroupMasks", Masks("m_Options")),
            ["lanes"] = ("TrafficManager.Components.NodeSubLaneGroupMasks", Masks("m_SubLane")),
            ["reprocess"] = ("TrafficManager.Systems.Pathfind.ReprocessMarkSystem", new[] { "property Reprocess" }),
            ["mod"] = ("TrafficManager.Mod", new[] { "static s_Settings" }),
            ["settings"] = ("TrafficManager.Settings", new[] { "property EnableConcurrentBusBoarding" }),
            ["member"] = ("TrafficManager.Components.TrafficLightMember", new[] { "m_TrafficLightGroup" }),
            ["members"] = ("TrafficManager.Components.TrafficLightMemberRef", new[] { "m_TrafficLightMember" }),
            ["phases"] = ("TrafficManager.Components.CustomPhase", new[] { "m_MinimumDuration", "m_MaximumDuration", "m_Options", "m_Name", "m_TargetDurationMultiplier", "m_TurnsSinceLastRunExponent", "m_CarLaneOccupiedMultiplier", "m_TrackLaneOccupiedMultiplier", "m_PedestrianLaneOccupiedMultiplier", "m_WeightedWaitingMultiplier" }),
            ["speed"] = ("TrafficManager.Components.LaneRules", new[] { "m_Options", "m_SpeedLimit" }),
            ["master"] = ("TrafficManager.Components.MasterLaneRules", Rules()),
            ["slave"] = ("TrafficManager.Components.SlaveLaneRules", Rules("m_Options")),
        });

        /// <summary>The types by their short names here. Throws with the first thing that is missing.</summary>
        public Dictionary<string, Type> Find(Assembly a)
        {
            var found = new Dictionary<string, Type>();
            foreach (var w in m_Want)
            {
                var t = a.GetType(w.Value.type) ?? throw new MissingMemberException("no type " + w.Value.type);
                foreach (var path in w.Value.fields)
                {
                    int cut = path.IndexOf(' ');
                    if (cut > 0)
                    {
                        string name = path.Substring(cut + 1);
                        if (path[0] == 's' ? t.GetField(name, kStatic) == null : t.GetProperty(name, kField)?.CanWrite != true) throw new MissingMemberException("no " + path + " in " + w.Value.type);
                        continue;
                    }
                    var at = t;
                    foreach (var f in path.Split('.')) at = (at.GetField(f, kField) ?? throw new MissingMemberException("no field " + path + " in " + w.Value.type)).FieldType;
                }
                found[w.Key] = t;
            }
            return found;
        }

        /// <summary>A field, or a field of a field.</summary>
        public static object Get(object o, string path)
        {
            foreach (var f in path.Split('.')) o = o.GetType().GetField(f, kField).GetValue(o);
            return o;
        }

        public static object Static(Type t, string name) => t.GetField(name, kStatic).GetValue(null);

        /// <summary>Changes a field, or a field of a field, of a boxed struct. Numbers become the type of the field.</summary>
        public static void Set(object o, string path, object value)
        {
            int dot = path.IndexOf('.');
            var f = o.GetType().GetField(dot < 0 ? path : path.Substring(0, dot), kField);
            if (dot < 0) f.SetValue(o, f.FieldType.IsEnum ? value is string s ? Enum.Parse(f.FieldType, s) : Enum.ToObject(f.FieldType, value) : value is IConvertible && f.FieldType.IsPrimitive ? Convert.ChangeType(value, f.FieldType) : value);
            else { var inner = f.GetValue(o); Set(inner, path.Substring(dot + 1), value); f.SetValue(o, inner); }
        }

        /// <summary>What the mod itself counts or remembers while the city runs. It says nothing about the settings.</summary>
        private static readonly HashSet<string> s_Running = new HashSet<string> { "m_Count", "m_TurnsSinceLastRun", "m_CarLaneOccupied", "m_TrackLaneOccupied", "m_PedestrianLaneOccupied", "m_WeightedWaiting", "m_Priority", "modifiedConnections" };

        /// <summary>All settings in a struct as text, to see whether something changed.</summary>
        public static string Text(object o)
        {
            if (o == null) return "-";
            var t = o.GetType();
            if (t.IsPrimitive || t.IsEnum || t.Name.StartsWith("FixedString")) return Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture);
            var b = new System.Text.StringBuilder("(");
            foreach (var f in t.GetFields(kField)) if (!s_Running.Contains(f.Name)) b.Append(Text(f.GetValue(o))).Append(' ');
            return b.Append(')').ToString();
        }

        public static bool Vehicle(ref string name)
        {
            foreach (var v in s_Vehicles) if (v.Equals(name.Replace("_", ""), StringComparison.OrdinalIgnoreCase)) { name = v; return true; }
            return false;
        }
        public static string Vehicles => string.Join(", ", s_Vehicles);

        /// <summary>Which vehicles a lane prefers, forbids or disallows, as the mod names it. Vehicles without a rule are left out.</summary>
        public static Dictionary<string, string> VehicleRules(object rules)
        {
            var d = new Dictionary<string, string>();
            foreach (var v in s_Vehicles)
            {
                string s = Get(rules, "m_VehicleRules.m_" + v + ".m_Option").ToString();
                if (s != "None") d[v] = s.ToLowerInvariant();
            }
            return d;
        }
    }
}
