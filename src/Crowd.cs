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
    /// The protest at a working Subcontracting Office and at data centres: 8 protesters after the first prompt and one more per prompt, at most
    /// 24 (Contract.Signs), while the agent works and for one game hour after. The count is kept per city in ModsData.
    /// Since 2026-12-22 the protesters are fake (Signs, FakeCims): the game's own cims made by the mod, outside the simulation. This class says
    /// where and how many (Signs.FakeWant). The code below for real citizens (sent on a leisure trip and held there) is kept but off (Citizens).
    /// </summary>
    public static class Crowd
    {
        /// <summary>The forecourt in the office's own space: z from, z to, x either side. Null when it could not be made.</summary>
        public static (float z0, float z1, float x)? Spots;

        private const float Every = 5f, Far = 2000f;
        private const int PerTick = 6, ScanAtMost = 30000;
        /// <summary>A trip ends at the latest after this many game hours; the crowd is topped up while prompts count.</summary>
        private const float Hours = 3f;

        private static float s_Next;
                private static EntityQuery s_Sent, s_Free, s_Walkers;
        private static World s_World;
        private static uint s_Seed = 1;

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

        /// <summary>Whether a point is on the building's strip, with a margin of a few metres. Without a known strip, within 20 m of the building.</summary>
        internal static bool OnStrip(EntityManager em, Entity building, float3 p)
        {
            var t = em.GetComponentData<Game.Objects.Transform>(building);
            var name = City.Sys<PrefabSystem>().GetPrefab<PrefabBase>(em.GetComponentData<PrefabRef>(building))?.name;
            if (name == null || !Strips.TryGetValue(name, out var r)) return math.distance(p.xz, t.m_Position.xz) < 20f;
            var l = math.mul(math.inverse(t.m_Rotation), p - t.m_Position);
            const float m = 3f;
            return l.x > r.xa - m && l.x < r.xb + m && l.z > r.z0 - m && l.z < r.z1 + m;
        }
        /// <summary>Real citizens as protesters: off since the owner chose fake protesters with the game's own cims (Signs, FakeCims), 2026-12-22.</summary>
        public static readonly bool Citizens = false;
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
                if (DataCentres.Count > 0 && (want > 0 || s_Held.Count > 0))
                {
                    var ps = City.Sys<PrefabSystem>();
                    var kinds = new HashSet<Entity>(DataCentres.Select(p => ps.TryGetEntity(p, out var pe) ? pe : Entity.Null).Where(pe => pe != Entity.Null));
                    using (var es = s_Buildings.ToEntityArray(Allocator.Temp))
                        foreach (var e in es)
                            if (kinds.Contains(em.GetComponentData<PrefabRef>(e).m_Prefab)) sites.Add((e, em.GetComponentData<Game.Objects.Transform>(e).m_Position, "data centre " + e.Index));
                }
                if (!Citizens)
                {
                    // Fake protesters (Signs, FakeCims): made and taken away where the game makes objects, from this list.
                    Signs.FakeWant(sites.Select(x => (x.e, want)).ToList());
                    foreach (var (site, _, what) in sites)
                    {
                        string fl = $"Protest at {what}: want {want}, fake protesters there {Signs.FakeCount(site)}{(Signs.FakesOn ? "" : " (fake protesters are off)")}";
                        lock (s_Now) s_Now[what] = new { place = what, wanted = want, sent = 0, held = 0, standing = Signs.FakeCount(site) };
                        if (!s_LastAt.TryGetValue(site, out var fla) || fla != fl) { s_LastAt[site] = fl; Mod.log.Info(fl); }
                    }
                    View(em, sites, fps, now);
                    ChirpAbout(em, want, sites);
                    return;
                }
                // Held cims whose place is gone (demolished, or no longer a protest site) are let go.
                var places = new HashSet<Entity>(sites.Select(t => t.e));
                foreach (var h in s_Held.ToList())
                    if (!em.Exists(h) || !em.HasComponent<Leisure>(h) || !places.Contains(em.GetComponentData<Leisure>(h).m_TargetAgent)) Let(em, h, true);
                if (sites.Count == 0) return;
                var sentTo = new Dictionary<Entity, int>();
                using (var es = s_Sent.ToEntityArray(Allocator.Temp))
                    foreach (var e in es) { var t = em.GetComponentData<Leisure>(e).m_TargetAgent; sentTo[t] = (sentTo.TryGetValue(t, out var n) ? n : 0) + 1; }
                foreach (var (site, pos, what) in sites)
                {
                    int sent = sentTo.TryGetValue(site, out var n) ? n : 0;
                    int add = Contract.Recruit(want, sent, PerTick);
                    int added = add > 0 ? Send(em, site, pos, add) : 0;
                    var (held, inside, freed) = Hold(em, site, active);
                    int there = Anger(em, site, pos, Reach(em, site) + 15f);
                    string line = $"Protest at {what}: want {want}, sent {sent + added} (new {added}), held there {held}, went inside and let go {inside}, let go {freed}, standing on the strip {there}; {fps:0} fps, this tick {tickWatch.Elapsed.TotalMilliseconds:0.0} ms";
                    lock (s_Now) s_Now[what] = new { place = what, wanted = want, sent = sent + added, held, standing = there };
                    if (!s_LastAt.TryGetValue(site, out var last) || last != line) { s_LastAt[site] = line; Mod.log.Info(line); }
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
        private static readonly Dictionary<string, object> s_Now = new Dictionary<string, object>();

        /// <summary>For get_city: whether a protest is on and how many cims are at each place, as of the last tick (5 s).</summary>
        public static object Snapshot() { lock (s_Now) return new { on = s_Now.Values.Any(v => (int)v.GetType().GetProperty("wanted").GetValue(v) > 0), places = s_Now.Values.ToList() }; }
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

        /// <summary>The cims this mod holds at a protest (EngagedInActivity), so that they can be let go before a save and when the protest ends.</summary>
        private static readonly HashSet<Entity> s_Held = new HashSet<Entity>();
        private static readonly Dictionary<Entity, float> s_Sampled = new Dictionary<Entity, float>();

        /// <summary>
        /// Keeps the protesters there while they are wanted, the way the game keeps a cim on an amusement ride: EngagedInActivity.
        /// Without it the game sends an arrived visitor away within seconds to minutes: LeisureSystem.SpendLeisure rolls "lost interest"
        /// (high at a place of the lowest kind), and CitizenBehaviorSystem sends it home to sleep, to work, to school or shopping. Both skip a
        /// citizen with EngagedInActivity (CitizenBehaviorSystem, TripNeededSystem, WorkerSystem and StudentSystem leave it out of their queries;
        /// SpendLeisure returns "stay" for it). Its cim gets the game's CannotIgnore, so that it does not wander from the standing area into
        /// the building (ResidentAISystem.ReachTarget, GetIgnoreFlags). A cim who went inside anyway is let go, and a new one comes.
        /// When the protest ends, or the cim falls ill or moves away, it is let go: without Leisure the game sends it home.
        /// The component is taken off again before every save (BeforeSave), so no save holds a cim that only this mod would let go.
        /// </summary>
        private static (int held, int inside, int freed) Hold(EntityManager em, Entity site, bool active)
        {
            int held = 0, inside = 0, freed = 0;
            // Once a minute, where the first three held protesters really are, against the strip.
            int sample = s_Sampled.TryGetValue(site, out var last) && UnityEngine.Time.realtimeSinceStartup - last < 60f ? 3 : 0, onWay = sample == 0 ? 0 : 3;
            using (var es = s_Sent.ToEntityArray(Allocator.Temp))
                foreach (var e in es)
                {
                    if (em.GetComponentData<Leisure>(e).m_TargetAgent != site) continue;
                    bool here = em.HasComponent<CurrentBuilding>(e) && em.GetComponentData<CurrentBuilding>(e).m_CurrentBuilding == site;
                    if (!here) // still on the way: once a minute, where three of them are
                    {
                        if (onWay < 3 && em.HasComponent<CurrentTransport>(e) && em.Exists(em.GetComponentData<CurrentTransport>(e).m_CurrentTransport) &&
                            em.HasComponent<Game.Objects.Transform>(em.GetComponentData<CurrentTransport>(e).m_CurrentTransport))
                        {
                            var w = em.GetComponentData<CurrentTransport>(e).m_CurrentTransport;
                            var wv = em.HasComponent<CurrentVehicle>(w) ? em.GetComponentData<CurrentVehicle>(w).m_Vehicle : Entity.Null;
                            var wp = em.GetComponentData<Game.Objects.Transform>(em.Exists(wv) && em.HasComponent<Game.Objects.Transform>(wv) ? wv : w).m_Position;
                            var bt0 = em.GetComponentData<Game.Objects.Transform>(site);
                            var wl = math.mul(math.inverse(bt0.m_Rotation), wp - bt0.m_Position);
                            Mod.log.Info($"Protest check at {site.Index}: on the way {++onWay}: {math.distance(wp.xz, bt0.m_Position.xz):0} m from the building, at {wl.x:0.0}, {wl.z:0.0} in its own space, {Mode(em, w)}{(OnStrip(em, site, wp) ? ", already on the strip but not yet arrived" : "")}");
                        }
                        continue;
                    }
                    var hh = em.HasComponent<HouseholdMember>(e) ? em.GetComponentData<HouseholdMember>(e).m_Household : Entity.Null;
                    bool visible = em.HasComponent<CurrentTransport>(e) && em.Exists(em.GetComponentData<CurrentTransport>(e).m_CurrentTransport);
                    bool leave = !active || em.HasComponent<HealthProblem>(e) || (hh != Entity.Null && em.HasComponent<Game.Agents.MovingAway>(hh));
                    if (leave || !visible)
                    {
                        Let(em, e, true);
                        if (leave) freed++; else inside++;
                        continue;
                    }
                    if (!em.HasComponent<EngagedInActivity>(e)) em.AddComponent<EngagedInActivity>(e);
                    s_Held.Add(e);
                    held++;
                    var cim = em.GetComponentData<CurrentTransport>(e).m_CurrentTransport;
                    if (em.HasComponent<Game.Creatures.Resident>(cim))
                    {
                        var r = em.GetComponentData<Game.Creatures.Resident>(cim);
                        if ((r.m_Flags & ResidentFlags.CannotIgnore) == 0) { r.m_Flags |= ResidentFlags.CannotIgnore; em.SetComponentData(cim, r); }
                    }
                    Signs.Hold(em, e, cim, site);
                    if (sample < 3 && em.HasComponent<Game.Objects.Transform>(cim))
                    {
                        var p = em.GetComponentData<Game.Objects.Transform>(cim).m_Position;
                        var bt = em.GetComponentData<Game.Objects.Transform>(site);
                        var l = math.mul(math.inverse(bt.m_Rotation), p - bt.m_Position);
                        Mod.log.Info($"Protest check at {site.Index}: held protester {++sample}: {(OnStrip(em, site, p) ? "PASS, on the strip" : "FAIL, not on the strip")} at {l.x:0.0}, {l.z:0.0} m in the building's own space ({p.x:0.0}, {p.z:0.0} in the city)");
                    }
                }
            if (sample > 0 || onWay > 0) s_Sampled[site] = UnityEngine.Time.realtimeSinceStartup;
            return (held, inside, freed);
        }

        /// <summary>How a protester on the way travels: on foot, or in which vehicle (car, bus, train...), for the log.</summary>
        private static string Mode(EntityManager em, Entity creature)
        {
            if (!em.HasComponent<CurrentVehicle>(creature)) return "on foot";
            var v = em.GetComponentData<CurrentVehicle>(creature).m_Vehicle;
            if (!em.Exists(v)) return "in a vehicle";
            string kind = em.HasComponent<Game.Vehicles.PersonalCar>(v) ? "own car" : em.HasComponent<Game.Vehicles.Taxi>(v) ? "taxi" : em.HasComponent<Game.Vehicles.PublicTransport>(v) ? "public transport" : "vehicle";
            bool parked = em.HasComponent<Game.Objects.Moving>(v) ? false : true;
            return $"in a {kind}{(parked ? ", standing still" : "")}";
        }

        /// <summary>Lets a held cim go: without EngagedInActivity, and with its Leisure too when it should go home.</summary>
        private static void Let(EntityManager em, Entity e, bool home)
        {
            Signs.Let(em, e);
            if (!em.Exists(e)) { s_Held.Remove(e); return; }
            if (s_Held.Remove(e) && em.HasComponent<EngagedInActivity>(e)) em.RemoveComponent<EngagedInActivity>(e);
            if (home && em.HasComponent<Leisure>(e)) em.RemoveComponent<Leisure>(e);
        }

        /// <summary>
        /// Before each save (ProtestSaveSystem, first in the game's Serialize phase): the held cims are let go of EngagedInActivity, so that a
        /// save never holds a cim that only this mod would release. They keep their visit; the next tick, seconds later, holds them again.
        /// </summary>
        /// <summary>A city is unloaded: its cims are gone. A city never comes back held, as the hold is not saved.</summary>
        public static void Forget() { s_Held.Clear(); s_Sampled.Clear(); Signs.Forget(); lock (s_Now) s_Now.Clear(); }

        public static void BeforeSave()
        {
            var em = City.EM;
            try { Signs.FakeSaveCheck(em); } catch (Exception e) { Mod.log.Warn("Fake protesters, save check failed to run: " + e.Message); }
            int signs = Signs.RemoveAll(em);
            if (signs > 0) Mod.log.Info($"Protest: before the save {signs} signs were taken away; they come back after it");
            if (s_Held.Count == 0) return;
            int n = 0;
            foreach (var e in s_Held.ToList()) { Let(em, e, false); n++; }
            Mod.log.Info($"Protest: before the save {n} protesters were let go of the hold; they are held again after it");
        }

        /// <summary>Half the diagonal of a building's lot, in metres.</summary>
        private static float Reach(EntityManager em, Entity building)
        {
            var prefab = em.GetComponentData<PrefabRef>(building).m_Prefab;
            return em.HasComponent<BuildingData>(prefab) ? math.length((float2)em.GetComponentData<BuildingData>(prefab).m_LotSize) * 4f : 20f;
        }

        private static void Queries(EntityManager em)
        {
            if (s_World == City.W) return;
            s_World = City.W;
            s_Sent = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<Leisure>() }, None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() } });
            s_Free = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<HouseholdMember>(), ComponentType.ReadOnly<CurrentBuilding>(), ComponentType.ReadOnly<TripNeeded>() },
                None = new[] { ComponentType.ReadOnly<Leisure>(), ComponentType.ReadOnly<TravelPurpose>(), ComponentType.ReadOnly<Target>(), ComponentType.ReadOnly<HealthProblem>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
            });
            s_Buildings = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Game.Objects.Transform>() }, None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() } });
            s_Walkers = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Human>(), ComponentType.ReadOnly<Game.Creatures.Resident>(), ComponentType.ReadOnly<Target>(), ComponentType.ReadOnly<Game.Objects.Transform>() }, None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() } });
        }

        /// <summary>The nearest grown-ups who are at home with nothing to do get a leisure trip to the office, as the game's own leisure code gives one.</summary>
        private static int Send(EntityManager em, Entity office, float3 at, int count)
        {
            var best = new List<(float d, Entity e)>();
            using (var es = s_Free.ToEntityArray(Allocator.Temp))
            {
                int n = es.Length, start = n == 0 ? 0 : (int)(s_Seed++ * 7919u % (uint)n), scan = Math.Min(n, ScanAtMost);
                for (int k = 0; k < scan; k++)
                {
                    var e = es[(start + k) % n];
                    if (em.GetComponentData<Citizen>(e).GetAge() == CitizenAge.Child || em.GetBuffer<TripNeeded>(e, true).Length != 0) continue;
                    var home = em.GetComponentData<HouseholdMember>(e).m_Household;
                    var here = em.GetComponentData<CurrentBuilding>(e).m_CurrentBuilding;
                    if (home == Entity.Null || !em.HasComponent<PropertyRenter>(home) || em.GetComponentData<PropertyRenter>(home).m_Property != here) continue; // only from home
                    if (!em.HasComponent<Game.Objects.Transform>(here)) continue;
                    float d = math.distance(em.GetComponentData<Game.Objects.Transform>(here).m_Position.xz, at.xz);
                    if (d > Far) continue;
                    best.Add((d, e));
                }
            }
            uint frame = City.Sys<SimulationSystem>().frameIndex, until = frame + (uint)(Hours / 24f * 262144f);
            int sent = 0;
            foreach (var (_, e) in best.OrderBy(b => b.d).Take(count))
            {
                em.AddComponentData(e, new Leisure { m_TargetAgent = office, m_LastPossibleFrame = until, m_LastPossibleFrameSkippingWork = until });
                em.GetBuffer<TripNeeded>(e).Add(new TripNeeded { m_TargetAgent = office, m_Purpose = Purpose.Leisure, m_Priority = 128 });
                em.AddComponentData(e, new Target(office));
                sent++;
            }
            return sent;
        }

        /// <summary>The cims standing at the office are angry: the game then plays its agitated and impatient moods. Returns how many are there.</summary>
        private static int Anger(EntityManager em, Entity office, float3 at, float reach)
        {
            int there = 0;
            using (var es = s_Walkers.ToEntityArray(Allocator.Temp))
                foreach (var e in es)
                {
                    if (em.GetComponentData<Target>(e).m_Target != office) continue;
                    if (math.distance(em.GetComponentData<Game.Objects.Transform>(e).m_Position.xz, at.xz) > reach) continue;
                    if (!OnStrip(em, office, em.GetComponentData<Game.Objects.Transform>(e).m_Position)) continue; // on the way: not counted
                    there++;
                    var h = em.GetComponentData<Human>(e);
                    if ((h.m_Flags & HumanFlags.Angry) == 0) { h.m_Flags |= HumanFlags.Angry; em.SetComponentData(e, h); }
                }
            return there;
        }

        /// <summary>
        /// Dev build: what the game's hand props are made of, for the planned signs in the protesters' hands.
        /// Which clips carry a prop (name after '#'), with activity, state, layer and conditions; and the prop meshes with their materials.
        /// </summary>
        public static void ProbeProps(PrefabSystem ps)
        {
            try
            {
                var all = Office.AllPrefabs(ps);
                var clips = new SortedDictionary<string, int>();
                foreach (var style in all.OfType<CharacterStyle>())
                {
                    if (style.m_Animations == null) continue;
                    foreach (var a in style.m_Animations)
                    {
                        if (a?.name == null || a.name.IndexOf('#') < 0 && a.activity != ActivityType.Mood) continue;
                        string prop = a.name.IndexOf('#') < 0 ? "-" : a.name.Substring(a.name.IndexOf('#') + 1);
                        string key = $"{prop} | {a.activity} {a.state} {a.layer} {a.conditions} | {a.name.Split('#')[0]} | target {a.target?.name ?? "-"} | style {style.name}";
                        clips[key] = clips.TryGetValue(key, out var c) ? c + 1 : 1;
                    }
                }
                Mod.log.Info($"Probe: {clips.Count} prop or mood clips:\n  " + string.Join("\n  ", clips.Keys.Take(400)));
                // The clips in which a cim holds something: their target is the prop's mesh, with the prop's name (AnimatedPrefabSystem).
                var held = new SortedDictionary<string, int>();
                foreach (var style in all.OfType<CharacterStyle>())
                    foreach (var a in style.m_Animations ?? new CharacterStyle.AnimationInfo[0])
                        if (a?.target != null && a.target.TryGet<CharacterProperties>(out var tp) && !string.IsNullOrEmpty(tp.m_AnimatedPropName))
                        {
                            string key = $"{tp.m_AnimatedPropName} | {a.activity} {a.state} {a.type} {a.layer} cond {a.conditions} {a.playback} | {a.name} | {a.frameCount} frames | style {style.name}";
                            held[key] = held.TryGetValue(key, out var c) ? c + 1 : 1;
                        }
                Mod.log.Info($"Probe: {held.Count} clips with a prop in hand:\n  " + string.Join("\n  ", held.Keys.Take(400)));
                // Where a cim gets a prop for an activity: objects with activity locations (a bench to sit, a stand to read) name the prop.
                var spots = new SortedSet<string>();
                foreach (var o in all.OfType<ObjectPrefab>())
                    if (o.TryGet<ActivityLocation>(out var al) && al.m_Locations != null)
                        spots.Add($"{o.GetType().Name} {o.name}: prop {(string.IsNullOrEmpty(al.m_AnimatedPropName) ? "-" : al.m_AnimatedPropName)}, {al.m_Locations.Length} places: " +
                            string.Join("; ", al.m_Locations.Take(6).Select(l => $"{l.m_Activity?.name} [{string.Join(",", l.m_Activity?.m_Activities ?? new ActivityType[0])}] at {l.m_Position}")));
                Mod.log.Info($"Probe: {spots.Count} objects with activity places:\n  " + string.Join("\n  ", spots.Take(600)));
                foreach (var ap in all.OfType<ActivityPropPrefab>())
                    if (ap.m_Animations != null) Mod.log.Info($"Probe: prop {ap.name}: " + string.Join("; ", ap.m_Animations.Take(12).Select(a => $"{a.activity} {a.state} {a.gender} {a.name}")));
                var props = new List<string>();
                foreach (var r in all.OfType<RenderPrefab>())
                {
                    if (!r.TryGet<CharacterProperties>(out var cp) || string.IsNullOrEmpty(cp.m_AnimatedPropName)) continue;
                    string surfaces = string.Join(",", Enumerable.Range(0, r.materialCount).Select(i => r.GetSurfaceAsset(i)?.name ?? "?"));
                    props.Add($"{r.name}: prop {cp.m_AnimatedPropName}, vertices {r.vertexCount}, meshes {r.meshCount}, materials [{surfaces}], VT {r.manualVTRequired}, components {string.Join(",", r.components.Select(c => c.GetType().Name))}");
                }
                foreach (var p in all.OfType<ActivityPropPrefab>()) props.Add($"ActivityProp {p.name}: bones {p.m_BoneCount}, animations {p.m_Animations?.Length ?? 0}");
                // The bones that the prop meshes are skinned to: the body has 146 (0..145), a prop's own bones come after them.
                foreach (var r in all.OfType<RenderPrefab>())
                {
                    if (!r.TryGet<CharacterProperties>(out var cp) || string.IsNullOrEmpty(cp.m_AnimatedPropName) || !(r.name.Contains("Umbrella") || r.name.Contains("Broom") || r.name.Contains("Book01") || r.name.Contains("Cell_Phone"))) continue;
                    try
                    {
                        var meshes = r.ObtainMeshes();
                        foreach (var m in meshes ?? new UnityEngine.Mesh[0])
                        {
                            if (m == null) continue;
                            var used = new SortedDictionary<int, float>();
                            if (m.isReadable) foreach (var bw in m.boneWeights) { void Add(int i, float w) { if (w > 0) used[i] = (used.TryGetValue(i, out var x) ? x : 0) + w; } Add(bw.boneIndex0, bw.weight0); Add(bw.boneIndex1, bw.weight1); Add(bw.boneIndex2, bw.weight2); Add(bw.boneIndex3, bw.weight3); }
                            var b = m.bounds;
                            props.Add($"{r.name} mesh {m.name}: readable {m.isReadable}, vertices {m.vertexCount}, bindposes {m.bindposes?.Length ?? 0}, bones used {string.Join(" ", used.Select(kv => kv.Key + ":" + kv.Value.ToString("0")))}, bounds centre {b.center} size {b.size}, uv channels {string.Join("", Enumerable.Range(0, 4).Select(i => m.HasVertexAttribute((UnityEngine.Rendering.VertexAttribute)((int)UnityEngine.Rendering.VertexAttribute.TexCoord0 + i)) ? i.ToString() : ""))}");
                        }
                        r.ReleaseMeshes();
                    }
                    catch (Exception e) { props.Add($"{r.name}: meshes not readable: {e.Message}"); }
                }
                // Which character groups carry the prop meshes, so that a sign mesh could be added the same way.
                foreach (var g in all.OfType<CharacterGroup>())
                {
                    if (g.m_Characters == null) continue;
                    var withProps = g.m_Characters.SelectMany(ch => ch?.m_MeshPrefabs ?? new RenderPrefab[0]).Where(m => m != null && m.TryGet<CharacterProperties>(out var cp) && !string.IsNullOrEmpty(cp.m_AnimatedPropName)).Select(m => m.name).Distinct().ToList();
                    if (withProps.Count > 0) props.Add($"CharacterGroup {g.name}: {g.m_Characters.Length} characters, prop meshes {string.Join(",", withProps.Take(20))}");
                }
                // The game's data centre, for protests there too: what kind of building it is.
                foreach (var b in all.OfType<BuildingPrefab>().Where(b => b.name.IndexOf("ServerFarm", StringComparison.OrdinalIgnoreCase) >= 0 || b.name.IndexOf("DataCent", StringComparison.OrdinalIgnoreCase) >= 0))
                    props.Add($"Data centre {b.name}: lot {b.m_LotWidth}x{b.m_LotDepth}, components {string.Join(",", b.components.Select(c => c.GetType().Name))}" +
                        (b.TryGet<ObjectSubAreas>(out var sa) && sa.m_SubAreas != null ? ", sub-areas " + string.Join(",", sa.m_SubAreas.Select(a => a?.m_AreaPrefab?.name)) : ""));
                // Pipes and cables: how high the game places them, for the ground they reshape.
                foreach (var np in all.OfType<NetPrefab>().Where(n => n is PipelinePrefab || n is PowerLinePrefab))
                    if (ps.TryGetEntity(np, out var ne) && City.EM.HasComponent<PlaceableNetData>(ne))
                    {
                        var pd = City.EM.GetComponentData<PlaceableNetData>(ne);
                        var gd = City.EM.HasComponent<NetGeometryData>(ne) ? City.EM.GetComponentData<NetGeometryData>(ne) : default;
                        props.Add($"Net {np.name}: elevation {pd.m_ElevationRange.min}..{pd.m_ElevationRange.max}, placement {pd.m_PlacementFlags}, geometry {gd.m_Flags}, edge length {gd.m_EdgeLengthRange.min}..{gd.m_EdgeLengthRange.max}");
                    }
                Mod.log.Info($"Probe: {props.Count} prop meshes:\n  " + string.Join("\n  ", props.Take(400)));
            }
            catch (Exception e) { Mod.log.Warn("Probe: " + e); }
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
