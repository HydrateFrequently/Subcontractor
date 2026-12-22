using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Unity.Entities;

namespace CityMcp
{
    /// <summary>
    /// Reads what the Traffic and Traffic Manager mods keep on roads and junctions. Both are optional and nothing here depends on their files.
    /// When one is missing, or not as expected, the rest works on without it. Main thread only.
    /// </summary>
    internal sealed class OtherMod
    {
        public static readonly OtherMod Traffic = new OtherMod(ModShape.Traffic), Manager = new OtherMod(ModShape.TrafficManager);

        private readonly ModShape m_Shape;
        private Dictionary<string, Type> m_Types;
        private bool m_Looked;
        private OtherMod(ModShape s) { m_Shape = s; }

        /// <summary>"off", "on" or "unsupported version".</summary>
        public string State { get; private set; } = "off";
        public bool On { get { Look(); return m_Types != null; } }

        private void Look()
        {
            if (m_Looked) return;
            m_Looked = true;
            var a = AppDomain.CurrentDomain.GetAssemblies().LastOrDefault(x => x.GetName().Name == m_Shape.assembly);
            if (a == null) return;
            try { m_Types = m_Shape.Find(a); State = "on"; }
            catch (Exception e) { Fail(e); }
        }

        private void Fail(Exception e)
        {
            m_Types = null;
            State = "unsupported version";
            Mod.log.Warn($"{m_Shape.title} is not as expected and is left alone: {(e as TargetInvocationException)?.InnerException?.Message ?? e.Message}");
        }

        private static object One<T>(Entity e) where T : unmanaged, IComponentData => City.EM.GetComponentData<T>(e);
        private static List<object> Rows<T>(Entity e) where T : unmanaged, IBufferElementData
        {
            var l = new List<object>();
            foreach (var r in City.EM.GetBuffer<T>(e, true)) l.Add(r);
            return l;
        }

        private object Call(string method, string what, Entity e)
        {
            if (!On || !City.EM.Exists(e)) return null;
            try
            {
                var t = m_Types[what];
                if (!City.EM.HasComponent(e, ComponentType.ReadOnly(t))) return null;
                return typeof(OtherMod).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(t).Invoke(null, new object[] { e });
            }
            catch (Exception x) { Fail(x); return null; }
        }

        /// <summary>The mod's data on an entity, or null.</summary>
        public object Data(string what, Entity e) => Call(nameof(One), what, e);
        public List<object> List(string what, Entity e) => (List<object>)Call(nameof(Rows), what, e) ?? new List<object>();

        public static JObject States()
        {
            Traffic.Look(); Manager.Look();
            return new JObject { ["traffic"] = Traffic.State, ["traffic_manager"] = Manager.State };
        }
    }
}
