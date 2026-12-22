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
            public bool posed;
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
        public static bool FakesOn => s_HeldOk && Mod.config.fakeProtesters && !s_FakesFailed;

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
                    int n = RemoveFakes(em);
                    if (n > 0) Mod.log.Info($"Fake protesters: a save is coming, so {n} were taken away first; they come back after it");
                }
                s_FakeWasSaving = true;
                return;
            }
            s_FakeWasSaving = false;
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
                if (n == 0 || n + 1 == kv.Value) Mod.log.Info($"Fake protesters: {(n == 0 ? "the first" : "the last")} made at site {kv.Key.Index}, at {f.at.x:0.0}, {f.at.y:0.0}, {f.at.z:0.0} ({n + 1} of {kv.Value} there)");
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
            float turn = (((h >> 20) % 100) / 100f - 0.5f) * 0.6f; // up to 17 degrees either way
            return (at, math.mul(t.m_Rotation, quaternion.RotateY(turn)));
        }

        /// <summary>A fake protester: one of the game's resident cims, made without its citizen. Its pose and sign follow the next frame.</summary>
        private static Fake Spawn(EntityManager em, Entity site, float3 at, quaternion facing, out string why)
        {
            why = null;
            var prefabs = HumanPrefabs(em);
            if (prefabs.Count == 0) { why = "no resident cim of the game has the sign pose"; return null; }
            uint seed = (uint)(s_FakeSeed++ * 2654435761u);
            var prefab = prefabs[(int)(seed % (uint)prefabs.Count)];
            var arch = em.GetComponentData<ObjectData>(prefab).m_Archetype;
            if (!arch.Valid) { why = "the cim's archetype is not valid"; return null; }
            var e = em.CreateEntity(arch); // with Created and Updated, as the game makes a cim
            em.RemoveComponent<Game.Creatures.Resident>(e);
            em.AddComponentData(e, new Game.Debug.ActivitySpotHuman { m_Activity = (ActivityType)HoldActivity });
            em.SetComponentData(e, new PrefabRef { m_Prefab = prefab });
            em.SetComponentData(e, new Transform(at, facing));
            em.SetComponentData(e, new PseudoRandomSeed((ushort)(seed >> 16)));
            em.SetComponentData(e, new Human());
            em.SetComponentData(e, Navigation(at, facing));
            return new Fake { cim = e, site = site, at = at, facing = facing, signIndex = (int)((seed >> 8) % (uint)Math.Max(1, s_HeldProps.Count)), made = s_FakeFrame };
        }

        private static HumanNavigation Navigation(float3 at, quaternion facing)
        {
            var ahead = math.mul(facing, new float3(0, 0, 1));
            return new HumanNavigation { m_TargetPosition = at, m_TargetDirection = math.normalizesafe(ahead.xz), m_MaxSpeed = 0f, m_TargetActivity = HoldActivity };
        }

        /// <summary>
        /// Keeps the pose (Creatures.InitializeSystem resets the navigation of a new cim) and the four frames the game draws from, and makes the
        /// sign when it is not there.
        /// </summary>
        private static void Keep(EntityManager em, Fake f)
        {
            if (!em.Exists(f.cim) || em.HasComponent<Deleted>(f.cim)) return;
            var nav = em.GetComponentData<HumanNavigation>(f.cim);
            if (nav.m_TargetActivity != HoldActivity || nav.m_MaxSpeed != 0f || math.distance(nav.m_TargetPosition, f.at) > 0.01f)
                em.SetComponentData(f.cim, Navigation(f.at, f.facing));
            var frames = em.GetBuffer<TransformFrame>(f.cim);
            bool frameOk = frames.Length == 4;
            for (int i = 0; frameOk && i < 4; i++) frameOk = frames[i].m_Activity == HoldActivity && frames[i].m_State == TransformState.Idle;
            if (!frameOk)
            {
                var tf = new TransformFrame(new Transform(f.at, f.facing)) { m_State = TransformState.Idle, m_Activity = HoldActivity };
                frames.ResizeUninitialized(4);
                for (int i = 0; i < 4; i++) frames[i] = tf;
            }
            if (!em.Exists(f.sign) || em.HasComponent<Deleted>(f.sign))
            {
                if (f.posed) { f.remade++; Mod.log.Warn($"Fake protesters: a sign was taken away by the game (the cim was updated); made again ({f.remade})"); }
                f.sign = MakeSign(em, f);
            }
            f.posed = true;
        }

        /// <summary>The sign in the cim's hand: our ActivityPropPrefab, owned by the cim the way the game's held props are.</summary>
        private static Entity MakeSign(EntityManager em, Fake f)
        {
            var ps = City.Sys<PrefabSystem>();
            if (s_HeldProps.Count == 0 || !ps.TryGetEntity(s_HeldProps[f.signIndex % s_HeldProps.Count], out var pe)) return Entity.Null;
            var arch = em.GetComponentData<ObjectData>(pe).m_Archetype;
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
                    for (int i = 0; all && i < chars.Length; i++) all = StyleHasPose(em, chars[i].m_Style);
                    if (all) s_HumanPrefabs.Add(p);
                }
            q.Dispose();
            var ps = City.Sys<PrefabSystem>();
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
            void Line(bool ok, string what) => log.Add((ok ? "PASS " : "FAIL ") + what);
            var e = f.cim;
            bool alive = em.Exists(e) && !em.HasComponent<Deleted>(e);
            Line(alive, "the cim is there");
            if (!alive) return;
            var name = City.Sys<PrefabSystem>().GetPrefab<PrefabBase>(em.GetComponentData<PrefabRef>(e).m_Prefab)?.name;
            Line(!em.HasComponent<Game.Creatures.Resident>(e) && !em.HasComponent<HumanCurrentLane>(e) && !em.HasComponent<TripSource>(e) && !em.HasComponent<Unspawned>(e),
                $"{name}: no citizen, no lane, no trip, not unspawned");
            Line(em.HasComponent<Game.Debug.ActivitySpotHuman>(e), "marked to be left out of saves (ActivitySpotHuman)");
            var nav = em.GetComponentData<HumanNavigation>(e);
            Line(nav.m_TargetActivity == HoldActivity && nav.m_MaxSpeed == 0f, $"standing still in the sign pose (activity {nav.m_TargetActivity}, speed {nav.m_MaxSpeed})");
            var frames = em.GetBuffer<TransformFrame>(e, true);
            bool fr = frames.Length == 4;
            for (int i = 0; fr && i < frames.Length; i++) fr = frames[i].m_Activity == HoldActivity;
            Line(fr, $"the game's {frames.Length} frames hold the pose");
            float moved = math.distance(em.GetComponentData<Transform>(e).m_Position, f.at);
            Line(moved < 0.05f, $"where it was put ({moved:0.000} m off)");
            bool group = em.HasBuffer<MeshGroup>(e) && em.GetBuffer<MeshGroup>(e, true).Length > 0;
            if (group)
            {
                var chars = em.GetBuffer<CharacterElement>(em.GetComponentData<PrefabRef>(e).m_Prefab, true);
                int g = em.GetBuffer<MeshGroup>(e, true)[0].m_SubMeshGroup;
                Line(g >= 0 && g < chars.Length && StyleHasPose(em, chars[g].m_Style), $"the game chose its look ({g}), which has the pose");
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
            Line(em.HasComponent<Owner>(s) && em.GetComponentData<Owner>(s).m_Owner == e && em.HasComponent<Relative>(s) && em.HasComponent<Secondary>(s) && !em.HasComponent<Static>(s),
                "the sign is held by the cim (Owner, Relative, Secondary, not Static)");
            bool listed = false;
            if (em.HasBuffer<Game.Objects.SubObject>(e)) { var subs = em.GetBuffer<Game.Objects.SubObject>(e, true); for (int i = 0; i < subs.Length; i++) listed |= subs[i].m_SubObject == s; }
            Line(listed, "the game listed the sign among the cim's sub-objects");
            Line(!moving.TryGet(s, out _) && !statics.TryGet(s, out _), "the sign is in no search tree");
            Line(em.HasComponent<Game.Debug.ActivitySpotHuman>(s), "the sign is marked to be left out of saves");
            if (test) return;
            // Drawn: only near the camera do the game's culling and animation take it.
            int cc = em.HasComponent<CullingInfo>(e) ? em.GetComponentData<CullingInfo>(e).m_CullingIndex : -1;
            int sc = em.HasComponent<CullingInfo>(s) ? em.GetComponentData<CullingInfo>(s).m_CullingIndex : -1;
            log.Add($"cim culling index {cc}, sign culling index {sc}{(cc == 0 ? " (0: not drawn now, far from the camera)" : "")}");
            if (cc > 0) log.Add("cim body: " + Playing(em, e, true));
            if (sc > 0) log.Add("sign: " + Playing(em, s, false));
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
            if (!s_HeldOk) return;
            var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Game.Debug.ActivitySpotHuman>() }, None = new[] { ComponentType.ReadOnly<Deleted>() } });
            int n = 0;
            using (var es = q.ToEntityArray(Allocator.Temp)) foreach (var e in es) { em.AddComponent<Deleted>(e); n++; }
            q.Dispose();
            s_Fakes.Clear();
            if (n == 0) Mod.log.Info("Fake protesters, save check: PASS, none goes into the save");
            else Mod.log.Warn($"Fake protesters, save check: FAIL, {n} (cims and signs) were still there; taken away now, before the save is written");
        }
    }
}
