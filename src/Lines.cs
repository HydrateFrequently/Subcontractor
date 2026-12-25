using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Policies;
using Game.Prefabs;
using Game.Routes;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Edge = Game.Net.Edge;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    /// <summary>Transit lines and their stops.</summary>
    internal static class Lines
    {
        private static EntityManager EM => City.EM;
        private static bool Has<T>(Entity e) where T : unmanaged, IComponentData => EM.HasComponent<T>(e);
        private static T Get<T>(Entity e) where T : unmanaged, IComponentData => EM.GetComponentData<T>(e);
        private static Entity Prefab(Entity e) => Get<PrefabRef>(e).m_Prefab;

        private static Entity Line(string id)
        {
            var e = City.Live(id);
            return Has<Route>(e) && Has<TransportLine>(e) && EM.HasBuffer<RouteWaypoint>(e) ? e : throw new ToolError($"{id} is not a transit line. Use get_lines.");
        }

        private static bool IsStop(Entity e) => Has<Game.Routes.TransportStop>(e) && EM.HasBuffer<ConnectedRoute>(e) && Has<Transform>(e) && Has<PrefabRef>(e) && Has<TransportStopData>(Prefab(e));

        /// <summary>Stops inside a building, such as the platforms of a station.</summary>
        private static List<Entity> Platforms(Entity e, int depth = 0)
        {
            var r = new List<Entity>();
            if (depth > 4 || !EM.Exists(e)) return r;
            if (EM.HasBuffer<Game.Objects.SubObject>(e)) foreach (var s in EM.GetBuffer<Game.Objects.SubObject>(e, true)) { if (IsStop(s.m_SubObject)) r.Add(s.m_SubObject); else r.AddRange(Platforms(s.m_SubObject, depth + 1)); }
            if (EM.HasBuffer<InstalledUpgrade>(e)) foreach (var u in EM.GetBuffer<InstalledUpgrade>(e, true)) r.AddRange(Platforms(u.m_Upgrade, depth + 1));
            return r;
        }

        private static string Kind(TransportStopData d) => d.m_TransportType + (d.m_CargoTransport ? d.m_PassengerTransport ? " passengers and cargo" : " cargo" : "");

        /// <summary>The stops in a part of the map, or of one building.</summary>
        public static Table Stops(IEnumerable<Entity> found, Func<float2, bool> inside, int limit)
        {
            var t = new Table("id", "type", "prefab", "pos", "building", "lines");
            foreach (var e in found)
            {
                if (!Labels.Alive(e) || !IsStop(e)) continue;
                var at = Get<Transform>(e).m_Position;
                if (!inside(at.xz)) continue;
                var top = e;
                for (int i = 0; i < 6 && Has<Owner>(top) && EM.Exists(Get<Owner>(top).m_Owner); i++) top = Get<Owner>(top).m_Owner;
                var lines = new List<string>();
                foreach (var c in EM.GetBuffer<ConnectedRoute>(e, true)) if (Has<Owner>(c.m_Waypoint)) lines.Add(Fmt.Id(Get<Owner>(c.m_Waypoint).m_Owner));
                t.Add(limit, Fmt.Id(e), Kind(Get<TransportStopData>(Prefab(e))), City.PrefabOf(e), Fmt.XZ(at), top != e && Has<Building>(top) ? Fmt.Id(top) : null, lines.Distinct().ToArray());
            }
            return t;
        }

        public static Table StopsOf(Entity building) { var l = Platforms(building); return l.Count == 0 ? null : Stops(l, p => true, 60); }

        // ---- reading ----

        private static List<WaypointDefinition> Waypoints(Entity line)
        {
            var r = new List<WaypointDefinition>();
            foreach (var w in EM.GetBuffer<RouteWaypoint>(line, true))
                r.Add(new WaypointDefinition(Get<Position>(w.m_Waypoint).m_Position) { m_Connection = Has<Connected>(w.m_Waypoint) ? Get<Connected>(w.m_Waypoint).m_Connected : Entity.Null, m_Original = w.m_Waypoint });
            return r;
        }

        /// <summary>Time for one round, in the unit that the game uses for the distance between vehicles. 0 while it is not known.</summary>
        private static float Round(Entity line)
        {
            var d = Get<TransportLineData>(Prefab(line));
            float sum = 0f;
            foreach (var s in EM.GetBuffer<RouteSegment>(line, true)) if (Has<PathInformation>(s.m_Segment)) sum += math.max(0f, Get<PathInformation>(s.m_Segment).m_Duration);
            if (sum <= 0f) return 0f;
            foreach (var w in EM.GetBuffer<RouteWaypoint>(line, true)) if (Has<VehicleTiming>(w.m_Waypoint)) sum += d.m_StopDuration;
            return sum;
        }

        private static int Wanted(Entity line)
        {
            float interval = Get<TransportLineData>(Prefab(line)).m_DefaultVehicleInterval, round = Round(line);
            if (EM.HasBuffer<RouteModifier>(line)) RouteUtils.ApplyModifier(ref interval, EM.GetBuffer<RouteModifier>(line, true), RouteModifierType.VehicleInterval);
            return round > 0f ? TransportLineSystem.CalculateVehicleCount(interval, round) : 0;
        }

        private static string Hex(Color32 c) => $"#{c.r:X2}{c.g:X2}{c.b:X2}";

        public static object List(JObject a)
        {
            string id = Fmt.S(a, "id");
            if (id != null) return Detail(Line(id));
            var t = new Table("id", "number", "untrusted_name", "prefab", "stops", "vehicles", "vehicles_wanted", "color", "active");
            using (var q = EM.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<TransportLine>(), ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<PrefabRef>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            }))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                    t.Add(200, Fmt.Id(e), Has<RouteNumber>(e) ? Get<RouteNumber>(e).m_Number : 0, Fmt.Untrusted(City.Sys<NameSystem>().GetRenderedLabelName(e)), City.PrefabOf(e),
                        Waypoints(e).Count(w => w.m_Connection != Entity.Null), EM.HasBuffer<RouteVehicle>(e) ? EM.GetBuffer<RouteVehicle>(e, true).Length : 0, Wanted(e), Hex(Get<Game.Routes.Color>(e).m_Color), !RouteUtils.CheckOption(Get<Route>(e), RouteOption.Inactive));
            return t;
        }

        private static object Detail(Entity e)
        {
            var r = Get<Route>(e);
            var d = Get<TransportLineData>(Prefab(e));
            var stops = new Table("stop", "prefab", "pos", "waiting", "fastest_way_to_next");
            var ways = EM.GetBuffer<RouteSegment>(e, true);
            var points = Waypoints(e);
            for (int i = 0; i < points.Count; i++)
            {
                var w = points[i];
                bool stop = w.m_Connection != Entity.Null && EM.Exists(w.m_Connection);
                var way = i < ways.Length && Has<PathInformation>(ways[i].m_Segment) ? Get<PathInformation>(ways[i].m_Segment) : default;
                stops.Add(200, stop ? Fmt.Id(w.m_Connection) : null, stop ? City.PrefabOf(w.m_Connection) : "point on the way", Fmt.XZ(w.m_Position), Has<WaitingPassengers>(w.m_Original) ? Get<WaitingPassengers>(w.m_Original).m_Count : (int?)null, way.m_Distance < 0f ? "no way found" : Fmt.R(way.m_Distance) + " m");
            }
            float price = 0f;
            if (EM.HasBuffer<RouteModifier>(e)) RouteUtils.ApplyModifier(ref price, EM.GetBuffer<RouteModifier>(e, true), RouteModifierType.TicketPrice);
            return new
            {
                id = Fmt.Id(e), prefab = City.PrefabOf(e), untrusted_name = Fmt.Untrusted(City.Sys<NameSystem>().GetRenderedLabelName(e)), color = Hex(Get<Game.Routes.Color>(e).m_Color),
                active = !RouteUtils.CheckOption(r, RouteOption.Inactive),
                schedule = RouteUtils.CheckOption(r, RouteOption.Day) ? "day" : RouteUtils.CheckOption(r, RouteOption.Night) ? "night" : "both",
                ticket_price = d.m_PassengerTransport ? Math.Round(price) : (double?)null,
                vehicles = EM.HasBuffer<RouteVehicle>(e) ? EM.GetBuffer<RouteVehicle>(e, true).Length : 0, vehicles_wanted = Wanted(e), stops
            };
        }

        // ---- building ----

        private static WaypointDefinition Stop(string id, TransportLineData line)
        {
            var e = City.Live(id);
            if (!IsStop(e))
            {
                var l = Platforms(e);
                throw new ToolError(l.Count == 0 ? $"{id} is not a transit stop." : $"{id} is a building. Give the id of one of its platforms: " + string.Join(", ", l.Take(20).Select(x => $"{Fmt.Id(x)} ({Kind(Get<TransportStopData>(Prefab(x)))})")));
            }
            var s = Get<TransportStopData>(Prefab(e));
            if (s.m_TransportType != line.m_TransportType || line.m_PassengerTransport && !s.m_PassengerTransport || line.m_CargoTransport && !s.m_CargoTransport)
                throw new ToolError($"Stop {id} is for {Kind(s)}, not for this line.");
            return new WaypointDefinition(Get<Transform>(e).m_Position) { m_Connection = e };
        }

        private static List<WaypointDefinition> Wanted(JObject a, Entity prefab)
        {
            if (!(a["stops"] is JArray j)) return null;
            if (j.Count > 101) throw new ToolError("\"stops\" needs 2 to 100 different stops.");
            var line = Get<TransportLineData>(prefab);
            float gap = RouteUtils.GetMinWaypointDistance(Get<RouteData>(prefab));
            var l = j.Select(x => Stop((string)x, line)).ToList();
            if (l.Count > 1 && l[0].m_Connection == l[l.Count - 1].m_Connection) l.RemoveAt(l.Count - 1); // the line closes by itself
            if (l.Count < 2 || l.Count > 100) throw new ToolError("\"stops\" needs 2 to 100 different stops.");
            for (int i = 0; i < l.Count; i++)
                if (math.distance(l[i].m_Position, l[(i + 1) % l.Count].m_Position) < gap) throw new ToolError($"Stops {i + 1} and {(i + 1) % l.Count + 1} of the list are the same or too close together.");
            return l;
        }

        /// <summary>Waypoints that the line has already stay the same ones, so that its vehicles and waiting passengers are kept.</summary>
        private static List<WaypointDefinition> Match(List<WaypointDefinition> want, Entity line)
        {
            var old = Waypoints(line);
            var r = new List<WaypointDefinition>();
            int from = 0;
            foreach (var w in want)
            {
                var n = w;
                n.m_Original = Entity.Null;
                int at = old.FindIndex(from, o => o.m_Connection == n.m_Connection && (n.m_Connection != Entity.Null || math.distance(o.m_Position, n.m_Position) < 1f));
                if (at >= 0) { n.m_Original = old[at].m_Original; from = at + 1; }
                r.Add(n);
            }
            return r;
        }

        private static readonly ComponentType[] s_Preview = { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<RouteSegment>(), ComponentType.Exclude<Deleted>() };

        private static IEnumerable<(int i, Entity from, Entity to, Entity way)> Ways()
        {
            var r = new List<(int, Entity, Entity, Entity)>();
            using (var q = EM.CreateEntityQuery(s_Preview))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    var w = EM.GetBuffer<RouteWaypoint>(e, true);
                    var s = EM.GetBuffer<RouteSegment>(e, true);
                    for (int i = 0; i < s.Length && i < w.Length; i++) r.Add((i, w[i].m_Waypoint, w[(i + 1) % w.Length].m_Waypoint, s[i].m_Segment));
                }
            return r;
        }

        /// <summary>The game looks for the way between stops in the background. The line must not be built before that is done.</summary>
        private static bool Ready()
        {
            bool At(Entity w, float3 p) => !Has<Position>(w) || math.distancesq(Get<Position>(w).m_Position, p) < 1f;
            foreach (var (_, from, to, way) in Ways())
                if (Has<PathTargets>(way)) { var t = Get<PathTargets>(way); if (!At(from, t.m_ReadyStartPosition) || !At(to, t.m_ReadyEndPosition)) return false; }
            return true;
        }

        private static bool Broken(Entity way) => Has<PathInformation>(way) && Get<PathInformation>(way).m_Distance < 0f;

        /// <summary>A line that has broken parts already may be repaired step by step: only more broken parts than before are refused.</summary>
        private static string NoWay(Entity line)
        {
            int before = 0;
            if (line != Entity.Null) foreach (var s in EM.GetBuffer<RouteSegment>(line, true)) if (Broken(s.m_Segment)) before++;
            var bad = Ways().Where(w => Broken(w.way)).Select(w => w.i + 1).ToList();
            return bad.Count <= before ? null : $"PathfindFailed: there is no way from stop {string.Join(", ", bad)} of the list to the next one";
        }

        private static Task<BuildResult> Run(Entity prefab, Entity target, List<WaypointDefinition> stops, Color32 color, bool dry, bool undo = false)
        {
            var op = new BuildOp
            {
                kind = OpKind.Line, prefab = prefab, dryRun = dry, color = color, remove = stops == null,
                prepare = o =>
                {
                    o.target = Reborn.Now(target);
                    if (o.target != Entity.Null && !Labels.Alive(o.target)) { o.skip = true; return; }
                    if (stops == null) { o.stops = Waypoints(o.target); return; }
                    var l = stops.Select(s => { s.m_Connection = Reborn.Now(s.m_Connection); return s; }).ToList();
                    if (l.Any(s => s.m_Connection != Entity.Null && !Labels.Alive(s.m_Connection))) throw new ToolError("One of the stops no longer exists.");
                    o.stops = o.target != Entity.Null ? Match(l, o.target) : l.Select(s => { s.m_Original = Entity.Null; return s; }).ToList();
                }
            };
            if (stops != null) { op.ready = Ready; op.verify = () => undo && op.target != Entity.Null ? null : NoWay(op.target); }
            return Tools.Build(op);
        }

        private static List<Entity> StopIds(Entity line) => Waypoints(line).Select(w => w.m_Connection).ToList();

        /// <summary>made: the stops right after the agent's change.</summary>
        private static async Task<UndoResult> Back(Func<Task<BuildResult>> run, Entity target, List<Entity> made)
        {
            try
            {
                var no = target == Entity.Null ? null : await MainThreadSystem.City(() => { var e = Reborn.Now(target); return !Labels.Alive(e) ? UndoResult.Gone : !StopIds(e).SequenceEqual(made.Select(Reborn.Now)) ? UndoResult.Theirs : null; });
                if (no != null) return no;
                var r = await run();
                return new UndoResult { done = r.ok, why = r.ok ? null : string.Join("; ", r.errors ?? new List<string>()), cost = r.cost };
            }
            catch (ToolError e) when (!e.halt) { return new UndoResult { done = false, why = e.Message }; }
        }

        private static Color32? Colour(JObject a)
        {
            string s = Fmt.S(a, "color");
            if (s == null) return null;
            if (!System.Text.RegularExpressions.Regex.IsMatch(s, @"^#?[0-9a-fA-F]{6}\z")) throw new ToolError("Give \"color\" as #RRGGBB.");
            int v = Convert.ToInt32(s.TrimStart('#'), 16);
            return new Color32((byte)(v >> 16), (byte)(v >> 8), (byte)v, 255);
        }

        public static async Task<object> Set(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run"), remove = Fmt.B(a, "remove");
            string id = Fmt.S(a, "id"), name = Labels.Clean(a);
            var undo = Undo.Current;
            if (remove && id == null) throw new ToolError("Give the \"id\" of the line to remove.");
            var (target, prefab, stops, old, labels, oldColor, color, models, broken) = await MainThreadSystem.City(() =>
            {
                var e = id == null ? Entity.Null : Line(id);
                var p = e != Entity.Null ? Prefab(e) : City.Find(Fmt.Req(a, "prefab"), "line").entity;
                var now = e != Entity.Null ? Get<Game.Routes.Color>(e).m_Color : Get<RouteData>(p).m_Color;
                var want = remove ? null : Wanted(a, p);
                Options(a, e, p, null, true); // refuses bad values before anything is built
                return (e, p, want, e != Entity.Null ? Waypoints(e) : null, e != Entity.Null ? Labels.Read(e) : null, now, Colour(a) ?? now, remove ? Models(e) : null, remove && EM.GetBuffer<RouteSegment>(e, true).AsNativeArray().Any(x => Broken(x.m_Segment)));
            });
            if (id == null && stops == null) throw new ToolError("A new line needs \"prefab\" and \"stops\".");
            if (!dry) await Saves.BeforeWrite();
            var r = new BuildResult { ok = true, dry_run = dry ? true : (bool?)null };
            if (remove || stops != null)
            {
                r = await Run(prefab, target, remove ? null : stops, color, dry);
                if (!r.ok) return r;
            }
            if (dry) return r;
            if (remove)
            {
                Undo.Add(undo, "line restored", () => Back(async () =>
                {
                    var b = await Run(prefab, Entity.Null, old, oldColor, false, true);
                    if (b.ok && b.created != null) await MainThreadSystem.City<object>(() => { var n = Fmt.Entity(b.created[0]); Reborn.Add(target, n); Labels.Write(n, labels); Models(n, models); return null; }, true);
                    return b;
                }, Entity.Null, null));
                if (broken) Undo.Lost(undo, "transit line that had a stop without a way to the next one (the game may refuse to build it again)", 1);
                Undo.Lost(undo, "transit line with its vehicles and waiting passengers (they start again)", 1);
                return new { ok = true, removed = id };
            }
            bool built = id == null || stops != null;
            if (id == null)
            {
                if (r.created == null) throw new ToolError("The line was made, but its id was not found. Use get_lines.");
                target = Fmt.Entity(r.created[0]);
                var line = target;
                var at = await MainThreadSystem.City(() => StopIds(line), true);
                Undo.Add(undo, "new line removed", () => Back(() => Run(prefab, line, null, color, false, true), line, at));
            }
            else if (stops != null)
            {
                var at = await MainThreadSystem.City(() => StopIds(target), true);
                Undo.Add(undo, "stops of the line restored", () => Back(() => Run(prefab, target, old, oldColor, false, true), target, at));
            }
            string later = null, note = null;
            await MainThreadSystem.City<object>(() =>
            {
                if (name != null) Labels.Name(target, name, undo);
                try { note = Options(a, target, prefab, undo, false); } catch (ToolError e) { later = e.Message; } // the line itself is built
                return null;
            }, built); // settings alone are a change of their own, which Stop prevents
            return new { ok = later == null, id = Fmt.Id(target), settings_not_changed = later, note, r.warnings };
        }

        /// <summary>The vehicle models that the player chose for a line.</summary>
        private static List<VehicleModel> Models(Entity line)
        {
            var l = new List<VehicleModel>();
            if (EM.HasBuffer<VehicleModel>(line)) foreach (var m in EM.GetBuffer<VehicleModel>(line, true)) l.Add(m);
            return l;
        }

        private static void Models(Entity line, List<VehicleModel> l)
        {
            if (l == null || l.Count == 0 || !EM.HasBuffer<VehicleModel>(line)) return;
            var b = EM.GetBuffer<VehicleModel>(line);
            b.Clear();
            foreach (var m in l) b.Add(m);
        }

        // ---- settings ----

        /// <summary>Colour, schedule, ticket price and number of vehicles. check: only look whether the values are allowed.</summary>
        private static string Options(JObject a, Entity line, Entity prefab, Undo.Entry undo, bool check)
        {
            var color = Colour(a);
            string schedule = Fmt.S(a, "schedule");
            if (schedule != null && schedule != "day" && schedule != "night" && schedule != "both") throw new ToolError("\"schedule\" must be day, night or both.");
            bool price = a["ticket_price"] != null, count = a["vehicles"] != null, active = a["active"] != null;
            if (!price && !count && !active && schedule == null && (color == null || check)) return null;
            string note = null;
            UITransportConfigurationPrefab c;
            using (var q = EM.CreateEntityQuery(ComponentType.ReadOnly<UITransportConfigurationData>())) c = City.Sys<PrefabSystem>().GetSingletonPrefab<UITransportConfigurationPrefab>(q);
            Entity P(PolicyPrefab p) => City.Sys<PrefabSystem>().GetEntity(p);
            var data = Get<TransportLineData>(prefab);
            if (price)
            {
                if (!data.m_PassengerTransport) throw new ToolError("A cargo line has no ticket price.");
                var policy = P(c.m_TicketPricePolicy);
                var range = Get<PolicySliderData>(policy).m_Range;
                float v = Fmt.In(a, "ticket_price", math.min(0f, range.min), range.max);
                if (!check) Labels.Set(line, policy, v > 0f, math.clamp(v, range.min, range.max), "ticket price set back", undo);
            }
            if (count)
            {
                int n = (int)Fmt.In(a, "vehicles", 1, 200);
                if (!check)
                {
                    float round = Round(line);
                    if (round <= 0f) throw new ToolError("The travel time of this line is not known yet. Set the number of vehicles again in a few seconds.");
                    var policy = P(c.m_VehicleCountPolicy);
                    var slider = Get<PolicySliderData>(policy);
                    float? adjust = null;
                    // The same sum as the game's own slider for this.
                    foreach (var m in EM.GetBuffer<RouteModifierData>(policy, true))
                    {
                        if (m.m_Type != RouteModifierType.VehicleInterval) continue;
                        float first = data.m_DefaultVehicleInterval, want = TransportLineSystem.CalculateVehicleInterval(round, n);
                        var d = new RouteModifier { m_Delta = m.m_Mode == ModifierValueMode.Absolute ? new float2(want - first, 0f) : new float2(0f, (want - first) / first) };
                        adjust = RouteModifierInitializeSystem.RouteModifierRefreshData.GetPolicyAdjustmentFromModifierDelta(m, RouteModifierInitializeSystem.RouteModifierRefreshData.GetDeltaFromModifier(d, m), slider);
                        // The slider has limits that depend on the length of the line. Work out what it really gives.
                        float share = slider.m_Range.max > slider.m_Range.min ? math.saturate((adjust.Value - slider.m_Range.min) / (slider.m_Range.max - slider.m_Range.min)) : 0f;
                        var real = new RouteModifier();
                        RouteModifierInitializeSystem.RouteModifierRefreshData.AddModifierData(ref real, m, math.lerp(m.m_Range.min, m.m_Range.max, share));
                        int get = TransportLineSystem.CalculateVehicleCount((first + real.m_Delta.x) * (1f + real.m_Delta.y), round);
                        if (get != n) note = $"this line can have {get} vehicles, not {n}";
                        break;
                    }
                    if (adjust == null) throw new ToolError("This game version has no setting for the number of vehicles.");
                    Labels.Set(line, policy, true, adjust.Value, "number of vehicles set back", undo);
                }
            }
            if (check) return null;
            if (active) Labels.Set(line, P(c.m_OutOfServicePolicy), !Fmt.B(a, "active", true), 0f, "service set back", undo);
            if (schedule != null)
            {
                Labels.Set(line, P(c.m_NightRoutePolicy), schedule == "night", 0f, "schedule set back", undo);
                Labels.Set(line, P(c.m_DayRoutePolicy), schedule == "day", 0f, "schedule set back", undo);
            }
            if (color != null)
            {
                var old = Get<Game.Routes.Color>(line).m_Color;
                if (old.Equals(color.Value)) return note;
                Paint(line, color.Value);
                Undo.Add(undo, "line colour set back", () => MainThreadSystem.City(() => { var e = Reborn.Now(line); if (!Labels.Alive(e)) return UndoResult.Gone; if (!Get<Game.Routes.Color>(e).m_Color.Equals(color.Value)) return UndoResult.Theirs; Paint(e, old); return new UndoResult(); }));
            }
            return note;
        }

        private static void Paint(Entity line, Color32 c)
        {
            var later = City.Later;
            later.SetComponent(line, new Game.Routes.Color(c));
            if (EM.HasBuffer<RouteVehicle>(line)) foreach (var v in EM.GetBuffer<RouteVehicle>(line, true)) later.AddComponent(v.m_Vehicle, new Game.Routes.Color(c));
            var e = later.CreateEntity();
            later.AddComponent(e, default(Game.Common.Event));
            later.AddComponent(e, new ColorUpdated(line));
        }

        // ---- stops ----

        /// <summary>Where a stop goes beside a road, found in the same way as the game's own placement tool.</summary>
        public static ControlPoint StopPoint(Entity edge, Entity prefab, float t, bool left)
        {
            if (!Has<Composition>(edge) || !Has<EdgeGeometry>(edge)) throw new ToolError("Stops cannot be placed on this road.");
            var curve = Get<Curve>(edge).m_Bezier;
            var composition = Get<Composition>(edge).m_Edge;
            if (!EM.HasBuffer<NetCompositionArea>(composition)) throw new ToolError("Stops cannot be placed on this road.");
            var data = Get<NetCompositionData>(composition);
            float2 dir = math.normalizesafe(MathUtils.Tangent(curve, t).xz), side = left ? MathUtils.Left(dir) : MathUtils.Right(dir);
            float2 hit = MathUtils.Position(curve, t).xz + side * data.m_Width * 0.5f;
            float radius = 0f;
            if (Has<ObjectGeometryData>(prefab))
            {
                var g = Get<ObjectGeometryData>(prefab);
                radius = (g.m_Flags & Game.Objects.GeometryFlags.Standing) == 0 ? g.m_Size.z * 0.5f : g.m_LegSize.z * 0.5f + g.m_LegOffset.y;
                if ((g.m_Flags & Game.Objects.GeometryFlags.Standing) != 0 && g.m_LegSize.y <= data.m_HeightRange.max) radius = math.max(radius, g.m_Size.z * 0.5f);
            }
            var geometry = Get<EdgeGeometry>(edge);
            ControlPoint best = default;
            float near = float.MaxValue;
            foreach (var half in new[] { geometry.m_Start, geometry.m_End })
                foreach (var area in EM.GetBuffer<NetCompositionArea>(composition, true))
                {
                    if ((area.m_Flags & NetAreaFlags.Buildable) == 0 || (area.m_Flags & NetAreaFlags.Median) != 0 || radius >= area.m_Width * 0.51f) continue;
                    var along = MathUtils.Lerp(half.m_Left, half.m_Right, area.m_Position.x / data.m_Width + 0.5f);
                    MathUtils.Distance(along.xz, hit, out float at);
                    float3 p = MathUtils.Position(along, at);
                    float2 way = math.normalizesafe(MathUtils.Tangent(along, at).xz), face = (area.m_Flags & NetAreaFlags.Invert) != 0 ? MathUtils.Right(way) : MathUtils.Left(way);
                    float3 snap = MathUtils.Position(MathUtils.Lerp(half.m_Left, half.m_Right, area.m_SnapPosition.x / data.m_Width + 0.5f), at);
                    p.xz += MathUtils.ClampLength(snap.xz - p.xz, math.max(0f, math.min(area.m_Width * 0.5f, math.abs(area.m_SnapPosition.x - area.m_Position.x) + area.m_SnapWidth * 0.5f) - radius));
                    p.xz += MathUtils.ClampLength(hit - p.xz, math.max(0f, area.m_SnapWidth * 0.5f - radius));
                    p.y += area.m_Position.y;
                    float d = math.distance(p.xz, hit);
                    if (d >= near || math.dot(p.xz - MathUtils.Position(curve, t).xz, side) < 0f) continue;
                    near = d;
                    best = new ControlPoint { m_Position = p, m_HitPosition = p, m_Direction = face, m_Rotation = ToolUtils.CalculateRotation(face), m_OriginalEntity = edge, m_CurvePosition = t, m_ElementIndex = new int2(-1, -1) };
                }
            return near < float.MaxValue ? best : throw new ToolError("This side of the road has no sidewalk or platform that is wide enough for this stop.");
        }
    }
}
