using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Game;
using Game.SceneFlow;

namespace CityMcp
{
    /// <summary>
    /// Runs queued work on the game's main thread, inside a fixed time budget per frame.
    /// With an empty queue the cost is one integer check per frame.
    /// </summary>
    public partial class MainThreadSystem : GameSystemBase
    {
        private static readonly Stopwatch s_Watch = new Stopwatch();
        private static double s_MaxMs, s_TotalMs;
        private static long s_Jobs;

        public static MainThreadSystem Instance { get; private set; }
        public static object Stats => new { jobs = s_Jobs, total_ms = Math.Round(s_TotalMs, 2), worst_frame_ms = Math.Round(s_MaxMs, 2) };

        protected override void OnCreate() { base.OnCreate(); Instance = this; }
        protected override void OnDestroy() { Instance = null; base.OnDestroy(); }

        public static bool InCity
        {
            get
            {
                var gm = GameManager.instance;
                return gm != null && gm.gameMode.IsGame() && !gm.isGameLoading;
            }
        }

        /// <summary>Queues work that needs a loaded city. always: also run when the player stopped the agent.</summary>
        public static Task<T> City<T>(Func<T> f, bool always = false) => Work.Run(() =>
        {
            if (!InCity) throw new ToolError("No city is loaded. Ask the player to load a city first.");
            return f();
        }, always);

        protected override void OnUpdate()
        {
            AgentToolSystem.Instance?.Pump();
            if (!Work.Any) return;
            s_Watch.Restart();
            s_Jobs += Work.Step(Mod.config.frameBudgetMs, s_Watch);
            double ms = s_Watch.Elapsed.TotalMilliseconds;
            s_TotalMs += ms;
            if (ms > s_MaxMs) s_MaxMs = ms;
        }
    }
}
