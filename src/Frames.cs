using System;
using Game.Simulation;

namespace CityMcp
{
    /// <summary>
    /// Only with Config.diagnostics: catches frame-rate drops while the player plays, for CityMcp.log. A slow frame (over 100 ms and over
    /// four times the usual) is logged with what was going on: the agent, the protest, the game speed, the camera and the garbage
    /// collector, at most once every 10 s; and once a minute the frame rate of that minute. Cheap: a few numbers per frame.
    /// </summary>
    public static class Frames
    {
        private static float s_Usual = 1f / 60f, s_Worst, s_MinuteStart, s_NextSlow;
        private static int s_Count, s_Slow;
        private static int[] s_Gc = new int[3];

        public static void Watch()
        {
            float dt = UnityEngine.Time.unscaledDeltaTime, now = UnityEngine.Time.realtimeSinceStartup;
            if (dt <= 0f || dt > 30f) return; // the first frame, or the game was paused in the background
            if (s_MinuteStart == 0f) { s_MinuteStart = now; Gc(); }
            s_Count++;
            s_Worst = Math.Max(s_Worst, dt);
            if (dt > 0.1f && dt > 4f * s_Usual)
            {
                s_Slow++;
                if (now >= s_NextSlow) { s_NextSlow = now + 10f; Mod.log.Info($"Frames: a slow frame, {dt * 1000f:0} ms (usual {s_Usual * 1000f:0} ms). {What()}"); }
            }
            else s_Usual += (dt - s_Usual) * 0.02f; // slow frames do not count towards the usual
            if (now - s_MinuteStart >= 60f)
            {
                Mod.log.Info($"Frames: last minute {s_Count / (now - s_MinuteStart):0} fps on average, slowest frame {s_Worst * 1000f:0} ms, {s_Slow} slow. {What()}");
                s_MinuteStart = now; s_Count = 0; s_Slow = 0; s_Worst = 0f;
            }
        }

        private static string What()
        {
            string s = $"Agent {(Chat.Busy ? "working" : "idle")}, protesters {Signs.FakeTotal}";
            try
            {
                if (MainThreadSystem.InCity) s += $", game speed {City.Sys<SimulationSystem>().selectedSpeed:0.#}";
                var cam = UnityEngine.Camera.main;
                if (cam != null) { var c = cam.transform.position; s += $", camera at {c.x:0},{c.y:0},{c.z:0}"; }
            }
            catch (Exception) { } // only for the log
            return s + $", garbage collections since the last line {Gc()}, managed memory {GC.GetTotalMemory(false) / 1048576} MB";
        }

        /// <summary>Collections of each generation since the last call, as "0/1/2".</summary>
        private static string Gc()
        {
            var d = new int[3];
            for (int g = 0; g < 3; g++) { int n = GC.CollectionCount(g); d[g] = n - s_Gc[g]; s_Gc[g] = n; }
            return $"{d[0]}/{d[1]}/{d[2]}";
        }
    }
}
