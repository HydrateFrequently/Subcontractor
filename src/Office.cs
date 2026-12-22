using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Localization;
using Colossal.Mathematics;
using Game.Buildings;
using Game.Agents;
using Game.Common;
using Game.Economy;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// The Subcontracting Office: a building that the mod makes from one of the game's own, with its name and icon. See Contract.
    /// It carries only the game's own components, so nothing of the mod is in a save. Without the mod, the game keeps it as an unknown building that can be bulldozed.
    /// Until a city has unlocked it, no AI (the owner's choice). When it cannot be made or its tab is gone (a game update), the requirement is off: the player is never locked out by a fault.
    /// </summary>
    public static class Office
    {
        /// <summary>Saves refer to this name: never change it. The name the player sees is in Texts.</summary>
        public const string Name = "Subcontractor.ProcurementOffice";
        /// <summary>Whose look it takes: a plain low office block first, the welfare office if a game update removed those.</summary>
        private static readonly string[] Sources = { "OfficeLow01_L1_3x4", "OfficeLow01_L1_2x4", "OfficeLow01_L1_2x2", "WelfareOffice01" };
        /// <summary>Whose toolbar tab and budget line it joins (the owner's choice): the City Hall's, next to it.</summary>
        private const string Home = "CityHall01";
        /// <summary>Only these parts of the source stay: what it looks like. Everything it does is left out and replaced.</summary>
        private static readonly HashSet<string> Keep = new HashSet<string> { "ObjectSubObjects", "ObjectSubAreas", "ObjectSubLanes", "ObjectSubNets", "BuildingTerraformOverride", "EffectSource", "BuildingAnimationTargets", "StandingObject", "DestructibleObject" };
        /// <summary>Cheap to build; an upkeep and power use that a small town notices. The log shows the home building's numbers next to them.</summary>
        private const uint Cost = 40000;
        private const int Upkeep = 2500, Power = 150;
        private const string Icon = "coui://ui-mods/SubcontractorOffice.svg";

        private static BuildingPrefab s_Prefab;
        private static bool s_Tried;
        /// <summary>False after a technical failure: then no office is required.</summary>
        private static bool s_Gate;
        private static EntityQuery s_Query;
        private static Unity.Entities.World s_QueryWorld;

        /// <summary>Where the working office stands, for the planned protesters. Null when there is none.</summary>
        public static float3? Where;
        /// <summary>From its centre to the corners of its lot, in metres.</summary>
        public static float Reach = 20f;

        private static Entity PrefabEntity => s_Prefab != null && City.Sys<PrefabSystem>().TryGetEntity(s_Prefab, out var e) ? e : Entity.Null;

        /// <summary>Main thread, once the game's own buildings are loaded and before a city is.</summary>
        public static void Install()
        {
            if (s_Tried) return;
            s_Tried = true;
            try { Signs.Make(City.Sys<PrefabSystem>()); } catch (Exception e) { Mod.log.Warn("Signs: " + e.Message); }
            try { DataCentres(City.Sys<PrefabSystem>()); } catch (Exception e) { Mod.log.Warn("Data centres: " + e.Message); }
            try
            {
                var ps = City.Sys<PrefabSystem>();
                BuildingPrefab Get(string name) => ps.TryGetPrefab(new PrefabID(nameof(BuildingPrefab), name), out var p) ? p as BuildingPrefab : null;
                if (Get(Name) is BuildingPrefab had) { s_Prefab = had; s_Gate = true; Mod.log.Info("Subcontracting Office: already there"); return; }
                var source = Sources.Select(Get).FirstOrDefault(p => p != null) ?? throw new Exception("none of these buildings exists: " + string.Join(", ", Sources));
                // Its toolbar tab and budget line: the City Hall's (Contract.ChooseTab), or the earliest tab if a game update removed that.
                var found = Tabs(ps);
                var tabs = found.Select(t => new Contract.Tab { Name = t.Key.Item1.name, Service = t.Key.Item2.name, Milestone = t.Value }).ToList();
                var hall = Get(Home);
                UIObject hu = null;
                ServiceObject hs = null;
                string hallTab = hall != null && hall.TryGet(out hu) ? hu.m_Group?.name : null, hallService = hall != null && hall.TryGet(out hs) ? hs.m_Service?.name : null;
                bool atHall = hallTab != null && tabs.Any(t => t.Name == hallTab && t.Service == hallService);
                if (!atHall) Mod.log.Warn($"Subcontracting Office: {Home} or its tab is gone (a game update?), so it joins the earliest tab and is not required: the AI works without it.");
                int chosen = Contract.ChooseTab(tabs, hallTab, hallService);
                if (chosen < 0) throw new Exception("no service building of the game has a toolbar tab");
                var tab = found[chosen].Key.Item1;
                var service = found[chosen].Key.Item2;
                Mod.log.Info("Subcontracting Office, the tabs it could join (tab/service: milestone): " + string.Join(", ", tabs.OrderBy(t => t.Milestone).ThenBy(t => t.Name).Select(t => $"{t.Name}/{t.Service}: {t.Milestone}")));

                var copy = (BuildingPrefab)source.Clone(Name);
                var dropped = copy.components.Where(c => !Keep.Contains(c.GetType().Name)).ToList();
                foreach (var c in dropped) copy.components.Remove(c);
                var place = copy.AddComponent<PlaceableObject>();
                place.m_ConstructionCost = Cost;
                place.m_XPReward = 0;
                var use = copy.AddComponent<ServiceConsumption>();
                use.m_Upkeep = Upkeep;
                use.m_ElectricityConsumption = Power;
                copy.AddComponent<CityServiceBuilding>();
                copy.AddComponent<ServiceObject>().m_Service = service;
                copy.AddComponent<Game.Prefabs.BuildingEfficiency>(); // with it the game shows its own switch-off button, and power counts
                if (Contract.OnePerCity) copy.AddComponent<UniqueObject>();
                var ui = copy.AddComponent<UIObject>();
                ui.m_Group = tab;
                ui.m_Priority = hallTab == tab.name ? hu.m_Priority + 1 : 1; // right after the City Hall, or first in another tab
                ui.m_Icon = Icon;
                // Its own unlock rule: available exactly when its tab and its service are, whatever else they hold.
                var unlock = copy.AddComponent<Unlockable>();
                unlock.m_IgnoreDependencies = true;
                unlock.m_RequireAll = new PrefabBase[] { tab, service };
                // A standing area is cut off unless footpaths cross it: alone, every lane end of the strip showed "No Pedestrian Access"
                // (18 of them, seen in the game on 2026-12-22). So the forecourt comes with its footpaths.
                if (ForecourtWithPaths) Forecourt(ps, copy);
                OwnSigns(ps, copy);
                if (!ps.AddPrefab(copy)) throw new Exception("the game did not take the new building");
                s_Prefab = copy;
                s_Gate = atHall;
                Contract.Unlocks = $"the {Text("SubServices.NAME[" + tab.name + "]")} tab (milestone {Milestone(copy)})";
                Texts();
                if (Probe) Crowd.ProbeProps(ps);
                if (Probe) // the owner found the office costly to draw up close: its meshes and levels of detail against the game's own building
                    foreach (var (tag, p) in new[] { ("game's", (ObjectGeometryPrefab)source), ("ours", copy) })
                        Mod.log.Info($"Office meshes, {tag} {p.name}: " + string.Join("; ", (p.m_Meshes ?? new ObjectMeshInfo[0]).Select(m => m.m_Mesh is RenderPrefab r
                            ? $"{r.name} vertices {r.vertexCount}, lods {(r.TryGet<LodProperties>(out var lp) && lp.m_LodMeshes != null ? string.Join("/", lp.m_LodMeshes.Select(x => x == null ? "-" : x.vertexCount.ToString())) : "none")}, state {m.m_RequireState}"
                            : m.m_Mesh?.name ?? "-")) + $"; sub-objects {(p.TryGet<ObjectSubObjects>(out var so) && so.m_SubObjects != null ? string.Join(",", so.m_SubObjects.Select(o => o.m_Object?.name)) : "none")}");

                string Numbers(PrefabBase p) => (p.TryGet<PlaceableObject>(out var po) ? $"cost {po.m_ConstructionCost}" : "no cost") + (p.TryGet<ServiceConsumption>(out var sc) ? $", upkeep {sc.m_Upkeep}, power {sc.m_ElectricityConsumption}" : "");
                Mod.log.Info($"Subcontracting Office made from {source.name}. Left out: {string.Join(", ", dropped.Select(c => c.GetType().Name))}. " +
                    $"It has: {string.Join(", ", copy.components.Select(c => c.GetType().Name))}. In the toolbar: menu \"{Text("Services.NAME[" + tab.m_Menu?.name + "]")}\", tab \"{Text("SubServices.NAME[" + tab.name + "]")}\" ({tab.name}), budget of {service.name}. " +
                    $"Its own: {Numbers(copy)}. Unlocks at milestone {Milestone(copy)}.");
            }
            catch (Exception e)
            {
                s_Prefab = null;
                Mod.log.Error(e, "The Subcontracting Office could not be made, so it is not required: the AI works without it.");
            }
        }

        /// <summary>
        /// A forecourt where protesters stand, made only of the game's own parts: at the front of the lot, a hangaround area of the kind parks use (cims stand on it, ActivityType.Standing).
        /// A leisure provider of the lowest kind makes the game's own leisure code handle a visit: the stay, the way home.
        /// </summary>
        private static void Forecourt(PrefabSystem ps, BuildingPrefab copy)
        {
            try
            {
                // Inside the lot as it is: a deeper lot left the building's own paths 8 m short of the road, so the game
                // warned of no pedestrian access (seen in the game on 2026-12-22).
                int d = copy.m_LotDepth, w = copy.m_LotWidth;
                // The paved strip at the front, between the entrance's bushes and the pavement, the full width of the lot (marked by the
                // owner on 2026-12-22). In three parts, the middle one in front of the entrance with the footpath to the pavement, so that
                // the crowd gathers there first and spreads to the sides as it grows.
                float z1 = d * 4f - 0.7f, z0 = z1 - 3f, x = math.min(w * 4f - 1.5f, 4f), full = w * 4f - 1.5f;
                if (!Crowd.Citizens)
                {
                    // Fake protesters are placed by the mod: the lot gets no strip, no footpath and no leisure, so the office is as the game
                    // makes it, and an office that stood before works as it is. Tight from the entrance outwards, the front row first.
                    Crowd.Spots = (z0, z1, full);
                    Crowd.Strips[copy.name] = (-full, full, z0, z1);
                    // A tight block centred on the entrance (chosen by the owner on 2026-12-22): on the paved strip, kept 6 m either side
                    // of the middle so the planting beds at its ends stay clear, then the overflow on the pavement in front of the lot.
                    float half = math.min(full - 0.4f, 6f), edge = d * 4f;
                    var strip = Crowd.Grid(-half, half, z0 + 0.3f, z1 - 0.3f, new float2(0f, z1 - 0.3f), Step);
                    var pavement = Crowd.Grid(-half, half, edge + 0.4f, edge + 2.2f, new float2(0f, edge + 0.4f), Step);
                    Crowd.Places[copy.name] = strip.Concat(pavement).ToList();
                    Mod.log.Info($"Subcontracting Office protest place: a block at the entrance, x ±{half:0.0} m, {strip.Count} places on the strip (z {z0:0.0}..{z1:0.0} m) then {pavement.Count} on the pavement (z {edge + 0.4f:0.0}..{edge + 2.2f:0.0} m), {Step} m apart");
                    return;
                }
                if (!Strip(ps, copy, z0, z1, -x, x)) return;
                if (full > x + 1.5f) { Strip(ps, copy, z0, z1, -full, -x); Strip(ps, copy, z0, z1, x, full); }
                else full = x;
                if (!Paths(copy, z0, z1, 0f, full)) { Mod.log.Warn("Subcontracting Office forecourt: no footpath found, so no protesters"); return; }
                Crowd.Spots = (z0, z1, full);
                Crowd.Strips[copy.name] = (-full, full, z0, z1);
                Mod.log.Info($"Subcontracting Office forecourt: inside its {w}x{d} lot at the front, z {z0:0.0}..{z1:0.0} m, the middle x ±{x:0.0} m{(full > x ? $" and the sides out to ±{full:0.0} m" : "")}");
            }
            catch (Exception e) { Mod.log.Warn("Subcontracting Office forecourt not made, so no protesters: " + e.Message); }
        }

        /// <summary>
        /// The game's own data centre (ServerFarm01) gets protesters too, as the owner chose. Its own ten standing areas lie all over its
        /// 192 x 144 m lot, and the game sends each visitor to any of them, so the crowd was spread thin. The owner wants one tight crowd:
        /// so the data centre's standing areas make way for one small strip at the front with its own footpaths, as at the office.
        /// This changes data centres that are built from now on; one that stands already keeps its areas until it is rebuilt.
        /// </summary>
        public static void DataCentres(PrefabSystem ps)
        {
            try
            {
                foreach (var b in AllPrefabs(ps).OfType<BuildingPrefab>().Where(b => Contract.IsDataCentre(b.name)))
                {
                    int d = b.m_LotDepth, w = b.m_LotWidth;
                    var sa = b.GetComponent<ObjectSubAreas>();
                    var before = sa?.m_SubAreas ?? new ObjectSubAreaInfo[0];
                    var (cx, half, z0, z1, where) = Plaza(b, before);
                    if (!Crowd.Citizens)
                    {
                        // Fake protesters: the data centre stays as the game makes it. They fill its marked plaza first, tight from the
                        // front middle; any more stand along the front of the lot in line with it, 20 m wide.
                        var (pa, pb, p0, p1) = s_PlazaBox;
                        float lotHalf = w * 4f, fx = math.clamp(cx, -lotHalf + 11.5f, lotHalf - 11.5f);
                        var anchor = new float2((pa + pb) * 0.5f, p1 - 0.4f);
                        var places = pb > pa ? Crowd.Grid(pa + 0.4f, pb - 0.4f, p0 + 0.4f, p1 - 0.4f, anchor, Step) : new List<float2>();
                        int inPlaza = places.Count;
                        places.AddRange(Crowd.Grid(fx - 10f, fx + 10f, z0 + 0.4f, z1 - 0.4f, anchor, Step, pb > pa ? (pa, pb, p0, p1) : ((float, float, float, float)?)null));
                        Crowd.Places[b.name] = places;
                        Crowd.Strips[b.name] = (math.min(pa, fx - 10f), math.max(pb, fx + 10f), math.min(p0, z0), z1);
                        Crowd.DataCentres.Add(b);
                        Mod.log.Info($"Data centre {b.name}: protest place {where}: {inPlaza} places in the plaza x {pa:0.0}..{pb:0.0}, z {p0:0.0}..{p1:0.0}, then {places.Count - inPlaza} along the front x {fx - 10f:0.0}..{fx + 10f:0.0}, z {z0:0.0}..{z1:0.0}; nothing of the building changed");
                        continue;
                    }
                    var keep = before.Where(a => a?.m_AreaPrefab == null || !a.m_AreaPrefab.TryGet<HangaroundArea>(out _)).ToArray();
                    if (sa != null) sa.m_SubAreas = keep; // a new array
                    if (!Strip(ps, b, z0, z1, cx - half, cx + half) || !Paths(b, z0, z1, cx, half))
                    {
                        if (sa != null) sa.m_SubAreas = before; // as it was
                        Mod.log.Info($"Data centre {b.name}: no strip of our own, so no protesters there");
                        continue;
                    }
                    float x = half;
                    Mod.log.Info($"Data centre {b.name}: its {before.Length - keep.Length} standing areas make way for one strip {where}, x {cx - x:0.0}..{cx + x:0.0} m, z {z0:0.0}..{z1:0.0} m of a {w}x{d} lot");
                    ps.UpdatePrefab(b);
                    Crowd.DataCentres.Add(b);
                    Crowd.Strips[b.name] = (cx - half, cx + half, z0, z1);
                }
            }
            catch (Exception e) { Mod.log.Warn("Data centre protest strip not made: " + e.Message); }
        }

        /// <summary>
        /// Where the data centre's crowd stands: the paved plaza at its entrance that the owner marked (2026-12-22), the one of its own paved
        /// areas that reaches furthest to the front of the lot. The strip lies at the front of that plaza, at most 8 m wide and 3 m deep.
        /// Falls back to the middle of the lot's front. The log lists the paved areas, so that a wrong choice shows.
        /// </summary>
        /// <summary>The plaza Plaza found last (x from, x to, z from, z to), or all zero.</summary>
        private static (float xa, float xb, float z0, float z1) s_PlazaBox;
        /// <summary>How far apart fake protesters stand: close, as a crowd does (a cim is about 0.45 m across, a sign 0.5 m).</summary>
        private const float Step = 0.75f;

        private static (float cx, float half, float z0, float z1, string where) Plaza(BuildingPrefab b, ObjectSubAreaInfo[] areas)
        {
            int d = b.m_LotDepth, w = b.m_LotWidth;
            float front = d * 4f;
            var paved = areas.Where(a => a?.m_AreaPrefab != null && a.m_NodePositions != null && a.m_NodePositions.Length >= 3 &&
                a.m_AreaPrefab.name.IndexOf("Pavement", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            Mod.log.Info($"Data centre {b.name}: its paved areas " + string.Join("; ", paved.Select(a =>
                $"x {a.m_NodePositions.Min(p => p.x):0.0}..{a.m_NodePositions.Max(p => p.x):0.0}, z {a.m_NodePositions.Min(p => p.z):0.0}..{a.m_NodePositions.Max(p => p.z):0.0}")) +
                "; walking and standing areas " + string.Join("; ", areas.Where(a => a?.m_AreaPrefab != null && a.m_NodePositions != null && a.m_AreaPrefab.name.IndexOf("Grass", StringComparison.OrdinalIgnoreCase) < 0 && a.m_AreaPrefab.name.IndexOf("Pavement", StringComparison.OrdinalIgnoreCase) < 0).Select(a => a.m_AreaPrefab.name + " " +
                $"x {a.m_NodePositions.Min(p => p.x):0.0}..{a.m_NodePositions.Max(p => p.x):0.0}, z {a.m_NodePositions.Min(p => p.z):0.0}..{a.m_NodePositions.Max(p => p.z):0.0}")));
            // The whole lot is paved under the building; the entrance plaza shows as a smaller paved path that leads to the front, at a corner
            // (ServerFarm01: x 73.1..78.7, z 40..64 of a lot reaching to x ±96, z ±72). The strip goes at the lot's front edge in line with it.
            float lotHalf = w * 4f;
            var best = paved.Where(a => a.m_NodePositions.Max(p => p.x) - a.m_NodePositions.Min(p => p.x) < lotHalf)
                .OrderByDescending(a => a.m_NodePositions.Max(p => p.z)).FirstOrDefault();
            if (best != null && best.m_NodePositions.Max(p => p.z) > front - 12f)
            {
                float minX = best.m_NodePositions.Min(p => p.x), maxX = best.m_NodePositions.Max(p => p.x);
                s_PlazaBox = (minX, maxX, best.m_NodePositions.Min(p => p.z), best.m_NodePositions.Max(p => p.z));
                float half = 4f, cx = math.clamp((minX + maxX) / 2, -lotHalf + 1.5f + half, lotHalf - 1.5f - half);
                float z1 = front - 0.7f;
                return (cx, half, z1 - 3f, z1, $"in line with its entrance path (x {minX:0.0}..{maxX:0.0}, z {best.m_NodePositions.Min(p => p.z):0.0}..{best.m_NodePositions.Max(p => p.z):0.0}), at the front of the lot");
            }
            float zf = front - 0.7f;
            s_PlazaBox = default;
            return (0f, math.min(w * 4f - 1.5f, 4f), zf - 3f, zf, "at the middle of the front (no paved plaza at the front found)");
        }

        /// <summary>
        /// The office's own signs in place of the game's "Advertise Here" boards: the boards that a company's brand would fill (the sub-objects
        /// with a brand, or a placeholder for one) become our boards of the same size, at the same place (Signs). The log lists them all.
        /// </summary>
        private static void OwnSigns(PrefabSystem ps, BuildingPrefab copy)
        {
            try
            {
                var so = copy.GetComponent<ObjectSubObjects>();
                if (so?.m_SubObjects == null) { Mod.log.Info("Subcontracting Office signs: the building has no sub-objects"); return; }
                var all = AllPrefabs(ps);
                var list = new List<ObjectSubObjectInfo>();
                var seen = new List<string>();
                int swapped = 0;
                foreach (var i in so.m_SubObjects)
                {
                    var o = i?.m_Object;
                    var brand = o == null ? null : o.TryGet<BrandObject>(out _) ? o
                        : o.TryGet<PlaceholderObject>(out _) ? all.OfType<ObjectGeometryPrefab>().FirstOrDefault(v => v.TryGet<BrandObject>(out _) && v.TryGet<SpawnableObject>(out var sp) && sp.m_Placeholders != null && sp.m_Placeholders.Contains(o)) : null;
                    var box = brand is ObjectGeometryPrefab g ? Box(g) : null;
                    seen.Add($"{o?.name} at {i?.m_Position.x:0.0},{i?.m_Position.y:0.0},{i?.m_Position.z:0.0}" + (brand != null ? $" (a brand sign{(box != null ? $", {box.Value.size.x:0.00}x{box.Value.size.y:0.00}x{box.Value.size.z:0.00} m" : "")})" : ""));
                    if (box == null) { list.Add(i); continue; }
                    var size = box.Value.size;
                    float wide = math.max(size.x, size.z);
                    bool round = math.abs(wide - size.y) < 0.2f * math.max(wide, size.y);
                    var p = round ? Signs.RoundSignFor(size) : Signs.RoofBoardFor(size);
                    if (p == null) { list.Add(i); continue; }
                    list.Add(new ObjectSubObjectInfo { m_Object = p, m_Position = i.m_Position + math.mul(i.m_Rotation, box.Value.centre), m_Rotation = i.m_Rotation, m_ParentMesh = i.m_ParentMesh, m_GroupIndex = i.m_GroupIndex, m_Probability = 100 });
                    swapped++;
                }
                so.m_SubObjects = list.ToArray();
                Mod.log.Info($"Subcontracting Office signs: {swapped} of the game's brand boards became ours. Its sub-objects: {string.Join("; ", seen)}");
            }
            catch (Exception e) { Mod.log.Warn("Subcontracting Office signs: the game's boards stay: " + e.Message); }
        }

        /// <summary>The size and middle of what a prop draws, from its meshes. Null when it has none.</summary>
        private static (float3 size, float3 centre)? Box(ObjectGeometryPrefab g)
        {
            if (g.m_Meshes == null) return null;
            float3 lo = float.MaxValue, hi = float.MinValue;
            foreach (var m in g.m_Meshes)
                if (m?.m_Mesh is RenderPrefab r) { lo = math.min(lo, r.bounds.min + m.m_Position); hi = math.max(hi, r.bounds.max + m.m_Position); }
            if (lo.x > hi.x) return null;
            return (hi - lo, (hi + lo) / 2);
        }

        private static AreaPrefab s_Hang;
        private static float3[] s_HangSample;

        /// <summary>Adds a hangaround strip (z0..z1 in front, x from xa to xb) and, when it has none, a leisure provider of the lowest kind. False when the game has no such area.</summary>
        private static bool Strip(PrefabSystem ps, BuildingPrefab b, float z0, float z1, float xa, float xb)
        {
            if (s_Hang == null)
                foreach (var p in AllPrefabs(ps).OfType<BuildingPrefab>())
                {
                    if (!p.TryGet<ObjectSubAreas>(out var subs) || subs.m_SubAreas == null) continue;
                    // The hangaround area that parks use, with only Standing (or the default, which is Standing), and its winding.
                    var a = subs.m_SubAreas.FirstOrDefault(s => s?.m_AreaPrefab is SpacePrefab && s.m_NodePositions != null && s.m_NodePositions.Length >= 3 && s.m_AreaPrefab.TryGet<HangaroundArea>(out var h) &&
                        (h.m_Activities == null || h.m_Activities.Length == 0 || h.m_Activities.All(t => t == ActivityType.Standing)));
                    if (a == null) continue;
                    s_Hang = a.m_AreaPrefab; s_HangSample = a.m_NodePositions;
                    Mod.log.Info($"Protest strips: hangaround area {s_Hang.name}, seen in {p.name}");
                    break;
                }
            if (s_Hang == null) { Mod.log.Warn("Protest strips: no hangaround area found, so no protesters."); return false; }
            var ring = new[] { new float3(xa, 0, z0), new float3(xb, 0, z0), new float3(xb, 0, z1), new float3(xa, 0, z1) };
            if (Contract.Winding(s_HangSample.Select(p => new[] { p.x, p.z }).ToArray()) != Contract.Winding(ring.Select(p => new[] { p.x, p.z }).ToArray())) Array.Reverse(ring);
            var subAreas = b.GetComponent<ObjectSubAreas>() ?? b.AddComponent<ObjectSubAreas>();
            var list = (subAreas.m_SubAreas ?? new ObjectSubAreaInfo[0]).ToList(); // a new array: a building it was copied from keeps its own
            list.Add(new ObjectSubAreaInfo { m_AreaPrefab = s_Hang, m_NodePositions = ring });
            subAreas.m_SubAreas = list.ToArray();
            if (!b.TryGet<Game.Prefabs.LeisureProvider>(out _))
            {
                var leisure = b.AddComponent<Game.Prefabs.LeisureProvider>();
                leisure.m_Efficiency = 1; // the lowest: nobody comes for fun, the protesters are sent (Crowd)
                leisure.m_LeisureType = LeisureType.Relaxation;
                leisure.m_Resources = ResourceInEditor.NoResource;
            }
            return true;
        }

        private static NetPrefab s_Path;

        /// <summary>
        /// A standing area only joins the footpaths that cross it. So the forecourt gets a footpath along it and one to the front of the
        /// lot, where the game joins a building's paths to the pavement, as in parks. The path is the kind that parks use.
        /// </summary>
        private static bool Paths(BuildingPrefab b, float z0, float z1, float cx, float x)
        {
            if (s_Path == null)
                foreach (var p in AllPrefabs(City.Sys<PrefabSystem>()).OfType<BuildingPrefab>())
                {
                    if (!p.TryGet<ObjectSubNets>(out var nets) || nets.m_SubNets == null) continue;
                    var n = nets.m_SubNets.FirstOrDefault(i => i?.m_NetPrefab is PathwayPrefab);
                    if (n == null) continue;
                    s_Path = n.m_NetPrefab; Mod.log.Info($"Protest forecourt: footpath {s_Path.name}, seen in {p.name}");
                    break;
                }
            if (s_Path == null) return false;
            float zm = (z0 + z1) * 0.5f, front = z1 + 0.7f;
            ObjectSubNetInfo Line(float3 a, float3 d, int i, int j) => new ObjectSubNetInfo { m_NetPrefab = s_Path, m_BezierCurve = new Bezier4x3(a, math.lerp(a, d, 1f / 3f), math.lerp(a, d, 2f / 3f), d), m_NodeIndex = new int2(i, j) };
            var mid = new float3(cx, 0, zm);
            var nets2 = b.GetComponent<ObjectSubNets>() ?? b.AddComponent<ObjectSubNets>();
            var list = (nets2.m_SubNets ?? new ObjectSubNetInfo[0]).ToList(); // a new array: the building it was copied from keeps its own
            int k = list.Count == 0 ? 0 : list.Max(i => math.cmax(i.m_NodeIndex)) + 1;
            list.Add(Line(new float3(cx - x + 1f, 0, zm), mid, k, k + 1));
            list.Add(Line(mid, new float3(cx + x - 1f, 0, zm), k + 1, k + 2));
            list.Add(Line(mid, new float3(cx, 0, front), k + 1, k + 3));
            nets2.m_SubNets = list.ToArray();
            return true;
        }

        /// <summary>Every prefab the game has. The list is not public, so it is read by name; empty when that fails.</summary>
        public static List<PrefabBase> AllPrefabs(PrefabSystem ps)
        {
            var f = typeof(PrefabSystem).GetField("m_Prefabs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return f?.GetValue(ps) is List<PrefabBase> l ? new List<PrefabBase>(l) : new List<PrefabBase>();
        }

        /// <summary>Dev build: write what the game's hand props are made of to the log, once at start. Turn off before release.</summary>
        public const bool Probe = true;
        /// <summary>The forecourt with its own footpaths. False: no forecourt and no protest at the office.</summary>
        private const bool ForecourtWithPaths = true;

        /// <summary>Each toolbar tab that holds one of the game's service buildings, with its service and the milestone that opens both.</summary>
        private static List<KeyValuePair<Tuple<UIAssetCategoryPrefab, ServicePrefab>, int>> Tabs(PrefabSystem ps)
        {
            var seen = new Dictionary<Tuple<UIAssetCategoryPrefab, ServicePrefab>, int>();
            var em = City.EM;
            using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<BuildingData>(), ComponentType.ReadOnly<ServiceObjectData>(), ComponentType.ReadOnly<UIObjectData>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    if (!ps.TryGetPrefab<BuildingPrefab>(e, out var b) || b.name == Name || !b.Has<CityServiceBuilding>()) continue;
                    if (!b.TryGet<UIObject>(out var ui) || !(ui.m_Group is UIAssetCategoryPrefab tab) || tab.m_Menu == null) continue;
                    if (!b.TryGet<ServiceObject>(out var so) || so.m_Service == null) continue;
                    var key = Tuple.Create(tab, so.m_Service);
                    if (!seen.ContainsKey(key)) seen[key] = Math.Max(Milestone(tab), Milestone(so.m_Service));
                }
            return seen.ToList();
        }

        /// <summary>What the player reads for a text key, in the current language; the key itself when there is none.</summary>
        private static string Text(string key) => GameManager.instance.localizationManager.activeDictionary.TryGetValue(key, out var v) ? v : key;

        private static void Texts()
        {
            const string text = "A soulless government building where the city signs contracts with its AI subcontractor. Needs power. Upkeep is charged whether anyone feels good about it or not.";
            var lm = GameManager.instance.localizationManager;
            var words = new Dictionary<string, string> { ["Assets.NAME[" + Name + "]"] = Contract.OfficeName, ["Assets.DESCRIPTION[" + Name + "]"] = text };
            foreach (var locale in lm.GetSupportedLocales()) lm.AddSource(locale, new MemorySource(words)); // English for all, until there are translations
        }

        /// <summary>The milestone that unlocks a prefab, following what it needs. 0 is from the start.</summary>
        private static int Milestone(PrefabBase p, int depth = 0)
        {
            if (p == null || depth > 8) return 0;
            if (p is MilestonePrefab m) return m.m_Index;
            int need = 0;
            if (p.TryGet<Unlockable>(out var u))
            {
                if (u.m_RequireAll != null) foreach (var x in u.m_RequireAll) need = Math.Max(need, Milestone(x, depth + 1));
                if (u.m_RequireAny != null && u.m_RequireAny.Length > 0) need = Math.Max(need, u.m_RequireAny.Min(x => Milestone(x, depth + 1)));
                if (u.m_IgnoreDependencies) return need;
            }
            if (p.TryGet<ServiceObject>(out var s)) need = Math.Max(need, Milestone(s.m_Service, depth + 1));
            if (p.TryGet<UIObject>(out var ui) && ui.m_Group != null) need = Math.Max(need, Milestone(ui.m_Group, depth + 1));
            if (p is UIAssetCategoryPrefab c) need = Math.Max(need, Milestone(c.m_Menu, depth + 1));
            return need;
        }

        /// <summary>For the agent's tools: the office is the player's.</summary>
        public static void Mine(EntityManager em, Entity e) { if (!Contract.AgentMayTouchOffice && (Is(em, e) || e == PrefabEntity && e != Entity.Null)) throw new ToolError(Contract.NotYours); }

        public static bool Is(EntityManager em, Entity e)
        {
            var office = PrefabEntity;
            return office != Entity.Null && em.HasComponent<PrefabRef>(e) && em.GetComponentData<PrefabRef>(e).m_Prefab == office;
        }

        /// <summary>For the agent's previews: the office must not be built, moved or removed. Null when it is not touched.</summary>
        /// <summary>move: the agent moves something, so a changed office would be moved. Other work can mark it changed only because a road beside it changes.</summary>
        public static string Touched(EntityManager em, EntityQuery temps, bool move)
        {
            var office = PrefabEntity;
            if (Contract.AgentMayTouchOffice || office == Entity.Null) return null;
            using (var all = temps.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    var t = em.GetComponentData<Temp>(e);
                    if ((t.m_Flags & TempFlags.Cancel) != 0) continue;
                    bool made = (t.m_Flags & TempFlags.Create) != 0 && Is(em, e);
                    bool changed = t.m_Original != Entity.Null && (t.m_Flags & (move ? TempFlags.Delete | TempFlags.Modify | TempFlags.Replace : TempFlags.Delete)) != 0 && Is(em, t.m_Original);
                    if (made || changed) return Contract.NotYours;
                }
            return null;
        }

        /// <summary>Main thread, a few times per second: is there an office that works? Tells the window when that changed.</summary>
        public static void Tick()
        {
            bool required = s_Prefab != null && s_Gate && MainThreadSystem.InCity && PrefabEntity != Entity.Null;
            string state = "none";
            float3? where = null;
            Entity building = Entity.Null;
            if (required)
            {
                var em = City.EM;
                if (s_QueryWorld != City.W)
                {
                    s_QueryWorld = City.W;
                    var all = new List<ComponentType> { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PrefabRef>() };
                    if (Contract.OnePerCity) all.Add(ComponentType.ReadOnly<Game.Objects.UniqueObject>()); // few buildings, so this is cheap
                    s_Query = em.CreateEntityQuery(new EntityQueryDesc { All = all.ToArray(), None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() } });
                }
                var office = PrefabEntity;
                int best = -1;
                using (var es = s_Query.ToEntityArray(Allocator.Temp))
                    foreach (var e in es)
                    {
                        if (em.GetComponentData<PrefabRef>(e).m_Prefab != office) continue;
                        string s = State(em, e);
                        int rank = Array.IndexOf(Ranks, s);
                        if (rank <= best) continue;
                        best = rank;
                        state = s;
                        building = e;
                        where = em.HasComponent<Game.Objects.Transform>(e) ? em.GetComponentData<Game.Objects.Transform>(e).m_Position : (float3?)null;
                    }
            }
            // The owner's choice: no AI until the city has unlocked the office.
            if (required && state != "ok" && City.Locked(PrefabEntity)) state = "locked";
            Where = state == "ok" ? where : null;
            if (Where != null && City.EM.HasComponent<BuildingData>(PrefabEntity)) Reach = math.length((float2)City.EM.GetComponentData<BuildingData>(PrefabEntity).m_LotSize) * 4f;
            if (MainThreadSystem.InCity) Crowd.Tick(Where != null ? building : Entity.Null, Where ?? default);
            if (required == Contract.Required && state == Contract.Office) return;
            Contract.Required = required;
            Contract.Office = state;
            Chat.Touch();
        }

        /// <summary>From worst to best: with more than one, the best counts.</summary>
        private static readonly string[] Ranks = { "destroyed", "building", "off", "unpowered", "ok" };

        private static string State(EntityManager em, Entity e)
        {
            if (em.HasComponent<Destroyed>(e)) return "destroyed";
            if (em.HasComponent<Game.Objects.UnderConstruction>(e)) return "building";
            if (BuildingUtils.CheckOption(em.GetComponentData<Building>(e), BuildingOption.Inactive)) return "off";
            if (em.HasComponent<ElectricityConsumer>(e))
            {
                var c = em.GetComponentData<ElectricityConsumer>(e);
                // The game's own warning comes after a short wait, so a dip does not switch the AI off. No power at all counts at once.
                if ((c.m_Flags & (ElectricityConsumerFlags.NoElectricityWarning | ElectricityConsumerFlags.BottleneckWarning)) != 0 || c.m_WantedConsumption > 0 && c.m_FulfilledConsumption == 0) return "unpowered";
            }
            return "ok";
        }
    }
}
