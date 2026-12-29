using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Notifications;
using Game.Policies;
using Game.Prefabs;
using Game.Rendering;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using Game.Zones;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    public static class Tools
    {
        private static readonly HashSet<string> s_NeedsIndex = new HashSet<string> { "search_prefabs", "get_entity", "build_road", "replace_road", "set_road_service", "place_building", "add_upgrade", "set_zoning", "set_line", "place_interchange", "build_highway", "build_network", "solve_interchange", "road_calculator", "save_blueprint", "survey_site" };

        /// <summary>Tools that most prompts do not need. Claude Code names them at the start and loads one only when the agent needs it. All others are always loaded, also those for highways.</summary>
        public static readonly HashSet<string> Rare = new HashSet<string> { "set_lane_connections", "set_lane_priority", "set_lane_rules", "set_light_phases", "set_bus_boarding",
            "terraform", "get_water_sources", "set_water_source", "set_line", "get_lines", "set_district", "get_districts", "set_work_area", "set_policy", "get_policies",
            "rename", "save_game", "save_blueprint", "protect_object", "get_mod_stats", "check_traffic" };

        /// <summary>Tools that take "more": further calls in the same one.</summary>
        public static readonly HashSet<string> Batched = new HashSet<string> { "build_road", "place_building" };

        /// <summary>These wait for the player's tool, so they can take long.</summary>
        private static readonly HashSet<string> s_Queued = new HashSet<string> { "do_steps", "build_grid", "build_shape", "place_interchange", "build_highway", "build_network", "solve_interchange", "road_calculator", "build_road", "replace_road", "set_road_service", "place_building", "add_upgrade", "move_building", "move_object", "move_node", "even_slope", "move_segment", "set_zoning", "bulldoze", "undo_last", "set_district", "set_work_area", "set_line", "terraform" };

        /// <summary>These work for up to a minute by themselves: the call stays open and says how far it is. See Tool.blocking.</summary>
        private static readonly HashSet<string> s_Blocking = new HashSet<string> { "build_network", "solve_interchange", "place_interchange" };

        private static Tool T(string name, bool writes, string description, string props, string required, Func<JObject, Task<object>> run)
        {
            var step = Batches.Wrap(name, s_NeedsIndex.Contains(name) ? async a => { await City.WarmIndex(); return await run(a); } : run);
            return new Tool
        {
            name = name, writes = writes, description = description, queued = s_Queued.Contains(name), blocking = s_Blocking.Contains(name),
            run = Wrap(name, step), // a batch is one undo step
            step = Batches.Steppable.Contains(name) ? step : null,
            schema = JObject.Parse("{\"type\":\"object\",\"properties\":{" + props.Replace('\'', '"') + "},\"required\":[" + string.Join(",", required.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(r => "\"" + r + "\"")) + "]}")
        };
        }

        /// <summary>Tools whose changes undo_last can take back.</summary>
        private static readonly HashSet<string> s_Undo = new HashSet<string>(s_Queued) { "set_tax", "set_service_budget", "set_policy", "rename", "set_water_source", "set_lane_connections", "set_lane_priority", "set_light_phases", "set_lane_rules", "set_bus_boarding", "protect_object" };
        private static Func<JObject, Task<object>> Wrap(string name, Func<JObject, Task<object>> run) => s_Undo.Contains(name) && name != "undo_last" ? a => Undo.Track(name, () => run(a)) : run;

        private static Task<object> Read(Func<object> f) => MainThreadSystem.City(f);
        private static async Task<object> Write(Func<Undo.Entry, object> f) { var undo = Undo.Current; await Saves.BeforeWrite(); return await MainThreadSystem.City(() => f(undo)); }

        private const string Area = "'x':{'type':'number'},'z':{'type':'number'},'radius':{'type':'number','description':'metres, max 4000'}";
        private const string Dry = "'dry_run':{'type':'boolean','description':'check and price only, without building; not needed before normal building'}";
        private const string Point = "{'type':'object','properties':{'x':{'type':'number'},'z':{'type':'number'},'elevation':{'type':'number','description':'metres above ground or water, negative for tunnels'},'entity':{'type':'string','description':'exact node or segment id to connect to, instead of x/z'},'t':{'type':'number','description':'position 0..1 along it'},'cx':{'type':'number'},'cz':{'type':'number'},'smooth':{'type':'boolean','description':'the segment that arrives here is an arc that flows on from the one before, or from the open road end it starts at; no cx/cz needed'}," + GeoBuild.RelSchema + "}}";

        public static IEnumerable<Tool> All() => new[]
        {
            T("get_city", false, "City overview: money, budget, population, demand, jobs, time, speed, theme, wind direction, and this mod's protest: on or not, prompts sent in this city, protesters wanted and present at each place, when it ends.", "", "", a => Read(Overview)),
            T("get_budget", false, "Monthly income and expense by source, tax rates and service budgets.", "", "", a => Read(Budget)),
            T("get_statistic", false, "History of one city statistic, newest last.", "'type':{'type':'string','description':'such as Population, Money, Income, Expense, CrimeRate, Unemployed'},'parameter':{'type':'integer'},'samples':{'type':'integer'}", "type", a => Read(() => Statistic(a))),
            T("search_prefabs", false, "Names of unlocked things to build, with cost and lot size: roads, buildings, zones, utilities, paths, trees, props, stops, lines, and stamps (ready-made road layouts such as interchanges, smallest first, with size in metres). Search by category, by words, or both; an empty query lists a category.", "'query':{'type':'string'},'category':{'type':'string','enum':['road','road_service','track','utility','path','building','upgrade','zone','tree','prop','stop','line','stamp']},'include_locked':{'type':'boolean'},'limit':{'type':'integer'}", "", a => Read(() => Search(a))),
            T("query_area", false, "What is around a point or in the player's selection: road segments, buildings, zoning totals, transit stops. Roads and buildings are grouped by prefab; nodes_x_z_height has each road node's position and height; slope_pct is shown from 1%.", Area + ",'selection':{'type':'boolean','description':'use the area the player selected instead of x, z and radius'},'include':{'type':'array','items':{'type':'string','enum':['roads','buildings','zones','stops']},'description':'default is all but stops'},'limit':{'type':'integer','description':'rows per table, default 60'}", "", a => Read(() => QueryArea(a))),
            T("get_plan", false, "The plan you proposed, while it is open: main roads (and which are not built), areas with outlines and state, and what the player must decide. For when your memory of it is gone.", "", "", a => Task.FromResult(Plans.Describe())),
            T("get_selection", false, "The area the player selected on the map: box, circle, freeform outline or district.", "", "", a => Read(() => Selection.Need().Json())),
            T("get_entity", false, "Details of an entity: prefab, position, connections, upgrades it has and can get, problems. Give ids to look at several in one call.", "'id':{'type':'string'},'ids':{'type':'array','items':{'type':'string'},'maxItems':20,'description':'several entities at once, instead of id'}", "", a => Read(() => a["ids"] is JArray ids ? (object)Batches.Several(ids, Detail) : Detail(a))),
            T("get_lanes", false, "Lanes of a junction or segment, left to right for the driver: use and speed limit; at a junction also where each leads, who gives way and its green light phases. Marks what the Traffic and Traffic Manager mods have set, and says whether they are on. Use it before and after changing a junction.", "'id':{'type':'string','description':'node or segment id'}", "id", a => Read(() => Lanes.Get(a))),
            T("find_problems", false, "Active problem icons in the city, grouped, with sample locations.", "'type':{'type':'string','description':'filter by icon name'},'samples':{'type':'integer'}", "", a => Read(() => Problems(a))),
            T("get_traffic", false, "Roads with the slowest traffic flow (100 is free flow).", "'limit':{'type':'integer'},'min_length':{'type':'number'}", "", a => Read(() => Traffic(a))),
            T("check_traffic", false, "Whether cars can get through a highway network: which of its ends cannot reach each other, by the game's own path finder (works while paused), where an exit comes too soon after an entry, and after the game has run, where traffic is slow or stuck. Give the ids of its roads, or a place and radius for the highways there. Ends are named by their x,z.", "'ids':{'type':'array','items':{'type':'string'},'maxItems':400,'description':'road segments, such as created from a build'}," + Area.Replace("4000", "6000"), "", CityMcp.Traffic.Tool),
            T("get_terrain", false, "Grid of ground heights and water depths, and where the wind blows to at x, z.", Area + ",'steps':{'type':'integer','description':'grid size, 2 to 33'}", "x z radius", a => Read(() => Terrain(a))),
            T("get_policies", false, "Policies and their state, of the city or one district.", "'district_id':{'type':'string'}", "", a => Read(() => Policies(a))),
            T("get_districts", false, "All districts with position, size and active policies.", "", "", a => Read(Areas.List)),
            T("get_lines", false, "All transit lines, or with id the stops, settings and vehicles of one.", "'id':{'type':'string'}", "", a => Read(() => Lines.List(a))),
            T("get_water_sources", false, "Water sources on the map, also those that feed its rivers and sea.", "", "", a => Read(Land.Sources)),
            T("get_camera", false, "Where the player is looking. You cannot move the camera.", "", "", a => Read(Camera)),
            T("survey_site", false, "Everything a highway plan needs to know of a place, in one short answer: for each point its ground height, land or water and the nearest highway; open highway ends with heading and traffic; existing highways as lines; pieces of land with outline, flatness and heights; where the water between them is narrowest; placed buildings and high-voltage lines in the way. Give nothing for the player's selection and marked points, or points, or x, z and radius. Use it instead of several look-ups when places for highways are unclear.",
                "'points':{'type':'array','maxItems':20,'items':{'type':['string','array'],'items':{'type':'number'}},'description':'[x,z] or the name of a point the player marked, such as Point A'}," + Area, "", Survey.Run),
            T("map_image", false, "Map picture of any area: terrain, water, roads, buildings, zoning and the player's selection. query_area is exact and cheaper: use it first, and this only when layout or shape matters, such as for a street grid.", Area.Replace("4000", "2500") + ",'selection':{'type':'boolean','description':'show the player\\u0027s selected area instead of x, z and radius'},'size':{'type':'integer','description':'pixels, 256 to 768, default 512; larger costs more tokens at every later step, so only for fine detail'}", "", MapImage.Draw),
            T("screenshot", false, "The player's screen now. It cannot be aimed; use map_image for other places.", "'width':{'type':'integer','description':'320 to 1600, default 960'}", "", Screenshot),
            T("set_speed", true, "Simulation speed: 0 pauses, 1 to 3 as in the game. Only when the player asks.", "'speed':{'type':'number'}", "speed", a => Read(() => SetSpeed(a))),
            T("run_simulation", true, "Run some in-game minutes, then restore the old speed. Only when the player asks or agrees.", "'minutes':{'type':'integer','description':'1 to 1440 in-game minutes'},'speed':{'type':'number'}", "minutes", RunSimulation),
            T("build_road", true, "Build roads, tracks, paths, pipes or power lines through points. Ends snap to existing networks. cx/cz on a point curves the segment that arrives there; smooth makes the curve.", "'prefab':{'type':'string'}," + GeoBuild.ParallelSchema + "" + (GeoBuild.EvenSlope ? "'even_slope':{'type':'boolean','description':'one even ramp from the first point to the last; the mod sets the heights in between, and the game makes cuttings, embankments, bridges or tunnels where the ground is far off. Points that join a road or have an elevation keep their height'}," : "") + "'points':{'type':'array','minItems':2,'items':" + Point + "},'snap':{'type':'number','description':'snap metres, default 10, 0 off'},'player_agreed':{'type':'boolean'}," + Batches.More("roads") + Dry, "prefab points", BuildRoad),
            T("build_grid", true, "A rectangle of streets by the game's grid tool, which chooses the block size that fits zoning. Give three corners, or selection for the player's box.", "'prefab':{'type':'string'},'corner':{'type':'array','items':{'type':'number'},'description':'[x,z]'},'along':{'type':'array','items':{'type':'number'},'description':'[x,z] the next corner: the first side. Without it the grid lies along the map axes'},'opposite':{'type':'array','items':{'type':'number'},'description':'[x,z] the corner across from corner'},'selection':{'type':'boolean','description':'use the box the player selected'},'snap':{'type':'number'}," + Dry, "prefab", GeoBuild.Grid),
            T("build_shape", true, "A circle (a roundabout ring, a loop), polygon or spiral ramp of roads, with exact heights. Its roads join the roads they meet, and the answer lists open ends.", "'prefab':{'type':'string'},'shape':{'type':'string','enum':['circle','polygon','spiral']},'x':{'type':'number'},'z':{'type':'number'},'radius':{'type':'number','description':'metres to the middle of the road'},'sides':{'type':'integer','description':'polygon, default 6'},'turns':{'type':'number','description':'spiral, default 1'},'rise':{'type':'number','description':'spiral: metres it climbs, negative goes down'},'elevation':{'type':'number','description':'metres above the ground at x,z, default 0'},'clockwise':{'type':'boolean','description':'direction of one-way roads'},'rotation':{'type':'number','description':'degrees'}," + Dry, "prefab x z radius", Shapes.Build),
            T("place_interchange", true, "The usual way to put an interchange on an existing highway, joining a road or another highway. Say where and what for; the mod works out one made to measure for the highway's lanes and the land (Instachange), replaces that stretch and joins both sides. Only where none fits does it take a ready-made one. The answer lists the open ends for the other road and other types that fit. Not sure about the pick? Use dry_run first, then build the one you choose with its type or prefab: undoing a built one costs its full price.",
                "'highway':{'type':'string','description':'id of a highway segment where the middle should be; either carriageway'},'t':{'type':'number','description':'position 0..1 on it, default 0.5'},'joins':{'type':'string','enum':['road_crosses','road_ends','highway_crosses','highway_ends'],'description':'what meets the highway: a smaller road or another highway, that goes on at both sides or ends here'},'toward':{'type':'array','items':{'type':'number'},'description':'[x,z] on the side where the other road comes from; needed for road_ends and highway_ends'},'type':{'type':'string','description':'only when the player asks for a type: a word in its name, such as trumpet or cloverleaf'},'prefab':{'type':'string','description':'one exact stamp or saved blueprint instead of one made to measure'},'crossing_road':{'type':'string','description':'road type of the smaller road, for one made to measure; default a medium two-way road'},'exact_place':{'type':'boolean','description':'only at this very place, such as where a road crosses already; otherwise the mod may move it up to 600 m along the highway'},'max_size':{'type':'number','description':'metres'}," + Dry, "highway joins", Interchange.Place),
            T("solve_interchange", true, "The same made to measure (Instachange) with every size and angle open to you, also where there is no highway yet, built whole: cloverstack, stack, turbine, cloverleaf, Pinavia, trumpet, T, Y, diamonds, roundabouts; also slanted and on curves, with bends, heights and pillars worked out. Use it for two new highways that cross, or when the player wants a certain size, angle or look. Existing highway: give highway; new ones: at and heading_deg. Leave out what the player did not ask for. When nothing fits, the reason says what to change. The player sees the tries as a preview.",
                "'junction':{'type':'string','enum':['highway_crosses','highway_ends','road_crosses','roads_meet'],'description':'roads_meet: 3 to 8 roads at one junction, needs star'},'star':{'type':'array','items':{'type':'number'},'description':'roads_meet: [x,z] of the junction that is there; a roundabout or Pinavia takes its place'},'highway':{'type':'string','description':'segment id, where the middle should be; also a two-way highway, and for road_crosses an avenue'},'existing_road':{'type':'string','description':'road_crosses: id of the road that crosses highway already; the interchange takes the place of that crossing'},'flip':{'type':'boolean','description':'the mirror image, such as a trumpet with its loop on the other side'},'t':{'type':'number','description':'position 0..1 on it'},'second_highway':{'type':'string','description':'id of an existing highway that crosses it'},'at':{'type':'array','items':{'type':'number'},'description':'[x,z] of the crossing, for new highways'},'heading_deg':{'type':'number','description':'compass direction of the first new highway, 0 north'},'second_heading_deg':{'type':'number','description':'compass direction of the second road seen from the crossing; for highway_ends the side it comes from'},'bend_radius':{'type':'number','description':'metres, for a curved new highway: above 0 bends left, below 0 right'},'second_bend_radius':{'type':'number'},'type':{'type':'string','description':'a word in the type name, such as turbine; default: the best of all'},'settings':{'type':'object','description':'any size, angle or limit by name, one number or [from,to]; see list_settings','additionalProperties':{'type':['number','array'],'items':{'type':'number'}}},'list_settings':{'type':'string','description':'only lists types and settings, with those of this type'},'prefab':{'type':'string','description':'highway type for new highways, default Highway Oneway - 3 lanes. With highway it changes the lanes of the one that is there: leave it out to keep them'},'second_prefab':{'type':'string'},'crossing_road':{'type':'string'},'ring_road':{'type':'string','description':'one-way road type of roundabouts; default a street, between two highways a highway'},'carriageway_gap':{'type':'number','description':'between the middles of the two directions, default 24'},'legs':{'type':'array','description':'what new legs end at: highway, the id of an existing highway with an open end within 1300 m, which the leg bends into and joins (heading_deg and prefab may then be left out); road, the same for the crossing road; or heading_deg and gap','items':{'type':'object','properties':{'highway':{'type':'string'},'road':{'type':'string'},'heading_deg':{'type':'number'},'gap':{'type':'number'}}}},'inside_selection':{'type':'boolean','description':'all ramps stay inside the selected area'},'keep_roads':{'type':'boolean','description':'default true: pass over existing roads and railways'},'look_around':{'type':'number','description':'metres in which they count, default 600'},'replace_highway':{'type':'boolean'}," + Dry, "junction", SolveInterchange.Run),
            T("build_network", true, "Build a highway network, or any highway with junctions, in one call. Name the places and say which joins which; the mod lays the lines round water and hills, makes every interchange to measure (Instachange), works out bends, heights and bridges, and builds all of it as one undo step. Preview with dry_run: you get a picture, a number and the price. Then build it with only that number. Without dry_run a network with parts missing is only shown. What does not fit is left out with a problem and mostly an offer, which accept takes. Example: nodes {W:{at:'Point A',meets:'existing'}, X:{at:[120,380],junction:'highway_crosses'}, E:{at:[900,400]}, N:{at:[640,900]}, S:{at:[-380,-700]}, exit1:{on:['X','S'],junction:'road_crosses'}}, links [['W','X','E'],['N','X','S']].",
                "'prefab':{'type':'string','description':'highway type with one-way carriageways, such as Highway Oneway - 2 lanes; both directions are built'},'nodes':{'type':'object','description':'places by name. at: [x,z] or a point the player marked. meets: existing, for a highway or open highway end that is there and gets joined. junction: what meets there. on: [node, node], for a junction partway between two. A node with none of these is an open end or a place to pass. Only when the player asks: type (a word in the interchange name), prefab, max_size (metres), toward ([x,z], side of a road_ends), crossing_road (road type)','additionalProperties':{'type':'object','properties':{'at':{'type':['array','string'],'items':{'type':'number'}},'meets':{'type':'string','enum':['existing']},'junction':{'type':'string','enum':['highway_crosses','highway_ends','road_crosses','road_ends']},'end':{'type':'string','enum':['open']},'on':{'type':'array','items':{'type':'string'}},'type':{'type':'string'},'prefab':{'type':'string'},'max_size':{'type':'number'},'toward':{'type':['array','string'],'items':{'type':'number'}},'crossing_road':{'type':'string'}}}},'links':{'type':'array','maxItems':30,'items':{'type':'array','items':{'type':['string','array'],'items':{'type':'number'}}},'description':'each highway from end to end: node names, and [x,z] only for a place that it has to pass'},'number':{'type':'integer','description':'build this preview; then give nothing else but accept or replace_highway'},'replace_highway':{'type':'boolean','description':'needed when the preview rebuilds segments of a highway that is there now'},'accept':{'type':'array','items':{'type':'string'},'description':'node or link names whose offers you take'},'max_slope_percent':{'type':'number','description':'default 4; past it only when nothing fits, to 8 at most'},'max_height_m':{'type':'number','description':'highest bridge, default 40'},'max_depth_m':{'type':'number'},'gap':{'type':'number','description':'between the two carriageways, metres'}," + Dry, "", Network.Build),
            T("build_highway", true, "Build one highway, both carriageways, or one ramp, through a few places as in a rough sketch: the mod draws straight lines with wide bends, stays as level as the land allows, and bridges water and roads. Never work out bends or heights yourself. For a network, or a highway with junctions, use build_network instead. Piece by piece: the through highway first, with interchanges_at for every junction on it, then its interchanges, then the next highway outward from their open ends to a free place. If your line does not fit, it builds the nearest that does and says in changed what is different. The answer lists the open ends with heading, traffic and pairs.",
                "'max_height_m':{'type':'number','description':'highest bridge, default 40; more if the player asks'},'max_depth_m':{'type':'number'},'leave_highway':{'type':'string','description':'instead of from_ends, for an off-ramp: id of a segment of the carriageway that it leaves partway. The mod gives the highway one lane more there, and that lane becomes the ramp'},'leave_t':{'type':'number','description':'position 0..1 on it, default 0.5'},'join_highway':{'type':'string','description':'instead of to_ends, for an on-ramp: id of a segment of the carriageway that it joins partway'},'join_t':{'type':'number'},'replace_highway':{'type':'boolean','description':'needed for leave_highway and join_highway: the player agreed that these segments of the highway are replaced, or they are your own new work'},'number':{'type':'integer','description':'build this calculation of road_calculator; then give nothing else but replace_highway'},'if_it_does_not_fit':{'type':'string','enum':['build_nearest','ask'],'description':'default build_nearest: when your line does not fit, the nearest one that does is built, and changed says what is different. ask: nothing is built and you get that line as an offer'},'one_carriageway':{'type':'boolean','description':'a single one-way road, such as a ramp between two open ends'},'points':{'type':'array','maxItems':30,'items':{'type':'array','items':{'type':'number'}},'description':'[[x,z],...] along the middle, few and far apart; not needed between two pairs of open ends'},'from_ends':{'type':'array','maxItems':2,'items':{'type':['string','number','array'],'items':{'type':'number'}},'description':'the open ends where it starts: a place as [x,z] (also [[x,z]]), and the mod finds both carriageways within 150 m; or the node ids of both carriageways'},'to_ends':{'type':'array','maxItems':2,'items':{'type':['string','number','array'],'items':{'type':'number'}},'description':'the same where it ends'},'prefab':{'type':'string','description':'highway type; default that of the open ends'},'interchanges_at':{'type':'array','items':{'type':'array','items':{'type':'number'}},'description':'[[x,z],...] every place on it where an interchange comes: the mod keeps it straight and nearly level there. Not needed for pieces of a plan'},'gap':{'type':'number','description':'metres between the centre lines of the carriageways'},'max_slope_percent':{'type':'number','description':'default 4; past it only when nothing fits, to 8 at most'},'min_radius':{'type':'number','description':'default 350, and 250 within 300 m of an interchange, 150 when nothing else fits; give it only when the player asks for other bends'}," + Dry, "", Highway.Build),
            T("road_calculator", false, "Whether a highway or ramp fits between two places, or from partway on a highway (leave_highway, join_highway), and what it costs. Builds nothing, and is not needed before build_highway, which finds the nearest road that fits by itself. If it fits, you get a number, price, bends, slope and every road it crosses: build it with build_highway and that number. If not, you get what is wrong and one solution: another way round with its own number, or how far and which way an interchange has to move. Placed buildings stay; zoned ones in the way are demolished, and it says how many.",
                "'max_height_m':{'type':'number','description':'highest bridge, default 40; more if the player asks'},'max_depth_m':{'type':'number'},'leave_highway':{'type':'string','description':'instead of from_ends, for an off-ramp: id of a segment of the carriageway that it leaves partway. The mod gives the highway one lane more there, and that lane becomes the ramp'},'leave_t':{'type':'number','description':'position 0..1 on it, default 0.5'},'join_highway':{'type':'string','description':'instead of to_ends, for an on-ramp: id of a segment of the carriageway that it joins partway'},'join_t':{'type':'number'},'from_ends':{'type':'array','maxItems':2,'items':{'type':['string','number','array'],'items':{'type':'number'}},'description':'the open ends where it starts: a place as [x,z] (also [[x,z]]), and the mod finds them within 150 m; or their node ids, both carriageways, or one for a ramp'},'to_ends':{'type':'array','maxItems':2,'items':{'type':['string','number','array'],'items':{'type':'number'}},'description':'the same where it ends'},'points':{'type':'array','maxItems':30,'items':{'type':'array','items':{'type':'number'}},'description':'[[x,z],...] only for a place without an open end, or one it has to pass'},'one_carriageway':{'type':'boolean','description':'a single one-way road, such as a ramp, with the traffic from from_ends to to_ends'},'prefab':{'type':'string','description':'highway or ramp type; default that of the open ends'},'may_move':{'type':'string','enum':['both','from','to','none'],'description':'which end may move when nothing else fits, default both'},'interchanges_at':{'type':'array','items':{'type':'array','items':{'type':'number'}},'description':'[[x,z],...] where interchanges come on it later'},'gap':{'type':'number'},'max_slope_percent':{'type':'number','description':'default 4, ramps 6; past it only when nothing fits, to 8, ramps 10'},'min_radius':{'type':'number','description':'default 350, 250 near an interchange, ramps 135; tighter only when nothing fits, to 150, ramps 50'}", "", Highway.Calculate),
            T("replace_road", true, "Change existing segments to another road type. Roads that were there before your work need player_agreed.", "'prefab':{'type':'string'},'ids':{'type':'array','items':{'type':'string'}},'player_agreed':{'type':'boolean','description':'true only when the player asked for exactly this or agreed to it'}," + Dry, "prefab ids", ReplaceRoad),
            T("set_road_service", true, "Add or remove road services on existing roads: crosswalks, traffic lights, stop signs, turn bans, wide sidewalks, grass, trees, sound barriers, lighting, quays. Names: search_prefabs category road_service. get_entity shows what is there now.",
                "'service':{'type':'string','description':'prefab name'},'ids':{'type':'array','items':{'type':'string'},'description':'segment ids, or node ids for traffic lights and stop signs. A node id with a crosswalk or turn ban means every road at that junction'},'remove':{'type':'boolean','description':'take it away, also crosswalks and traffic lights that the game placed by itself'},'at_node':{'type':'string','description':'crosswalks and turn bans: only at this end of the segments. Default both ends'},'side':{'type':'string','enum':['left','right','both','middle'],'description':'side of the road, seen from start_node to end_node'}," + Dry, "service ids", a => RoadServices.Run(a, Ids(a), Build)),
            T("do_steps", true, "Several building steps in one call: roads, zoning, buildings, road services, upgrades. Each step is {tool, args} with that tool's args. Done in order; stops at the first that fails.", "'steps':{'type':'array','minItems':1,'maxItems':40,'items':{'type':'object','properties':{'tool':{'type':'string','enum':['" + string.Join("','", Batches.Steppable) + "']},'args':{'type':'object'}}}}," + Dry, "steps", a => Batches.Steps(a, Mcp.Find, Mcp.Known)),
            T("propose_plan", false, "After read_guide: store a plan for a big build instead of building; give the main roads and up to 12 areas. The player sees numbered outlines and builds it with one click: the mod builds the main roads and gives each area to a helper agent that sees only that area, its brief and a 50 m margin. When the selection has numbered parts, areas name parts by number: join neighbours if one purpose needs more room, leave out parts with nothing to do, and run main roads along the borders between parts where the land allows. Run each main road through to a planned junction or the outer edge of the last area it serves, never to an end in the middle of an area. Highway-only work needs no plan: build_network does it in one call. When areas need new highways too, give those in highways as a rough sketch in building order: the through stretch first, then the interchanges on it, then the next stretch outward from them. Each piece gets a helper with a fresh memory, one after the other.",
                "'summary':{'type':'string','description':'the whole plan in one or two sentences, given to every helper'},'main_roads':{'type':'array','maxItems':30,'items':{'type':'object'},'description':'roads that tie the areas together, each with the args of build_road (prefab, points); built first, in order, with their pipes and cables. Each ends at a junction or at the outer edge of the plan'},'main_roads_cost':{'type':'integer','description':'rough city cost of the main roads'},"
                + "'highways':{'type':'array','maxItems':12,'items':{'type':'object','properties':{'kind':{'type':'string','enum':['interchange','stretch']},'points':{'type':'array','items':{'type':'array','items':{'type':'number'}},'description':'interchange: [[x,z]] on the highway; stretch: [[x,z],...] a few places it runs through, from end to end'},'purpose':{'type':'string','description':'a few words'},'brief':{'type':'string','description':'what meets what, which side a road comes from, which directions are busy, highway type; no coordinates of ramps'},'cost':{'type':'integer','description':'rough city cost'}}},'description':'in building order, before main_roads: a stretch comes before the interchanges on it; each piece joins what is there or what an earlier piece left'},"
                + "'areas':{'type':'array','maxItems':12,'items':{'type':'object','properties':{'parts':{'type':'array','items':{'type':'integer'},'description':'when the selection has numbered parts: the part, or neighbouring parts to join into one area; leave out parts with nothing to build'},'outline':{'type':'array','items':{'type':'array','items':{'type':'number'}},'description':'without numbered parts only: [[x,z],...], about 300 to 800 m across, at most 1200; compact blocks, not long strips; areas may share borders but not overlap; keep main roads on the borders'},'purpose':{'type':'string','description':'one purpose, a few words'},'brief':{'type':'string','description':'what to build, concrete enough for a light model: street pattern, zoning, services, which main road ends to join'},'zone':{'type':'string','description':'zone prefab to use, if the area is zoned'},'prefabs':{'type':'array','items':{'type':'string'},'description':'exact names of roads, buildings and zones to use'},'cost':{'type':'integer','description':'rough city cost'}}}},"
                + "'demolish':{'type':'array','items':{'type':'string'},'description':'ids of existing roads or buildings that the plan removes; the player approves them with the plan'}", "summary", async a => Plans.Propose(a, await Read(PlanGame.Lacks) as string)),
            T("place_building", true, "Place a service building, transit stop, prop or tree: beside road_id (a building faces the road, a stop stands on its sidewalk) or free at x/z/rotation. Farms, mines and similar get a small work area at first: draw the real one with set_work_area and the id in work_areas.", "'prefab':{'type':'string'},'node_id':{'type':'string','description':'junction for a roundabout'},'road_id':{'type':'string'},'t':{'type':'number','description':'position 0..1 along the road, default 0.5'},'side':{'type':'string','enum':['left','right']},'x':{'type':'number'},'z':{'type':'number'},'rotation':{'type':'number','description':'degrees; the front faces this way, 0 is north'},'row_to':{'type':'array','items':{'type':'number'},'description':'trees and props: [x,z] where a row from x/z ends'},'spacing':{'type':'number','description':'metres between them in the row'}," + Batches.More("buildings") + Dry, "prefab", PlaceBuilding),
            T("add_upgrade", true, "Add an extension or upgrade to a service building. get_entity lists the ones it can get.", "'building_id':{'type':'string'},'prefab':{'type':'string'},'x':{'type':'number'},'z':{'type':'number'},'rotation':{'type':'number'}," + Dry, "building_id prefab", AddUpgrade),
            T("move_building", true, "Move a service building.", "'id':{'type':'string'},'x':{'type':'number'},'z':{'type':'number'},'rotation':{'type':'number'}," + Dry, "id x z", MoveBuilding),
            T("move_object", true, "Move a tree or prop (not a building) to x,z, optionally with a new rotation. A tree keeps its age. Costs the game's moving fee, at most the price of a new one.", "'id':{'type':'string'},'x':{'type':'number'},'z':{'type':'number'},'rotation':{'type':'number'}," + Dry, "id x z", MoveObject),
            T("move_node", true, "Move a road node (junction or road end) to x,z without rebuilding: its segments bend to follow, straight ones stay straight. Height above the ground and ids stay. Free. Zoning along a moved road is laid out again, so zoned buildings next to it can go; the result warns of them, and undo does not bring them back. Use dry_run first.", "'id':{'type':'string','description':'node id, from query_area nodes or get_entity of a segment'},'x':{'type':'number'},'z':{'type':'number'}," + Dry, "id x z", Reshape.MoveNode),
            T("move_segment", true, "Reshape a road segment without rebuilding. Give one of: through, bend it to pass [x,z] half way, ends stay; straight; shift, move it all by [dx,dz], its nodes and the other segments at them follow. Free.", "'id':{'type':'string'},'through':{'type':'array','items':{'type':'number'},'description':'[x,z]'},'straight':{'type':'boolean'},'shift':{'type':'array','items':{'type':'number'},'description':'[dx,dz] in metres'}," + Dry, "id", Reshape.MoveSegment),
            T("even_slope", true, "Give road segments that form one stretch one even slope from its first node to its last. It is built again, so the segments get new ids; if it does not come out right it is put back. Not for a highway from build_highway or place_interchange, which have their heights, nor where buildings stand along it. Free.", "'ids':{'type':'array','items':{'type':'string'},'description':'segment ids, each joined to the next'}," + Dry, "ids", Reshape.Slope),
            T("set_zoning", true, "Zone cells beside roads: selection for the player's selected area, corners for an area (4 points), or fill for a flood fill from one point. prefab \"none\" clears zoning.", "'prefab':{'type':'string'},'corners':{'type':'array','minItems':4,'maxItems':4,'items':{'type':'array','items':{'type':'number'}},'description':'[[x,z],...] in order around the area'},'fill':{'type':'array','items':{'type':'number'},'description':'[x,z]'},'overwrite':{'type':'boolean'},'selection':{'type':'boolean','description':'use the area the player selected'}," + Dry, "prefab", SetZoning),
            T("bulldoze", true, "Demolish roads, buildings or objects by id. Roads and placed buildings that were there before your work need player_agreed. trees_on removes only the trees and bushes on those road segments.", "'ids':{'type':'array','items':{'type':'string'}},'player_agreed':{'type':'boolean','description':'true only when the player asked for exactly this or agreed to it'},'trees_on':{'type':'array','items':{'type':'string'},'description':'road segment ids'}," + Dry, "", Bulldoze),
            T("set_district", true, "Make a district (without id), change its outline or name, or remove it.", "'id':{'type':'string'},'points':{'type':'array','minItems':3,'maxItems':128,'items':{'type':'array','items':{'type':'number'}},'description':'outline [[x,z],...] in order, at least 9 m apart'},'selection':{'type':'boolean','description':'use the area the player selected as the outline'},'name':{'type':'string'},'remove':{'type':'boolean'}," + Dry, "", Areas.SetDistrict),
            T("set_work_area", true, "Draw the work area of a farm, forestry, mine, oil field, landfill or similar building. get_entity shows the present outline and how far it may reach.", "'id':{'type':'string','description':'building or area id'},'points':{'type':'array','minItems':3,'maxItems':128,'items':{'type':'array','items':{'type':'number'}},'description':'outline [[x,z],...] in order, at least 9 m apart'},'selection':{'type':'boolean','description':'use the area the player selected as the outline'}," + Dry, "id", Areas.SetWorkArea),
            T("set_line", true, "Make a transit line through existing stops (without id), change its stops or settings, or remove it. It loops through the list back to the first stop, so for a two-way line list the stops of the way back too. It needs a depot of the same kind to get vehicles.", "'id':{'type':'string'},'prefab':{'type':'string','description':'from search_prefabs category line; only for a new line'},'stops':{'type':'array','items':{'type':'string'},'description':'stop or platform ids in order; query_area with include stops finds them'},'name':{'type':'string'},'color':{'type':'string','description':'#RRGGBB'},'vehicles':{'type':'integer'},'ticket_price':{'type':'number'},'schedule':{'type':'string','enum':['day','night','both']},'active':{'type':'boolean'},'remove':{'type':'boolean'}," + Dry, "", Lines.Set),
            T("rename", true, "Name a road, building, district, transit stop or transit line. An empty name brings the game's own back.", "'id':{'type':'string'},'name':{'type':'string','description':'at most 80 characters'}", "id name", a => Write(u => Labels.Rename(a, u))),
            T("set_lane_connections", true, "Choose where the lanes of a junction lead, with the player's Traffic mod: lane merges, banned turns and U-turns. Each lane in the list gets exactly the targets given; other lanes stay. Read get_lanes before and after, use dry_run first, and look again after you change a road there, because that can lose the settings. Free.",
                "'node_id':{'type':'string'},'lanes':{'type':'array','items':{'type':'object','properties':{'segment':{'type':'string'},'lane':{'type':'integer','description':'an arriving lane, from get_lanes'},'to':{'type':'array','description':'empty closes the lane','items':{'type':'object','properties':{'segment':{'type':'string'},'lane':{'type':'integer'},'unsafe':{'type':'boolean','description':'the mod\\u0027s mark for a risky connection. Only when the player asks for it'}},'required':['segment','lane']}},'reset':{'type':'boolean','description':'back to the game\\u0027s own connections'}},'required':['segment','lane']}},'reset_all':{'type':'boolean'}," + Dry, "node_id", Junctions.Connect),
            T("set_lane_priority", true, "Choose who gives way at a junction without traffic lights, with the player's Traffic mod: all lanes of a segment that arrive there, or only some. Free.",
                "'node_id':{'type':'string'},'segments':{'type':'array','items':{'type':'string'}},'lanes':{'type':'array','items':{'type':'integer'},'description':'only these lanes, with one segment'},'priority':{'type':'string','enum':['right_of_way','yield','stop','default']}", "node_id segments priority", a => Write(u => Junctions.Priority(a, u))),
            T("set_light_phases", true, "Replace all traffic light phases of a junction, with the player's Traffic Manager mod. Several node_ids share one program and change together. What no phase lists stays red: use dry_run first and check never_green in the result. Pedestrians need crossings or all_crossings in some phase. The junction must have traffic lights (set_road_service). Free.",
                "'node_ids':{'type':'array','items':{'type':'string'}},'phases':{'type':'array','maxItems':16,'items':{'type':'object','properties':{'name':{'type':'string'},'min':{'type':'integer','description':'shortest duration in the mod\\u0027s steps, default 3'},'max':{'type':'integer','description':'longest, up to 255'},'linked_with_next':{'type':'boolean'},'green':{'type':'array','items':{'type':'object','properties':{'segment':{'type':'string','description':'the road the traffic comes from'},'node_id':{'type':'string','description':'only when the segment lies between two of the junctions'},'turns':{'type':'array','items':{'type':'string','enum':['straight','left','right','u-turn']},'description':'default all. Slight turns count as straight'},'lane':{'type':'integer','description':'only this lane'}},'required':['segment']}},'crossings':{'type':'array','items':{'type':'string'},'description':'segments whose crosswalk is green'},'all_crossings':{'type':'boolean'}}}},'reset':{'type':'boolean','description':'back to the game\\u0027s own lights'}," + Dry, "node_ids", Signals.Set),
            T("set_lane_rules", true, "Speed limit and vehicle rules of road segments, with the player's Traffic Manager mod. Vehicle rules decide which roads vehicles take, or with lanes, which of the lanes. Free.",
                "'ids':{'type':'array','items':{'type':'string'},'description':'segment ids'},'lanes':{'type':'array','items':{'type':'integer'},'description':'only these lanes, from get_lanes'},'speed_limit':{'type':'number','description':'as on road signs, 5 to 240'},'vehicles':{'type':'object','description':'rule per kind: prefer, disallow, forbidden or none. Kinds: PersonalCar, Taxi, PublicTransport, DeliveryTruck, Maintenance, Ambulance, Hearse, GarbageTruck, FireTruck, Police, PostVan, Bicycle'},'keep_in_lane':{'type':'boolean','description':'no lane changes'},'reset':{'type':'boolean','description':'back to the road\\u0027s own rules'}", "ids", a => Write(u => LaneRules.Set(a, u))),
            T("set_bus_boarding", true, "Whether several buses can board at one stop at the same time: a setting of the player's Traffic Manager mod for all cities. Only when the player asks.", "'several_buses_at_once':{'type':'boolean'}", "several_buses_at_once", a => Write(u => LaneRules.Boarding(a, u))),
            T("protect_object", true, "With the player's Anarchy mod: protect keeps the game from hiding a tree, prop or building that overlaps something, lock keeps it where it is.", "'ids':{'type':'array','items':{'type':'string'}},'protect':{'type':'boolean'},'lock':{'type':'boolean'}", "ids", a => Write(u => AnarchySystem.Protect(a, u))),
            T("terraform", true, "Shape the ground in a circle: raise or lower its middle, level it to a height, smooth it, or make an even slope from x,z to x2,z2. At most 100 m up or down. Cannot be undone: use dry_run first. Refused near roads and buildings unless near_buildings is set.", "'mode':{'type':'string','enum':['raise','lower','level','smooth','slope']},'x':{'type':'number'},'z':{'type':'number'},'radius':{'type':'number','description':'8 to 250 m; for a slope half of its width'},'amount':{'type':'number','description':'raise and lower: metres, up to 100'},'height':{'type':'number','description':'level and slope: ground height at x,z as get_terrain gives it; default the present height'},'x2':{'type':'number'},'z2':{'type':'number'},'height2':{'type':'number','description':'slope: height at its end'},'rounds':{'type':'integer','description':'smooth: 1 to 30, default 5'},'near_buildings':{'type':'boolean'}," + Dry, "mode x z radius", Land.Terraform),
            T("set_water_source", true, "Make, change or remove a water source, which fills the low ground around it up to its height as game time runs. Refused when the water would reach roads or buildings or run away, unless allow_flooding is set.", "'id':{'type':'string'},'x':{'type':'number'},'z':{'type':'number'},'height':{'type':'number','description':'water level above the ground at the source, 0.5 to 30 m'},'radius':{'type':'number','description':'5 to 100 m, default 20 or as it is'},'remove':{'type':'boolean'},'allow_flooding':{'type':'boolean'}," + Dry, "", Land.SetSource),
            T("set_tax", true, "Set the tax rate of an area type in percent.", "'area':{'type':'string','enum':['Residential','Commercial','Industrial','Office']},'rate':{'type':'integer'}", "area rate", a => Write(u => SetTax(a, u))),
            T("set_service_budget", true, "Set a city service budget in percent (50 to 150).", "'service':{'type':'string'},'percent':{'type':'integer'}", "service percent", a => Write(u => SetBudget(a, u))),
            T("set_policy", true, "Turn a policy of the city or one district on or off, or set its slider value.", "'district_id':{'type':'string'},'policy':{'type':'string'},'active':{'type':'boolean'},'value':{'type':'number'}", "policy active", a => Write(u => SetPolicy(a, u))),
            T("undo_last", true, "Take back your own latest changes, newest first: what was built, road types, road services, positions, zoning, districts, work areas, transit lines, water sources, lane and light settings, names, taxes, budgets and policies. Demolished things, terrain and money spent cannot come back; refunds follow the game's rules.", "'count':{'type':'integer','description':'how many tool calls to take back, default 1, max 20'},'list':{'type':'boolean','description':'only show what can be undone'},'forget':{'type':'boolean','description':'drop the latest change from the list without undoing it, when it cannot be undone'}", "", a => Fmt.B(a, "list") ? Task.FromResult(Undo.Show()) : Undo.Last(Fmt.I(a, "count", 1, 1, 20), Fmt.B(a, "forget"))),
            T("save_blueprint", true, "Keep an interchange of this city as a blueprint, so that place_interchange can build it again, in other cities too. Give its road segments or the player's selection: all of the interchange, with a bit of the highway at both ends and of the other road. Without a name it lists the saved ones. Changes nothing in the city.",
                "'name':{'type':'string','description':'letters, digits, spaces, - _ ( and )'},'ids':{'type':'array','items':{'type':'string'},'description':'ids of its road segments'},'selection':{'type':'boolean','description':'instead of ids: all roads in the selected area'},'replace':{'type':'boolean','description':'overwrite the one with this name; only when the player wants it'},'remove':{'type':'boolean','description':'delete the one with this name; only when the player asks'}", "", BlueprintRoads.Run),
            T("save_game", true, "Save the city under a new name.", "'name':{'type':'string'}", "name", async a => new { saved = await Saves.SaveForAgent(Fmt.Req(a, "name")) }),
            T("get_mod_stats", false, "Main-thread time this mod has used.", "", "", a => Task.FromResult(MainThreadSystem.Stats)),
        };

        // ---- reading ----

        private static object Overview()
        {
            var em = City.EM;
            var pop = em.GetComponentData<Population>(City.CityEntity);
            var sim = City.Sys<SimulationSystem>();
            var budget = City.Sys<CityServiceBudgetSystem>();
            var res = City.Sys<ResidentialDemandSystem>();
            var com = City.Sys<CommercialDemandSystem>();
            var ind = City.Sys<IndustrialDemandSystem>();
            var stats = City.Sys<CityStatisticsSystem>();
            int Stat(StatisticType t) => stats.GetStatisticValue(t);
            return new
            {
                untrusted_name = Fmt.Untrusted(City.Sys<CityConfigurationSystem>().cityName),
                theme = City.CityTheme,
                time = City.Sys<TimeSystem>().GetCurrentDateTime().ToString("yyyy-MM-dd HH:mm"),
                speed = sim.selectedSpeed,
                wind_blows_to = WindTo(City.Sys<WindSimulationSystem>().constantWind),
                money = City.Sys<CitySystem>().moneyAmount,
                monthly = new { income = budget.GetTotalIncome(), expenses = budget.GetTotalExpenses(), balance = budget.GetBalance() },
                population = pop.m_Population, happiness = pop.m_AverageHappiness, health = pop.m_AverageHealth,
                unemployed = Stat(StatisticType.Unemployed), homeless = Stat(StatisticType.HomelessCount), tourists = Stat(StatisticType.TouristCount),
                demand = new
                {
                    residential = new { low = res.buildingDemand.x, medium = res.buildingDemand.y, high = res.buildingDemand.z },
                    commercial = com.buildingDemand, industrial = ind.industrialBuildingDemand, storage = ind.storageBuildingDemand, office = ind.officeBuildingDemand
                },
                protest = Crowd.Snapshot(),
                anarchy = AnarchySystem.On
            };
        }

        /// <summary>Where the wind blows to, as air pollution follows it (AirPollutionSystem takes each place's pollution from upwind).</summary>
        private static string WindTo(float2 wind) => math.length(wind) < 0.01f ? "nowhere, it is calm" : Geo.Point(wind.x, wind.y);
        private static string WindAt(float2 c)
        {
            var map = City.Sys<WindSystem>().GetMap(true, out var deps);
            deps.Complete();
            return WindTo(WindSystem.GetWind(new float3(c.x, 0, c.y), map).m_Wind);
        }

        private static EntityQuery Q(params ComponentType[] c) => City.EM.CreateEntityQuery(c);

        private static List<(Entity e, string name)> Services()
        {
            var r = new List<(Entity, string)>();
            using (var q = Q(ComponentType.ReadOnly<ServiceData>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all) r.Add((e, City.PrefabName(e)));
            return r;
        }

        private static object Budget()
        {
            var b = City.Sys<CityServiceBudgetSystem>();
            var tax = City.Sys<TaxSystem>();
            var income = new Dictionary<string, int>();
            for (var s = (IncomeSource)0; s < IncomeSource.Count; s++) { int v = b.GetIncome(s); if (v != 0) income[s.ToString()] = v; }
            var expense = new Dictionary<string, int>();
            for (var s = (ExpenseSource)0; s < ExpenseSource.Count; s++) { int v = b.GetExpense(s); if (v != 0) expense[s.ToString()] = v; }
            var services = new Table("service", "budget_percent", "upkeep");
            foreach (var (e, name) in Services())
            {
                if (!City.EM.GetComponentData<ServiceData>(e).m_BudgetAdjustable) continue;
                b.GetEstimatedServiceBudget(e, out int upkeep);
                services.Add(100, name, b.GetServiceBudget(e), upkeep);
            }
            var rates = new Dictionary<string, int>();
            foreach (var t in new[] { TaxAreaType.Residential, TaxAreaType.Commercial, TaxAreaType.Industrial, TaxAreaType.Office }) rates[t.ToString()] = tax.GetTaxRate(t);
            return new { balance = b.GetBalance(), income, expense, tax_rates = rates, services };
        }

        private static object Statistic(JObject a)
        {
            var type = Fmt.Enum<StatisticType>(Fmt.Req(a, "type"));
            if (type == StatisticType.Invalid || type == StatisticType.Count) throw new ToolError("Choose a real statistic type.");
            var sys = City.Sys<CityStatisticsSystem>();
            sys.CompleteWriters();
            var data = sys.GetStatisticDataArrayLong(type, (int)Fmt.In(a, "parameter", 0, 10000, 0));
            try
            {
                int n = math.min(data.Length, Fmt.I(a, "samples", 24, 1, 200));
                var values = new long[n];
                for (int i = 0; i < n; i++) values[i] = data[data.Length - n + i];
                return new { type = type.ToString(), samples_per_day = CityStatisticsSystem.kUpdatesPerDay, values };
            }
            finally { if (data.IsCreated) data.Dispose(); }
        }

        private static object Search(JObject a)
        {
            string cat = Fmt.S(a, "category");
            var words = Fmt.S(a, "query", "").ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            bool locked = Fmt.B(a, "include_locked");
            int limit = Fmt.I(a, "limit", 30, 1, 200);
            // Columns that would say the same in every row are left out.
            var cols = new List<string> { "prefab", "untrusted_title", "cost" };
            if (cat == null || cat == "road_service") cols.Add("category");
            if (cat == null || cat == "building") cols.Add("lot");
            bool stamps = cat == "stamp";
            if (stamps) cols.Add("size_m"); // ready-made layouts: their real size, so a compact one can be chosen
            if (locked) cols.Add("locked");
            // Zones come once per theme. The city's own theme first, and each zone row says its theme, so that a European town gets European zones.
            bool themes = cat == null || cat == "zone";
            string home = themes ? City.CityTheme : null;
            if (themes) cols.Add("theme");
            var t = new Table(cols.ToArray());
            var all = themes ? City.Prefabs().OrderBy(p => { var th = p.category == "zone" ? City.ThemeOf(p.entity) : null; return th != null && th != home ? 1 : 0; })
                : stamps ? City.Prefabs().OrderBy(p => p.lot.x > 0 ? p.lot.x * p.lot.y : int.MaxValue) : City.Prefabs().AsEnumerable(); // the smallest first
            foreach (var p in all)
            {
                if (cat != null && p.category != cat && !(cat == "road_service" && p.service)) continue;
                if (!words.All(w => p.key.Contains(w))) continue;
                bool l = City.Locked(p.entity);
                if (l && !locked) continue;
                var row = new List<object> { p.name, Fmt.Untrusted(City.NewTitle(p)), p.cost };
                if (cols.Contains("category")) row.Add(p.category);
                if (cols.Contains("lot")) row.Add(p.lot.x > 0 ? p.lot.x + "x" + p.lot.y : null);
                if (stamps) row.Add(p.lot.x > 0 ? p.lot.x * 8 + "x" + p.lot.y * 8 : null);
                if (themes) row.Add(p.category == "zone" ? City.ThemeOf(p.entity) : null);
                if (locked) row.Add(l);
                t.Add(limit, row.ToArray());
            }
            if (!stamps) return t;
            var o = JObject.FromObject(t);
            o["note"] = "Smallest first. Prefer the smallest layout that fits the roads and the space, such as a single-point interchange (SPUI) or a diamond, unless the player asks for a big one.";
            return o;
        }

        private static Bounds2 Box(JObject a, out float2 c, out float r)
        {
            c = Fmt.Pos(a);
            r = math.clamp(Fmt.F(a, "radius"), 1f, 4000f);
            return new Bounds2(c - r, c + r);
        }

        private static object QueryArea(JObject a)
        {
            var em = City.EM;
            var sel = Fmt.B(a, "selection") ? Selection.Need().points : null;
            float2 c = default; float r = 0;
            Bounds2 box;
            float margin = a["margin"]?.Type == JTokenType.Float || a["margin"]?.Type == JTokenType.Integer ? (float)a["margin"] : 0f; // only from the mod: a split build's look-only margin
            if (sel != null) { Shape.Bounds(sel, out var lo, out var hi); box = new Bounds2(lo - margin, hi + margin); }
            else box = Box(a, out c, out r);
            bool Inside(float2 p) => sel != null ? margin > 0f ? Shape.Within(sel, p, margin) : Shape.Contains(sel, p) : math.distance(p, c) <= r;
            bool Touches(Bezier4x2 b)
            {
                if (sel == null) return MathUtils.Distance(b, c, out _) <= r;
                for (int i = 0; i <= 8; i++) if (Inside(MathUtils.Position(b, i / 8f))) return true;
                return false;
            }
            int limit = Fmt.I(a, "limit", 60, 1, 500);
            var include = (a["include"] as JArray)?.Select(x => (string)x).ToArray();
            bool Want(string s) => include == null || include.Length == 0 || include.Contains(s);
            Grouped roads = null, buildings = null;
            Table stops = null;
            var nodes = new Dictionary<string, double[]>();
            var streets = new List<string>();
            Dictionary<string, int[]> zones = null;
            if (Want("roads"))
            {
                roads = new Grouped(limit, "id", "start_node", "end_node", "street_index", "length_if_curved", "elevation", "slope_pct");
                var names = City.Sys<NameSystem>();
                var found = City.Nets(box);
                foreach (var e in found)
                {
                    if (!em.HasComponent<Edge>(e) || em.HasComponent<Owner>(e) || em.HasComponent<Temp>(e) || em.HasComponent<Deleted>(e)) continue;
                    var curve = em.GetComponentData<Curve>(e);
                    if (!Touches(curve.m_Bezier.xz)) continue;
                    if (roads.Full) { roads.Skip(); continue; }
                    var d = em.GetComponentData<Edge>(e);
                    string name = null;
                    if (em.HasComponent<Aggregated>(e)) { var g = em.GetComponentData<Aggregated>(e).m_Aggregate; if (em.Exists(g)) name = Fmt.Untrusted(names.GetRenderedLabelName(g)); }
                    object el = null;
                    if (em.HasComponent<Game.Net.Elevation>(e)) { var v = em.GetComponentData<Game.Net.Elevation>(e).m_Elevation; el = new[] { Fmt.R(v.x), Fmt.R(v.y) }; }
                    int street = streets.IndexOf(name);
                    if (street < 0 && !string.IsNullOrEmpty(name)) { street = streets.Count; streets.Add(name); }
                    nodes[Fmt.Id(d.m_Start)] = new[] { Fmt.R(curve.m_Bezier.a.x), Fmt.R(curve.m_Bezier.a.z), Fmt.R(curve.m_Bezier.a.y) };
                    nodes[Fmt.Id(d.m_End)] = new[] { Fmt.R(curve.m_Bezier.d.x), Fmt.R(curve.m_Bezier.d.z), Fmt.R(curve.m_Bezier.d.y) };
                    double slope = curve.m_Length > 1f ? Math.Round(100.0 * (curve.m_Bezier.d.y - curve.m_Bezier.a.y) / curve.m_Length, 1) : 0;
                    bool curved = curve.m_Length - math.distance(curve.m_Bezier.a.xz, curve.m_Bezier.d.xz) >= 1f;
                    roads.Add(City.PrefabOf(e), Fmt.Id(e), Fmt.Id(d.m_Start), Fmt.Id(d.m_End), street < 0 ? null : (object)street, curved ? (object)Fmt.R(curve.m_Length) : null, el, Math.Abs(slope) >= 1 ? (object)slope : null);
                }
                found.Dispose();
            }
            if (Want("buildings"))
            {
                buildings = new Grouped(limit, "id", "x", "z", "rotation", "road");
                var found = City.Objects(box);
                foreach (var e in found)
                {
                    if (!em.HasComponent<Building>(e) || em.HasComponent<Temp>(e) || em.HasComponent<Deleted>(e)) continue;
                    var t = em.GetComponentData<Transform>(e);
                    if (!Inside(t.m_Position.xz)) continue;
                    if (buildings.Full) { buildings.Skip(); continue; }
                    var road = em.GetComponentData<Building>(e).m_RoadEdge;
                    buildings.Add(City.PrefabOf(e), Fmt.Id(e), Fmt.R(t.m_Position.x), Fmt.R(t.m_Position.z), Yaw(t.m_Rotation), road == Entity.Null ? null : Fmt.Id(road));
                }
                found.Dispose();
            }
            if (include != null && include.Contains("stops"))
            {
                var found = City.Objects(box);
                stops = Lines.Stops(found.AsArray().ToArray(), Inside, limit);
                found.Dispose();
            }
            if (Want("zones"))
            {
                zones = new Dictionary<string, int[]>();
                var prefabs = City.Sys<ZoneSystem>().GetPrefabs();
                var counts = new Dictionary<ushort, int[]>();
                var found = City.Blocks(box);
                foreach (var e in found)
                {
                    if (em.HasComponent<Temp>(e) || em.HasComponent<Deleted>(e)) continue;
                    var b = em.GetComponentData<Block>(e);
                    var cells = em.GetBuffer<Cell>(e, true);
                    for (int i = 0; i < cells.Length; i++)
                    {
                        var cell = cells[i];
                        if ((cell.m_State & CellFlags.Visible) == 0) continue;
                        if (!Inside(ZoneUtils.GetCellPosition(b, new int2(i % b.m_Size.x, i / b.m_Size.x)).xz)) continue;
                        if (!counts.TryGetValue(cell.m_Zone.m_Index, out var n)) counts[cell.m_Zone.m_Index] = n = new int[2];
                        n[0]++;
                        if ((cell.m_State & CellFlags.Occupied) != 0) n[1]++;
                    }
                }
                found.Dispose();
                foreach (var kv in counts)
                    zones[kv.Key == 0 ? "none" : City.PrefabName(prefabs[new ZoneType { m_Index = kv.Key }])] = kv.Value;
            }
            return new { roads, nodes_x_z_height = roads == null ? null : nodes, untrusted_streets = streets.Count > 0 ? streets : null, buildings, stops, zone_cells_total_and_occupied = zones };
        }

        /// <summary>What is in the player's selection, sent with a prompt when the selection is new: the agent need not look first.
        /// A large area gets fewer rows (the counts of the rest stay).</summary>
        /// <summary>A split build's area and its look-only margin, for its helper (while the area is the limit).</summary>
        internal static object AreaContents(float margin, int rows) => QueryArea(new JObject { ["selection"] = true, ["limit"] = rows, ["margin"] = margin });

        public static object SelectionContents()
        {
            var sel = Selection.Current;
            if (sel == null) return null;
            bool big = math.abs(Shape.Area(sel.points)) > 1000000f; // over 1 km2
            var all = QueryArea(new JObject { ["selection"] = true, ["limit"] = big ? 8 : 30 });
            if (sel.parts == null) return all;
            return new { whole_selection = all, per_part = PartCounts(sel.parts) };
        }

        /// <summary>What is in each part of a split selection, counted: for the planner, who gives each part a purpose.</summary>
        private static object PartCounts(List<List<float2>> parts)
        {
            var em = City.EM;
            var o = new JObject();
            for (int k = 0; k < parts.Count; k++)
            {
                var p = parts[k];
                Shape.Bounds(p, out var lo, out var hi);
                var box = new Bounds2(lo, hi);
                int roads = 0, buildings = 0, zoned = 0, built = 0;
                var nets = City.Nets(box);
                foreach (var e in nets)
                    if (em.HasComponent<Edge>(e) && !em.HasComponent<Owner>(e) && !em.HasComponent<Temp>(e) && !em.HasComponent<Deleted>(e)
                        && Shape.Contains(p, MathUtils.Position(em.GetComponentData<Curve>(e).m_Bezier, 0.5f).xz)) roads++;
                nets.Dispose();
                var objs = City.Objects(box);
                foreach (var e in objs)
                    if (em.HasComponent<Building>(e) && !em.HasComponent<Temp>(e) && !em.HasComponent<Deleted>(e) && Shape.Contains(p, em.GetComponentData<Transform>(e).m_Position.xz)) buildings++;
                objs.Dispose();
                var blocks = City.Blocks(box);
                foreach (var e in blocks)
                {
                    if (em.HasComponent<Temp>(e) || em.HasComponent<Deleted>(e)) continue;
                    var b = em.GetComponentData<Block>(e);
                    var cells = em.GetBuffer<Cell>(e, true);
                    for (int i = 0; i < cells.Length; i++)
                    {
                        var cell = cells[i];
                        if ((cell.m_State & CellFlags.Visible) == 0 || cell.m_Zone.m_Index == 0) continue;
                        if (!Shape.Contains(p, ZoneUtils.GetCellPosition(b, new int2(i % b.m_Size.x, i / b.m_Size.x)).xz)) continue;
                        zoned++;
                        if ((cell.m_State & CellFlags.Occupied) != 0) built++;
                    }
                }
                blocks.Dispose();
                o[(k + 1).ToString()] = new JArray(roads, buildings, zoned, built);
            }
            return new { part_roads_buildings_zonedcells_occupiedcells = o };
        }

        private static double Yaw(quaternion q)
        {
            var f = math.forward(q);
            return Math.Round((math.degrees(math.atan2(f.x, f.z)) + 360f) % 360f, 1);
        }

        private static object Detail(JObject a)
        {
            var em = City.EM;
            var e = City.Live(Fmt.Req(a, "id"));
            var o = new JObject { ["id"] = Fmt.Id(e), ["prefab"] = City.PrefabOf(e) };
            if (City.Sys<NameSystem>().TryGetCustomName(e, out var custom)) o["untrusted_custom_name"] = Fmt.Untrusted(custom);
            if (em.HasComponent<Owner>(e)) o["owner"] = Fmt.Id(em.GetComponentData<Owner>(e).m_Owner);
            if (em.HasComponent<Transform>(e))
            {
                var t = em.GetComponentData<Transform>(e);
                o["position"] = new JArray(Fmt.R(t.m_Position.x), Fmt.R(t.m_Position.y), Fmt.R(t.m_Position.z));
                o["rotation"] = Yaw(t.m_Rotation);
            }
            if (em.HasComponent<Node>(e))
            {
                var p = em.GetComponentData<Node>(e).m_Position;
                o["position"] = new JArray(Fmt.R(p.x), Fmt.R(p.y), Fmt.R(p.z));
                if (em.HasBuffer<ConnectedEdge>(e)) { var l = new JArray(); foreach (var c in em.GetBuffer<ConnectedEdge>(e, true)) l.Add(Fmt.Id(c.m_Edge)); o["segments"] = l; }
            }
            if (em.HasComponent<Edge>(e))
            {
                var d = em.GetComponentData<Edge>(e);
                var c = em.GetComponentData<Curve>(e);
                o["start_node"] = Fmt.Id(d.m_Start);
                o["end_node"] = Fmt.Id(d.m_End);
                o["length"] = Fmt.R(c.m_Length);
                o["curve_xz"] = new JArray(new[] { c.m_Bezier.a, c.m_Bezier.b, c.m_Bezier.c, c.m_Bezier.d }.Select(p => new JArray(Fmt.R(p.x), Fmt.R(p.z))));
                if (em.HasComponent<Road>(e)) o["flow_percent"] = Flow(em.GetComponentData<Road>(e));
            }
            var services = RoadServices.Describe(e);
            if (services != null) o["road_services"] = services;
            if (em.HasComponent<Node>(e) && em.HasBuffer<Game.Objects.SubObject>(e)) { var l = new JArray(); foreach (var s in em.GetBuffer<Game.Objects.SubObject>(e, true)) if (em.HasComponent<NetObjectData>(em.GetComponentData<PrefabRef>(s.m_SubObject).m_Prefab)) l.Add(new JObject { ["id"] = Fmt.Id(s.m_SubObject), ["prefab"] = City.PrefabOf(s.m_SubObject) }); if (l.Count > 0) o["objects"] = l; }
            if (em.HasComponent<Transform>(e)) { if (AnarchySystem.Protected(e)) o["protected_with_anarchy"] = true; if (AnarchySystem.Locked(e)) o["locked_with_anarchy"] = true; }
            if (em.HasComponent<Building>(e)) { var road = em.GetComponentData<Building>(e).m_RoadEdge; if (road != Entity.Null) o["road"] = Fmt.Id(road); }
            if (em.HasComponent<Building>(e))
            {
                var work = Areas.Describe(e);
                if (work.Count > 0) o["work_areas"] = work;
                var stops = Lines.StopsOf(e);
                if (stops != null) o["transit_stops"] = JObject.FromObject(stops);
            }
            if (em.HasBuffer<Efficiency>(e)) o["efficiency_percent"] = Math.Round(BuildingUtils.GetEfficiency(em.GetBuffer<Efficiency>(e, true)) * 100f);
            if (em.HasBuffer<InstalledUpgrade>(e)) { var l = new JArray(); foreach (var u in em.GetBuffer<InstalledUpgrade>(e, true)) l.Add(new JObject { ["id"] = Fmt.Id(u.m_Upgrade), ["prefab"] = City.PrefabOf(u.m_Upgrade) }); o["upgrades"] = l; if (em.HasComponent<PrefabRef>(e)) { var can = City.UpgradesFor(e); if (can.Count > 0) o["can_get_upgrades"] = new JArray(can); } }
            if (em.HasBuffer<IconElement>(e)) { var l = new JArray(); foreach (var i in em.GetBuffer<IconElement>(e, true)) l.Add(City.PrefabOf(i.m_Icon)); if (l.Count > 0) o["icons"] = l; }
            return o;
        }

        private static object Problems(JObject a)
        {
            var em = City.EM;
            string filter = Fmt.S(a, "type");
            int samples = Fmt.I(a, "samples", 3, 0, 100);
            var groups = new Dictionary<Entity, (int count, string severity, List<object> at)>();
            using (var q = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Icon>(), ComponentType.ReadOnly<PrefabRef>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            }))
            using (var entities = q.ToEntityArray(Allocator.Temp))
            using (var icons = q.ToComponentDataArray<Icon>(Allocator.Temp))
            using (var prefabs = q.ToComponentDataArray<PrefabRef>(Allocator.Temp))
                for (int i = 0; i < icons.Length; i++)
                {
                    if (icons[i].m_Priority < IconPriority.Problem) continue;
                    var p = prefabs[i].m_Prefab;
                    if (!groups.TryGetValue(p, out var g)) g = (0, icons[i].m_Priority.ToString(), new List<object>());
                    if (g.at.Count < samples)
                        g.at.Add(new object[] { em.HasComponent<Owner>(entities[i]) ? Fmt.Id(em.GetComponentData<Owner>(entities[i]).m_Owner) : null, Fmt.R(icons[i].m_Location.x), Fmt.R(icons[i].m_Location.z) });
                    g.count++;
                    groups[p] = g;
                }
            return groups.Select(g => new { type = City.PrefabName(g.Key), g.Value.severity, g.Value.count, owner_x_z = g.Value.at })
                .Where(g => filter == null || g.type.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(g => g.count).ToList();
        }

        private static double Flow(Road r) => Math.Round(math.csum(NetUtils.GetTrafficFlowSpeed(r)) * 25f);

        private static object Traffic(JObject a)
        {
            var em = City.EM;
            int limit = Fmt.I(a, "limit", 20, 1, 100);
            float min = Fmt.F(a, "min_length", 30f);
            using (var q = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Road>(), ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Curve>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Owner>() }
            }))
            using (var e = q.ToEntityArray(Allocator.Temp))
            using (var roads = q.ToComponentDataArray<Road>(Allocator.Temp))
            using (var curves = q.ToComponentDataArray<Curve>(Allocator.Temp))
            {
                var list = new List<(double flow, int i)>();
                for (int i = 0; i < e.Length; i++) if (curves[i].m_Length >= min) list.Add((Flow(roads[i]), i));
                list.Sort((x, y) => x.flow.CompareTo(y.flow));
                var t = new Table("id", "prefab", "flow_percent", "middle", "length");
                foreach (var (flow, i) in list.Take(limit))
                    t.Add(limit, Fmt.Id(e[i]), City.PrefabOf(e[i]), flow, Fmt.XZ(MathUtils.Position(curves[i].m_Bezier, 0.5f)), Fmt.R(curves[i].m_Length));
                t.total = list.Count;
                return t;
            }
        }

        private static object Terrain(JObject a)
        {
            Box(a, out var c, out float r);
            int n = Fmt.I(a, "steps", 9, 2, 33);
            var h = City.Sys<TerrainSystem>().GetHeightData();
            var w = City.Sys<WaterSystem>().GetSurfaceData(out var deps);
            deps.Complete();
            var heights = new double[n][];
            var water = new object[n];
            bool wet = false;
            for (int j = 0; j < n; j++)
            {
                heights[j] = new double[n];
                var depth = new double[n];
                for (int i = 0; i < n; i++)
                {
                    var p = new float3(c.x - r + 2 * r * i / (n - 1), 0, c.y - r + 2 * r * j / (n - 1));
                    heights[j][i] = Fmt.R(TerrainUtils.SampleHeight(ref h, p));
                    depth[i] = Fmt.R(math.max(0, WaterUtils.SampleDepth(ref w, p)));
                }
                bool any = depth.Any(x => x > 0);
                wet |= any;
                water[j] = any ? depth : (object)0;
            }
            return new { note = "rows go south to north, columns west to east; 0 for a whole water row means dry", spacing = Fmt.R(2 * r / (n - 1)), wind_blows_to = WindAt(c), from = new[] { c.x - r, c.y - r }, heights, water_depth = wet ? water : null };
        }

        private static List<(Entity e, string name)> PolicyPrefabs(bool district = false)
        {
            var r = new List<(Entity, string)>();
            using (var q = Q(ComponentType.ReadOnly<PolicyData>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                    // The same filter as the game's own lists.
                    if (City.Sys<PrefabSystem>().TryGetPrefab<PolicyPrefab>(e, out var prefab) && prefab.m_Visibility == PolicyVisibility.HideFromPolicyList || district && City.EM.HasComponent<OverlayDistrictPolicyData>(e)) continue;
                    else if (district ? City.EM.HasComponent<DistrictOptionData>(e) || City.EM.HasBuffer<DistrictModifierData>(e) : City.EM.HasComponent<CityOptionData>(e) || City.EM.HasBuffer<CityModifierData>(e)) r.Add((e, City.PrefabName(e)));
            return r;
        }

        private static object Policies(JObject a)
        {
            var em = City.EM;
            string id = Fmt.S(a, "district_id");
            var target = id == null ? City.CityEntity : Areas.District(id);
            var on = new Dictionary<Entity, Policy>();
            if (em.HasBuffer<Policy>(target)) foreach (var p in em.GetBuffer<Policy>(target, true)) on[p.m_Policy] = p;
            var t = new Table("policy", "active", "value", "range", "locked");
            foreach (var (e, name) in PolicyPrefabs(id != null))
            {
                bool has = on.TryGetValue(e, out var p), slider = em.HasComponent<PolicySliderData>(e);
                var s = slider ? em.GetComponentData<PolicySliderData>(e) : default;
                t.Add(200, name, has && (p.m_Flags & PolicyFlags.Active) != 0, slider ? (object)(has ? p.m_Adjustment : s.m_Default) : null, slider ? new[] { s.m_Range.min, s.m_Range.max } : null, City.Locked(e));
            }
            return t;
        }

        private static CameraController Cam() => City.Sys<CameraUpdateSystem>().gamePlayController ?? throw new ToolError("The gameplay camera is not active.");

        private static object Camera()
        {
            var c = Cam();
            return new { x = Fmt.R(c.pivot.x), z = Fmt.R(c.pivot.z), zoom = Fmt.R(c.zoom), pitch = Fmt.R(c.angle.y), yaw = Fmt.R(c.angle.x) };
        }

        internal static async Task<object> Screenshot(JObject a)
        {
            int width = Fmt.I(a, "width", 960, 320, 1600);
            var tcs = new TaskCompletionSource<(byte[] data, int w, int h)>(TaskCreationOptions.RunContinuationsAsynchronously);
            await MainThreadSystem.City<object>(() => { GameManager.instance.StartCoroutine(Capture(width, tcs)); return null; });
            if (await Task.WhenAny(tcs.Task, Task.Delay(10000)) != tcs.Task) throw new ToolError("The screenshot timed out. Is the game minimised?");
            var (data, w, h) = await tcs.Task;
            // The JPEG is encoded here, off the main thread.
            return new ImageResult { jpeg = ImageConversion.EncodeArrayToJPG(data, GraphicsFormat.R8G8B8A8_SRGB, (uint)w, (uint)h, 0, 80) };
        }

        private static IEnumerator Capture(int width, TaskCompletionSource<(byte[], int, int)> tcs)
        {
            yield return new WaitForEndOfFrame();
            RenderTexture full = null, small = null;
            try
            {
                int w = math.min(width, Screen.width), h = math.max(1, w * Screen.height / Screen.width);
                full = RenderTexture.GetTemporary(Screen.width, Screen.height, 0, RenderTextureFormat.ARGB32);
                ScreenCapture.CaptureScreenshotIntoRenderTexture(full);
                small = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                // The back buffer is upside down on Direct3D; JPEG encoding expects bottom-up rows.
                if (SystemInfo.graphicsUVStartsAtTop) Graphics.Blit(full, small, new Vector2(1, -1), new Vector2(0, 1));
                else Graphics.Blit(full, small);
                var target = small;
                AsyncGPUReadback.Request(small, 0, TextureFormat.RGBA32, r =>
                {
                    if (r.hasError) tcs.TrySetException(new ToolError("The GPU readback failed."));
                    else tcs.TrySetResult((r.GetData<byte>().ToArray(), w, h));
                    RenderTexture.ReleaseTemporary(target);
                });
                small = null;
            }
            catch (Exception e) { tcs.TrySetException(e); }
            finally
            {
                if (full != null) RenderTexture.ReleaseTemporary(full);
                if (small != null) RenderTexture.ReleaseTemporary(small);
            }
        }

        // ---- simulation ----

        private static object SetSpeed(JObject a)
        {
            var s = City.Sys<SimulationSystem>();
            s.selectedSpeed = math.clamp(Fmt.F(a, "speed"), 0f, 3f);
            return new { speed = s.selectedSpeed };
        }

        private static async Task<object> RunSimulation(JObject a)
        {
            uint frames = (uint)(Fmt.I(a, "minutes", 60, 1, 1440) * (TimeSystem.kTicksPerDay / 1440f));
            float speed = math.clamp(Fmt.F(a, "speed", 3f), 0.5f, 3f);
            var (start, old) = await MainThreadSystem.City(() =>
            {
                var s = City.Sys<SimulationSystem>();
                var r = (s.frameIndex, s.selectedSpeed);
                s.selectedSpeed = speed;
                return r;
            });
            var until = DateTime.UtcNow.AddSeconds(100);
            uint now = start;
            try
            {
                while (now - start < frames && DateTime.UtcNow < until)
                {
                    await Task.Delay(200);
                    now = await MainThreadSystem.City(() => City.Sys<SimulationSystem>().frameIndex);
                }
            }
            finally
            {
                // Also after Stop or Disconnect. Not when the player chose another speed meanwhile.
                await MainThreadSystem.City<object>(() => { var s = City.Sys<SimulationSystem>(); if (s.selectedSpeed == speed) s.selectedSpeed = old; return null; }, true);
            }
            var after = await MainThreadSystem.City(Overview);
            return new { minutes_run = Math.Round((now - start) * 1440.0 / TimeSystem.kTicksPerDay), finished = now - start >= frames, city = after };
        }

        // ---- building ----

        internal static async Task<BuildResult> Build(BuildOp op)
        {
            using (var cancel = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Work.Token))
            {
                op.cancel = cancel.Token;
                op.undo = Undo.Current;
                op.job = Work.Here;
                await MainThreadSystem.City<object>(() =>
                {
                    (AgentToolSystem.Instance ?? throw new ToolError("The build tool is not ready.")).Submit(op);
                    return null;
                });
                return await op.done.Task; // ends by itself on Stop, Disconnect and when the city closes
            }
        }

        private static async Task<object> One(JObject a, Func<BuildOp> make)
        {
            bool dry = Fmt.B(a, "dry_run");
            if (!dry) await Saves.BeforeWrite();
            var op = await MainThreadSystem.City(make);
            op.dryRun = dry;
            return await Build(op);
        }

        /// <summary>
        /// Pipes and cables lie a fixed depth under the points, and straight between them. Over a dip, such as a river, the line came
        /// out of the ground and the game lifted the ground up to it, so the river was dammed (seen in the game on 2026-12-22). More
        /// points, at most 40 m apart, keep it under the ground as it goes.
        /// </summary>
        internal static JObject[] Follow(JObject[] pts)
        {
            const float most = 40f;
            var r = new List<JObject> { pts[0] };
            for (int i = 1; i < pts.Length; i++)
            {
                JObject from = pts[i - 1], to = pts[i];
                if (from["entity"] == null && to["entity"] == null && to["cx"] == null && from["x"] != null && to["x"] != null)
                {
                    var p = Fmt.Pos(from); var q = Fmt.Pos(to);
                    int n = (int)math.ceil(math.distance(p, q) / most);
                    for (int k = 1; k < n; k++)
                    {
                        var m = math.lerp(p, q, k / (float)n);
                        r.Add(new JObject { ["x"] = m.x, ["z"] = m.y });
                    }
                }
                r.Add(to);
            }
            return r.ToArray();
        }

        /// <summary>
        /// A one-way highway that joins a highway at a node with roads on both sides, or partway along a segment, is a ramp: build_road
        /// plans no bends, grades or pillars for it (R's island run on 2026-12-24 ended in ramps by hand that nobody would accept).
        /// Going on from an open end stays possible. Main thread.
        /// </summary>
        private static string HandRamp(Entity prefab, JObject[] pts)
        {
            var k = RoadKind.Of(prefab);
            if (!k.highway || !k.oneway) return null;
            foreach (var p in pts)
            {
                string id = Fmt.S(p, "entity"); if (id == null) continue;
                var e = City.Live(id); var em = City.EM;
                bool highway = false;
                if (em.HasComponent<Edge>(e)) highway = RoadKind.Of(em.GetComponentData<PrefabRef>(e).m_Prefab).highway;
                else if (em.HasComponent<Node>(e)) { var on = Courses.Ends(e); highway = on.Count >= 2 && on.Any(x => RoadKind.Of(em.GetComponentData<PrefabRef>(x).m_Prefab).highway); }
                if (highway) return $"Nothing was built. {id} is on a highway: a ramp built with build_road gets no planned bends, grades or pillars. Use build_highway with leave_highway or join_highway, or place_interchange. If no interchange fits, tell the player why and ask; build ramps by hand only when the player asks for it (player_agreed).";
            }
            return null;
        }

        private static async Task<object> BuildRoad(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run");
            int mark = Undo.Mark(Undo.Current); // in a list, the items before this one share its undo entry
            var pts = (a["points"] as JArray)?.OfType<JObject>().ToArray();
            if (pts == null || pts.Length < 2 || pts.Length > 50) throw new ToolError("\"points\" needs 2 to 50 points.");
            float snap = math.clamp(Fmt.F(a, "snap", 10f), 0f, 50f);
            var prefab = await MainThreadSystem.City(() => City.Find(Fmt.Req(a, "prefab"), "road", "track", "utility", "path").entity);
            var parallel = GeoBuild.Parallel(a);
            if (!Fmt.B(a, "player_agreed")) { string ramp = await MainThreadSystem.City(() => HandRamp(prefab, pts)); if (ramp != null) throw new ToolError(ramp); }
            // Places measured from existing roads become x/z once, before anything is built: the first segments can split the road they are measured from.
            if (pts.Any(p => p["rel"] != null))
                await MainThreadSystem.City<object>(() =>
                {
                    foreach (var p in pts)
                    {
                        if (!(p["rel"] is JObject rel)) continue;
                        if (p["x"] != null || p["entity"] != null) throw new ToolError("A point has rel, or x/z, or entity: one of them.");
                        var xz = GeoBuild.Relative(rel);
                        p["x"] = xz.x; p["z"] = xz.y; p.Remove("rel");
                    }
                    return null;
                });
            bool under = await MainThreadSystem.City(() => City.Underground(prefab));
            if (under) pts = Follow(pts);
            double? steepest = null, limit = null;
            if (Fmt.B(a, "even_slope") && !GeoBuild.EvenSlope) throw new ToolError("even_slope is not available in this version. Give points with an elevation instead.");
            if (Fmt.B(a, "even_slope"))
            {
                if (under) throw new ToolError("even_slope is for roads, tracks and paths. Pipes and cables keep their depth.");
                (pts, steepest) = await MainThreadSystem.City(() => GeoBuild.Grade(pts, p => City.NetPoint(prefab, p["entity"] != null ? default : Fmt.Pos(p), Fmt.In(p, "elevation", -1000f, 1000f, 0f), snap, Fmt.S(p, "entity"), Fmt.F(p, "t", 0.5f))));
                limit = await MainThreadSystem.City(() => City.EM.HasComponent<NetGeometryData>(prefab) ? Math.Round(City.EM.GetComponentData<NetGeometryData>(prefab).m_MaxSlopeSteepness * 100.0, 1) : (double?)null);
            }
            var arrive = new float2?[pts.Length]; // the direction in which each segment reaches its end point
            if (pts.Length > 200) throw new ToolError("Too long in one call: build it in parts.");
            if (!dry) await Saves.BeforeWrite();

            ControlPoint P(JObject p)
            {
                string id = Fmt.S(p, "entity");
                var xz = id != null ? default : Fmt.Pos(p);
                return City.NetPoint(prefab, xz, Fmt.In(p, "elevation", -1000f, 1000f, 0f), snap, id, Fmt.F(p, "t", 0.5f));
            }
            async Task<BuildResult> Segment(int i, bool only)
            {
                JObject from = pts[i - 1], to = pts[i];
                return await Build(new BuildOp
                {
                    kind = OpKind.Net, prefab = prefab, dryRun = only, parallel = parallel?.count ?? default, gap = parallel?.gap ?? 0f,
                    prepare = op =>
                    {
                        arrive[i] = null;
                        ControlPoint s = P(from), e = P(to);
                        if (math.distance(s.m_Position.xz, e.m_Position.xz) < 4f) throw new ToolError("Two consecutive points are closer than 4 m after snapping.");
                        bool smooth = Fmt.B(to, "smooth");
                        if (smooth && to["cx"] != null) throw new ToolError("A point has smooth or cx/cz, not both.");
                        float2 leave = smooth ? (i > 1 ? arrive[i - 1] : GeoBuild.OpenEnd(s))
                                ?? throw new ToolError(i > 1 ? "The segment before failed, so this smooth one has no direction to flow on from."
                                    : "The first segment can be smooth only when it starts at the open end of an existing road (entity: that node). Give cx/cz, or a straight first segment.")
                            : math.normalize((to["cx"] != null ? Fmt.Pos(to, "cx", "cz") : e.m_Position.xz) - s.m_Position.xz);
                        if (parallel != null && i > 1 && arrive[i - 1] != null && GeoBuild.Angle(arrive[i - 1].Value, leave) > GeoBuild.Corner)
                            throw new ToolError($"Parallel roads do not join around a corner of {GeoBuild.Angle(arrive[i - 1].Value, leave):0} degrees. Make this point smooth, or build the two legs in separate calls.");
                        if (smooth)
                        {
                            arrive[i] = GeoBuild.Smooth(op, s, e, leave);
                            return;
                        }
                        arrive[i] = math.normalize(e.m_Position.xz - (to["cx"] != null ? Fmt.Pos(to, "cx", "cz") : s.m_Position.xz));
                        if (to["cx"] != null)
                        {
                            var m = City.NetPoint(prefab, Fmt.Pos(to, "cx", "cz"), 0f, 0f, null, 0f);
                            m.m_Position.y = (s.m_Position.y + e.m_Position.y) * 0.5f;
                            m.m_Elevation = (s.m_Elevation + e.m_Elevation) * 0.5f;
                            op.points = new[] { s, m, e };
                        }
                        else op.points = new[] { s, e };
                    }
                });
            }
            async Task<List<BuildResult>> Pass(bool only)
            {
                var l = new List<BuildResult>();
                for (int i = 1; i < pts.Length; i++)
                {
                    BuildResult r;
                    try { r = await Segment(i, only); }
                    catch (ToolError e) when (!e.halt) { r = new BuildResult { errors = new List<string> { e.Message } }; }
                    catch (ToolError e) when (l.Any(x => x.ok) && !only) { r = new BuildResult { errors = new List<string> { e.Message } }; } // stopped: report what is already built
                    if (!r.ok) r.errors = (r.errors ?? new List<string>()).Select(e => $"segment {i}: {e}").ToList();
                    l.Add(r);
                    if (!r.ok && !only) break;
                }
                return l;
            }
            // A road of several segments is checked in full first, so that a bad point at its end costs nothing.
            var results = dry || pts.Length > 2 ? await Pass(true) : null;
            bool built = !dry && (results == null || results.All(r => r.ok));
            if (built) results = await Pass(false);
            bool ok = results.All(r => r.ok);
            if (Mod.Diagnostics && steepest != null)
                await MainThreadSystem.City(() =>
                {
                    // even_slope: the pieces as the game made them, for the slope faults seen in the game on 2026-12-23
                    foreach (var r in results)
                    {
                        if (!r.ok) { Mod.log.Info($"even_slope refused: {string.Join("; ", r.errors ?? new List<string>())}"); continue; }
                        foreach (var id in r.created ?? new List<string>())
                        {
                            Entity e; try { e = City.Live(id); } catch (ToolError) { continue; }
                            if (!City.EM.HasComponent<Curve>(e)) continue;
                            var b = City.EM.GetComponentData<Curve>(e).m_Bezier;
                            float len = MathUtils.Length(b.xz);
                            var el = City.EM.HasComponent<Game.Net.Elevation>(e) ? City.EM.GetComponentData<Game.Net.Elevation>(e).m_Elevation.ToString() : "none";
                            Mod.log.Info($"even_slope piece {id}: {b.a.x:0.0},{b.a.z:0.0} y {b.a.y:0.00} to {b.d.x:0.0},{b.d.z:0.0} y {b.d.y:0.00}, {len:0.0} m, slope {(len > 0 ? (b.d.y - b.a.y) / len * 100 : 0):0.0}%, elevation {el}");
                        }
                    }
                    return 0;
                });
            int done = results.Count(r => r.ok), cost = results.Where(r => r.ok).Sum(r => r.cost);
            List<string> created = Join(results.Select(r => r.created)), stuck = null;
            bool back = built && !ok && done > 0 && !Work.Token.IsCancellationRequested;
            if (back)
            {
                var r = await Undo.Revert(Undo.Current, mark); // this road only, not what the same call built before it
                cost += r.cost;
                if (r.failed.Count > 0) stuck = r.failed; else { done = 0; created = null; }
            }
            return new
            {
                ok, dry_run = dry ? true : (bool?)null,
                segments_done = dry ? (int?)null : built ? done : 0, segments = pts.Length - 1, slope_percent = steepest, max_slope_percent = steepest != null && limit > 0 ? limit : null,
                removed_again = back && stuck == null ? true : (bool?)null, not_removed = stuck,
                overlap_allowed = results.Any(r => r.overlap_allowed == true) ? true : (bool?)null,
                cost = built || dry ? cost : 0,
                created, errors = Join(results.Select(r => r.errors)), warnings = Join(results.Select(r => r.warnings))
            };
        }

        private static List<string> Join(IEnumerable<List<string>> l) { var r = l.Where(x => x != null).SelectMany(x => x).Distinct().ToList(); return r.Count > 0 ? r : null; }

        private static List<string> Ids(JObject a)
        {
            var l = (a["ids"] as JArray)?.Select(x => (string)x).Distinct().ToList();
            if (l == null || l.Count == 0 || l.Count > 200) throw new ToolError("\"ids\" needs 1 to 200 entity ids.");
            return l;
        }

        /// <summary>The two ends of a segment, in the form the game's Replace mode wants.</summary>
        internal static void ReplacePoints(BuildOp op, string id)
        {
            var e = City.Live(id);
            if (!City.EM.HasComponent<Edge>(e)) throw new ToolError($"{id} is not a road segment.");
            var d = City.EM.GetComponentData<Edge>(e);
            var s = City.NetPoint(op.prefab, default, 0, 0, Fmt.Id(d.m_Start), 0);
            var t = City.NetPoint(op.prefab, default, 0, 0, Fmt.Id(d.m_End), 0);
            var b = City.EM.GetComponentData<Curve>(e).m_Bezier;
            s.m_Position = b.a; t.m_Position = b.d;
            op.points = new[] { s, s, t };
        }

        private static async Task<object> ReplaceRoad(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run");
            var ids = Ids(a);
            var prefab = await MainThreadSystem.City(() => City.Find(Fmt.Req(a, "prefab"), "road", "track", "utility", "path").entity);
            // Roads older than the agent's work: only when the player agreed. Jobs of a plan have their own rule (Plans.Removes).
            if (!dry && !(Work.Here is Plans.Job))
            {
                bool agreed = Fmt.B(a, "player_agreed");
                string older = await MainThreadSystem.City(() => Older.Refuse(City.EM, ids.Select(x => Fmt.Entity(x)), agreed, "changed"));
                if (older != null) throw new ToolError(older);
            }
            if (!dry) await Saves.BeforeWrite();
            var results = new List<(string id, BuildResult r)>();
            foreach (var id in ids)
            {
                if (Work.Token.IsCancellationRequested) break;
                BuildResult r;
                try
                {
                    r = await Build(new BuildOp
                    {
                        kind = OpKind.Replace, prefab = prefab, dryRun = dry,
                        prepare = op => ReplacePoints(op, id)
                    });
                }
                catch (ToolError e)
                {
                    results.Add((id, new BuildResult { errors = new List<string> { e.Message } }));
                    if (e.halt) break; // the other segments are not tried
                    continue;
                }
                results.Add((id, r));
            }
            return new
            {
                ok = results.Count == ids.Count && results.All(x => x.r.ok), dry_run = dry ? true : (bool?)null, done = results.Count(x => x.r.ok), not_tried = ids.Count - results.Count, cost = results.Where(x => x.r.ok).Sum(x => x.r.cost),
                failed = results.Where(x => !x.r.ok).Select(x => new { x.id, x.r.errors }).ToList()
            };
        }

        private static float NetWidth(Entity prefab) => City.EM.HasComponent<NetGeometryData>(prefab) ? City.EM.GetComponentData<NetGeometryData>(prefab).m_DefaultWidth : 4f;

        private static ControlPoint Spot(float2 xz, float yaw)
        {
            var p = new float3(xz.x, City.Ground(xz), xz.y);
            return new ControlPoint { m_Position = p, m_HitPosition = p, m_Rotation = quaternion.RotateY(math.radians(yaw)), m_ElementIndex = new int2(-1, -1) };
        }

        private static async Task<object> PlaceBuilding(JObject a)
        {
            var o = await PlaceOne(a);
            // A ready-made interchange follows the ground, so on a hillside its ramps can come out far too steep.
            if (o is BuildResult r && r.ok && r.dry_run != true && r.created != null)
                await MainThreadSystem.City<object>(() =>
                {
                    if (City.Find(Fmt.Req(a, "prefab"), "building", "prop", "tree", "stop", "stamp").category != "stamp") return null;
                    float most = 0f; float3 at = default;
                    foreach (var id in r.created)
                    {
                        Entity e; try { e = City.Live(id); } catch (ToolError) { continue; }
                        if (!City.EM.HasComponent<Edge>(e) || !City.EM.HasComponent<Curve>(e)) continue;
                        var c = City.EM.GetComponentData<Curve>(e).m_Bezier;
                        float s = math.abs(c.d.y - c.a.y) / math.max(8f, MathUtils.Length(c.xz));
                        if (s > most) { most = s; at = MathUtils.Position(c, 0.5f); }
                    }
                    r.slope_percent = Math.Round(most * 100, 1);
                    if (most > 0.08f) (r.warnings ?? (r.warnings = new List<string>())).Add($"Its steepest road is {most * 100:0}% near {at.x:0},{at.z:0}; ramps should stay under about 6 to 8%. If the ground slopes there, undo it and try a flatter spot or another type.");
                    return null;
                });
            return o;
        }

        private static Task<object> PlaceOne(JObject a) => One(a, () =>
        {
            var em = City.EM;
            var p = City.Find(Fmt.Req(a, "prefab"), "building", "prop", "tree", "stop", "stamp");
            if (p.category == "stamp" && (Fmt.S(a, "road_id") != null || Fmt.S(a, "node_id") != null)) throw new ToolError("A stamp goes at x, z with rotation; its roads join the roads they meet.");
            Office.Mine(em, p.entity);
            ControlPoint c;
            if (p.category == "stop" && Fmt.S(a, "road_id") == null) throw new ToolError("A stop goes beside a road. Give road_id, t and side.");
            string road = Fmt.S(a, "road_id"), junction = Fmt.S(a, "node_id");
            bool onNode = (em.GetComponentData<PlaceableObjectData>(p.entity).m_Flags & Game.Objects.PlacementFlags.RoadNode) != 0;
            if (onNode && junction == null) throw new ToolError($"\"{p.name}\" goes on a junction. Give node_id.");
            if (junction != null)
            {
                if (!onNode) throw new ToolError("node_id works only for objects that go on a junction, such as roundabouts.");
                var n = City.Live(junction);
                if (!em.HasComponent<Node>(n)) throw new ToolError($"{junction} is not a junction.");
                var d = em.GetComponentData<Node>(n);
                c = new ControlPoint { m_Position = d.m_Position, m_HitPosition = d.m_Position, m_Rotation = d.m_Rotation, m_OriginalEntity = n, m_ElementIndex = new int2(-1, -1) };
            }
            else if (road != null)
            {
                if (p.lot.x == 0 && p.category != "stop") throw new ToolError("road_id works only for buildings and stops. Use x and z.");
                var e = City.Live(road);
                if (!em.HasComponent<Edge>(e)) throw new ToolError($"{road} is not a road segment.");
                if (p.category == "stop") return new BuildOp { kind = OpKind.Object, prefab = p.entity, points = new[] { Lines.StopPoint(e, p.entity, math.saturate(Fmt.F(a, "t", 0.5f)), Fmt.S(a, "side", "right") == "left") } };
                var curve = em.GetComponentData<Curve>(e).m_Bezier;
                float t = math.saturate(Fmt.F(a, "t", 0.5f));
                float2 at = MathUtils.Position(curve, t).xz, dir = math.normalizesafe(MathUtils.Tangent(curve, t).xz);
                float2 side = Fmt.S(a, "side", "right") == "left" ? MathUtils.Left(dir) : MathUtils.Right(dir);
                float width = NetWidth(em.GetComponentData<PrefabRef>(e).m_Prefab);
                c = Spot(at + side * (width * 0.5f + p.lot.y * 4f), math.degrees(math.atan2(-side.x, -side.y)));
            }
            else c = Spot(Fmt.Pos(a), Fmt.Deg(a, "rotation", 0f));
            if (a["row_to"] != null)
            {
                if (road != null || junction != null || p.category != "tree" && p.category != "prop") throw new ToolError("row_to makes a row of trees or props from x/z. It does not go with road_id, node_id or buildings.");
                float2 from = Fmt.Pos(a), to = Fmt.Pos(a["row_to"]);
                float spacing = Fmt.In(a, "spacing", 1f, 200f);
                int n = Geo.RowCount(new Geo.V(from.x, from.y), new Geo.V(to.x, to.y), spacing);
                if (n > 100) throw new ToolError($"That row has {n} objects. At most 100 in one call: a shorter row or a larger spacing.");
                return new BuildOp { kind = OpKind.Object, prefab = p.entity, points = new[] { c, Spot(to, Fmt.Deg(a, "rotation", 0f)) }, spacing = spacing, brief = true };
            }
            return new BuildOp { kind = OpKind.Object, prefab = p.entity, points = new[] { c } };
        });

        private static Task<object> AddUpgrade(JObject a) => One(a, () =>
        {
            var em = City.EM;
            var b = City.Live(Fmt.Req(a, "building_id"));
            if (!em.HasBuffer<InstalledUpgrade>(b) || !em.HasComponent<Transform>(b) || !em.HasComponent<PrefabRef>(b)) throw new ToolError("This building takes no upgrades.");
            var p = City.Find(Fmt.Req(a, "prefab"), "upgrade");
            var main = em.GetComponentData<PrefabRef>(b).m_Prefab;
            bool fits = false;
            if (em.HasBuffer<ServiceUpgradeBuilding>(p.entity)) foreach (var s in em.GetBuffer<ServiceUpgradeBuilding>(p.entity, true)) fits |= s.m_Building == main;
            if (!fits) throw new ToolError($"\"{p.name}\" does not fit {City.PrefabName(main)}.");
            if (em.GetComponentData<ServiceUpgradeData>(p.entity).m_ForbidMultiple)
                foreach (var u in em.GetBuffer<InstalledUpgrade>(b, true))
                    if (em.GetComponentData<PrefabRef>(u.m_Upgrade).m_Prefab == p.entity) throw new ToolError("This upgrade is already installed.");
            var t = em.GetComponentData<Transform>(b);
            ControlPoint c;
            if (em.HasComponent<BuildingExtensionData>(p.entity))
            {
                var pos = Game.Objects.ObjectUtils.LocalToWorld(t, em.GetComponentData<BuildingExtensionData>(p.entity).m_Position);
                c = new ControlPoint { m_Position = pos, m_HitPosition = pos, m_Rotation = t.m_Rotation };
            }
            else c = Spot(Fmt.Pos(a), Fmt.Deg(a, "rotation", (float)Yaw(t.m_Rotation)));
            return new BuildOp { kind = OpKind.Upgrade, prefab = p.entity, target = b, points = new[] { c } };
        });

        private static Task<object> MoveBuilding(JObject a) => One(a, () =>
        {
            var em = City.EM;
            var b = City.Live(Fmt.Req(a, "id"));
            if (!em.HasComponent<Building>(b) || !em.HasComponent<Transform>(b) || !em.HasComponent<PrefabRef>(b)) throw new ToolError("This is not a building.");
            Office.Mine(em, b);
            var prefab = em.GetComponentData<PrefabRef>(b).m_Prefab;
            if ( em.HasComponent<SpawnableBuildingData>(prefab)) throw new ToolError("Only service buildings can be moved.");
            if (AnarchySystem.Locked(b)) throw new ToolError("This is locked in its place with the Anarchy mod. Unlock it with protect_object first, if the player wants it moved.");
            var c = Spot(Fmt.Pos(a), Fmt.Deg(a, "rotation", (float)Yaw(em.GetComponentData<Transform>(b).m_Rotation)));
            return new BuildOp { kind = OpKind.Move, prefab = prefab, target = b, points = new[] { c } };
        });

        /// <summary>The same rule as the game's own Move button for things that are not buildings.</summary>
        private static Task<object> MoveObject(JObject a) => One(a, () =>
        {
            var em = City.EM;
            var o = City.Live(Fmt.Req(a, "id"));
            if (em.HasComponent<Building>(o)) throw new ToolError("This is a building: use move_building.");
            if (em.HasComponent<Edge>(o) || em.HasComponent<Node>(o)) throw new ToolError("This is a road or other network piece: use move_node or move_segment.");
            if (em.HasComponent<Game.Areas.Area>(o)) throw new ToolError("This is an area, not a tree or prop.");
            if (em.HasComponent<Game.Vehicles.Vehicle>(o) || em.HasComponent<Game.Creatures.Creature>(o)) throw new ToolError("Vehicles, people and animals cannot be moved.");
            if (!em.HasComponent<Game.Objects.Object>(o) || !em.HasComponent<Game.Objects.Static>(o) || !em.HasComponent<Transform>(o) || !em.HasComponent<PrefabRef>(o)) throw new ToolError("This is not a tree or prop.");
            if (em.HasComponent<Owner>(o)) throw new ToolError("This is part of a building or road and moves with it. Move that instead.");
            if (em.HasComponent<Game.Common.Native>(o) || em.HasComponent<Game.Objects.OutsideConnection>(o)) throw new ToolError("The game does not let this be moved.");
            if (AnarchySystem.Locked(o)) throw new ToolError("This is locked in its place with the Anarchy mod. Unlock it with protect_object first, if the player wants it moved.");
            var c = Spot(Fmt.Pos(a), Fmt.Deg(a, "rotation", (float)Yaw(em.GetComponentData<Transform>(o).m_Rotation)));
            return new BuildOp { kind = OpKind.Move, prefab = em.GetComponentData<PrefabRef>(o).m_Prefab, target = o, points = new[] { c } };
        });

        private static Task<object> SetZoning(JObject a) => One(a, () =>
        {
            string name = Fmt.Req(a, "prefab");
            bool clear = name.Equals("none", StringComparison.OrdinalIgnoreCase);
            Entity zone;
            if (clear) zone = (City.Prefabs().FirstOrDefault(p => p.category == "zone" && !City.Locked(p.entity)) ?? throw new ToolError("No zone type is unlocked.")).entity;
            else zone = City.Find(name, "zone").entity;
            var flags = clear ? ZoningFlags.Dezone | ZoningFlags.Overwrite : ZoningFlags.Zone | (Fmt.B(a, "overwrite") ? ZoningFlags.Overwrite : 0);
            float3 P(JToken t)
            {
                var xz = Fmt.Pos(t);
                return new float3(xz.x, City.Ground(xz), xz.y);
            }
            float3 G(float2 p) => new float3(p.x, City.Ground(p), p.y);
            var quads = new List<Quad3>();
            if (Fmt.B(a, "selection"))
            {
                var tris = Shape.Triangles(Selection.Need().points) ?? throw new ToolError("The selected outline crosses itself. Ask the player to draw it again.");
                foreach (var q in tris.SelectMany(Shape.Quads)) quads.Add(new Quad3(G(q[0]), G(q[1]), G(q[2]), G(q[3])));
                flags |= ZoningFlags.Marquee;
            }
            else if (a["corners"] is JArray c && c.Count == 4) { quads.Add(new Quad3(P(c[0]), P(c[1]), P(c[2]), P(c[3]))); flags |= ZoningFlags.Marquee; }
            else if (a["fill"] != null) { var p = P(a["fill"]); quads.Add(new Quad3(p, p, p, p)); flags |= ZoningFlags.FloodFill; }
            else throw new ToolError("Give \"selection\", \"corners\" with 4 points, or \"fill\".");
            return new BuildOp { kind = OpKind.Zone, prefab = zone, quads = quads, zoning = flags };
        });

        private static async Task<object> Bulldoze(JObject a)
        {
            if (a["trees_on"] is JArray on && on.Count > 0)
            {
                if (a["ids"] is JArray both && both.Count > 0) throw new ToolError("Give ids or trees_on, not both.");
                var named = LaneTools.List(a, "trees_on", 500).Select(i => (string)i).ToList();
                bool dry = Fmt.B(a, "dry_run");
                var job = Work.Here as Plans.Job;
                var limit = job != null ? PlanGame.LimitOf(job) : Selection.Limit;
                return await Write(u =>
                {
                    var l = named.Select(City.Live).ToList();
                    foreach (var e in l) if (!City.EM.HasComponent<Edge>(e)) throw new ToolError(Fmt.Id(e) + " is not a road segment.");
                    if (dry) return (object)new { ok = true, dry_run = true, roads = l.Count };
                    var n = Trees.OnRoads(City.EM, l, limit);
                    Undo.Lost(u, "trees removed", n.removed);
                    return new { ok = true, trees_removed = n.removed, trees_left_protected = n.kept > 0 ? n.kept : (int?)null, undo = n.removed > 0 ? "undo_last cannot plant them again" : null };
                });
            }
            if (!(a["ids"] is JArray given) || given.Count == 0) throw new ToolError("Give ids, or trees_on.");
            var ids = Ids(a);
            int roads = 0;
            bool ask = !Fmt.B(a, "dry_run") && !(Work.Here is Plans.Job), agreed = Fmt.B(a, "player_agreed");
            var r = await One(a, () =>
            {
                var em = City.EM;
                var l = ids.Select(City.Live).ToList();
                foreach (var e in l)
                {
                    if (!em.HasComponent<PrefabRef>(e) || !em.HasComponent<Edge>(e) && !em.HasComponent<Node>(e) && !em.HasComponent<Transform>(e)) throw new ToolError(Fmt.Id(e) + " is not a road, building or object.");
                    Office.Mine(em, e);
                }
                // The road segments that go, as Restore counts them: those named, and those that end at a named node. Undo cannot build them again (the owner's choice, 2026-12-23).
                var gone = new HashSet<Entity>(l.Where(em.HasComponent<Edge>));
                foreach (var n in l.Where(em.HasComponent<Node>))
                    if (em.HasBuffer<ConnectedEdge>(n))
                        foreach (var c in em.GetBuffer<ConnectedEdge>(n, true)) { var d = em.GetComponentData<Edge>(c.m_Edge); if (d.m_Start == n || d.m_End == n) gone.Add(c.m_Edge); }
                roads = gone.Count;
                // Roads and placed buildings older than the agent's work: only when the player agreed. Jobs of a plan have their own rule (Plans.Removes).
                if (ask) { string older = Older.Refuse(em, l, agreed, "demolished"); if (older != null) throw new ToolError(older); }
                return new BuildOp { kind = OpKind.Bulldoze, entities = l };
            });
            if (roads > 0 && r is BuildResult b && (b.ok || b.dry_run == true))
                (b.warnings ?? (b.warnings = new List<string>())).Add($"not undoable: {roads} road segment{(roads == 1 ? "" : "s")}{(b.dry_run == true ? " would be" : "")} demolished, and undo_last cannot build them again");
            return r;
        }

        // ---- city management ----

        private static object SetTax(JObject a, Undo.Entry undo)
        {
            var area = Fmt.Enum<TaxAreaType>(Fmt.Req(a, "area"));
            if (area == TaxAreaType.None) throw new ToolError("Choose an area type.");
            var tax = City.Sys<TaxSystem>();
            var limits = tax.GetTaxParameterData().m_TotalTaxLimits;
            int rate = (int)Fmt.In(a, "rate", -100, 100);
            if (rate < limits.x || rate > limits.y) throw new ToolError($"The rate must be {limits.x} to {limits.y}.");
            tax.Readers.Complete();
            int old = tax.GetTaxRate(area);
            tax.SetTaxRate(area, rate);
            int now = tax.GetTaxRate(area);
            if (old != rate) Undo.Add(undo, $"{area} tax set back to {old} %", () => MainThreadSystem.City(() => { tax.Readers.Complete(); if (tax.GetTaxRate(area) != now) return UndoResult.Theirs; tax.SetTaxRate(area, old); return new UndoResult(); }));
            return new { area = area.ToString(), rate = tax.GetTaxRate(area) };
        }

        private static object SetBudget(JObject a, Undo.Entry undo)
        {
            string name = Fmt.Req(a, "service");
            int percent = (int)Fmt.In(a, "percent", 50, 150);
            var all = Services().Where(s => City.EM.GetComponentData<ServiceData>(s.e).m_BudgetAdjustable).ToList();
            var hit = all.FirstOrDefault(s => s.name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (hit.name == null) throw new ToolError($"No adjustable service \"{name}\". Use one of: {string.Join(", ", all.Select(s => s.name))}");
            var b = City.Sys<CityServiceBudgetSystem>();
            int old = b.GetServiceBudget(hit.e);
            b.SetServiceBudget(hit.e, percent);
            int now = b.GetServiceBudget(hit.e);
            if (old != percent) Undo.Add(undo, $"{hit.name} budget set back to {old} %", () => MainThreadSystem.City(() => { if (b.GetServiceBudget(hit.e) != now) return UndoResult.Theirs; b.SetServiceBudget(hit.e, old); return new UndoResult(); }));
            return new { service = hit.name, percent = b.GetServiceBudget(hit.e) };
        }

        private static object SetPolicy(JObject a, Undo.Entry undo)
        {
            string name = Fmt.Req(a, "policy");
            string id = Fmt.S(a, "district_id");
            var target = id == null ? City.CityEntity : Areas.District(id);
            var all = PolicyPrefabs(id != null);
            var hit = all.FirstOrDefault(p => p.name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (hit.name == null) throw new ToolError($"No {(id == null ? "city" : "district")} policy \"{name}\". Use get_policies.");
            if (City.Locked(hit.e)) throw new ToolError($"\"{hit.name}\" is not unlocked yet.");
            float value = 0f;
            if (City.EM.HasComponent<PolicySliderData>(hit.e))
            {
                var s = City.EM.GetComponentData<PolicySliderData>(hit.e);
                value = Fmt.F(a, "value", s.m_Default);
                if (value < s.m_Range.min || value > s.m_Range.max) throw new ToolError($"The value must be {s.m_Range.min} to {s.m_Range.max}.");
            }
            Labels.Set(target, hit.e, Fmt.B(a, "active"), value, $"policy {hit.name} set back", undo);
            return new { policy = hit.name, requested = true, note = "applied on the next simulation step" };
        }
    }
}
