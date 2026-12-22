using System;
using System.Collections.Generic;
using System.Linq;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Creatures;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// The protest at a working Subcontracting Office and at data centres: 8 protesters for each prompt, at most 96 at each place
    /// (Contract.Signs), while the agent works and for a game hour after (at least 5 real minutes). The count is kept per city in ModsData.
    /// The protesters are fake (Signs, FakeCims): the game's own cims made by the mod, outside the simulation. This class says where and
    /// how many (Signs.FakeWant), and what get_city reports (Snapshot).
    /// </summary>
    public static class Crowd
    {
        /// <summary>The forecourt in the office's own space: z from, z to, x either side. Null when it could not be made.</summary>
        public static (float z0, float z1, float x)? Spots;

        private const float Every = 5f;

        private static float s_Next;
        private static World s_World;

        /// <summary>The game's data centres that got a protest strip (Office.DataCentres).</summary>
        public static readonly List<PrefabBase> DataCentres = new List<PrefabBase>();

        /// <summary>Each protest building's strip in its own space (x from, x to, z from, z to), by prefab name: who stands on it counts as there.</summary>
        public static readonly Dictionary<string, (float xa, float xb, float z0, float z1)> Strips = new Dictionary<string, (float, float, float, float)>();

        /// <summary>
        /// Where fake protesters stand, in each protest building's own space (x, z), by prefab name, in the order they are taken: the marked
        /// place first, tight from its front middle outwards, then any overflow. Worked out from the building's prefab, so a building that
        /// stood before works as it is (Office.Forecourt, Office.DataCentres).
        /// </summary>
        public static readonly Dictionary<string, List<float2>> Places = new Dictionary<string, List<float2>>();

        /// <summary>Places on a grid in a box, sorted by distance from an anchor; those inside 'not' (if given) are left out.</summary>
        internal static List<float2> Grid(float xa, float xb, float z0, float z1, float2 anchor, float step, (float xa, float xb, float z0, float z1)? not = null)
        {
            var l = new List<float2>();
            for (float z = z1; z >= z0 - 0.001f; z -= step)
                for (float x = xa; x <= xb + 0.001f; x += step)
                {
                    if (not is var (na, nb, nz0, nz1) && x >= na - step * 0.5f && x <= nb + step * 0.5f && z >= nz0 - step * 0.5f && z <= nz1 + step * 0.5f) continue;
                    l.Add(new float2(x, z));
                }
            return l.OrderBy(p => math.distance(p, anchor)).ThenBy(p => p.x).ToList();
        }

        private static EntityQuery s_Buildings;
        private static readonly Dictionary<Entity, string> s_LastAt = new Dictionary<Entity, string>();

        /// <summary>
        /// Main thread, from the window's tick. Protests at the working office (office is Null when it does not work) and at every data centre
        /// of the game, each with the same number of protesters. Cheap when nothing is missing: a few small queries every five seconds.
        /// </summary>
        public static void Tick(Entity office, float3 at)
        {
            if (!MainThreadSystem.InCity) return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < s_Next) return;
            // Frames per second since the last tick, for the log: the owner found the office costly to draw up close.
            int frames = UnityEngine.Time.frameCount - s_Frames; s_Frames = UnityEngine.Time.frameCount;
            float fps = s_Next > 0 ? frames / Math.Max(0.001f, now - (s_Next - Every)) : 0f;
            s_Next = now + Every;
            var tickWatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var em = City.EM;
                Queries(em);
                Remember();
                uint frame = City.Sys<SimulationSystem>().frameIndex;
                if (Chat.Busy) { s_LastBusy = frame; s_LastBusyReal = now; }
                // While the agent works and for a game hour after, but at least 5 real minutes: at the game's top speed an hour
                // passes in about a minute (seen in the game on 2026-12-22). The crowd is there for what the AI does, not for ever.
                bool active = s_LastBusy != 0 && (frame - s_LastBusy < HourFrames || now - s_LastBusyReal < AfterSeconds);
                int want = active ? Contract.Signs(System.Threading.Volatile.Read(ref Contract.Signed)) : 0;
                var sites = new List<(Entity e, float3 at, string what)>();
                if (Spots != null && office != Entity.Null) sites.Add((office, at, "the office"));
                if (DataCentres.Count > 0 && (want > 0 || Signs.FakeTotal > 0))
                {
                    var ps = City.Sys<PrefabSystem>();
                    var kinds = new HashSet<Entity>(DataCentres.Select(p => ps.TryGetEntity(p, out var pe) ? pe : Entity.Null).Where(pe => pe != Entity.Null));
                    using (var es = s_Buildings.ToEntityArray(Allocator.Temp))
                        foreach (var e in es)
                            if (kinds.Contains(em.GetComponentData<PrefabRef>(e).m_Prefab)) sites.Add((e, em.GetComponentData<Game.Objects.Transform>(e).m_Position, "data centre " + e.Index));
                }
                {
                    // Fake protesters (Signs, FakeCims): made and taken away where the game makes objects, from this list.
                    Signs.FakeWant(sites.Select(x => (x.e, want)).ToList());
                    lock (s_Now) s_Now.Clear();
                    foreach (var (site, _, what) in sites)
                    {
                        string fl = $"Protest at {what}: want {want}, fake protesters there {Signs.FakeCount(site)}{(Signs.FakesOn ? "" : " (fake protesters are off)")}";
                        lock (s_Now) s_Now[what] = (want, Signs.FakeCount(site));
                        if (!s_LastAt.TryGetValue(site, out var fla) || fla != fl) { s_LastAt[site] = fl; Mod.log.Info(fl); }
                    }
                    if (Mod.Diagnostics) View(em, sites, fps, now);
                    ChirpAbout(em, want, sites);
                }
            }
            catch (Exception e) { s_Next = now + 60f; Mod.log.Warn("Protest: " + e.Message); }
        }

        private static float s_NextView, s_NextAmbient;
        private static int s_ChirpWant;

        /// <summary>What the protest chirps about: its start, 48 and 96, now and then while it goes on, and its end (Chirps sends them).</summary>
        private static void ChirpAbout(EntityManager em, int want, List<(Entity e, float3 at, string what)> sites)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            int prev = s_ChirpWant;
            s_ChirpWant = want;
            if (want > 0 && prev == 0) { Chirps.Want(Chirps.Kind.Start); s_NextAmbient = now + 300f; return; }
            if (want == 0 && prev > 0) { Chirps.Want(Chirps.Kind.End); return; }
            if (want == 0) return;
            if (want >= 96 && prev < 96) { Chirps.Want(Chirps.Kind.Full); return; }
            if (want >= 48 && prev < 48) { Chirps.Want(Chirps.Kind.Grow); return; }
            if (now < s_NextAmbient || Chirps.Waiting) return;
            s_NextAmbient = now + 360f;
            bool dc = sites.Any(s => s.what.StartsWith("data centre") && Signs.FakeCount(s.e) > 0);
            Chirps.Want(dc && (int)(now / 360f) % 2 == 1 ? Chirps.Kind.DataCentre : Chirps.Kind.Grow);
        }


        /// <summary>
        /// For the frame-rate cost of the crowd: every 15 s while the camera is within 300 m of a protest place, the frame rate, the camera's
        /// place and how many fake protesters there are. Lines at the same camera place before and during a protest compare the two.
        /// </summary>
        private static void View(EntityManager em, List<(Entity e, float3 at, string what)> sites, float fps, float now)
        {
            if (now < s_NextView) return;
            var cam = UnityEngine.Camera.main;
            if (cam == null) return;
            float3 c = cam.transform.position;
            foreach (var (site, at, what) in sites)
            {
                float d = math.distance(c, at);
                if (d > 300f) continue;
                s_NextView = now + 15f;
                Mod.log.Info($"Protest view: {fps:0} fps, camera {d:0} m from {what} at {c.x:0},{c.y:0},{c.z:0} looking {cam.transform.forward.x:0.00},{cam.transform.forward.y:0.00},{cam.transform.forward.z:0.00}; fake protesters {Signs.FakeCount(site)} there, {Signs.FakeTotal} in all");
                return;
            }
        }

        private const uint HourFrames = 262144u / 24u;
        private static int s_Frames;
        private static readonly Dictionary<string, (int wanted, int standing)> s_Now = new Dictionary<string, (int, int)>();

        /// <summary>
        /// For get_city: the protest as it is now. On while the agent works (also at the very start of a prompt, before the next tick) and for
        /// a game hour after its last work, at least 5 real minutes; the places as of the last tick (every 5 s).
        /// </summary>
        public static object Snapshot()
        {
            int signed = System.Threading.Volatile.Read(ref Contract.Signed);
            int size = Contract.Signs(signed);
            bool busy = Chat.Busy;
            uint frame = MainThreadSystem.InCity ? City.Sys<SimulationSystem>().frameIndex : 0;
            float now = UnityEngine.Time.realtimeSinceStartup;
            bool after = s_LastBusy != 0 && (frame - s_LastBusy < HourFrames || now - s_LastBusyReal < AfterSeconds);
            bool on = (busy || after) && size > 0;
            List<object> places;
            lock (s_Now) places = s_Now.Select(kv => (object)new { place = kv.Key, wanted = on ? size : 0, standing = kv.Value.standing }).ToList();
            string ends = busy ? "while the agent works, then a game hour after its last work (at least 5 real minutes)"
                : after ? $"about {math.max(0f, AfterSeconds - (now - s_LastBusyReal)) / 60f:0} real minutes from now at the most, or when a game hour has passed since the agent's last work, whichever is later"
                : "not on";
            return new
            {
                on,
                prompts = signed,
                per_place = on ? size : 0,
                rule = "8 fake protesters for each prompt sent in this city, at most 96 at each place: the Subcontracting Office and every data centre. They come while the agent works and stay a game hour after (at least 5 real minutes). They are not citizens and are not saved.",
                ends,
                places
            };
        }
        private static uint s_LastBusy;
        private static float s_LastBusyReal;
        private const float AfterSeconds = 300f;
        private static string s_City;
        private static int s_Saved = -1;

        /// <summary>The prompt count of the loaded city: read when a city is loaded, written when it grows. One small file, not the save.</summary>
        private static void Remember()
        {
            string city = Chat.CityName ?? "";
            string file = System.IO.Path.Combine(Config.Dir, "protests.json");
            try
            {
                if (city != s_City)
                {
                    s_City = city; s_LastBusy = 0;
                    var all = System.IO.File.Exists(file) ? Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(file)) : new Newtonsoft.Json.Linq.JObject();
                    int had = (int?)all[city] ?? 0;
                    // Prompts sent before the city was loaded (none, as a rule) count as well.
                    s_Saved = had + System.Threading.Interlocked.Exchange(ref Contract.Signed, 0);
                    System.Threading.Interlocked.Add(ref Contract.Signed, s_Saved);
                    if (had > 0) Mod.log.Info($"Protest: {had} prompts in {city} before, so a crowd of {Contract.Signs(had)} once the agent works");
                    return;
                }
                int now = System.Threading.Volatile.Read(ref Contract.Signed);
                if (now == s_Saved || city == "") return;
                var data = System.IO.File.Exists(file) ? Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(file)) : new Newtonsoft.Json.Linq.JObject();
                data[city] = now;
                System.IO.Directory.CreateDirectory(Config.Dir);
                System.IO.File.WriteAllText(file, data.ToString());
                s_Saved = now;
            }
            catch (Exception e) { s_Saved = System.Threading.Volatile.Read(ref Contract.Signed); Mod.log.Warn("Protest count not kept: " + e.Message); }
        }

        /// <summary>A city is unloaded: its fake protesters and chirps are forgotten.</summary>
        public static void Forget() { Signs.Forget(); lock (s_Now) s_Now.Clear(); }

        public static void BeforeSave()
        {
            var em = City.EM;
            try { Signs.FakeSaveCheck(em); } catch (Exception e) { Mod.log.Warn("Fake protesters, save check failed to run: " + e.Message); }
        }

        private static void Queries(EntityManager em)
        {
            if (s_World == City.W) return;
            s_World = City.W;
            s_Buildings = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Game.Objects.Transform>() }, None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() } });
        }
    }

    /// <summary>First in the game's Serialize phase, so before the save is written: takes the protest hold off (Crowd.BeforeSave).</summary>
    public partial class ProtestSaveSystem : Game.GameSystemBase
    {
        protected override void OnUpdate()
        {
            try { Crowd.BeforeSave(); } catch (Exception e) { Mod.log.Warn("Protest before save: " + e.Message); }
        }
    }
}
