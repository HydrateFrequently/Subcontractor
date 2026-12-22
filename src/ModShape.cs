using System;
using System.Collections.Generic;
using System.Reflection;

namespace CityMcp
{
    /// <summary>
    /// What Subcontractor reads from the Traffic and Traffic Manager mods. They have no interface for other mods, so their own types are found
    /// by name. Everything is checked before the first use: after an update that changes one of these, the mod counts as unsupported and is left alone.
    /// </summary>
    internal sealed class ModShape
    {
        private const BindingFlags kField = BindingFlags.Public | BindingFlags.Instance;
        public readonly string assembly, title;
        private readonly Dictionary<string, (string type, string[] fields)> m_Want;

        private ModShape(string assembly, string title, Dictionary<string, (string, string[])> want) { this.assembly = assembly; this.title = title; m_Want = want; }

        public static readonly ModShape Traffic = new ModShape("Traffic", "Traffic", new Dictionary<string, (string, string[])>
        {
            ["connections"] = ("Traffic.Components.LaneConnections.ModifiedLaneConnections", new[] { "laneIndex", "edgeEntity", "modifiedConnections" }),
            ["priorities"] = ("Traffic.Components.PrioritySigns.LanePriority", new[] { "laneIndex.x", "priority", "isEnd" }),
        });

        private static readonly string[] s_Vehicles = { "PersonalCar", "Taxi", "PublicTransport", "DeliveryTruck", "Maintenance", "Ambulance", "Hearse", "GarbageTruck", "FireTruck", "Police", "PostVan", "Bicycle" };
        private static string[] Rules(params string[] more)
        {
            var l = new List<string>(more);
            foreach (var v in s_Vehicles) l.Add("m_VehicleRules.m_" + v + ".m_Option");
            return l.ToArray();
        }

        public static readonly ModShape TrafficManager = new ModShape("TrafficManager", "Traffic Manager", new Dictionary<string, (string, string[])>
        {
            ["member"] = ("TrafficManager.Components.TrafficLightMember", new[] { "m_TrafficLightGroup" }),
            ["members"] = ("TrafficManager.Components.TrafficLightMemberRef", new[] { "m_TrafficLightMember" }),
            ["phases"] = ("TrafficManager.Components.CustomPhase", new[] { "m_MinimumDuration", "m_MaximumDuration", "m_Options", "m_Name" }),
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
