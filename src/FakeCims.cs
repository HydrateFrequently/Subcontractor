using System;
using System.Collections.Generic;
using System.Linq;
using Game.Common;
using Game.Creatures;
using Game.Objects;
using Game.Prefabs;
using Game.Rendering;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    /// <summary>
    /// Fake protesters: cims made from the game's own resident cims (their bodies, clothes, hair and textures, drawn by the game), that stand
    /// still on a protest strip holding our sign. They are no citizens: no household, no trip, no needs, no statistics, no path. Traced in the
    /// game's code (the list of every system that could touch them is in the commit's report):
    /// <list type="bullet">
    /// <item>Made from a resident cim prefab's own archetype (ObjectData.m_Archetype, as TripNeededSystem.SpawnResident does), without
    /// Resident (so no system of citizens sees them), and without HumanCurrentLane, TripSource and Unspawned (so HumanNavigationSystem,
    /// CreatureSpawnSystem, the lanes and the moving search tree never see them: nobody can click them, no one walks around them).</item>
    /// <item>With the game's own Game.Debug.ActivitySpotHuman: the game's save (SerializerSystem) leaves out every entity that has it. They are
    /// also removed before every save, so not even their prefab is named in it.</item>
    /// <item>HumanMoveSystem still moves them: to where they stand, at speed 0, with the sign pose (activity 31) as their activity. Their four
    /// transform frames are also written here (as the game's ActivitySpotHumanSystem does), so they hold the pose while the game is paused.</item>
    /// <item>The sign is an ActivityPropPrefab entity owned by the cim (Owner, Relative), as the game's own held props are, and marked Secondary,
    /// so that SubObjectSystem does not take it away when the cim's props are updated. SecondaryObjectSystem would, if the cim were ever
    /// Updated again: the sign is then made again.</item>
    /// <item>Deleted, the game's own way: its systems take them out (UpdateGroupSystem, SecondaryObjectSystem takes the sign) and CleanUpSystem
    /// destroys them at the end of the frame.</item>
    /// </list>
    /// At the first frames of a city, one is made and taken away again as a self-test: any FAIL turns them off until the game is started again.
    /// config.json "fakeProtesters": false turns them off; "fakeProtestersMax" is the most at once at each place (up to 96).
    /// </summary>
    public static partial class Signs
    {
        private sealed class Fake
        {
            public Entity cim, sign, site;
            public float3 at;
            public quaternion facing;
            public int signIndex, made, remade, slot;
            public bool posed, held, standing;
        }

        private static readonly List<Fake> s_Fakes = new List<Fake>();
        private static readonly Dictionary<Entity, int> s_FakeWant = new Dictionary<Entity, int>();
        private static readonly List<Entity> s_HumanPrefabs = new List<Entity>();
        private static World s_HumanWorld;
        private static int s_FakeFrame, s_FakeSeed = 1, s_TestStage, s_TestAt, s_Checks;
        private static Fake s_Test;
        private static bool s_FakesFailed, s_FakeWasSaving;
        private static string s_FakeFail;
        private static readonly int[] CheckAt = { 600, 3600, 10800 }; // frames after the first fake was made: about 10 s, 1 min, 3 min

        /// <summary>Fake protesters are on: built at startup, allowed in config.json, and the self-test did not fail.</summary>
        public static bool FakesOn => (s_HeldOk || Hand.Count > 0) && Mod.config.fakeProtesters && !s_FakesFailed;

        /// <summary>The activity a fake protester stands in: the sign pose when it was given to the game at startup, else the game's plain idle.</summary>
        private static int Act(Fake f) => f.held ? HoldActivity : 0;
        private static int s_HeldSigns, s_StandingSigns, s_NoSign;

        /// <summary>The self-test passed in this city.</summary>
        public static bool FakesTested => s_TestStage == 9;

        /// <summary>From the protest (Crowd, every 5 s): how many fake protesters each site should have, in the order of the sites.</summary>
        public static void FakeWant(List<(Entity site, int count)> want)
        {
            s_FakeWant.Clear();
            int most = Math.Max(0, Mod.config.fakeProtestersMax);
            foreach (var (site, count) in want)
            {
                int n = Math.Min(count, most);
                if (n > 0) s_FakeWant[site] = n;
            }
            s_Reconcile = true;
        }

        public static int FakeCount(Entity site) => s_Fakes.Count(f => f.site == site);
        public static int FakeTotal => s_Fakes.Count;
        private static bool s_Reconcile;

        private static void ForgetFakes() { s_Fakes.Clear(); s_FakeWant.Clear(); s_Test = null; s_TestStage = 0; s_Checks = 0; s_HumanWorld = null; s_HumanPrefabs.Clear(); }

        /// <summary>SignSystem, every frame in Modification1, where the game makes objects.</summary>
        private static void ApplyFakes(EntityManager em, bool saving)
        {
            s_FakeFrame++;
            if (saving)
            {
                if (!s_FakeWasSaving)
                {
                    int n = RemoveFakes(em), c = Chirps.RemoveAll(em);
                    if (n > 0 || c > 0) Mod.log.Info($"Fake protesters: a save is coming, so {n} protesters and {c} protest chirps were taken away first; the protesters come back after it");
                }
                s_FakeWasSaving = true;
                return;
            }
            s_FakeWasSaving = false;
            Chirps.Apply(em);
            if (!FakesOn) { if (s_Fakes.Count > 0) RemoveFakes(em); return; }
            if (s_TestStage != 9) { SelfTest(em); return; }

            // Nothing to do in most frames: the game draws and animates them. The list is gone through when the protest says how many
            // (every 5 s), while some are still to be made, and once a second to see that the game has not taken one away.
            bool full = s_Fakes.Count == s_FakeWant.Values.Sum() || s_Full;
            if (!s_Reconcile && full && s_FakeFrame % 60 != 0) { KeepSome(em); Check(em); return; }
            s_Reconcile = false;
            // Those that are gone or no longer wanted.
            var have = new Dictionary<Entity, int>();
            for (int i = s_Fakes.Count - 1; i >= 0; i--)
            {
                var f = s_Fakes[i];
                bool alive = em.Exists(f.cim) && !em.HasComponent<Deleted>(f.cim);
                int n = have.TryGetValue(f.site, out var c) ? c : 0;
                bool wanted = s_FakeWant.TryGetValue(f.site, out var w) && n < w && em.Exists(f.site) && !em.HasComponent<Deleted>(f.site);
                if (!alive || !wanted)
                {
                    Gone(em, f);
                    s_Fakes.RemoveAt(i);
                    if (!alive) Mod.log.Warn("Fake protesters: one was taken away by the game; a new one is made");
                    continue;
                }
                have[f.site] = n + 1;
            }
            // Those that are missing: one per frame.
            bool made = false;
            foreach (var kv in s_FakeWant)
            {
                int n = have.TryGetValue(kv.Key, out var c) ? c : 0;
                if (n >= kv.Value) continue;
                int slot = 0;
                while (s_Fakes.Any(x => x.site == kv.Key && x.slot == slot)) slot++;
                var spot = Spot(em, kv.Key, slot);
                if (spot == null) continue;
                var f = Spawn(em, kv.Key, spot.Value.at, spot.Value.facing, out var why);
                if (f == null) { Fail("could not make one: " + why); return; }
                f.slot = slot;
                s_Fakes.Add(f);
                if (Mod.Diagnostics && (n == 0 || n + 1 == kv.Value)) Mod.log.Info($"Fake protesters: {(n == 0 ? "the first" : "the last")} made at site {kv.Key.Index}, at {f.at.x:0.0}, {f.at.y:0.0}, {f.at.z:0.0} ({n + 1} of {kv.Value} there)");
                made = true;
                break;
            }
            s_Full = !made;
            KeepSome(em);
            Check(em);
        }

        private static bool s_Full;

        /// <summary>
        /// The pose and the sign, the frame after a cim was made (the game sets up a new cim in its creation frame); after that each one is
        /// looked at only once in 8 s or so, a few per frame, to see that it still holds its pose and its sign.
        /// </summary>
        private static void KeepSome(EntityManager em)
        {
            for (int i = 0; i < s_Fakes.Count; i++)
            {
                var f = s_Fakes[i];
                if (s_FakeFrame - f.made < 1) continue;
                if (!f.posed || (s_FakeFrame + i) % 512 == 0) Keep(em, f);
            }
        }

        /// <summary>The place of the protester in a slot of a site (Crowd.Places: tight from the front middle outwards), facing the street.
        /// Null when the site has no places or the slot is past the last place.</summary>
        private static (float3 at, quaternion facing)? Spot(EntityManager em, Entity site, int slot)
        {
            if (!em.HasComponent<Transform>(site)) return null;
            var t = em.GetComponentData<Transform>(site);
            var name = City.Sys<PrefabSystem>().GetPrefab<PrefabBase>(em.GetComponentData<PrefabRef>(site))?.name;
            if (name == null || !Crowd.Places.TryGetValue(name, out var places) || slot >= places.Count) return null;
            var p = places[slot];
            // A little off the grid and each turned a little, so that it looks like a crowd and not a parade.
            uint h = (uint)(slot * 2654435761u + (uint)site.Index * 40503u);
            float jx = ((h >> 4) % 100 / 100f - 0.5f) * 0.24f, jz = ((h >> 12) % 100 / 100f - 0.5f) * 0.24f;
            var at = t.m_Position + math.mul(t.m_Rotation, new float3(p.x + jx, 0f, p.y + jz));
            // On the ground where it stands: the game's terrain height there (a building's lot is levelled into the terrain), not the
            // building's base height, which is off on a large lot (the data centre's plaza is 40-64 m from its middle).
            var hd = City.Sys<Game.Simulation.TerrainSystem>().GetHeightData();
            float ground = Game.Simulation.TerrainUtils.SampleHeight(ref hd, at);
            if (Mod.Diagnostics && s_HeightShown++ < 4) Mod.log.Info($"Fake protesters: place {slot} at site {site.Index}: building base y {t.m_Position.y:0.00}, ground there {ground:0.00} ({ground - t.m_Position.y:+0.00;-0.00} m)");
            if (math.isfinite(ground) && math.abs(ground - t.m_Position.y) < 20f) at.y = ground;
            float turn = (((h >> 20) % 100) / 100f - 0.5f) * 0.6f; // up to 17 degrees either way
            return (at, math.mul(t.m_Rotation, quaternion.RotateY(turn)));
        }

        /// <summary>A fake protester: one of the game's resident cims, made without its citizen. Its pose and sign follow the next frame.</summary>
        private static Fake Spawn(EntityManager em, Entity site, float3 at, quaternion facing, out string why)
        {
            why = null;
            var prefabs = HumanPrefabs(em);
            if (prefabs.Count == 0) { why = s_PoseOk ? "no resident cim of the game has the sign pose" : "no grown-up resident cim found"; return null; }
            uint seed = (uint)(s_FakeSeed++ * 2654435761u);
            var prefab = prefabs[(int)(seed % (uint)prefabs.Count)];
            var arch = em.GetComponentData<ObjectData>(prefab).m_Archetype;
            if (!arch.Valid) { why = "the cim's archetype is not valid"; return null; }
            var e = em.CreateEntity(arch); // with Created and Updated, as the game makes a cim
            em.RemoveComponent<Game.Creatures.Resident>(e);
            em.AddComponentData(e, new Game.Debug.ActivitySpotHuman { m_Activity = (ActivityType)(s_PoseOk ? HoldActivity : 0) });
            em.SetComponentData(e, new PrefabRef { m_Prefab = prefab });
            em.SetComponentData(e, new Transform(at, facing));
            em.SetComponentData(e, new PseudoRandomSeed((ushort)(seed >> 16)));
            em.SetComponentData(e, new Human());
            em.SetComponentData(e, Navigation(at, facing, s_PoseOk ? HoldActivity : 0));
            return new Fake { cim = e, site = site, at = at, facing = facing, signIndex = (int)(seed >> 8), made = s_FakeFrame, held = s_PoseOk };
        }

        private static HumanNavigation Navigation(float3 at, quaternion facing, int activity)
        {
            var ahead = math.mul(facing, new float3(0, 0, 1));
            return new HumanNavigation { m_TargetPosition = at, m_TargetDirection = math.normalizesafe(ahead.xz), m_MaxSpeed = 0f, m_TargetActivity = (byte)activity };
        }

        /// <summary>
        /// Keeps the pose (Creatures.InitializeSystem resets the navigation of a new cim) and the four frames the game draws from, and makes the
        /// sign when it is not there.
        /// </summary>
        private static void Keep(EntityManager em, Fake f)
        {
            if (!em.Exists(f.cim) || em.HasComponent<Deleted>(f.cim)) return;
            var nav = em.GetComponentData<HumanNavigation>(f.cim);
            int act = Act(f);
            if (nav.m_TargetActivity != act || nav.m_MaxSpeed != 0f || math.distance(nav.m_TargetPosition, f.at) > 0.01f)
                em.SetComponentData(f.cim, Navigation(f.at, f.facing, act));
            var frames = em.GetBuffer<TransformFrame>(f.cim);
            bool frameOk = frames.Length == 4;
            for (int i = 0; frameOk && i < 4; i++) frameOk = frames[i].m_Activity == act && frames[i].m_State == TransformState.Idle;
            if (!frameOk)
            {
                var tf = new TransformFrame(new Transform(f.at, f.facing)) { m_State = TransformState.Idle, m_Activity = (byte)act };
                frames.ResizeUninitialized(4);
                for (int i = 0; i < 4; i++) frames[i] = tf;
            }
            if (!em.Exists(f.sign) || em.HasComponent<Deleted>(f.sign))
            {
                if (f.posed) { f.remade++; Mod.log.Warn($"Fake protesters: a sign was taken away by the game (the cim was updated); made again ({f.remade})"); }
                f.sign = MakeSign(em, f);
                if (f.sign == Entity.Null)
                {
                    // No protester without a sign: this one goes (taken off the list at the next look); after many in a row, no more are made.
                    Gone(em, f);
                    if (++s_NoSign >= 8) Fail("8 protesters in a row could get neither a held sign nor a standing one");
                    return;
                }
                s_NoSign = 0;
            }
            f.posed = true;
        }

        /// <summary>
        /// The protester's sign: held in the raised hand (our ActivityPropPrefab, owned by the cim the way the game's held props are); if that
        /// cannot be made, the standing picket sign (Signs.Protest, a plain static object, the kind drawn in the game as the office's signs)
        /// at the protester's side. Null when neither can be made.
        /// </summary>
        private static Entity MakeSign(EntityManager em, Fake f)
        {
            if (s_HeldOk && !f.standing)
            {
                var held = HeldSign(em, f, out var why);
                if (held != Entity.Null)
                {
                    if (s_HeldSigns++ == 0) Mod.log.Info("Fake protesters: signs held in the raised hand (the held sign)");
                    return held;
                }
                Mod.log.Warn($"Fake protesters: a held sign could not be made ({why}); this protester gets the hand sign");
                f.standing = true;
            }
            var hand = HandSign(em, f, out var why2);
            if (hand != Entity.Null)
            {
                if (s_StandingSigns++ == 0 && Mod.Diagnostics) Mod.log.Info($"Fake protesters: the hand sign, at the {(f.held ? "raised" : "lowered")} hand{(s_HeldOk ? "" : " (no held signs: see the startup check)")}");
                return hand;
            }
            Mod.log.Warn($"Fake protesters: no sign could be made for a protester ({why2})");
            return Entity.Null;
        }

        private static Entity HeldSign(EntityManager em, Fake f, out string why)
        {
            why = null;
            var ps = City.Sys<PrefabSystem>();
            if (s_HeldProps.Count == 0) { why = "no held sign props"; return Entity.Null; }
            if (!ps.TryGetEntity(s_HeldProps[(int)((uint)f.signIndex % (uint)s_HeldProps.Count)], out var pe) || !em.HasComponent<ObjectData>(pe)) { why = "the held sign prop is not in the game"; return Entity.Null; }
            var arch = em.GetComponentData<ObjectData>(pe).m_Archetype;
            if (!arch.Valid) { why = "the held sign's archetype is not valid"; return Entity.Null; }
            var s = em.CreateEntity(arch);
            em.RemoveComponent<Static>(s); // not in the static search tree: it moves with its cim
            em.SetComponentData(s, new PrefabRef { m_Prefab = pe });
            var t = em.GetComponentData<Transform>(f.cim);
            em.SetComponentData(s, t);
            em.SetComponentData(s, em.GetComponentData<PseudoRandomSeed>(f.cim));
            em.AddComponentData(s, new Owner(f.cim));
            em.AddComponentData(s, new Relative(new Transform(float3.zero, quaternion.identity), new int3(0, -1, -1)));
            em.AddComponentData(s, new InterpolatedTransform(t));
            em.AddComponent<Secondary>(s);
            em.AddComponentData(s, new Game.Debug.ActivitySpotHuman { m_Activity = (ActivityType)HoldActivity });
            return s;
        }

        /// <summary>
        /// The hand sign: a plain object of the held sign's shape, owned by the cim and placed relative to it (Owner, Relative), as the game
        /// places the things its cims carry, at the hand: where the startup check measured the raised hand, or at the side when the pose is
        /// not in. Drawn with its cim (the game culls relative objects with their owner).
        /// </summary>
        private static Entity HandSign(EntityManager em, Fake f, out string why)
        {
            why = null;
            var ps = City.Sys<PrefabSystem>();
            if (Hand.Count == 0) { why = "no hand signs were made at startup"; return Entity.Null; }
            if (!ps.TryGetEntity(Hand[(int)((uint)f.signIndex % (uint)Hand.Count)], out var pe) || !em.HasComponent<ObjectData>(pe)) { why = "the hand sign is not in the game"; return Entity.Null; }
            var arch = em.GetComponentData<ObjectData>(pe).m_Archetype;
            if (!arch.Valid) { why = "the hand sign's archetype is not valid"; return Entity.Null; }
            var gender = Gender(em, f.cim);
            // Measured at startup (Held): the raised hand; at the side, the selfie's first frame (arm down): 0.22, 0.87, -0.05.
            float3 at = f.held && s_Hand.TryGetValue(gender, out var h) ? h : new float3(0.22f, 0.87f, 0f);
            var s = em.CreateEntity(arch);
            em.RemoveComponent<Static>(s); // it moves with its cim: not in the static search tree
            em.SetComponentData(s, new PrefabRef { m_Prefab = pe });
            var t = em.GetComponentData<Transform>(f.cim);
            var world = new Transform(t.m_Position + math.mul(t.m_Rotation, at), t.m_Rotation);
            em.SetComponentData(s, world);
            em.AddComponentData(s, new Owner(f.cim));
            em.AddComponentData(s, new Relative(new Transform(at, quaternion.identity), new int3(0, -1, -1)));
            em.AddComponentData(s, new InterpolatedTransform(world));
            em.AddComponent<Secondary>(s);
            em.AddComponentData(s, new Game.Debug.ActivitySpotHuman());
            if (Mod.Diagnostics && s_HandShown++ < 2) Mod.log.Info($"Fake protesters: hand sign for a {gender} cim at {at.x:0.00}, {at.y:0.00}, {at.z:0.00} m from its feet");
            return s;
        }

        private static int s_HandShown, s_HeightShown;

        private static GenderMask Gender(EntityManager em, Entity cim)
        {
            var prefab = em.GetComponentData<PrefabRef>(cim).m_Prefab;
            if (!em.HasBuffer<CharacterElement>(prefab)) return GenderMask.Male;
            var chars = em.GetBuffer<CharacterElement>(prefab, true);
            if (chars.Length == 0) return GenderMask.Male;
            var style = City.Sys<PrefabSystem>().GetPrefab<PrefabBase>(chars[0].m_Style) as CharacterStyle;
            return style != null && style.m_Gender == GenderMask.Female ? GenderMask.Female : GenderMask.Male;
        }

        /// <summary>The game's resident cims that are grown-ups and whose every look has the sign pose.</summary>
        private static List<Entity> HumanPrefabs(EntityManager em)
        {
            if (s_HumanWorld == em.World) return s_HumanPrefabs;
            s_HumanWorld = em.World;
            s_HumanPrefabs.Clear();
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<ObjectData>(), ComponentType.ReadOnly<HumanData>(), ComponentType.ReadOnly<ResidentData>(), ComponentType.ReadOnly<PrefabData>());
            using (var es = q.ToEntityArray(Allocator.Temp))
                foreach (var p in es)
                {
                    if ((em.GetComponentData<ResidentData>(p).m_Age & AgeMask.Adult) == 0 || !em.HasBuffer<CharacterElement>(p)) continue;
                    var chars = em.GetBuffer<CharacterElement>(p, true);
                    bool all = chars.Length > 0;
                    for (int i = 0; all && s_PoseOk && i < chars.Length; i++) all = StyleHasPose(em, chars[i].m_Style);
                    if (all) s_HumanPrefabs.Add(p);
                }
            var ps = City.Sys<PrefabSystem>();
            if (s_HumanPrefabs.Count == 0)
            {
                // Why none: the looks of the grown-up resident cims, and which of them have the pose.
                var seen = new SortedDictionary<string, bool>();
                using (var es = q.ToEntityArray(Allocator.Temp))
                    foreach (var p in es)
                        if ((em.GetComponentData<ResidentData>(p).m_Age & AgeMask.Adult) != 0 && em.HasBuffer<CharacterElement>(p))
                            foreach (var c in em.GetBuffer<CharacterElement>(p, true)) seen[ps.GetPrefab<PrefabBase>(c.m_Style)?.name ?? "?"] = StyleHasPose(em, c.m_Style);
                Mod.log.Warn("Fake protesters: no grown-up resident cim has the sign pose in every look; looks seen: " + string.Join(", ", seen.Select(kv => kv.Key + (kv.Value ? " (pose)" : ""))));
            }
            q.Dispose();
            Mod.log.Info($"Fake protesters: {s_HumanPrefabs.Count} of the game's grown-up resident cims have the sign pose in every look: {string.Join(", ", s_HumanPrefabs.Take(12).Select(p => ps.GetPrefab<PrefabBase>(p)?.name))}");
            return s_HumanPrefabs;
        }

        private static bool StyleHasPose(EntityManager em, Entity style)
        {
            if (!em.HasBuffer<Game.Prefabs.AnimationClip>(style)) return false;
            var clips = em.GetBuffer<Game.Prefabs.AnimationClip>(style, true);
            for (int i = 0; i < clips.Length; i++) if (clips[i].m_Activity == (ActivityType)HoldActivity) return true;
            return false;
        }

        /// <summary>Takes a fake protester away, the game's way: Deleted, then the game's systems let go of it and destroy it.</summary>
        private static void Gone(EntityManager em, Fake f)
        {
            if (em.Exists(f.sign) && !em.HasComponent<Deleted>(f.sign)) em.AddComponent<Deleted>(f.sign);
            if (em.Exists(f.cim) && !em.HasComponent<Deleted>(f.cim)) em.AddComponent<Deleted>(f.cim);
        }

        private static int RemoveFakes(EntityManager em)
        {
            int n = s_Fakes.Count;
            foreach (var f in s_Fakes) Gone(em, f);
            s_Fakes.Clear();
            if (s_Test != null) { Gone(em, s_Test); s_Test = null; if (s_TestStage != 9) s_TestStage = 0; }
            return n;
        }

        private static void Fail(string why)
        {
            if (s_FakesFailed) return;
            s_FakesFailed = true;
            s_FakeFail = why;
            Mod.log.Warn("Fake protesters: FAIL, so there are none until the game is started again: " + why);
        }

        /// <summary>
        /// The self-test, in the first frames of a city: one fake protester is made where the city's middle is, checked part by part, and
        /// taken away again. Stages: 0 make, 1 pose and sign, 2 and on check, 5 taken away, then checked gone; 9 PASS.
        /// </summary>
        private static void SelfTest(EntityManager em)
        {
            var log = new List<string>();
            try
            {
                switch (s_TestStage)
                {
                    case 0:
                        s_Test = Spawn(em, Entity.Null, new float3(0f, 0f, 0f), quaternion.identity, out var why);
                        if (s_Test == null) { Fail("self-test: " + why); return; }
                        s_TestStage = 1; s_TestAt = s_FakeFrame;
                        return;
                    case 1:
                        if (s_FakeFrame - s_TestAt < 2) return; // the game sets the new cim up in its creation frame
                        Keep(em, s_Test);
                        s_TestStage = 2; s_TestAt = s_FakeFrame;
                        return;
                    case 2:
                        if (s_FakeFrame - s_TestAt < 3) return;
                        Inspect(em, s_Test, log, true);
                        Gone(em, s_Test);
                        s_TestStage = 3; s_TestAt = s_FakeFrame;
                        Mod.log.Info("Fake protesters, self-test (made one, checked it, took it away):\n  " + string.Join("\n  ", log));
                        if (log.Any(l => l.StartsWith("FAIL"))) Fail("self-test: " + string.Join("; ", log.Where(l => l.StartsWith("FAIL"))));
                        return;
                    case 3:
                        bool gone = !em.Exists(s_Test.cim) && (s_Test.sign == Entity.Null || !em.Exists(s_Test.sign));
                        if (gone)
                        {
                            Mod.log.Info($"Fake protesters, self-test: PASS, taken away and destroyed by the game {s_FakeFrame - s_TestAt} frames later; fake protesters are on (at most {Mod.config.fakeProtestersMax} at each place)");
                            s_Test = null; s_TestStage = 9;
                        }
                        else if (s_FakeFrame - s_TestAt > 120) Fail($"self-test: still there 120 frames after it was taken away (cim {(em.Exists(s_Test.cim) ? "there" : "gone")}, sign {(em.Exists(s_Test.sign) ? "there" : "gone")})");
                        return;
                }
            }
            catch (Exception e)
            {
                if (s_Test != null) { try { Gone(em, s_Test); } catch { } }
                Fail("self-test: " + e.Message);
            }
        }

        /// <summary>Checks one fake protester part by part, as PASS or FAIL lines.</summary>
        private static void Inspect(EntityManager em, Fake f, List<string> log, bool test)
        {
            // Line: a check that guards against a crash, a stray entity or a damaged save; a FAIL turns fake protesters off.
            // Note: a check against what is expected only, logged as PASS or NOTE, which stops nothing.
            void Line(bool ok, string what) => log.Add((ok ? "PASS " : "FAIL ") + what);
            void Note(bool ok, string what) => log.Add((ok ? "PASS " : "NOTE ") + what);
            var e = f.cim;
            bool alive = em.Exists(e) && !em.HasComponent<Deleted>(e);
            Line(alive, "the cim is there");
            if (!alive) return;
            var name = City.Sys<PrefabSystem>().GetPrefab<PrefabBase>(em.GetComponentData<PrefabRef>(e).m_Prefab)?.name;
            Line(!em.HasComponent<Game.Creatures.Resident>(e) && !em.HasComponent<HumanCurrentLane>(e) && !em.HasComponent<TripSource>(e) && !em.HasComponent<Unspawned>(e),
                $"{name}: no citizen, no lane, no trip, not unspawned");
            Line(em.HasComponent<Game.Debug.ActivitySpotHuman>(e), "marked to be left out of saves (ActivitySpotHuman)");
            var nav = em.GetComponentData<HumanNavigation>(e);
            Note(nav.m_TargetActivity == Act(f) && nav.m_MaxSpeed == 0f, $"standing still {(f.held ? "in the sign pose" : "(plain idle)")} (activity {nav.m_TargetActivity}, speed {nav.m_MaxSpeed})");
            var frames = em.GetBuffer<TransformFrame>(e, true);
            bool fr = frames.Length == 4;
            for (int i = 0; fr && i < frames.Length; i++) fr = frames[i].m_Activity == Act(f);
            Note(fr, $"the game's {frames.Length} frames hold the pose (activities {string.Join(",", Enumerable.Range(0, frames.Length).Select(i => (int)frames[i].m_Activity))}, states {string.Join(",", Enumerable.Range(0, frames.Length).Select(i => frames[i].m_State))})");
            float moved = math.distance(em.GetComponentData<Transform>(e).m_Position, f.at);
            Note(moved < 0.05f, $"where it was put ({moved:0.000} m off)");
            bool group = em.HasBuffer<MeshGroup>(e) && em.GetBuffer<MeshGroup>(e, true).Length > 0;
            if (group)
            {
                var chars = em.GetBuffer<CharacterElement>(em.GetComponentData<PrefabRef>(e).m_Prefab, true);
                int g = em.GetBuffer<MeshGroup>(e, true)[0].m_SubMeshGroup;
                Note(g >= 0 && g < chars.Length && (!f.held || StyleHasPose(em, chars[g].m_Style)), $"the game chose its look ({g}){(f.held ? ", which has the pose" : "")}");
            }
            else log.Add("INFO the game has not chosen its look yet (MeshGroup, set when it is first drawn)");
            var objects = City.Sys<Game.Objects.SearchSystem>();
            var moving = objects.GetMovingSearchTree(true, out var d1); d1.Complete();
            var statics = objects.GetStaticSearchTree(true, out var d2); d2.Complete();
            Line(!moving.TryGet(e, out _) && !statics.TryGet(e, out _), "in no search tree (no one can click it or walk around it)");
            var s = f.sign;
            bool sign = s != Entity.Null && em.Exists(s) && !em.HasComponent<Deleted>(s);
            Line(sign, "the sign is there");
            if (!sign) return;
            if (!em.HasComponent<Owner>(s))
            {
                log.Add("INFO the sign stands on its own (not expected)");
                Note(statics.TryGet(s, out _), "the standing sign is in the game's static search tree (what the game draws is picked from it)");
                Line(em.HasComponent<Game.Debug.ActivitySpotHuman>(s), "the sign is marked to be left out of saves");
                if (!test)
                {
                    int c2 = em.HasComponent<CullingInfo>(e) ? em.GetComponentData<CullingInfo>(e).m_CullingIndex : -1, s2 = em.HasComponent<CullingInfo>(s) ? em.GetComponentData<CullingInfo>(s).m_CullingIndex : -1;
                    log.Add($"cim culling index {c2}, sign culling index {s2}{(c2 == 0 ? " (0: not drawn now, far from the camera)" : "")}");
                }
                return;
            }
            log.Add(em.HasBuffer<Game.Rendering.Animated>(s) ? "INFO the sign is the held sign" : "INFO the sign is the hand sign");
            Line(em.HasComponent<Owner>(s) && em.GetComponentData<Owner>(s).m_Owner == e && em.HasComponent<Relative>(s) && em.HasComponent<Secondary>(s) && !em.HasComponent<Static>(s),
                "the sign is held by the cim (Owner, Relative, Secondary, not Static)");
            bool listed = false;
            if (em.HasBuffer<Game.Objects.SubObject>(e)) { var subs = em.GetBuffer<Game.Objects.SubObject>(e, true); for (int i = 0; i < subs.Length; i++) listed |= subs[i].m_SubObject == s; }
            Note(listed, "the game listed the sign among the cim's sub-objects");
            Line(!moving.TryGet(s, out _) && !statics.TryGet(s, out _), "the sign is in no search tree");
            Line(em.HasComponent<Game.Debug.ActivitySpotHuman>(s), "the sign is marked to be left out of saves");
            if (test) return;
            // Drawn: only near the camera do the game's culling and animation take it.
            int cc = em.HasComponent<CullingInfo>(e) ? em.GetComponentData<CullingInfo>(e).m_CullingIndex : -1;
            int sc = em.HasComponent<CullingInfo>(s) ? em.GetComponentData<CullingInfo>(s).m_CullingIndex : -1;
            log.Add($"cim culling index {cc}, sign culling index {sc}{(cc == 0 ? " (0: not drawn now, far from the camera)" : "")}");
            if (cc > 0) log.Add("cim body: " + Playing(em, e, true));
            if (sc > 0 && em.HasBuffer<Game.Rendering.Animated>(s)) log.Add("sign: " + Playing(em, s, false));
        }

        /// <summary>Which activity the game plays on an animated entity's first mesh, against the sign pose.</summary>
        private static string Playing(EntityManager em, Entity e, bool body)
        {
            if (!em.HasBuffer<Animated>(e) || em.GetBuffer<Animated>(e, true).Length == 0) return "FAIL, nothing animated";
            int ci = em.GetBuffer<Animated>(e, true)[0].m_ClipIndexBody0;
            Entity clipsOf = em.GetComponentData<PrefabRef>(e).m_Prefab;
            if (body)
            {
                var chars = em.GetBuffer<CharacterElement>(clipsOf, true);
                int g = em.HasBuffer<MeshGroup>(e) && em.GetBuffer<MeshGroup>(e, true).Length > 0 ? em.GetBuffer<MeshGroup>(e, true)[0].m_SubMeshGroup : 0;
                if (g < 0 || g >= chars.Length) return "FAIL, no look";
                clipsOf = chars[g].m_Style;
            }
            if (ci < 0 || !em.HasBuffer<Game.Prefabs.AnimationClip>(clipsOf) || ci >= em.GetBuffer<Game.Prefabs.AnimationClip>(clipsOf, true).Length) return $"FAIL, no clip ({ci})";
            var c = em.GetBuffer<Game.Prefabs.AnimationClip>(clipsOf, true)[ci];
            return c.m_Activity == (ActivityType)HoldActivity ? "PASS, the sign pose plays" : $"FAIL, it plays activity {(int)c.m_Activity} ({c.m_Type})";
        }

        /// <summary>The first fake protester, checked about 10 s, 1 min and 3 min after it was made.</summary>
        private static void Check(EntityManager em)
        {
            if (!Mod.Diagnostics) return;
            if (s_Checks >= CheckAt.Length || s_Fakes.Count == 0) return;
            var f = s_Fakes[0];
            if (s_FakeFrame - f.made < CheckAt[s_Checks]) return;
            s_Checks++;
            var log = new List<string>();
            Inspect(em, f, log, false);
            Mod.log.Info($"Fake protesters, check {s_Checks} of the first one ({s_FakeFrame - f.made} frames after it was made):\n  " + string.Join("\n  ", log));
        }

        /// <summary>
        /// In the save itself (first in the Serialize phase): no fake protester and no sign of theirs may be written (the save would leave them
        /// out anyway, but it would still name their prefabs). Any still there is taken away now: FAIL in the log; otherwise PASS.
        /// </summary>
        public static void FakeSaveCheck(EntityManager em)
        {
            var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Game.Debug.ActivitySpotHuman>() }, None = new[] { ComponentType.ReadOnly<Deleted>() } });
            int n = 0;
            using (var es = q.ToEntityArray(Allocator.Temp))
                if (es.Length > 0)
                {
                    // A standing sign is in the static search tree: out of it now, as the game's CleanUpSystem destroys it at the end of this
                    // frame, before the search tree would see it (as Signs.RemoveAll does).
                    var tree = City.Sys<Game.Objects.SearchSystem>().GetStaticSearchTree(false, out var deps);
                    deps.Complete();
                    foreach (var e in es) { if (em.HasComponent<Static>(e)) tree.TryRemove(e); em.AddComponent<Deleted>(e); n++; }
                }
            q.Dispose();
            s_Fakes.Clear();
            if (n == 0) Mod.log.Info("Fake protesters, save check: PASS, none goes into the save");
            else Mod.log.Warn($"Fake protesters, save check: FAIL, {n} (cims and signs) were still there; taken away now, before the save is written");
        }
    }
}
