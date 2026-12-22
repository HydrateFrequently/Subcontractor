using System;
using System.IO;
using Colossal.Logging;
using Colossal.PSI.Environment;
using Game;
using Game.Modding;
using Newtonsoft.Json;

namespace CityMcp
{
    public sealed class Config
    {
        public int port = 8642;
        /// <summary>Main-thread time the mod may use per frame for queued requests.</summary>
        public float frameBudgetMs = 2f;
        public bool backupSave = true;
        /// <summary>A new backup is made when the agent builds again after this many idle minutes.</summary>
        public int backupIdleMinutes = 30;
        /// <summary>Keep a log of each prompt with pictures before and after. See JobLog.</summary>
        public bool jobLogs = false;
        /// <summary>Write the chats to disk, so that the last one can be loaded again. See ChatLog.</summary>
        public bool chatLogs = true;
        /// <summary>The mod's own 3D signs (Signs): false leaves them out, with the game's own boards on the office.</summary>
        public bool signs = true;
        /// <summary>Fake protesters (FakeCims): the game's own cims, holding our signs, outside the simulation. False turns them off.</summary>
        public bool fakeProtesters = true;
        /// <summary>The most fake protesters at once at each protest place (the protest wants 8 per prompt, up to 96).</summary>
        public int fakeProtestersMax = 96;
        /// <summary>The AI's cost is paid from the city's money.</summary>
        public bool hardmode = false;
        /// <summary>City money per US cent of AI cost.</summary>
        public int hardmodeRate = 10000;

        /// <summary>For the agent inside the game, with a Claude key, with an OpenAI key and with a local server. See Models.</summary>
        public string model = "claude-opus-5-6", openAiModel = "gpt-6.2-sol", localModel = "";
        /// <summary>The address of a local model server that the player entered.</summary>
        public string localUrl = "";
        /// <summary>For the Subcontractor app: fable, opus, sonnet, haiku, or empty for the default of the app and Claude Code.</summary>
        public string appModel = "";
        /// <summary>For the Subcontractor app: the id and title of the Claude Code conversation whose copy answers, or empty for a new agent. See Agents.</summary>
        public string agent = "", agentTitle = "";
        /// <summary>For the Subcontractor app: OpenAI's Codex answers and not Claude Code, and its model, or empty for Codex's own choice.</summary>
        public bool codex;
        public string codexModel = "";
        /// <summary>The same agent stops after this many US dollars per game start, until the player allows more. 0 is no limit.</summary>
        public double spendLimitUsd = 2;

        public static string Dir => Path.Combine(EnvPath.kUserDataPath, "ModsData", "CityMcp");

        public static Config Load()
        {
            Directory.CreateDirectory(Dir);
            string file = Path.Combine(Dir, "config.json");
            Config c = null;
            try { if (File.Exists(file)) c = JsonConvert.DeserializeObject<Config>(File.ReadAllText(file)); }
            catch (Exception e) { Mod.log.Warn("config.json is not readable, using defaults: " + e.Message); }
            c ??= new Config();
            if (c.port < 1024 || c.port > 65535) c.port = 8642;
            c.frameBudgetMs = c.frameBudgetMs >= 0.1f && c.frameBudgetMs <= 50f ? c.frameBudgetMs : 2f; // also replaces NaN
            c.hardmodeRate = Math.Min(Math.Max(0, c.hardmodeRate), 10000000);
            c.backupIdleMinutes = Math.Max(1, c.backupIdleMinutes);
            c.fakeProtestersMax = Math.Min(Math.Max(0, c.fakeProtestersMax), 96);
            if (!(c.spendLimitUsd >= 0 && c.spendLimitUsd <= 1000)) c.spendLimitUsd = 2; // also replaces NaN
            c.model = Models.Find(c.model).id;
            c.openAiModel = (c.openAiModel ?? "").Trim(); c.localModel = c.localModel ?? "";
            c.localUrl = string.IsNullOrWhiteSpace(c.localUrl) ? "" : LocalWire.Address(c.localUrl) ?? "";
            c.Save(); // also removes the token that version 0.1.0 test builds kept in this file
            return c;
        }

        public void Save()
        {
            try { File.WriteAllText(Path.Combine(Dir, "config.json"), JsonConvert.SerializeObject(this, Formatting.Indented)); }
            catch (Exception e) { Mod.log.Warn("config.json cannot be written: " + e.Message); }
        }
    }

    public sealed class Mod : IMod
    {
        /// <summary>Test builds: the extra lines in CityMcp.log for finding faults in the game (frame rate near the protest, the phone's
        /// mesh layout, the protester checks, heights). Off in a published build; errors and one-line summaries are always logged.</summary>
        public const bool Diagnostics = false;
        public static readonly ILog log = LogManager.GetLogger("CityMcp").SetShowsErrorsInUI(false);
        public static Config config = new Config();
        private HttpServer m_Server;

        public void OnLoad(UpdateSystem updateSystem)
        {
            config = Config.Load();
            updateSystem.UpdateAt<MainThreadSystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateBefore<ProtestSaveSystem>(SystemUpdatePhase.Serialize);
            updateSystem.UpdateAt<SignSystem>(SystemUpdatePhase.Modification1); // where the game makes objects: see Signs
            updateSystem.UpdateAt<ChatUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<TakeTurnSystem>(SystemUpdatePhase.PreTool);
            updateSystem.UpdateAt<AgentToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<GiveBackSystem>(SystemUpdatePhase.PostTool);
            updateSystem.UpdateBefore<AnarchySystem, Game.Tools.ValidationSystem>(SystemUpdatePhase.ModificationEnd);
            updateSystem.UpdateAt<SelectToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateBefore<SelectionOverlaySystem, Game.Rendering.OverlayRenderSystem>(SystemUpdatePhase.Rendering);
            if (config.jobLogs) JobLog.Start();
            ChatLog.Dir = config.chatLogs ? Path.Combine(Config.Dir, "chats") : null;
            Chat.FindOld();
            try
            {
                if (Game.SceneFlow.GameManager.instance.modManager.TryGetExecutableAsset(this, out var asset))
                {
                    if (config.signs) Signs.Folder = Path.Combine(Path.GetDirectoryName(asset.path), "signs");
                    if (AppFiles.Copy(Path.Combine(Path.GetDirectoryName(asset.path), "app"), Path.Combine(Config.Dir, "app")) > 0) log.Info("The Subcontractor app was put in ModsData/CityMcp/app");
                }
            }
            catch (Exception e) { log.Warn("The Subcontractor app was not copied: " + e.Message); }
            var gm = Game.SceneFlow.GameManager.instance;
            if (gm.state >= Game.SceneFlow.GameManager.State.WorldReady && gm.state != Game.SceneFlow.GameManager.State.Quitting) Office.Install();
            else gm.onWorldReady += Office.Install; // the game's own buildings are loaded then, and no city yet
            Direct.Load();
            m_Server = new HttpServer(config);
            m_Server.Start();
            log.Info("Subcontractor (CityMcp) 0.3.0 loaded");
        }

        public void OnDispose()
        {
            if (Game.SceneFlow.GameManager.instance != null) Game.SceneFlow.GameManager.instance.onWorldReady -= Office.Install;
            m_Server?.Dispose();
            m_Server = null;
            Pairing.RevokeAll();
            ChatLog.Flush(2000);
        }
    }
}
