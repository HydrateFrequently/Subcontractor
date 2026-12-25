using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Game;
using Game.Tools;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Decides when the agent may borrow the game's tool slot from the tool that the player has open.
    /// Starting a tool again clears the points it has placed, so it is borrowed only between two jobs of the player.
    /// </summary>
    internal sealed class Turns
    {
        // Seconds. A click that lands while the slot is borrowed is lost, so the moments in which clicks are likely are left to the player.
        private const double kAfterClick = 0.5, kBetween = 0.25, kStill = 0.7, kPatience = 1.5;
        private static readonly Dictionary<Type, FieldInfo> s_State = new Dictionary<Type, FieldInfo>();
        private readonly Stopwatch m_Clock = Stopwatch.StartNew();
        private double m_Click = double.MinValue, m_Moved = double.MinValue, m_Back = double.MinValue, m_Since = double.MinValue;
        private float2 m_Mouse;
        private bool m_WasMoving;

        public static bool LeftDown => UnityEngine.InputSystem.Mouse.current?.leftButton.isPressed == true;

        private double Now => m_Clock.Elapsed.TotalSeconds;

        public static bool MouseDown
        {
            get
            {
                var m = UnityEngine.InputSystem.Mouse.current;
                return m != null && (m.leftButton.isPressed || m.rightButton.isPressed || m.middleButton.isPressed);
            }
        }

        /// <summary>The player has the slot back.</summary>
        public void Returned() { m_Back = m_Since = Now; }
        /// <summary>New work came in while there was none.</summary>
        public void Begin() { m_Since = Now; }

        /// <summary>Follows the mouse. Called each frame while work is waiting.</summary>
        private void Look()
        {
            double now = Now;
            if (MouseDown) m_Click = now;
            var m = UnityEngine.InputSystem.Mouse.current;
            if (m == null) return;
            var v = m.position.ReadValue();
            var at = new float2(v.x, v.y);
            m_WasMoving = math.distance(at, m_Mouse) > 1.5f;
            if (m_WasMoving) { m_Mouse = at; m_Moved = now; }
        }

        /// <summary>Null when the agent may take the slot now, "" when it only waits for a quiet moment, else what the player has to finish.</summary>
        public string Wait(ToolBaseSystem tool, bool isDefault)
        {
            Look();
            if (isDefault) return MouseDown ? "" : null; // nothing can be lost
            string busy = Busy(tool);
            if (busy != null) return busy;
            double now = Now;
            if (MouseDown || now - m_Click < kAfterClick || now - m_Back < kBetween) return "";
            if (Game.Input.InputManager.instance.mouseOverUI || now - m_Moved >= kStill) return null;
            // A mouse that never rests must not block the work for ever. While it moves, a click is unlikely.
            return now - m_Since >= kPatience && m_WasMoving ? null : "";
        }

        private static string Busy(ToolBaseSystem tool)
        {
            switch (tool)
            {
                case NetToolSystem net:
                {
                    if (State(net) != 0) return "you are changing roads";
                    var points = net.GetControlPoints(out var deps);
                    deps.Complete();
                    return net.actualMode != NetToolSystem.Mode.Replace && points.Length > 1 ? "you are in the middle of a road" : null;
                }
                case ObjectToolSystem obj:
                {
                    if (obj.actualMode == ObjectToolSystem.Mode.Move) return "you are moving something";
                    if (obj.actualMode == ObjectToolSystem.Mode.Upgrade) return "you are placing an upgrade";
                    if (State(obj) != 0) return "you are placing something";
                    var points = obj.GetControlPoints(out var deps);
                    deps.Complete();
                    return points.Length > 1 ? "you are placing a row of objects" : null;
                }
                case ZoneToolSystem _: return State(tool) != 0 ? "you are zoning" : null;
                case BulldozeToolSystem _: return State(tool) != 0 ? "you are demolishing" : null;
                // The mod's own selection and Pick tool: at rest unless a shape is being drawn. The picks and the selection are kept apart from the tool.
                case SelectToolSystem sel: return sel.Drawing ? "you are drawing a selection" : null;
                default: return "you have another tool open (close it with Esc)";
            }
        }

        /// <summary>The tool's own state: 0 is at rest. Anything unknown counts as busy.</summary>
        private static int State(ToolBaseSystem tool)
        {
            var t = tool.GetType();
            if (!s_State.TryGetValue(t, out var f)) s_State[t] = f = t.GetField("m_State", BindingFlags.Instance | BindingFlags.NonPublic);
            return f == null ? -1 : Convert.ToInt32(f.GetValue(tool));
        }
    }

    /// <summary>Puts the agent's tool in the slot for the tool step only. Before and after it, panels and other mods see the player's own tool.</summary>
    public partial class TakeTurnSystem : GameSystemBase { protected override void OnUpdate() => AgentToolSystem.Instance?.BeforeTools(); }

    /// <summary>The second half of TakeTurnSystem.</summary>
    public partial class GiveBackSystem : GameSystemBase { protected override void OnUpdate() => AgentToolSystem.Instance?.AfterTools(); }
}
