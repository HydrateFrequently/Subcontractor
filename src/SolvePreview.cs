using System.Collections.Generic;
using Colossal.Mathematics;
using Game;
using Game.Rendering;
using RampSolver;
using Unity.Mathematics;
using UnityEngine;

namespace CityMcp
{
    /// <summary>
    /// Shows the roads that the interchange solver is thinking about, in blue over the map, moving from one try to the next. Only a picture: nothing is
    /// built by it, and it goes away by itself.
    /// </summary>
    public partial class SolvePreviewSystem : GameSystemBase
    {
        private static readonly object s_Lock = new object();
        private static readonly Morph s_Morph = new Morph();
        private static float2 s_Origin;
        private static float s_Left;
        private static bool s_Any;
        private OverlayRenderSystem m_Overlay;

        /// <summary>From any thread. plan: null takes the picture away. seconds: how long it stays when nothing new comes.</summary>
        internal static void Show(Plan plan, float2 origin, bool mirrored, float seconds)
        {
            lock (s_Lock) { s_Origin = origin; s_Left = plan == null ? 0f : seconds; s_Any = true; s_Morph.Show(plan, mirrored); }
        }

        protected override void OnCreate() { base.OnCreate(); m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>(); }

        protected override void OnUpdate()
        {
            if (!s_Any) return;
            var draw = new List<(Line3.Segment line, float width, float seen, bool ramp)>();
            lock (s_Lock)
            {
                float dt = UnityEngine.Time.unscaledDeltaTime; // also while the game is paused
                if (s_Left > 0f && (s_Left -= dt) <= 0f || !MainThreadSystem.InCity) s_Morph.Show(null);
                if (!(s_Any = s_Morph.Step(dt)) || !MainThreadSystem.InCity) return;
                foreach (var l in s_Morph.lines)
                    for (int i = 1; i < l.at.Length; i++) draw.Add((new Line3.Segment(At(l.at[i - 1]), At(l.at[i])), (float)l.width, (float)l.seen, l.kind == Kind.Ramp));
            }
            var buffer = m_Overlay.GetBuffer(out var deps);
            deps.Complete();
            foreach (var d in draw)
            {
                if (math.distancesq(d.line.a, d.line.b) < 0.01f) continue;
                var edge = new Color(0.45f, 0.85f, 1f, 0.95f * d.seen); var fill = d.ramp ? new Color(0.1f, 0.5f, 1f, 0.6f * d.seen) : new Color(0.2f, 0.4f, 0.8f, 0.35f * d.seen);
                buffer.DrawLine(edge, fill, 0.8f, 0, d.line, d.width, new float2(0f, 0f)); // at its own height, not on the ground
            }
        }

        private static float3 At(P p) => new float3((float)p.x + s_Origin.x, (float)p.y + 0.5f, (float)p.z + s_Origin.y);
    }
}
