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
        /// <summary>The AI's cost is paid from the city's money.</summary>
        public bool hardmode = false;
        /// <summary>City money per US cent of AI cost.</summary>
        public int hardmodeRate = 10000;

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
            // Rewriting also removes the token that version 0.1.0 test builds kept in this file.
            File.WriteAllText(file, JsonConvert.SerializeObject(c, Formatting.Indented));
            return c;
        }
    }

    public sealed class Mod : IMod
    {
        public static readonly ILog log = LogManager.GetLogger("CityMcp").SetShowsErrorsInUI(false);
        public static Config config = new Config();
        private HttpServer m_Server;

        public void OnLoad(UpdateSystem updateSystem)
        {
            config = Config.Load();
            updateSystem.UpdateAt<MainThreadSystem>(SystemUpdatePhase.UIUpdate);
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
                    if (AppFiles.Copy(Path.Combine(Path.GetDirectoryName(asset.path), "app"), Path.Combine(Config.Dir, "app")) > 0) log.Info("The Subcontractor app was put in ModsData/CityMcp/app");
            }
            catch (Exception e) { log.Warn("The Subcontractor app was not copied: " + e.Message); }
            m_Server = new HttpServer(config);
            m_Server.Start();
            log.Info("Subcontractor (CityMcp) 0.1.0 loaded");
        }

        public void OnDispose()
        {
            m_Server?.Dispose();
            m_Server = null;
            Pairing.RevokeAll();
            ChatLog.Flush(2000);
        }
    }
}
