using System;
using System.Collections.Generic;
using System.Linq;
using Colossal;
using Game.Citizens;
using Game.Common;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;

namespace CityMcp
{
    /// <summary>
    /// Chirps about the protest, as the game's own Chirper shows them (texts approved by the owner, 2026-12-22). One chirp prefab per kind;
    /// the game picks one of its texts at random (RandomLocalizationInitializeSystem), the sender is a grown-up citizen who lives in the city,
    /// as CreateChirpSystem picks one. Never in a save: marked with the game's ActivitySpotHuman, which its save leaves out, and taken away
    /// before every save (so a city saved with them has nothing of the mod, and no empty chirp is left when the mod is removed).
    /// At most one every 4 minutes and 6 an hour, and never two of ours without a chirp of the game's in between.
    /// </summary>
    public static class Chirps
    {
        public enum Kind { Start, Grow, DataCentre, Full, End }

        private static readonly Dictionary<Kind, string[]> Texts = new Dictionary<Kind, string[]>
        {
            [Kind.Start] = new[]
            {
                "There's a crowd outside the Subcontracting Office. One sign says AI TOOK OUR JOBS. Mine says I WAS GOING TO BE LATE ANYWAY. #protest",
                "Just walked past the Subcontracting Office. Apparently a chatbot plans the city now and nobody told the planning department. #WhoSignedThis",
                "Saw a road move this morning and nobody was holding a shovel. That's it, I'm making a sign. #AITookOurJobs",
                "First day of the protest. Brought snacks. Brought a sign. Forgot why. Something about tokens? #HumansPlanCities",
            },
            [Kind.Grow] = new[]
            {
                "Every time someone sends another prompt, eight more of us show up. Do the math, AI. Oh wait, you can. #StopTheSubcontractor",
                "Ran out of cardboard for signs. Could someone ask the AI to zone a cardboard factory? ...wait. #conflicted",
                "My sign says WE WANT CHEAP RAM. I don't know what RAM is. Still want it cheap. #solidarity",
                "The crowd at the office keeps growing. Someone's selling lemonade. Someone else is selling better lemonade. Market forces! #protest",
                "Overheard at the protest: \"My roads were hand-drawn.\" Respect. #MyRoadsWereHandDrawn",
            },
            [Kind.DataCentre] = new[]
            {
                "Protesting at the data centre. It hums. It blinks. It doesn't care. Neither does my sign. #NoMoreDataCenters",
                "Pro tip: the data centre is the warmest place in town to protest in winter. Still against it. #NoMoreDataCenters",
            },
            [Kind.Full] = new[]
            {
                "Ninety-six of us out here now. The servers hum louder when we chant. Coincidence? #StopTheSubcontractor",
            },
            [Kind.End] = new[]
            {
                "The protest is over. The AI finished its work. My feet hurt. The roads look... honestly fine? Don't tell anyone. #conflicted",
                "Folded up my sign for today. See you at the next prompt. #TokensAreNotTaxes",
                "Protest's over. I asked the AI how it felt about it. It said \"Great question!\" #BringBackThePlanningDept",
            },
        };

        private static string Id(Kind k) => "Subcontractor.Chirp." + k;
        private static readonly Dictionary<Kind, CitizenChirpPrefab> s_Prefabs = new Dictionary<Kind, CitizenChirpPrefab>();

        private sealed class Source : IDictionarySource
        {
            public IEnumerable<KeyValuePair<string, string>> ReadEntries(IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
            {
                foreach (var kv in Texts)
                {
                    indexCounts[Id(kv.Key)] = kv.Value.Length;
                    for (int i = 0; i < kv.Value.Length; i++) yield return new KeyValuePair<string, string>(Id(kv.Key) + ":" + i, kv.Value[i]);
                }
            }
            public void Unload() { }
        }

        /// <summary>At startup: the texts (English for every language, until there are translations), then one chirp prefab per kind.</summary>
        public static void Make(PrefabSystem ps)
        {
            try
            {
                var lm = GameManager.instance.localizationManager;
                foreach (var locale in lm.GetSupportedLocales()) lm.AddSource(locale, new Source());
                foreach (Kind k in Enum.GetValues(typeof(Kind)))
                {
                    var p = PrefabBase.Create<CitizenChirpPrefab>("Subcontractor.ProtestChirp" + k);
                    p.AddComponent<RandomLocalization>().m_LocalizationID = Id(k);
                    if (ps.AddPrefab(p)) s_Prefabs[k] = p;
                }
                Mod.log.Info($"Protest chirps: {s_Prefabs.Count} kinds, {Texts.Values.Sum(t => t.Length)} texts");
            }
            catch (Exception e) { Mod.log.Warn("Protest chirps not made: " + e.Message); s_Prefabs.Clear(); }
        }

        private static Kind? s_Pending;
        private static float s_PendingSince;
        private static readonly List<float> s_Posted = new List<float>();
        private static uint s_LastOurFrame;
        private static bool s_HadOurs;
        private static readonly List<Entity> s_Ours = new List<Entity>();

        /// <summary>From the protest (Crowd, every 5 s): something to chirp about. A newer one replaces one still waiting.</summary>
        public static void Want(Kind k)
        {
            if (s_Prefabs.Count == 0) return;
            s_Pending = k;
            s_PendingSince = UnityEngine.Time.realtimeSinceStartup;
        }

