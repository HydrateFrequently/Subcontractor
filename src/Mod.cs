using System.Linq;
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
        /// <summary>The fake protesters wave their signs (a stretch of the game's own selfie animation, there and back). False: held still.</summary>
        public bool animatedProtesters = true;
        /// <summary>The most fake protesters at once at each protest place (the protest wants 8 per prompt, up to 96).</summary>
        public int fakeProtestersMax = 96;
        /// <summary>Extra lines in CityMcp.log for finding faults: frame-rate drops with what was going on, the frame rate near a protest,
        /// the protester checks. Off for players; turn it on in config.json and start the game again.</summary>
        public bool diagnostics = false;
        /// <summary>New prompts need a working Subcontracting Office. False: none is needed. The player's switch is on the mod's page in the game's Options (OptionsPage).</summary>
        public bool officeRequired = true;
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
        /// <summary>How much the Claude agent thinks and checks: low, medium, high, xhigh, max, or empty for the usual. effort: with the Claude
        /// API key (the usual is medium). appEffort: for Claude Code in the Subcontractor app (the usual is Claude Code's own).</summary>
        public string effort = "", appEffort = "";
        /// <summary>Model of the helpers in a split build: haiku, sonnet or opus (the usual is sonnet).</summary>
        public string helperModel = "";
        /// <summary>Helpers of a split build at once, 1 to 4; 0: the default, 3.</summary>
        public int helperCount = 0;
        /// <summary>Helpers: Off. No plans and no split areas: the agent builds everything itself.</summary>
        public bool helpersOff = false;
        /// <summary>How long the chat stays in the API's prompt cache: 5 (cheaper to store, the usual) or 60 minutes (for long pauses between prompts).</summary>
        public int cacheMinutes = 5;
        /// <summary>The same agent stops after this many US dollars per game start, until the player allows more. 0 is no limit.</summary>
        public double spendLimitUsd = 2;

        public static string Dir => Path.Combine(EnvPath.kUserDataPath, "ModsData", "CityMcp");

        /// <summary>What was wrong with config.json at the start, for the chat window, or null.</summary>
        public static string Problem;

        public static Config Load()
        {
            Directory.CreateDirectory(Dir);
            string file = Path.Combine(Dir, "config.json");
            Config c = null;
            try
            {
                if (File.Exists(file))
                {
                    c = ConfigFile.Read<Config>(File.ReadAllText(file), out string problem);
                    if (problem != null)
                    {
                        // Keep the player's file as it was, beside the one written below, so a typo loses nothing.
                        string copy = file + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                        try { File.Copy(file, copy, true); } catch (Exception e) { Mod.log.Warn("config.json could not be copied: " + e.Message); }
                        Problem = "config.json has a mistake: " + problem + ". Those settings are back to their defaults; the others were kept. Your file is saved as " + Path.GetFileName(copy) + ".";
                        Mod.log.Warn(Problem);
                    }
                }
            }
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
            try { File.WriteAllText(Path.Combine(Dir, "config.json"), ConfigFile.Text(this)); }
            catch (Exception e) { Mod.log.Warn("config.json cannot be written: " + e.Message); }
        }
    }

    public sealed class Mod : IMod
    {
        /// <summary>The extra lines in CityMcp.log for finding faults (frame-rate drops, frame rate near the protest, the phone's mesh layout,
        /// the protester checks, heights): Config.diagnostics, off unless the player turns it on. Errors and one-line summaries are always logged.</summary>
        public static bool Diagnostics => config?.diagnostics == true;
        public static readonly ILog log = LogManager.GetLogger("CityMcp").SetShowsErrorsInUI(false);
        public static Config config = new Config();
        private HttpServer m_Server;
        private OptionsPage m_Options;

        public void OnLoad(UpdateSystem updateSystem)
        {
            config = Config.Load();
            m_Options = OptionsPage.Add(this);
            updateSystem.UpdateAt<MainThreadSystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateBefore<ProtestSaveSystem>(SystemUpdatePhase.Serialize);
            updateSystem.UpdateAt<SignSystem>(SystemUpdatePhase.Modification1); // where the game makes objects: see Signs
            updateSystem.UpdateAt<ChatUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<TakeTurnSystem>(SystemUpdatePhase.PreTool);
            updateSystem.UpdateAt<AgentToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<GiveBackSystem>(SystemUpdatePhase.PostTool);
            updateSystem.UpdateBefore<AnarchySystem, Game.Tools.ValidationSystem>(SystemUpdatePhase.ModificationEnd);
            updateSystem.UpdateAt<SelectToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<SelectTooltipSystem>(SystemUpdatePhase.UITooltip);
            updateSystem.UpdateBefore<SelectionOverlaySystem, Game.Rendering.OverlayRenderSystem>(SystemUpdatePhase.Rendering);
            updateSystem.UpdateBefore<MarkOverlaySystem, Game.Rendering.OverlayRenderSystem>(SystemUpdatePhase.Rendering);
            updateSystem.UpdateBefore<PlanOverlaySystem, Game.Rendering.OverlayRenderSystem>(SystemUpdatePhase.Rendering);
            updateSystem.UpdateBefore<SolvePreviewSystem, Game.Rendering.OverlayRenderSystem>(SystemUpdatePhase.Rendering);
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
            log.Info("Subcontractor (CityMcp) 0.5.0 loaded");
            try
            {
                // The game loads every folder whose name starts with "Mods" (a backup such as Mods-old too), and the first copy wins. Say which file runs.
                var me = typeof(Mod).Assembly;
                if (Game.SceneFlow.GameManager.instance?.modManager != null && Game.SceneFlow.GameManager.instance.modManager.TryGetExecutableAsset(this, out var asset) && !string.IsNullOrEmpty(asset.path))
                {
                    var file = new FileInfo(asset.path); // the folder names only, not the whole path
                    log.Info($"Running {file.Directory?.Parent?.Name}/{file.Directory?.Name}/{file.Name}, built {file.LastWriteTime:yyyy-MM-dd HH:mm:ss}");
                }
                int copies = AppDomain.CurrentDomain.GetAssemblies().Count(x => x.GetName().Name == me.GetName().Name);
                if (copies > 1) log.Warn($"{copies} copies of this mod are loaded, and only one runs. Move old copies out of the folders whose names start with Mods.");
            }
            catch (Exception e) { log.Warn("Which copy runs: " + e.Message); }
        }

        public void OnDispose()
        {
            if (Game.SceneFlow.GameManager.instance != null) Game.SceneFlow.GameManager.instance.onWorldReady -= Office.Install;
            m_Options?.UnregisterInOptionsUI();
            m_Options = null;
            m_Server?.Dispose();
            m_Server = null;
            Pairing.RevokeAll();
            ChatLog.Flush(2000);
        }
    }
}
