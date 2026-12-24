using Colossal.UI.Binding;
using Game.City;
using Game.UI;

namespace CityMcp
{
    /// <summary>Pushes chat state to the UI only when it changed, at most 10 times per second.</summary>
    public partial class ChatUISystem : UISystemBase
    {
        private ValueBinding<string> m_State, m_Rules, m_Earlier; // m_Earlier: the chat but its last message, sent only when it changes
        private long m_EarlierSig = -1;
        private ValueBinding<string> m_Unused; // m_Rules apart, so that its files are not sent again with every piece of a reply
        private ValueBinding<int> m_Heading; // where the player's camera looks, in degrees from north; -1 without a city
        private readonly MapPoint m_Point = new MapPoint();
        private int m_Seen, m_RulesSeen;
        private bool m_Connected;
        private float m_Next;

        protected override void OnCreate()
        {
            base.OnCreate();
            PlanGame.Init();
            Chat.Contents = () => MainThreadSystem.InCity ? Tools.SelectionContents() : null;
            Chat.Catalog = () => { if (MainThreadSystem.InCity) City.Warm(); return null; }; // no list up front: the agent searches (saves ~8k tokens per new chat)
            if (Config.Problem != null) Chat.Note(Config.Problem); // a typo in config.json: say so, and not only in the log
            AddBinding(m_Earlier = new ValueBinding<string>("cityMcp", "earlier", Chat.Earlier(ref m_EarlierSig) ?? "[]"));
            AddBinding(m_State = new ValueBinding<string>("cityMcp", "state", Chat.Snapshot(false, false)));
            AddBinding(m_Rules = new ValueBinding<string>("cityMcp", "rules", Rules.Snapshot()));
            AddBinding(m_Heading = new ValueBinding<int>("cityMcp", "heading", -1));
            AddBinding(m_Point.shift);
            AddBinding(m_Point.point);
            AddBinding(m_Point.marks);
            AddBinding(m_Point.marked);
            AddBinding(new TriggerBinding("cityMcp", "clearMarks", m_Point.Clear));
            AddBinding(new TriggerBinding<string>("cityMcp", "draftPoints", t => MapMarks.Draft = t ?? ""));
            AddBinding(new TriggerBinding("cityMcp", "mapPoint", m_Point.Click));
            AddBinding(new TriggerBinding("cityMcp", "openRules", Rules.Open));
            AddBinding(new TriggerBinding<string>("cityMcp", "saveRule", Rules.Save));
            AddBinding(new TriggerBinding<string>("cityMcp", "removeRule", Rules.Remove));
            AddBinding(new TriggerBinding<string>("cityMcp", "switchGuide", Rules.Switch));
            AddBinding(new TriggerBinding<string>("cityMcp", "send", t => { World.GetOrCreateSystemManaged<SelectToolSystem>().Close(); Send(t); }));
            AddBinding(new TriggerBinding("cityMcp", "stop", Chat.Stop));
            AddBinding(new TriggerBinding("cityMcp", "clear", Chat.Clear));
            AddBinding(new TriggerBinding<string>("cityMcp", "select", m => World.GetOrCreateSystemManaged<SelectToolSystem>().Begin(m)));
            AddBinding(new TriggerBinding<string>("cityMcp", "plan", PlanButton));
            AddBinding(new TriggerBinding<string>("cityMcp", "helpers", Models.ChooseHelper));
            AddBinding(new TriggerBinding("cityMcp", "selectDone", () => World.GetOrCreateSystemManaged<SelectToolSystem>().Close()));
            AddBinding(new TriggerBinding("cityMcp", "history", Chat.LoadOld));
            AddBinding(new TriggerBinding<string>("cityMcp", "unqueue", Chat.Unqueue));
            AddBinding(new TriggerBinding("cityMcp", "continue", Chat.Continue));
            AddBinding(new TriggerBinding("cityMcp", "connect", Pairing.Begin));
            AddBinding(new TriggerBinding("cityMcp", "cancel", Pairing.Cancel));
            AddBinding(new TriggerBinding<string>("cityMcp", "allow", Pairing.Allow));
            AddBinding(new TriggerBinding("cityMcp", "disconnect", Pairing.RevokeAll));
            AddBinding(new TriggerBinding<string>("cityMcp", "key", Direct.SetKey));
            AddBinding(new TriggerBinding<string>("cityMcp", "api", Direct.Connect));
            AddBinding(new TriggerBinding<string>("cityMcp", "forget", Direct.Forget));
            AddBinding(new TriggerBinding<string>("cityMcp", "local", Direct.Local));
            AddBinding(new TriggerBinding<string>("cityMcp", "model", Models.Choose));
            AddBinding(new TriggerBinding<string>("cityMcp", "effort", Models.ChooseEffort));
            AddBinding(new TriggerBinding("cityMcp", "openAgents", Agents.Look));
            AddBinding(new TriggerBinding<string>("cityMcp", "agent", Agents.Choose));
            AddBinding(new TriggerBinding("cityMcp", "copyJoin", () => UnityEngine.GUIUtility.systemCopyBuffer = Agents.JoinText));
            AddBinding(new TriggerBinding("cityMcp", "more", Direct.More));
            AddBinding(new TriggerBinding("cityMcp", "deselect", () => Selection.Set(null)));
            AddBinding(new TriggerBinding("cityMcp", "stay", Selection.ToggleStay));
            AddBinding(new TriggerBinding<string>("cityMcp", "restore", Saves.RestoreBackup));
            if (Mod.Diagnostics)
            {
                Chat.Bench = Bench.Snapshot;
                AddBinding(new TriggerBinding<string>("cityMcp", "bench", Bench.Button));
            }
        }