        public static void Forget() { s_Pending = null; s_Posted.Clear(); s_Ours.Clear(); s_HadOurs = false; s_LastOurFrame = 0; }

        /// <summary>Where the game makes objects (SignSystem), when no save is coming: posts the waiting chirp when the rules allow.</summary>
        public static void Apply(EntityManager em)
        {
            if (s_Pending == null) return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now - s_PendingSince > 600f) { s_Pending = null; return; } // old news
            s_Posted.RemoveAll(t => now - t > 3600f);
            if (s_Posted.Count >= 6 || (s_Posted.Count > 0 && now - s_Posted[s_Posted.Count - 1] < 240f)) return;
            if (s_HadOurs && !GameChirpedSince(em, s_LastOurFrame)) return;
            var k = s_Pending.Value;
            s_Pending = null;
            try
            {
                if (!s_Prefabs.TryGetValue(k, out var p) || !City.Sys<PrefabSystem>().TryGetEntity(p, out var pe) || !em.HasComponent<ChirpData>(pe)) return;
                var arch = em.GetComponentData<ChirpData>(pe).m_Archetype;
                if (!arch.Valid) return;
                var sender = Sender(em);
                if (sender == Entity.Null) { Mod.log.Info("Protest chirps: no citizen to send one"); return; }
                uint frame = City.Sys<SimulationSystem>().frameIndex;
                var r = new Unity.Mathematics.Random((uint)(frame * 747796405u + 1u));
                int population = Math.Max(1, PopulationGuess(em));
                var e = em.CreateEntity(arch); // with Created: the game picks one of the kind's texts
                em.SetComponentData(e, new Game.Triggers.Chirp(sender, frame)
                {
                    m_TargetLikes = (uint)(population * r.NextFloat(0.001f, 0.03f)),
                    m_InactiveFrame = (uint)(frame + r.NextFloat(0.2f, 1f) * 262144f),
                    m_ViralFactor = r.NextInt(5, 100),
                    m_Likes = (uint)Math.Min(population, r.NextInt(5)),
                });
                em.SetComponentData(e, new PrefabRef { m_Prefab = pe });
                var links = em.HasBuffer<Game.Triggers.ChirpEntity>(e) ? em.GetBuffer<Game.Triggers.ChirpEntity>(e) : em.AddBuffer<Game.Triggers.ChirpEntity>(e);
                links.Add(new Game.Triggers.ChirpEntity(sender));
                em.AddComponentData(e, new Game.Debug.ActivitySpotHuman()); // the game's save leaves it out
                s_Ours.Add(e);
                s_Posted.Add(now);
                s_LastOurFrame = frame;
                s_HadOurs = true;
                Mod.log.Info($"Protest chirps: one about {k} sent");
            }
            catch (Exception ex) { Mod.log.Warn("Protest chirps: " + ex.Message); }
        }

        /// <summary>Before a save: our chirps go (Deleted), so the save holds none.</summary>
        public static int RemoveAll(EntityManager em)
        {
            int n = 0;
            foreach (var e in s_Ours) if (em.Exists(e) && !em.HasComponent<Deleted>(e)) { em.AddComponent<Deleted>(e); n++; }
            s_Ours.Clear();
            return n;
        }

        public static bool Waiting => s_Pending != null;

        private static bool GameChirpedSince(EntityManager em, uint frame)
        {
            var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Game.Triggers.Chirp>() }, None = new[] { ComponentType.ReadOnly<Game.Debug.ActivitySpotHuman>(), ComponentType.ReadOnly<Deleted>() } });
            bool any = false;
            using (var cs = q.ToComponentDataArray<Game.Triggers.Chirp>(Allocator.Temp))
                for (int i = 0; i < cs.Length && !any; i++) any = cs[i].m_CreationFrame > frame;
            q.Dispose();
            return any;
        }

        private static int PopulationGuess(EntityManager em)
        {
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<HouseholdMember>());
            int n = q.CalculateEntityCount();
            q.Dispose();
            return n;
        }

        /// <summary>A grown-up citizen who lives in the city and is alive, as the game picks a chirp's sender.</summary>
        private static Entity Sender(EntityManager em)
        {
            var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<HouseholdMember>() }, None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Game.Tools.Temp>() } });
            try
            {
                using (var es = q.ToEntityArray(Allocator.Temp))
                {
                    if (es.Length == 0) return Entity.Null;
                    var r = new Unity.Mathematics.Random((uint)(UnityEngine.Time.frameCount * 2654435761u + 7u));
                    for (int i = 0; i < 100; i++)
                    {
                        var c = es[r.NextInt(es.Length)];
                        if (CitizenUtils.IsDead(em, c) || em.GetComponentData<Citizen>(c).GetAge() != CitizenAge.Adult) continue;
                        var hh = em.GetComponentData<HouseholdMember>(c).m_Household;
                        if (!em.HasComponent<Household>(hh) || (em.GetComponentData<Household>(hh).m_Flags & HouseholdFlags.MovedIn) == 0) continue;
                        return c;
                    }
                }
                return Entity.Null;
            }
            finally { q.Dispose(); }
        }
    }
}
