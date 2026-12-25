using System;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Says how much height a refused crossing lacks. The game only says NotEnoughClearance, so the agent raised its bridge a little at a
    /// time (four rounds for two flyovers in the island run of 2026-12-23). The numbers are those of the game's own check: how far each
    /// road's body reaches above and below its line (NetCompositionData.m_HeightRange, ValidationHelpers).
    /// </summary>
    internal static class Clear
    {
        private static EntityManager EM => City.EM;

        internal static bool Body(Entity e, out Bezier4x3 curve, out Bounds1 body, out float width)
        {
            curve = default; body = default; width = 0f;
            if (!EM.HasComponent<Curve>(e) || !EM.HasComponent<Composition>(e)) return false;
            var c = EM.GetComponentData<Composition>(e).m_Edge;
            if (c == Entity.Null || !EM.HasComponent<NetCompositionData>(c)) return false;
            var d = EM.GetComponentData<NetCompositionData>(c);
            curve = EM.GetComponentData<Curve>(e).m_Bezier; body = d.m_HeightRange; width = d.m_Width;
            return true;
        }

        /// <summary>For the error text, or null when it cannot be worked out. at: where the game put its warning.</summary>
        public static string Missing(EntityQuery temps, float3 at, Entity other)
        {
            if (!Body(other, out var theirs, out var theirBody, out float theirWidth)) return null;
            Entity mine = Entity.Null;
            float near = 60f;
            using (var all = temps.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    if (!EM.HasComponent<Edge>(e) || !EM.HasComponent<Curve>(e) || (EM.GetComponentData<Temp>(e).m_Flags & (TempFlags.Delete | TempFlags.Cancel)) != 0) continue;
                    float d = MathUtils.Distance(EM.GetComponentData<Curve>(e).m_Bezier.xz, at.xz, out _);
                    if (d < near && Body(e, out _, out _, out _)) { near = d; mine = e; }
                }
            if (mine == Entity.Null || !Body(mine, out var curve, out var body, out float width)) return null;
            // The worst place of the whole crossing, not only its middle: a sloping bridge is lower at one side.
            float worst = float.MinValue, need = 0f, have = 0f;
            bool over = true;
            int n = math.clamp((int)(MathUtils.Length(curve.xz) / 2f), 4, 400);
            for (int i = 0; i <= n; i++)
            {
                var p = MathUtils.Position(curve, i / (float)n);
                if (MathUtils.Distance(theirs.xz, p.xz, out float t) > (width + theirWidth) / 2f) continue;
                Layout.Clearance(p.y, body, MathUtils.Position(theirs, t).y, theirBody, out float needed, out float has, out bool above);
                if (needed - has > worst) { worst = needed - has; need = needed; have = has; over = above; }
            }
            if (worst <= 0f || worst > 40f) return null;
            double lift = Math.Ceiling(worst * 10f + 1f) / 10.0; // rounded up, and a hand's width more
            return $"the two roads are {have:0.0} m apart here and need {need:0.0} m: {(over ? "raise" : "lower")} this one by at least {lift:0.0} m here";
        }
    }
}
