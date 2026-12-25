using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Collections;
using Colossal.Mathematics;
using Game.Areas;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Notifications;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    public enum OpKind { Net, Replace, Object, Upgrade, Move, Zone, Bulldoze, Service, Area, Line, Reshape, Courses }

    public sealed class BuildOp
    {
        public OpKind kind;
        public Entity prefab;
        /// <summary>Edge to replace, object to move, or building that receives an upgrade.</summary>
        public Entity target;
        public ControlPoint[] points;
        public List<Entity> entities;
        public List<Quad3> quads;
        public ZoningFlags zoning;
        /// <summary>Areas: the new outline. Null when the area is removed.</summary>
        public List<Game.Areas.Node> nodes;
        /// <summary>Areas: the building that the area belongs to.</summary>
        public Entity owner;
        /// <summary>Transit lines: the stops in order.</summary>
        public List<Game.Routes.WaypointDefinition> stops;
        public UnityEngine.Color32 color;
        /// <summary>Reshape: road nodes and their new positions.</summary>
        public Dictionary<Entity, float3> moves;
        /// <summary>Reshape: segments with a given new curve. Other segments at a moved node follow it.</summary>
        public Dictionary<Entity, Bezier4x3> bends;
        /// <summary>Courses: no price, for a road that is only built again.</summary>
        public bool free;
        /// <summary>Courses: roads with exact curves and heights, built in one step. entities are the roads that go away in the same step.</summary>
        public List<Course> courses;
        /// <summary>Reshape: the Elevation that roads had before the mod changed it for this op, to put back when the op is not applied. null: none.</summary>
        public Dictionary<Entity, float2?> elevBefore;
        public bool applied;
        /// <summary>The split build's job that asked for it (Plans.Job), or null: its area is the limit, and its cost counts for the plan.</summary>
        public object job;
        /// <summary>Optional. A last check of the finished preview: an error text, or null.</summary>
        public Func<string> verify;
        public bool dryRun;
        /// <summary>Above 0: when it is not built, the player goes on seeing the game's preview of it with its errors, for at most so many seconds. For what they should look at, not for tries.</summary>
        public float show;
        /// <summary>Road services: take the service away instead of adding it.</summary>
        public bool remove;
        /// <summary>Road services: the flags to change, worked out by the game's own code.</summary>
        public NetToolSystem.UpgradeState upgrade;
        /// <summary>Road services at one end of a segment: the junction that changes. Null when the whole segment does.</summary>
        public float2? spot;
        /// <summary>Set by prepare when there is nothing to change.</summary>
        public bool skip;
        /// <summary>Roads: the mode of the game's road tool. Null for a straight piece (2 points) or a simple curve (3).</summary>
        public NetToolSystem.Mode? mode;
        /// <summary>Roads: how many copies the game lays beside the road, left (x) and right (y), and the gap between them in metres.</summary>
        public int2 parallel;
        public float gap;
        /// <summary>Objects: above 0, a row from the first point to the last with this many metres between them.</summary>
        public float spacing;
        /// <summary>The result counts what was made and does not list it: for grids and rows.</summary>
        public bool brief;
        /// <summary>Where to note how to take this change back, or null.</summary>
        public Undo.Entry undo;
        /// <summary>Cancelled by Stop, Disconnect, or when the caller gave up waiting.</summary>
        public System.Threading.CancellationToken cancel;
        /// <summary>Runs on the main thread just before the op, so it sees results of earlier ops.</summary>
        public Action<BuildOp> prepare;
        /// <summary>Optional. Checked each frame after the preview: false while the game still works on it, such as finding a path.</summary>
        public Func<bool> ready;
        /// <summary>Optional. Called after each applied step. Changes the op for its next step and returns true, or returns false at the end.</summary>
        public Func<BuildOp, bool> next;
        /// <summary>Totals of the steps that are already applied.</summary>
        public BuildResult before;
        public readonly TaskCompletionSource<BuildResult> done = new TaskCompletionSource<BuildResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class BuildResult
    {
        public bool ok;
        public bool? dry_run;
        /// <summary>For a job of several steps that ended early: how many are done and stay.</summary>
        public int? steps_done;
        /// <summary>The player has Anarchy on, so overlaps were not checked.</summary>
        public bool? overlap_allowed;
        /// <summary>The player's Anarchy switch was on for this build.</summary>
        public bool? anarchy;
        public int? trees_removed;
        public int? trees_left_protected;
        public int cost;
        public List<string> created;
        /// <summary>Zoned buildings that the game takes away for it, also those that only a pillar of a bridge hits.</summary>
        [Newtonsoft.Json.JsonIgnore] public int zoned;
        /// <summary>In place of created, for a grid or a row.</summary>
        public int? created_count;
        /// <summary>The open ends of new roads: where the agent connects the next piece, without looking again.</summary>
        public List<object> ends;
        /// <summary>Areas of a new building that set_work_area can draw.</summary>
        public List<string> work_areas;
        public List<string> errors;
        public List<string> warnings;
        /// <summary>The same one by one with what they stand on, for roads with exact curves while diagnostics is on. Never in an answer.</summary>
        [Newtonsoft.Json.JsonIgnore] public List<Fault> faults;
        /// <summary>The planned roads where three or more meet, with their shapes, for a preview of the scripted test that the game accepted. Never in an answer.</summary>
        [Newtonsoft.Json.JsonIgnore] public List<(Unity.Mathematics.float3 node, bool start, Fault.Thing road)> joints;
        /// <summary>even_slope and ready-made interchanges: the steepest piece after the change, from the heights the nodes really have.</summary>
        public double? slope_percent;
    }

    /// <summary>
    /// Drives the game's own tool pipeline: definitions, temporary preview, validation, apply.
    /// Collision checks, snapping, costs and refunds are therefore the same as for a player.
    /// The game has one tool slot. This tool borrows it for a few frames per operation, also from a tool that the player has open,
    /// but only while that tool is at rest (see Turns). Otherwise the work waits. Panels and the toolbar keep seeing the player's tool.
    /// </summary>
    public partial class AgentToolSystem : ObjectToolBaseSystem
    {
        /// <summary>Shown: an answered preview that stays up to be looked at. Nothing leads from there to Apply.</summary>
        private enum Phase { Idle, Settle, Check, Applied, Shown }

        private const double kReadySeconds = 20;
        private readonly System.Diagnostics.Stopwatch m_Wait = new System.Diagnostics.Stopwatch();
        private static readonly System.Reflection.FieldInfo s_ActiveTool = typeof(ToolSystem).GetField("m_ActiveTool", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private readonly LinkedList<BuildOp> m_Queue = new LinkedList<BuildOp>();
        private BuildOp m_Op;
        private BuildResult m_Result;
        private Restore m_Restore;
        /// <summary>Zoned buildings that the change being applied removes, for the plan's count.</summary>
        private int m_Zoned;
        /// <summary>Buildings that the game marked with a warning for this preview: when it is applied, the game deletes them (ToolApplySystem).</summary>
        private EntityQuery m_WarnedQuery;
        private Phase m_Phase;
        private float m_ShowFor;
        private bool m_ShowBench;
        private int m_ShowStops;
        private readonly Turns m_Turns = new Turns();
        private ToolBaseSystem m_Player;
        private bool m_Held;
        /// <summary>True while the previews in the game are the agent's, not the player's.</summary>
        public bool Holding => m_Held;
        private Exception m_Failed;
        private readonly List<Entity> m_Created = new List<Entity>();
        /// <summary>Of m_Created, what counts as the agent's own (Older): a new road only where it lies on a course of this change.</summary>
        private readonly HashSet<Entity> m_Own = new HashSet<Entity>();
        private NativeList<ControlPoint> m_Points;
        private NativeList<NetToolSystem.UpgradeState> m_Upgrades;
        private EntityQuery m_DefinitionQuery, m_TempQuery, m_IconQuery;
        private CityConfigurationSystem m_CityConfig;
        private uint m_Seed = 1;
        private NodeReductionSystem m_Joiner;

        public static AgentToolSystem Instance { get; private set; }
        public override string toolID => "CityMcp Tool";
        public override PrefabBase GetPrefab() => null;
        public override bool TrySetPrefab(PrefabBase prefab) => false;

        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
            m_Points = new NativeList<ControlPoint>(4, Allocator.Persistent);
            m_Upgrades = new NativeList<NetToolSystem.UpgradeState>(1, Allocator.Persistent);
            m_DefinitionQuery = GetDefinitionQuery();
            m_TempQuery = GetEntityQuery(ComponentType.ReadOnly<Temp>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Icon>());
            m_WarnedQuery = GetEntityQuery(ComponentType.ReadOnly<Warning>(), ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            m_IconQuery = GetEntityQuery(ComponentType.ReadOnly<Icon>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.Exclude<Deleted>());
            m_CityConfig = World.GetOrCreateSystemManaged<CityConfigurationSystem>();
            m_Joiner = World.GetOrCreateSystemManaged<NodeReductionSystem>();
        }

        protected override void OnDestroy()
        {
            Instance = null;
            m_Joiner.Enabled = true;
            m_Points.Dispose();
            m_Upgrades.Dispose();
            base.OnDestroy();
        }

        /// <summary>Main thread only.</summary>
        public void Submit(BuildOp op)
        {
            if (m_Queue.Count == 0) m_Turns.Begin();
            m_Queue.AddLast(op);
        }

        /// <summary>Called every frame from the main thread system. Costs one check when there is no work.</summary>
        public void Pump()
        {
            if (s_ActiveTool != null && m_ToolSystem.activeTool == this) s_ActiveTool.SetValue(m_ToolSystem, m_Player ?? m_DefaultToolSystem); // the tool step broke off
            if (m_Queue.Count == 0) { if (m_Op == null) Say(null); return; }
            for (var n = m_Queue.First; n != null;)
            {
                var next = n.Next;
                if (n.Value.cancel.IsCancellationRequested) { Fail(n.Value, Work.Stopped); m_Queue.Remove(n); }
                n = next;
            }
            if (!MainThreadSystem.InCity) FailAll("The city was unloaded.");
            else if (s_ActiveTool == null) FailAll("This game version changed its tools, so Subcontractor cannot build until it is updated.");
        }

        private static void Say(string why)
        {
            if (Work.Waiting == why) return;
            Work.Waiting = why;
            Chat.Touch();
        }

        /// <summary>Just before the game updates its tools: takes the slot, keeps it or leaves it to the player.</summary>
        internal void BeforeTools()
        {
            if (!m_Held && m_Queue.Count == 0 || s_ActiveTool == null) return;
            m_Player = m_ToolSystem.activeTool == this ? m_Player ?? m_DefaultToolSystem : m_ToolSystem.activeTool ?? m_DefaultToolSystem;
            bool isDefault = m_Player == m_DefaultToolSystem, held = m_Held;
            if (!MainThreadSystem.InCity) m_Held = false;
            else if (!held)
            {
                string why = m_Turns.Wait(m_Player, isDefault);
                m_Held = why == null;
                if (why != "") Say(why == null ? null : why);
            }
            // A preview is finished first, or cleaned up when the player presses a button. After that the slot goes back, unless no tool is open and there is more to do.
            else if (m_Phase == Phase.Idle || m_Phase == Phase.Applied) m_Held = isDefault && m_Queue.Count > 0 && !Turns.MouseDown;
            if (held && !m_Held) m_Turns.Returned();
            if (!m_Held) return;
            if (!held) m_ToolSystem.RequireFullUpdate();
            // The player's information view stays on screen.
            var prefab = m_Player.infoview != null ? m_Player.GetPrefab() : null;
            if (prefab != null) UpdateInfoview(m_PrefabSystem.GetEntity(prefab));
            s_ActiveTool.SetValue(m_ToolSystem, this);
        }

        /// <summary>Just after it: everything else in the game sees the player's own tool.</summary>
        internal void AfterTools()
        {
            if (m_Held && m_ToolSystem.activeTool == this) s_ActiveTool.SetValue(m_ToolSystem, m_Player);
            // This system joins a new road with the straight one it continues, or moves the node between them. Then nobody can say which part
            // is the agent's, and undo would take the player's part too. It only works on previews, and these frames have only the agent's.
            // Also off for removing roads: it would join what is left at the junction, and earlier undo steps would not find their road any more.
            bool join = !m_Held || m_Op == null && m_Phase != Phase.Shown;
            if (m_Joiner.Enabled != join) m_Joiner.Enabled = join;
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            Bench.Preload();
            Undo.Clear();
            Highway.Forget();
            Network.Forget();
            Older.Forget();
            Plans.CityChanged();
            PlanGame.Loaded();
            Reborn.Clear();
            Heirs.Clear();
            Saves.Forget();
            Crowd.Forget();
            m_Joiner.Enabled = true;
            Chat.SetBackup(""); // offered again after the next change, which makes a new one
            FailAll("The city was unloaded.");
            if (m_Op != null) Fail(m_Op, new ToolError("The city was unloaded.", true));
            m_Op = null;
            m_Failed = null;
            m_Phase = Phase.Idle;
            m_Held = false;
            Say(null);
        }

        /// <summary>Ends an op with an error. When earlier steps are already applied, they are reported too.</summary>
        private static void Fail(BuildOp op, Exception e)
        {
            if (op.before == null) { op.done.TrySetException(e); return; }
            op.before.ok = false;
            op.before.errors = new List<string> { e.Message };
            op.done.TrySetResult(op.before);
        }

        private void FailAll(string why)
        {
            while (m_Queue.Count > 0) { Fail(m_Queue.First.Value, new ToolError(why, true)); m_Queue.RemoveFirst(); }
        }

        protected override void OnStopRunning()
        {
            base.OnStopRunning();
            m_Points.Clear();
            if (m_Op != null)
            {
                if (!MainThreadSystem.InCity) { Fail(m_Op, new ToolError("The city was unloaded.", true)); m_Op = null; }
                else if (m_Phase == Phase.Applied) // already built; only the report or the next step was open
                {
                    Collect();
                    if (NextStep()) { m_Queue.AddFirst(m_Op); m_Op = null; } else Finish();
                }
                else { m_Queue.AddFirst(m_Op); m_Op = null; }               // only a preview so far; do it again later
            }
            m_Phase = Phase.Idle; // a preview that was up is taken away by the next tool; no command buffer may be made here
        }

        protected override JobHandle OnUpdate(JobHandle deps)
        {
            // The player's click comes first: throw the preview away and do it again later.
            if ((m_Phase == Phase.Settle || m_Phase == Phase.Check) && Turns.MouseDown) return StepAside(deps);
            switch (m_Phase)
            {
                case Phase.Settle: // the preview was generated last frame; let error icons appear
                    applyMode = ApplyMode.None;
                    m_Phase = Phase.Check;
                    m_Wait.Restart();
                    return deps;
                case Phase.Check:
                    if (StillWorking())
                    {
                        applyMode = ApplyMode.None;
                        return deps;
                    }
                    deps.Complete();
                    // Last moment before the change becomes real: a stopped or broken request is thrown away here.
                    if (m_Failed == null && m_Op.cancel.IsCancellationRequested) m_Failed = Work.Stopped;
                    if (m_Failed == null) try { Inspect(); } catch (Exception e) { m_Failed = e; m_Restore = null; Mod.log.Error(e, "preview check"); }
                    if (m_Failed == null && m_Op.show > 0f && !(m_Result.ok && !m_Op.dryRun) && m_Player == m_DefaultToolSystem && !Turns.LeftDown)
                    {
                        // Answered now, and only looked at from here on.
                        m_ShowFor = m_Op.show; m_ShowBench = Bench.Running; m_ShowStops = Pairing.Stops; m_Restore = null;
                        applyMode = ApplyMode.None;
                        Finish();
                        m_Phase = Phase.Shown;
                        m_Wait.Restart();
                        return deps;
                    }
                    deps = DestroyDefinitions(m_DefinitionQuery, m_ToolOutputBarrier, default);
                    if (m_Failed == null && m_Result.ok && !m_Op.dryRun)
                    {
                        applyMode = ApplyMode.Apply;
                        m_Op.applied = true;
                        m_Phase = Phase.Applied;
                    }
                    else
                    {
                        applyMode = ApplyMode.Clear;
                        Finish();
                    }
                    return deps;
                case Phase.Shown:
                    applyMode = ApplyMode.None;
                    if (!ShownLongEnough()) return deps;
                    // Taken away in a frame of its own, so that the next work never meets it.
                    deps = DestroyDefinitions(m_DefinitionQuery, m_ToolOutputBarrier, deps);
                    applyMode = ApplyMode.Clear;
                    m_Phase = Phase.Idle;
                    return deps;
                case Phase.Applied:
                    Collect();
                    if (NextStep()) { applyMode = ApplyMode.Clear; return Preview(deps); }
                    Finish();
                    break;
            }
            return StartNext(deps);
        }

        /// <summary>Other work, a click, a tool that the player opens, Stop, the end of a test, or its time: whatever comes first.</summary>
        private bool ShownLongEnough() => m_Queue.Count > 0 || m_Player != m_DefaultToolSystem || m_ShowStops != Pairing.Stops || m_ShowBench && !Bench.Running || !m_ShowBench && Turns.LeftDown || m_Wait.Elapsed.TotalSeconds >= m_ShowFor && !(m_ShowBench && Bench.Hold);

        private JobHandle StepAside(JobHandle deps)
        {
            deps = DestroyDefinitions(m_DefinitionQuery, m_ToolOutputBarrier, deps);
            applyMode = ApplyMode.Clear;
            m_Queue.AddFirst(m_Op);
            m_Op = null;
            m_Failed = null;
            m_Phase = Phase.Idle;
            return deps;
        }

        private JobHandle StartNext(JobHandle deps)
        {
            applyMode = ApplyMode.Clear;
            while (m_Queue.Count > 0 && !Turns.MouseDown)
            {
                m_Op = m_Queue.First.Value;
                m_Queue.RemoveFirst();
                m_Failed = null;
                deps.Complete();
                deps = default;
                try
                {
                    if (m_Op.cancel.IsCancellationRequested) throw Work.Stopped;
                    if (m_Op.before == null) m_Op.prepare?.Invoke(m_Op); // later steps were prepared by next()
                    if (m_Op.skip) throw new ToolError("Nothing to change.");
                }
                catch (Exception e)
                {
                    Fail(m_Op, e);
                    m_Op = null;
                    continue;
                }
                return Preview(deps);
            }
            return deps; // BeforeTools gives the slot back
        }

        private JobHandle Preview(JobHandle deps)
        {
            deps.Complete();
            // The player's tool leaves its own definitions behind. They must not be taken for the agent's.
            var old = DestroyDefinitions(m_DefinitionQuery, m_ToolOutputBarrier, default);
            deps = default;
            // When this fails half way, some definitions may already be queued. The check phase removes them, so they cannot join the next request.
            try { deps = Emit(m_Op); }
            catch (Exception e) { m_Failed = e; }
            m_Phase = Phase.Settle;
            return JobHandle.CombineDependencies(old, deps);
        }

        /// <summary>True while the preview of this op is not finished. Gives up after a time limit, and at once when the player stops the agent.</summary>
        private bool StillWorking()
        {
            if (m_Failed != null || m_Op.ready == null || m_Op.cancel.IsCancellationRequested) return false;
            try { if (m_Op.ready()) return false; }
            catch (Exception e) { m_Failed = e; return false; }
            if (m_Wait.Elapsed.TotalSeconds < kReadySeconds) return true;
            m_Failed = new ToolError($"Not built: the game did not finish checking it in {kReadySeconds:0} s.", true);
            return false;
        }

        /// <summary>Prepares the next step of a job that has several. Earlier steps are applied and stay.</summary>
        private bool NextStep()
        {
            var op = m_Op;
            if (op.next == null) return false;
            if (op.before != null)
            {
                m_Result.cost += op.before.cost;
                if (op.before.created != null) m_Result.created = op.before.created.Concat(m_Result.created ?? new List<string>()).Take(100).ToList();
                if (op.before.warnings != null) m_Result.warnings = op.before.warnings.Union(m_Result.warnings ?? new List<string>()).Take(50).ToList();
            }
            m_Result.steps_done = (op.before?.steps_done ?? 0) + 1;
            op.before = m_Result;
            try { if (op.cancel.IsCancellationRequested) throw Work.Stopped; return op.next(op); }
            catch (Exception e) { m_Failed = e; return false; }
        }

        private void Finish()
        {
            if (m_Op.elevBefore != null && !m_Op.applied) Reshape.PutBack(m_Op);
            var b = m_Op.before;
            if (m_Failed != null) Fail(m_Op, m_Failed);
            else if (b != null && m_Result != b) // a later step was refused: report what is already built
            {
                b.ok = false;
                b.errors = m_Result.errors;
                m_Op.done.TrySetResult(b);
            }
            else m_Op.done.TrySetResult(m_Result);
            m_Failed = null;
            m_Op = null;
            m_Result = null;
            m_Phase = Phase.Idle;
        }

        /// <summary>
        /// Fills m_Own. A new road counts as the agent's only where it lies along a course of this change: one that is new, or that changes a road the
        /// agent made before. The pieces of an older road that a new road crosses and splits are made new by the game too, but they stay older.
        /// </summary>
        private void Own()
        {
            var own = new List<Bezier4x2>();
            using (var defs = m_DefinitionQuery.ToEntityArray(Allocator.Temp))
                foreach (var d in defs)
                {
                    if (!EntityManager.HasComponent<NetCourse>(d) || !EntityManager.HasComponent<CreationDefinition>(d)) continue;
                    var c = EntityManager.GetComponentData<CreationDefinition>(d);
                    if ((c.m_Flags & CreationFlags.Delete) != 0) continue;
                    if (c.m_Original == Entity.Null || Older.IsMade(c.m_Original)) own.Add(EntityManager.GetComponentData<NetCourse>(d).m_Curve.xz);
                }
            foreach (var e in m_Created)
            {
                if (!EntityManager.HasComponent<Edge>(e) || !EntityManager.HasComponent<Curve>(e)) { m_Own.Add(e); continue; }
                var mid = MathUtils.Position(EntityManager.GetComponentData<Curve>(e).m_Bezier.xz, 0.5f);
                foreach (var b in own) if (MathUtils.Distance(b, mid, out float _) < 2f) { m_Own.Add(e); break; }
            }
        }

        private void Inspect()
        {
            var r = m_Result = new BuildResult { dry_run = m_Op.dryRun ? true : (bool?)null, overlap_allowed = AnarchySystem.Overlap ? true : (bool?)null, anarchy = AnarchySystem.On == true ? true : (bool?)null };
            if (r.anarchy == true && !m_Op.dryRun && Mod.Diagnostics) Mod.log.Info($"Build {m_Op.kind} with Anarchy on");
            m_Created.Clear(); m_Own.Clear();
            int made = 0;
            using (var entities = m_TempQuery.ToEntityArray(Allocator.Temp))
            using (var temps = m_TempQuery.ToComponentDataArray<Temp>(Allocator.Temp))
            {
                for (int i = 0; i < temps.Length; i++)
                {
                    var t = temps[i];
                    if ((t.m_Flags & TempFlags.Cancel) != 0) continue;
                    r.cost += t.m_Cost;
                    if ((t.m_Flags & TempFlags.Create) != 0 && !EntityManager.HasComponent<Owner>(entities[i])
                        && (EntityManager.HasComponent<Edge>(entities[i]) || EntityManager.HasComponent<Building>(entities[i]) || EntityManager.HasComponent<Transform>(entities[i])
                            || m_Op.kind == OpKind.Area && EntityManager.HasComponent<Game.Areas.Area>(entities[i]) || EntityManager.HasComponent<Game.Routes.Route>(entities[i])))
                    {
                        made++;
                        if (m_Created.Count < 5000) m_Created.Add(entities[i]); // all of them: the plan and the trees on new roads go by this list, and the answer has its own limit
                    }
                }
            }
            if (m_Op.brief) r.created_count = made;
            Own();
            var errors = new SortedSet<string>();
            var warnings = new SortedSet<string>();
            using (var prefabs = m_IconQuery.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            using (var icons = m_IconQuery.ToComponentDataArray<Icon>(Allocator.Temp))
            using (var iconEntities = m_IconQuery.ToEntityArray(Allocator.Temp))
                for (int i = 0; i < icons.Length; i++)
                    if (EntityManager.HasComponent<ToolErrorData>(prefabs[i].m_Prefab))
                    {
                        var l = icons[i].m_Location;
                        var kind = EntityManager.GetComponentData<ToolErrorData>(prefabs[i].m_Prefab).m_Error;
                        string s = $"{kind} at {l.x:0},{l.z:0}";
                        // The game names what is in the way (its ValidationSystem sets the icon's Target): say it, so the agent need not look.
                        if (EntityManager.HasComponent<Target>(iconEntities[i]))
                        {
                            var hit = EntityManager.GetComponentData<Target>(iconEntities[i]).m_Target;
                            if (hit != Entity.Null && EntityManager.Exists(hit) && !EntityManager.HasComponent<Temp>(hit)) s += $" (in the way: {City.PrefabOf(hit)} {Fmt.Id(hit)})";
                            if (kind == ErrorType.NotEnoughClearance && hit != Entity.Null && EntityManager.Exists(hit)) { string lift = Clear.Missing(m_TempQuery, l, hit); if (lift != null) s += ": " + lift; }
                        }
                        (icons[i].m_Priority >= IconPriority.Error ? errors : warnings).Add(s);
                        if (Mod.Diagnostics && m_Op.kind == OpKind.Courses && !m_Op.brief) (r.faults = r.faults ?? new List<Fault>()).Add(Fault.Of(EntityManager, iconEntities[i], kind.ToString(), l, icons[i].m_Priority < IconPriority.Error));
                    }
            r.ok = GetAllowApply();
            if (r.ok && Mod.Diagnostics && Bench.TestCity && m_Op.kind == OpKind.Courses && !m_Op.brief && m_Op.dryRun) r.joints = Fault.Joints(EntityManager, m_TempQuery);
            string wrong = m_Op.verify?.Invoke();
            if (wrong != null) { r.ok = false; errors.Add(wrong); }
            // The limit of the call that asked for this change: a split build's job brings its own area, also when changes of several helpers alternate here.
            var job = m_Op.job as Plans.Job;
            var limit = job != null ? PlanGame.LimitOf(job) : Selection.Limit;
            if (limit != null && !m_TempQuery.IsEmptyIgnoreFilter)
            {
                var outside = new AreaCheck(EntityManager, limit, m_Op, job?.area != null ? PlanGame.Join : 0f).Run(m_DefinitionQuery, m_TempQuery, m_WarnedQuery);
                if (outside != null) { r.ok = false; errors.Add(outside); }
                // A helper's road may run past its area to join a road, but never out of the player's own selection while Stay inside is on.
                var player = Plans.KeptInSelection(job, Selection.Stay, Selection.Current?.points != null) ? Selection.Current.points : null;
                if (outside == null && player != null)
                {
                    var past = new AreaCheck(EntityManager, player, m_Op).Run(m_DefinitionQuery, m_TempQuery, m_WarnedQuery);
                    if (past != null) { r.ok = false; errors.Add(past); }
                }
            }
            if (job != null && r.ok && !m_Op.dryRun)
            {
                string over = Plans.Reserve(job, r.cost); // one change at a time here, so helpers cannot spend past the approved cost together
                if (over != null) { r.ok = false; errors.Add(over); }
            }
            string office = Office.Touched(EntityManager, m_TempQuery, m_Op.kind == OpKind.Move); // also when a road would go through it
            if (office != null) { r.ok = false; errors.Add(office); }
            if (r.ok && m_TempQuery.IsEmptyIgnoreFilter) { r.ok = false; errors.Add("NothingToDo: the request matched nothing at this location"); }
            if (!r.ok && errors.Count == 0) errors.Add("Rejected by the game's validation");
            if (errors.Count > 0) r.errors = new List<string>(errors);
            if (warnings.Count > 0) r.warnings = new List<string>(warnings);
            m_Restore = r.ok && !m_Op.dryRun && m_Op.undo != null ? new Restore(m_Op, m_TempQuery) : null;
            r.zoned = m_Zoned = m_Op.kind == OpKind.Bulldoze ? 0 : ZonedGone();
        }

        /// <summary>
        /// Zoned buildings in the preview that go away: a road over them replaces them (allowed, but the plan tells the player how many).
        /// The game removes them in two ways: as part of the preview (Temp with Delete), and, for a zoned building that the new road
        /// touches (OverlapExisting of severity Warning, ValidationHelpers), by marking the building itself with Warning, which
        /// ToolApplySystem deletes when the change is applied. A building under a raised road that the road does not touch gets neither.
        /// </summary>
        private int ZonedGone()
        {
            int n = 0;
            using (var warned = m_WarnedQuery.ToEntityArray(Allocator.Temp))
                foreach (var e in warned)
                    if (EntityManager.HasComponent<SpawnableBuildingData>(EntityManager.GetComponentData<PrefabRef>(e).m_Prefab)) n++;
            using (var all = m_TempQuery.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    if (!EntityManager.HasComponent<Building>(e) || !EntityManager.HasComponent<Temp>(e) || !EntityManager.HasComponent<PrefabRef>(e)) continue;
                    if ((EntityManager.GetComponentData<Temp>(e).m_Flags & TempFlags.Delete) == 0) continue;
                    if (EntityManager.HasComponent<SpawnableBuildingData>(EntityManager.GetComponentData<PrefabRef>(e).m_Prefab)) n++;
                }
            return n;
        }

        private void Collect()
        {
            try { m_Restore?.Commit(); }
            catch (Exception e) { Mod.log.Error(e, "undo notes"); Undo.Lost(m_Op.undo, "changes that could not be noted", 1); }
            m_Restore = null;
            if (m_Op.kind == OpKind.Object || m_Op.kind == OpKind.Move)
                AnarchySystem.Keep(m_Created.Where(e => EntityManager.Exists(e) && !EntityManager.HasComponent<Temp>(e) && !EntityManager.HasComponent<Deleted>(e)).ToList());
            var ends = new Dictionary<Entity, int>();
            foreach (var e in m_Created)
                if (EntityManager.Exists(e) && !EntityManager.HasComponent<Temp>(e) && !EntityManager.HasComponent<Deleted>(e))
                {
                    if (!m_Op.brief && (m_Result.created?.Count ?? 0) < 100) (m_Result.created ??= new List<string>()).Add(Fmt.Id(e));
                    if (!m_Op.brief && EntityManager.HasComponent<Edge>(e))
                    {
                        var ed = EntityManager.GetComponentData<Edge>(e);
                        foreach (var n in new[] { ed.m_Start, ed.m_End }) ends[n] = ends.TryGetValue(n, out int k) ? k + 1 : 1;
                    }
                    if (m_Op.kind != OpKind.Object || !EntityManager.HasComponent<Building>(e)) continue;
                    foreach (var w in Areas.WorkAreas(e)) if (m_Result.work_areas?.Contains(Fmt.Id(w)) != true) (m_Result.work_areas ??= new List<string>()).Add(Fmt.Id(w));
                }
            // A node at one new road only is an end of the new piece; roads counts all roads there, so 1 is open and more is joined to the network.
            var loose = ends.Where(kv => kv.Value == 1 && EntityManager.Exists(kv.Key) && EntityManager.HasComponent<Node>(kv.Key)).Select(kv => kv.Key).Take(20).ToList();
            if (loose.Count > 0) m_Result.ends = OpenEnds.Tell(loose);
            if (!m_Op.dryRun && m_Op.kind != OpKind.Bulldoze)
                try
                {
                    var trees = Trees.OnRoads(EntityManager, m_Created);
                    if (trees.removed > 0) { m_Result.trees_removed = trees.removed; Undo.Lost(m_Op.undo, "trees removed from the new roads", trees.removed); }
                    if (trees.kept > 0) m_Result.trees_left_protected = trees.kept;
                }
                catch (Exception e) { Mod.log.Error(e, "trees on new roads"); }
            // The agent's own work only: not what undo builds again (no undo entry), and not the pieces of an older road that a new one split.
            if (!m_Op.dryRun && m_Op.undo != null) Older.Made(m_Created.Where(e => m_Own.Contains(e) && EntityManager.Exists(e) && !EntityManager.HasComponent<Temp>(e) && !EntityManager.HasComponent<Deleted>(e)));
            if (!m_Op.dryRun && m_Op.undo == null && m_Op.kind == OpKind.Courses) Restore.Rebuilt(m_Op.courses, m_Created);
            if (!m_Op.dryRun) Plans.Applied(m_Op.job, m_Result.cost, m_Created.Where(e => EntityManager.Exists(e) && !EntityManager.HasComponent<Temp>(e) && !EntityManager.HasComponent<Deleted>(e)).Select(e => Fmt.Id(e)).ToList(), m_Zoned);
            m_Zoned = 0;
        }

        private JobHandle Emit(BuildOp op)
        {
            m_Seed++;
            switch (op.kind)
            {
                case OpKind.Net:
                case OpKind.Service:
                case OpKind.Replace: return EmitNet(op);
                case OpKind.Object:
                case OpKind.Upgrade:
                case OpKind.Move: return EmitObject(op);
                case OpKind.Zone:
                {
                    var cb = m_ToolOutputBarrier.CreateCommandBuffer();
                    foreach (var q in op.quads)
                    {
                        var e = cb.CreateEntity();
                        cb.AddComponent(e, new CreationDefinition { m_Prefab = op.prefab });
                        cb.AddComponent(e, default(Updated));
                        cb.AddComponent(e, new Zoning { m_Position = q, m_Flags = op.zoning });
                    }
                    return default;
                }
                case OpKind.Area: EmitArea(op); return default;
                case OpKind.Line: EmitLine(op); return default;
                case OpKind.Reshape: Reshape.Emit(EntityManager, m_ToolOutputBarrier.CreateCommandBuffer(), op); return default;
                case OpKind.Courses: Courses.Emit(EntityManager, m_ToolOutputBarrier.CreateCommandBuffer(), op); return default;
                default:
                    new Bulldozer(EntityManager, m_ToolOutputBarrier.CreateCommandBuffer()).Run(op.entities);
                    return default;
            }
        }

        private void SetPoints(ControlPoint[] pts) { m_Points.Clear(); foreach (var p in pts) m_Points.Add(p); }

        private JobHandle EmitObject(BuildOp op)
        {
            SetPoints(op.points);
            // Farms, mines and similar come with a main building that the game chooses.
            NativeReference<AttachmentData> attach = default;
            if (op.kind == OpKind.Object && EntityManager.HasComponent<PlaceholderBuildingData>(op.prefab))
                attach = new NativeReference<AttachmentData>(MainBuilding(op.prefab), Allocator.TempJob);
            var handle = CreateDefinitions(op.prefab, Entity.Null, Entity.Null,
                op.kind == OpKind.Upgrade ? op.target : Entity.Null, op.kind == OpKind.Move ? op.target : Entity.Null,
                Entity.Null, m_CityConfig.defaultTheme, m_Points, attach, false, m_CityConfig.leftHandTraffic,
                false, op.kind == OpKind.Object && EntityManager.HasComponent<AssetStampData>(op.prefab), // a stamp as the game's Stamp mode places it: its roads are the city's own, not parts of an object
                0f, 0f, 0f, op.spacing, 0f, RandomSeed.Next(), Snap.None, default(Game.Tools.AgeMask), true, 0f, false, default(PlacementOverrides), default);
            if (attach.IsCreated) attach.Dispose(handle);
            return handle;
        }

        /// <summary>The largest fitting main building of the placeholder's zone, as the game's own tool chooses it.</summary>
        private AttachmentData MainBuilding(Entity placeholder)
        {
            var zone = EntityManager.GetComponentData<PlaceholderBuildingData>(placeholder).m_ZonePrefab;
            if (!EntityManager.HasComponent<ZoneData>(zone)) return default;
            var place = EntityManager.GetComponentData<BuildingData>(placeholder);
            bool2 Sides(BuildingData d) => new bool2((d.m_Flags & Game.Prefabs.BuildingFlags.LeftAccess) != 0, (d.m_Flags & Game.Prefabs.BuildingFlags.RightAccess) != 0);
            var random = new Unity.Mathematics.Random(m_Seed * 7919 + 1);
            var best = default(AttachmentData);
            float top = 0f;
            using (var q = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<BuildingData>(), ComponentType.ReadOnly<SpawnableBuildingData>(), ComponentType.ReadOnly<BuildingSpawnGroupData>(), ComponentType.ReadOnly<PrefabData>()))
            {
                q.SetSharedComponentFilter(new BuildingSpawnGroupData(EntityManager.GetComponentData<ZoneData>(zone).m_ZoneType));
                using (var all = q.ToEntityArray(Allocator.Temp))
                    foreach (var e in all)
                    {
                        if (EntityManager.GetComponentData<SpawnableBuildingData>(e).m_Level != 1) continue;
                        var b = EntityManager.GetComponentData<BuildingData>(e);
                        if (math.any(b.m_LotSize > place.m_LotSize)) continue;
                        // The same score as in the game.
                        int2 lot = place.m_LotSize, spare = math.select(lot - b.m_LotSize, 0, b.m_LotSize == lot - 1);
                        float score = b.m_LotSize.x * b.m_LotSize.y * random.NextFloat(1f, 1.05f) + spare.x * b.m_LotSize.y * random.NextFloat(0.95f, 1f) + lot.x * spare.y * random.NextFloat(0.55f, 0.6f);
                        score *= math.csum(math.select(0.01f, 0.5f, Sides(b) == Sides(place)));
                        if (score <= top) continue;
                        top = score;
                        best = new AttachmentData { m_Entity = e, m_Offset = new float3(0f, 0f, (place.m_LotSize.y - b.m_LotSize.y) * 4f) };
                    }
            }
            return best;
        }

        private void EmitArea(BuildOp op)
        {
            var cb = m_ToolOutputBarrier.CreateCommandBuffer();
            var c = new CreationDefinition { m_Prefab = op.prefab, m_Original = op.target, m_Owner = op.owner };
            if (op.remove) c.m_Flags = CreationFlags.Delete; else if (op.target != Entity.Null) c.m_Flags = CreationFlags.Relocate;
            List<Game.Areas.Node> nodes;
            if (op.remove) using (var old = EntityManager.GetBuffer<Game.Areas.Node>(op.target, true).ToNativeArray(Allocator.Temp)) nodes = old.ToList();
            else nodes = new List<Game.Areas.Node>(op.nodes);
            if (op.target == Entity.Null) nodes.Add(nodes[0]); // this is how the game sees that a new outline is closed
            var e = cb.CreateEntity();
            cb.AddComponent(e, c);
            cb.AddComponent(e, default(Updated));
            var buffer = cb.AddBuffer<Game.Areas.Node>(e);
            foreach (var n in nodes) buffer.Add(n);
            // Sheds and pumps that stood in the old area and are outside the new one, or too close to its border, go away. Same rule as the game's own tool.
            if (op.remove || op.target == Entity.Null || !EntityManager.HasBuffer<Game.Objects.SubObject>(op.target)) return;
            var ring = op.nodes.Select(p => p.m_Position.xz).ToList();
            float gap = EntityManager.HasComponent<AreaGeometryData>(op.prefab) ? AreaUtils.GetMinNodeDistance(EntityManager.GetComponentData<AreaGeometryData>(op.prefab)) : 8f;
            var outside = new List<Entity>();
            foreach (var s in EntityManager.GetBuffer<Game.Objects.SubObject>(op.target, true))
                if (EntityManager.HasComponent<Building>(s.m_SubObject) && EntityManager.HasComponent<Transform>(s.m_SubObject) && !Fits(ring, s.m_SubObject, gap)) outside.Add(s.m_SubObject);
            if (outside.Count > 0) new Bulldozer(EntityManager, cb).Run(outside);
        }

        private bool Fits(List<float2> ring, Entity shed, float gap)
        {
            var t = EntityManager.GetComponentData<Transform>(shed);
            var prefab = EntityManager.GetComponentData<PrefabRef>(shed).m_Prefab;
            float2 at = t.m_Position.xz;
            float r = 0f;
            if (EntityManager.HasComponent<ObjectGeometryData>(prefab))
            {
                var g = EntityManager.GetComponentData<ObjectGeometryData>(prefab);
                if ((g.m_Flags & Game.Objects.GeometryFlags.Circular) != 0) r = g.m_Size.x * 0.5f;
                else
                {
                    r = math.length(MathUtils.Size(g.m_Bounds.xz)) * 0.5f;
                    at -= math.rotate(t.m_Rotation, MathUtils.Center(g.m_Bounds)).xz; // minus, as in the game
                }
            }
            return Shape.Contains(ring, at) && Shape.ToBorder(ring, at) >= r + gap;
        }

        private void EmitLine(BuildOp op)
        {
            var cb = m_ToolOutputBarrier.CreateCommandBuffer();
            var c = new CreationDefinition { m_Prefab = op.prefab, m_Original = op.target };
            if (op.remove) c.m_Flags = CreationFlags.Delete;
            var stops = new List<Game.Routes.WaypointDefinition>(op.stops);
            if (op.target == Entity.Null) stops.Add(stops[0]); // closed, as for areas
            var e = cb.CreateEntity();
            cb.AddComponent(e, c);
            cb.AddComponent(e, new ColorDefinition { m_Color = op.color });
            cb.AddComponent(e, default(Updated));
            var buffer = cb.AddBuffer<Game.Routes.WaypointDefinition>(e);
            foreach (var s in stops) buffer.Add(s);
        }

        /// <summary>
        /// Lets the game work out which flags a road service changes at this place, as it does for a player's click.
        /// Main thread only. Returns false when the game does not allow changes to this road.
        /// </summary>
        public bool PlanService(BuildOp op, ControlPoint at)
        {
            var em = EntityManager;
            // Lookups do not wait for jobs that still write this data.
            em.CompleteDependencyBeforeRO<Owner>(); em.CompleteDependencyBeforeRO<BorderDistrict>(); em.CompleteDependencyBeforeRO<District>();
            em.CompleteDependencyBeforeRO<Edge>(); em.CompleteDependencyBeforeRO<Node>(); em.CompleteDependencyBeforeRO<Curve>();
            em.CompleteDependencyBeforeRO<Composition>(); em.CompleteDependencyBeforeRO<Upgraded>(); em.CompleteDependencyBeforeRO<EdgeGeometry>();
            em.CompleteDependencyBeforeRO<PrefabRef>(); em.CompleteDependencyBeforeRO<ConnectedEdge>(); em.CompleteDependencyBeforeRO<SubReplacement>();
            var owner = GetComponentLookup<Owner>(true); var border = GetComponentLookup<BorderDistrict>(true); var district = GetComponentLookup<District>(true);
            var edge = GetComponentLookup<Edge>(true); var node = GetComponentLookup<Node>(true); var curve = GetComponentLookup<Curve>(true);
            var composition = GetComponentLookup<Composition>(true); var upgraded = GetComponentLookup<Upgraded>(true); var geometry = GetComponentLookup<EdgeGeometry>(true);
            var prefabRef = GetComponentLookup<PrefabRef>(true); var netData = GetComponentLookup<NetData>(true); var netGeometry = GetComponentLookup<NetGeometryData>(true);
            var netComposition = GetComponentLookup<NetCompositionData>(true); var roadComposition = GetComponentLookup<RoadComposition>(true);
            var connected = GetBufferLookup<ConnectedEdge>(true); var replacements = GetBufferLookup<SubReplacement>(true);
            var auxiliary = GetBufferLookup<AuxiliaryNet>(true); var fixedNets = GetBufferLookup<FixedNetElement>(true);

            var placeable = em.GetComponentData<PlaceableNetData>(op.prefab);
            var set = placeable.m_SetUpgradeFlags;
            var sub = default(SubReplacement); // planted trees are stored apart from the flags
            if ((set.m_General & CompositionFlags.General.SecondaryMiddleBeautification) != 0 || ((set.m_Left | set.m_Right) & CompositionFlags.Side.SecondaryBeautification) != 0) sub.m_Type = SubReplacementType.Tree;

            using (var points = new NativeList<ControlPoint>(4, Allocator.Temp))
            using (var states = new NativeList<NetToolSystem.UpgradeState>(1, Allocator.Temp))
            using (var path = new NativeList<NetToolSystem.PathEdge>(1, Allocator.Temp))
            using (var applied = new NativeReference<NetToolSystem.AppliedUpgrade>(Allocator.Temp))
            {
                path.Add(new NetToolSystem.PathEdge { m_Entity = at.m_OriginalEntity, m_Upgrade = true });
                NetToolSystem.AddControlPoints(points, states, applied, at, at, path, Snap.None, op.remove, m_CityConfig.leftHandTraffic, false,
                    em.HasComponent<NetGeometryData>(op.prefab) ? em.GetComponentData<NetGeometryData>(op.prefab) : default, default, placeable, sub,
                    ref owner, ref border, ref district, ref edge, ref node, ref curve, ref composition, ref upgraded, ref geometry, ref prefabRef, ref netData, ref netGeometry,
                    ref netComposition, ref roadComposition, ref connected, ref replacements, ref auxiliary, ref fixedNets);
                if (states.Length != 1) return false;
                op.upgrade = states[0];
                op.points = new ControlPoint[points.Length];
                for (int i = 0; i < points.Length; i++) op.points[i] = points[i];
                return true;
            }
        }

        private JobHandle EmitNet(BuildOp op)
        {
            SetPoints(op.points);
            m_Upgrades.Clear();
            bool replace = op.kind == OpKind.Replace || op.kind == OpKind.Service;
            if (replace) m_Upgrades.Add(op.upgrade); // empty for a change of road type
            var job = new NetToolSystem.CreateDefinitionsJob
            {
                m_LefthandTraffic = m_CityConfig.leftHandTraffic,
                m_RemoveUpgrade = op.remove,
                m_Mode = replace ? NetToolSystem.Mode.Replace : op.mode ?? (op.points.Length > 2 ? NetToolSystem.Mode.SimpleCurve : NetToolSystem.Mode.Straight),
                m_ParallelCount = replace ? default : op.parallel,
                m_ParallelOffset = op.gap,
                m_RandomSeed = RandomSeed.Next(),
                m_ControlPoints = m_Points,
                m_UpgradeStates = m_Upgrades,
                m_EdgeData = GetComponentLookup<Edge>(true),
                m_NodeData = GetComponentLookup<Node>(true),
                m_CurveData = GetComponentLookup<Curve>(true),
                m_UpgradedData = GetComponentLookup<Upgraded>(true),
                m_FixedData = GetComponentLookup<Fixed>(true),
                m_EditorContainerData = GetComponentLookup<Game.Tools.EditorContainer>(true),
                m_OwnerData = GetComponentLookup<Owner>(true),
                m_TempData = GetComponentLookup<Temp>(true),
                m_LocalTransformCacheData = GetComponentLookup<LocalTransformCache>(true),
                m_TransformData = GetComponentLookup<Transform>(true),
                m_AttachmentData = GetComponentLookup<Attachment>(true),
                m_BuildingData = GetComponentLookup<Building>(true),
                m_ExtensionData = GetComponentLookup<Extension>(true),
                m_PrefabRefData = GetComponentLookup<PrefabRef>(true),
                m_NetGeometryData = GetComponentLookup<NetGeometryData>(true),
                m_PlaceableData = GetComponentLookup<PlaceableNetData>(true),
                m_PrefabSpawnableObjectData = GetComponentLookup<SpawnableObjectData>(true),
                m_PrefabAreaGeometryData = GetComponentLookup<AreaGeometryData>(true),
                m_ConnectedEdges = GetBufferLookup<ConnectedEdge>(true),
                m_SubReplacements = GetBufferLookup<SubReplacement>(true),
                m_SubNets = GetBufferLookup<Game.Net.SubNet>(true),
                m_CachedNodes = GetBufferLookup<LocalNodeCache>(true),
                m_SubAreas = GetBufferLookup<Game.Areas.SubArea>(true),
                m_AreaNodes = GetBufferLookup<Game.Areas.Node>(true),
                m_InstalledUpgrades = GetBufferLookup<InstalledUpgrade>(true),
                m_PrefabSubObjects = GetBufferLookup<Game.Prefabs.SubObject>(true),
                m_PrefabSubNets = GetBufferLookup<Game.Prefabs.SubNet>(true),
                m_PrefabSubAreas = GetBufferLookup<Game.Prefabs.SubArea>(true),
                m_PrefabSubAreaNodes = GetBufferLookup<SubAreaNode>(true),
                m_PrefabPlaceholderElements = GetBufferLookup<PlaceholderObjectElement>(true),
                m_NetPrefab = op.prefab,
                m_WaterSurfaceData = m_WaterSystem.GetVelocitiesSurfaceData(out var waterDeps),
                m_TerrainHeightData = m_TerrainSystem.GetHeightData(),
                m_CommandBuffer = m_ToolOutputBarrier.CreateCommandBuffer()
            };
            var handle = IJobExtensions.Schedule(job, waterDeps);
            m_WaterSystem.AddVelocitySurfaceReader(handle);
            m_TerrainSystem.AddCPUHeightReader(handle);
            m_ToolOutputBarrier.AddJobHandleForProducer(handle);
            return handle;
        }
    }

    /// <summary>In-game part of the stock bulldozer's definition job, for a list of entities.</summary>
    internal struct Bulldozer
    {
        private readonly EntityManager m_EM;
        private EntityCommandBuffer m_CB;
        private readonly HashSet<Entity> m_Done;

        public Bulldozer(EntityManager em, EntityCommandBuffer cb) { m_EM = em; m_CB = cb; m_Done = new HashSet<Entity>(); }

        public void Run(List<Entity> list)
        {
            var wanted = new HashSet<Entity>(list);
            foreach (var e in list) One(e, wanted);
        }

        private bool Has<T>(Entity e) where T : unmanaged, IComponentData => m_EM.HasComponent<T>(e);
        // The game's build has no check of its own here: reading missing data would crash it.
        private T Get<T>(Entity e) where T : unmanaged, IComponentData => Has<T>(e) ? m_EM.GetComponentData<T>(e) : throw new ToolError($"{Fmt.Id(e)} has no {typeof(T).Name}");

        private OwnerDefinition Def(Entity e)
        {
            var t = Get<Transform>(e);
            return new OwnerDefinition { m_Prefab = Get<PrefabRef>(e).m_Prefab, m_Position = t.m_Position, m_Rotation = t.m_Rotation };
        }

        private List<Entity> Upgrades(Entity e)
        {
            var r = new List<Entity>();
            if (m_EM.HasBuffer<InstalledUpgrade>(e))
                foreach (var u in m_EM.GetBuffer<InstalledUpgrade>(e, true)) r.Add(u.m_Upgrade);
            return r;
        }

        private void One(Entity e, HashSet<Entity> wanted)
        {
            OwnerDefinition owner = default;
            if (Has<Owner>(e) && Has<Game.Buildings.ServiceUpgrade>(e))
            {
                var main = Get<Owner>(e).m_Owner;
                owner = Def(main);
                Add(main, default, true, true, false);
                foreach (var u in Upgrades(main)) if (!wanted.Contains(u)) Add(u, owner, false, true, false);
            }
            else if (Has<Attachment>(e))
            {
                var a = Get<Attachment>(e).m_Attached;
                if (a != Entity.Null && Has<Transform>(a) && !Has<Owner>(a)) Add(a, default, false, false, true);
            }
            else if (Has<Attached>(e))
            {
                var parent = Get<Attached>(e).m_Parent;
                if (parent != Entity.Null && Has<Attachment>(parent) && Get<Attachment>(parent).m_Attached == e)
                {
                    Add(parent, default, false, false, true);
                    foreach (var u in Upgrades(parent)) Add(u, Def(parent), false, false, true);
                }
            }
            if (Has<Node>(e) && m_EM.HasBuffer<ConnectedEdge>(e))
            {
                var edges = new List<Entity>();
                foreach (var c in m_EM.GetBuffer<ConnectedEdge>(e, true))
                {
                    var d = Get<Edge>(c.m_Edge);
                    if (d.m_Start == e || d.m_End == e) edges.Add(c.m_Edge);
                }
                foreach (var x in edges) Add(x, owner, false, false, true);
                if (edges.Count == 0) Add(e, owner, false, false, true);
                return;
            }
            Add(e, owner, false, false, true);
            if (Has<Transform>(e)) foreach (var u in Upgrades(e)) Add(u, Def(e), false, false, true);
        }

        private Entity New(CreationDefinition c, OwnerDefinition owner)
        {
            var d = m_CB.CreateEntity();
            m_CB.AddComponent(d, c);
            m_CB.AddComponent(d, default(Updated));
            if (owner.m_Prefab != Entity.Null) m_CB.AddComponent(d, owner);
            return d;
        }

        private void Add(Entity e, OwnerDefinition owner, bool parent, bool upgrade, bool delete)
        {
            if (!m_Done.Add(e)) return;
            var c = new CreationDefinition { m_Original = e };
            if (upgrade) c.m_Flags |= CreationFlags.Upgrade;
            if (parent) c.m_Flags |= CreationFlags.Upgrade | CreationFlags.Parent;
            if (delete) c.m_Flags |= CreationFlags.Delete;
            var sub = owner;
            if (Has<Edge>(e))
            {
                var course = Course(e);
                m_CB.AddComponent(New(c, owner), course);
                sub = new OwnerDefinition { m_Prefab = Get<PrefabRef>(e).m_Prefab, m_Position = course.m_Curve.a, m_Rotation = new quaternion(new float4(course.m_Curve.d, 0f)) };
            }
            else if (Has<Node>(e))
            {
                var n = Get<Node>(e);
                var pos = new CoursePos { m_Entity = e, m_Position = n.m_Position, m_Rotation = n.m_Rotation };
                var end = pos; end.m_CourseDelta = 1f;
                m_CB.AddComponent(New(c, owner), new NetCourse { m_Curve = new Bezier4x3(n.m_Position, n.m_Position, n.m_Position, n.m_Position), m_FixedIndex = -1, m_StartPosition = pos, m_EndPosition = end });
            }
            else if (Has<Transform>(e))
            {
                var t = Get<Transform>(e);
                var o = new ObjectDefinition { m_Position = t.m_Position, m_Rotation = t.m_Rotation, m_ParentMesh = -1, m_Probability = 100, m_PrefabSubIndex = -1, m_LocalPosition = t.m_Position, m_LocalRotation = t.m_Rotation };
                if (Has<Game.Objects.Elevation>(e))
                {
                    var el = Get<Game.Objects.Elevation>(e);
                    o.m_Elevation = el.m_Elevation;
                    o.m_ParentMesh = ObjectUtils.GetSubParentMesh(el.m_Flags);
                }
                if (parent && Has<Attached>(e) && Has<PrefabRef>(Get<Attached>(e).m_Parent))
                {
                    c.m_Attached = Get<PrefabRef>(Get<Attached>(e).m_Parent).m_Prefab;
                    c.m_Flags |= CreationFlags.Attach;
                }
                if (owner.m_Prefab != Entity.Null)
                {
                    var l = ObjectUtils.WorldToLocal(ObjectUtils.InverseTransform(new Transform(owner.m_Position, owner.m_Rotation)), t);
                    o.m_LocalPosition = l.m_Position;
                    o.m_LocalRotation = l.m_Rotation;
                }
                m_CB.AddComponent(New(c, owner), o);
                sub = Def(e);
            }
            else throw new ToolError(Fmt.Id(e) + " is not a road, building or object");

            if (m_EM.HasBuffer<Game.Net.SubNet>(e))
            {
                var nets = new List<Entity>();
                foreach (var n in m_EM.GetBuffer<Game.Net.SubNet>(e, true)) nets.Add(n.m_SubNet);
                foreach (var n in nets)
                {
                    if (!Has<Edge>(n)) continue;
                    var sc = new CreationDefinition { m_Original = n };
                    if (delete) sc.m_Flags |= CreationFlags.Delete;
                    m_CB.AddComponent(New(sc, sub), Course(n));
                }
            }
            if (m_EM.HasBuffer<Game.Areas.SubArea>(e))
            {
                var areas = new List<Entity>();
                foreach (var a in m_EM.GetBuffer<Game.Areas.SubArea>(e, true)) areas.Add(a.m_Area);
                foreach (var a in areas)
                {
                    if (!m_EM.HasBuffer<Game.Areas.Node>(a)) continue;
                    var ac = new CreationDefinition { m_Original = a };
                    if (delete) ac.m_Flags |= Has<Game.Areas.Lot>(a) ? CreationFlags.Delete : CreationFlags.Delete | CreationFlags.Hidden;
                    var d = New(ac, sub);
                    using (var nodes = m_EM.GetBuffer<Game.Areas.Node>(a, true).ToNativeArray(Allocator.Temp))
                        m_CB.AddBuffer<Game.Areas.Node>(d).CopyFrom(nodes);
                    if (!m_EM.HasBuffer<Game.Objects.SubObject>(a)) continue;
                    var inner = new List<Entity>();
                    foreach (var s in m_EM.GetBuffer<Game.Objects.SubObject>(a, true)) if (Has<Building>(s.m_SubObject)) inner.Add(s.m_SubObject);
                    foreach (var s in inner) Add(s, default, false, false, true);
                }
            }
        }

        private NetCourse Course(Entity e)
        {
            var edge = Get<Edge>(e);
            var b = Get<Curve>(e).m_Bezier;
            return new NetCourse
            {
                m_Curve = b,
                m_Length = MathUtils.Length(b),
                m_FixedIndex = Has<Fixed>(e) ? Get<Fixed>(e).m_Index : -1,
                m_StartPosition = new CoursePos { m_Entity = edge.m_Start, m_Position = b.a, m_Rotation = NetUtils.GetNodeRotation(MathUtils.StartTangent(b)) },
                m_EndPosition = new CoursePos { m_Entity = edge.m_End, m_Position = b.d, m_Rotation = NetUtils.GetNodeRotation(MathUtils.EndTangent(b)), m_CourseDelta = 1f }
            };
        }
    }
}