        private static void Send(string text) => TrySend(text);

        /// <summary>The plan list's buttons: all, next, end, undo, remove:N.</summary>
        private static void PlanButton(string what)
        {
            if (what == "all" || what == "next") Plans.Build(what == "all");
            else if (what == "end") Plans.Drop();
            else if (what == "undo") Plans.UndoLast();
            else if (what != null && what.StartsWith("undo:") && int.TryParse(what.Substring(5), out int u)) Plans.UndoArea(u);
            else if (what != null && what.StartsWith("stop:") && int.TryParse(what.Substring(5), out int st)) Plans.StopArea(st);
            else if (what != null && what.StartsWith("hover:") && int.TryParse(what.Substring(6), out int hv)) Plans.Hover = hv;
            else if (what != null && what.StartsWith("remove:") && int.TryParse(what.Substring(7), out int n)) Plans.Remove(n);
        }

        /// <summary>Each city can have its own instructions. The game keeps this id in all saves of a city.</summary>
        private static void TellCity()
        {
            bool city = MainThreadSystem.InCity;
            Rules.City(city ? Game.PSI.Telemetry.GetCurrentSession() : default, city ? City.Sys<Game.City.CityConfigurationSystem>().cityName : "");
        }

        private static bool TrySend(string text)
        {
            if (Bench.Running) { Chat.Note("The standard test is running, so the prompt was not sent. Send it again when the test has ended."); return true; }
            PayFee();
            TellCity();
            Chat.CityName = MainThreadSystem.InCity ? City.Sys<Game.City.CityConfigurationSystem>().cityName ?? "" : "";
            if (Mod.config.hardmode && MainThreadSystem.InCity && City.EM.GetComponentData<PlayerMoney>(City.CityEntity).money <= 0)
            {
                Chat.Note("Hardmode: the city has no money, so Subcontractor does not work.");
                return false;
            }
            Chat.Send(text);
            return true;
        }

        /// <summary>Takes the fee from the city. Waits when no city is loaded.</summary>
        private static void PayFee()
        {
            if (!Fee.Any || !MainThreadSystem.InCity) return;
            long fee = Fee.Take();
            var m = City.EM.GetComponentData<PlayerMoney>(City.CityEntity);
            if (m.m_Unlimited) return;
            // Computed here in 64 bits: the game's own Subtract can overflow in a city with a large debt.
            City.EM.SetComponentData(City.CityEntity, new PlayerMoney((int)System.Math.Max(-PlayerMoney.kMaxMoney, m.money - fee)));
            Chat.Note("Subcontractor fee: " + fee.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), "fee");
        }

        private static int Heading()
        {
            var cam = MainThreadSystem.InCity ? UnityEngine.Camera.main : null;
            if (cam == null) return -1;
            var v = cam.transform.forward;
            if (v.x * v.x + v.z * v.z < 1e-4f) v = cam.transform.up; // looking straight down: the screen's up
            return Geo.Heading(v.x, v.z);
        }

        protected override void OnUpdate()
        {
            if (Mod.Diagnostics) Frames.Watch();
            m_Point.Tick();
            m_Heading.Update(Heading()); // each frame, so the compass turns with the camera; it is sent only when it changes
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < m_Next) return;
            m_Next = now + 0.1f;
            Pairing.Tick();
            PayFee();
            Office.Tick();
            if (Chat.Connected && MainThreadSystem.InCity) City.Warm(); // so that the first prompt can have the prefab list
            string next = Bench.Running ? null : Chat.NextQueued();
            if (next != null && !TrySend(next)) Chat.Requeue(next);
            TellCity();
            if (Rules.Version != m_RulesSeen) { m_RulesSeen = Rules.Version; m_Rules.Update(Rules.Snapshot()); }
            int v = Chat.Version;
            bool c = Chat.Connected;
            if (v == m_Seen && c == m_Connected) return;
            if (m_Connected && !c) { Chat.Drop(); v = Chat.Version; } // the bridge went away
            m_Seen = v;
            m_Connected = c;
            string earlier = Chat.Earlier(ref m_EarlierSig);
            if (earlier != null) m_Earlier.Update(earlier); // first, so the window never shows a last message without the ones before it
            m_State.Update(Chat.Snapshot(c, false));
        }
    }
}
