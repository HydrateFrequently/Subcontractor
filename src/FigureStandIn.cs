using System.Collections.Generic;
using Game.Common;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;

namespace CityMcp
{
    /// <summary>
    /// The still protest figure of an earlier test build (2026-12-22, given up for the fake protesters) was a sub-object of the office, so a
    /// city saved with that build holds it. Its prefab names are kept, with a sign's mesh, so that such a city loads without a missing asset;
    /// in a loaded city any such figure is taken away (Deleted, the game's way; the office lets go of it in SubObjectReferencesSystem).
    /// </summary>
    public static partial class Signs
    {
        private static readonly string[] OldFigures = { "Subcontractor.ProtestFigureA", "Subcontractor.ProtestFigureB", "Subcontractor.ProtestFigure" };
        private static readonly List<StaticObjectPrefab> s_StandIns = new List<StaticObjectPrefab>();
        private static bool s_FiguresCleared;

        private static void FigureStandIn(PrefabSystem ps)
        {
            if (Protest.Count == 0) return;
            foreach (var name in OldFigures)
            {
                var o = PrefabBase.Create<StaticObjectPrefab>(name);
                o.m_Meshes = Protest[0].m_Meshes;
                if (ps.AddPrefab(o)) s_StandIns.Add(o);
            }
        }

        /// <summary>Once per loaded city: figures of the old build are taken away.</summary>
        private static void ClearOldFigures(EntityManager em)
        {
            if (s_FiguresCleared) return;
            s_FiguresCleared = true;
            if (s_StandIns.Count == 0) return;
            var ps = City.Sys<PrefabSystem>();
            var kinds = new HashSet<Entity>();
            foreach (var p in s_StandIns) if (ps.TryGetEntity(p, out var pe)) kinds.Add(pe);
            var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Game.Objects.Object>() }, None = new[] { ComponentType.ReadOnly<Deleted>() } });
            int n = 0;
            using (var es = q.ToEntityArray(Allocator.Temp))
                foreach (var e in es)
                    if (kinds.Contains(em.GetComponentData<PrefabRef>(e).m_Prefab)) { em.AddComponent<Deleted>(e); n++; }
            q.Dispose();
            if (n > 0) Mod.log.Info($"Protest figures of the earlier test build: {n} taken away from this city");
        }
    }
}
