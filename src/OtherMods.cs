using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Unity.Entities;

namespace CityMcp
{
    /// <summary>
    /// Reads and changes what the Traffic and Traffic Manager mods keep on roads and junctions. Both are optional and nothing here depends on their files.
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

        private static void Write<T>(Entity e, object v) where T : unmanaged, IComponentData { var em = City.EM; if (em.HasComponent<T>(e)) em.SetComponentData(e, (T)v); else em.AddComponentData(e, (T)v); }
        private static void WriteRows<T>(Entity e, List<object> rows) where T : unmanaged, IBufferElementData
        {
            var em = City.EM;
            var b = em.HasBuffer<T>(e) ? em.GetBuffer<T>(e) : em.AddBuffer<T>(e);
            b.Clear();
            foreach (var r in rows) b.Add((T)r);
        }

        /// <summary>Like reading, but a failure stops the tool call: a change must not be lost without a word.</summary>
        private T Must<T>(Func<T> f)
        {
            Need();
            try { return f(); }
            catch (ToolError) { throw; }
            catch (Exception x) { Fail(x); throw new ToolError($"The {m_Shape.title} mod did not work as expected, and is left alone from now on. The change may be incomplete: check it with get_lanes."); }
        }

        public void Need()
        {
            if (!On) throw new ToolError(State == "off" ? $"This needs the {m_Shape.title} mod, which is not turned on. The player can add it in the game's mod list." : $"This version of the {m_Shape.title} mod is not supported yet.");
        }

        public Type Kind(string what) => Must(() => m_Types[what]);
        public object New(string what) => Must(() => Activator.CreateInstance(m_Types[what]));
        public void Put(string what, Entity e, object v) => Must<object>(() => typeof(OtherMod).GetMethod(nameof(Write), BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(m_Types[what]).Invoke(null, new[] { e, v }));
        public void PutRows(string what, Entity e, List<object> rows) => Must<object>(() => typeof(OtherMod).GetMethod(nameof(WriteRows), BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(m_Types[what]).Invoke(null, new object[] { e, rows }));
        public bool Has(string what, Entity e) => On && City.EM.Exists(e) && City.EM.HasComponent(e, ComponentType.ReadOnly(m_Types[what]));
        /// <summary>For marks without data.</summary>
        public void Mark(string what, Entity e) => Must(() => City.EM.AddComponent(e, ComponentType.ReadWrite(m_Types[what])));
        public void Drop(string what, Entity e) => Must(() => Has(what, e) && City.EM.RemoveComponent(e, ComponentType.ReadWrite(m_Types[what])));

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
