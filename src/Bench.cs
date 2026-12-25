using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Colossal.IO.AssetDatabase;
using Colossal.UI.Binding;
using Game;
using Game.Assets;
using Game.City;
using Game.SceneFlow;
using Game.Simulation;
using Game.UI;
using Game.UI.Menu;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// The standard test: only with diagnostics on in config.json. One press loads a fresh city on a fixed map, does a fixed set of tasks with
    /// the mod's own tools (no AI, no cost), checks the results and writes a report that is compared with the run before. See BenchTasks.
    /// The player's city: saved first under a new name, and never written to. In the test city there are no backup saves and no auto-saves,
    /// because an auto-save there would push out the player's own oldest one.
    /// </summary>
    internal static class Bench
    {
        private const string kMap = "Plains", kCityName = "Subcontractor standard test";
        private const int kYear = 2026;

        /// <summary>The city that is loaded was made by the test.</summary>
        public static volatile bool TestCity;
        public static volatile bool Running;
        private static volatile bool s_Loading;
        /// <summary>The player wants to look at what is shown: the interchange batch waits.</summary>
        public static volatile bool Hold;
        /// <summary>It waits now. Until then it still finishes what it is at.</summary>
        public static volatile bool Held;
        private static volatile string s_Status = "", s_Last = "";
        private static CancellationTokenSource s_Stop = new CancellationTokenSource();
        private static bool s_Achievements;

        private static string Root => Path.Combine(Config.Dir, "bench");

        public static object Snapshot() => Mod.Diagnostics ? new { running = Running, hold = Hold, held = Held, holds = s_Holds, status = s_Status, last = s_Last, agent = Chat.Connected && Direct.By == "" && !Agents.Codex, in_city = MainThreadSystem.InCity && !TestCity } : null;

        private static volatile bool s_Holds;

        internal static void Status(string s) { s_Status = s; Chat.Touch(); }

        /// <summary>The buttons on the settings page. Main thread.</summary>
        public static void Button(string what)
        {
            if (!Mod.Diagnostics) return;
            if (what == "hold" || what == "go") { Hold = what == "hold" && Running && s_Holds; Chat.Touch(); return; }
            if (what == "stop") { Hold = false; if (Running) { Status("Stopping"); s_Stop.Cancel(); } return; }
            bool agent = what == "agent";
            if (what != "run" && what != "solver" && !agent || Running) return;
            var gm = GameManager.instance;
            string no = Contract.Missing != null ? "the Instachange mod is missing" : Chat.Busy ? "the agent is working" : Plans.Open ? "a plan is open; loading the test city would end it. End the plan first" : Work.Any ? "a tool call is still running" : gm == null || gm.isGameLoading ? "the game is loading" : !gm.gameMode.IsGame() && gm.gameMode != GameMode.MainMenu ? "this works from the main menu or a city" : null;
            if (no == null && agent) no = !Chat.Connected || Direct.By != "" || Agents.Codex ? "the test with an agent needs the Subcontractor app with Claude Code" : Chat.Queued ? "a prompt of yours is still waiting" : null;
            if (no != null) { Chat.Note("The standard test did not start: " + no + "."); return; }
            Running = true; Hold = false; s_Holds = what == "solver";
            s_Stop = new CancellationTokenSource();
            Mcp.Reserved = "The standard test is running, so nothing else may change the city now. Nothing was done.";
            var token = s_Stop.Token;
            using (ExecutionContext.SuppressFlow()) Task.Run(() => Run(token, what == "run" ? "tools" : what));
        }

        /// <summary>A city is about to be loaded, or the menu. Main thread.</summary>
        internal static void Preload()
        {
            bool was = TestCity;
            TestCity = s_Loading;
            if (Running && !s_Loading) s_Stop.Cancel(); // the player left: not one more step, it would be in another city
            if (was && !TestCity) Leave();
        }

        /// <summary>What the test switched off is on again for the player's own cities.</summary>
        private static void Leave()
        {
            City.Sys<AutoSaveSystem>().Enabled = true;
            Colossal.PSI.Common.PlatformManager.instance.achievementsEnabled = s_Achievements;
        }

        /// <summary>Main-thread work that must happen in the test city and nowhere else.</summary>
        internal static Task<T> Main<T>(Func<T> f, CancellationToken stop) => MainThreadSystem.City(() =>
        {
            if (!TestCity) throw new ToolError("The test city is not loaded any more.", true);
            if (stop.IsCancellationRequested) throw Work.Stopped;
            return f();
        });

        private static async Task Run(CancellationToken stop, string kind)
        {
            var report = new BenchReport { at = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), kind = kind };
            string dir = null, said, saved = null;
            try
            {
                Status("Saving your city first");
                if (await Work.Run(() => MainThreadSystem.InCity && !TestCity))
                {
                    // A name that no save on disk has; Save refuses one that exists all the same. When anything fails, nothing is loaded.
                    string backup = await MainThreadSystem.City(() => SaveName.Free("Subcontractor backup " + DateTime.Now.ToString("yyyyMMdd-HHmmss"), Saves.ExistsNow));
                    await Saves.Save(backup);
                    if (!await MainThreadSystem.City(() => Saves.ExistsNow(backup))) throw new ToolError(FormattableString.Invariant($"The save \"{backup}\" is not on disk after saving, so the test city was not loaded."));
                    saved = backup;
                }
                if (stop.IsCancellationRequested) throw Work.Stopped;
                Status("Loading the test city");
                await Load();
                dir = Path.Combine(Root, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(dir);
                await Task.Delay(3000, stop); // the first frames of a new city: water and terrain settle
                await Main<object>(() => { City.Sys<SimulationSystem>().selectedSpeed = 0f; return null; }, stop);
                await City.WarmIndex();
                await Setup(report, stop);
                var tasks = new BenchTasks(report, dir, stop);
                await (kind == "agent" ? tasks.Agent() : kind == "solver" ? tasks.Interchanges() : tasks.All());
                report.finished = !stop.IsCancellationRequested;
                if (!report.finished) report.problem = "stopped";
            }
            catch (Exception e)
            {
                report.problem = stop.IsCancellationRequested ? "stopped, or the test city was closed" : e.Message;
                if (!stop.IsCancellationRequested && !(e is ToolError)) Mod.log.Error(e, "standard test");
            }
            try
            {
                if (dir == null) said = "The standard test did not run: " + report.problem;
                else
                {
                    var old = Previous(dir, report.kind);
                    File.WriteAllText(Path.Combine(dir, "report.json"), report.Json());
                    File.WriteAllText(Path.Combine(dir, "report.txt"), report.Text(old));
                    said = "Standard test: " + report.Line() + ". Report: ModsData/CityMcp/bench/" + Path.GetFileName(dir) + "/report.txt";
                    var worse = old == null ? new List<string>() : report.Changes(old).Where(c => c.StartsWith("WORSE") || c.StartsWith("Missing")).ToList();
                    if (report.finished && worse.Count > 0) said += "\n" + string.Join("\n", worse.Take(5));
                }
            }
            catch (Exception e) { Mod.log.Error(e, "standard test report"); said = "Standard test: " + report.Line() + ", but the report could not be written: " + e.Message; }
            if (saved != null) said += FormattableString.Invariant($"\nYour city was saved first as \"{saved}\".");
            Mod.log.Info(said);
            s_Last = said.Split('\n')[0];
            Mcp.Reserved = null;
            Running = false; Hold = false;
            Status("");
            Chat.Note(said, dir != null && report.finished && report.Count(BenchReport.Fail) == 0 ? "fee" : "error");
        }

        /// <summary>The newest finished run before this one.</summary>
        private static BenchReport Previous(string dir, string kind)
        {
            foreach (var d in new DirectoryInfo(Root).GetDirectories().Where(d => d.FullName != new DirectoryInfo(dir).FullName).OrderByDescending(d => d.Name, StringComparer.Ordinal))
            {
                string file = Path.Combine(d.FullName, "report.json");
                try { if (File.Exists(file)) { var r = BenchReport.Read(File.ReadAllText(file)); if (r != null && r.kind == kind) return r; } }
                catch (IOException) { }
            }
            return null;
        }

        /// <summary>
        /// Starts a new city as the game's own New Game does (MenuUISystem.NewGame), with everything unlocked. The player's choices in that menu
        /// are not touched, and the disk is not written to.
        /// </summary>
        private static async Task Load()
        {
            var done = await Work.Run(() =>
            {
                MapInfo map = null;
                foreach (var m in AssetDatabase.global.GetAssets<MapMetadata>())
                    if (m.target != null && m.target.displayName == kMap) { map = m.target; map.metaData = m; break; }
                if (map == null) throw new ToolError(FormattableString.Invariant($"The game's map \"{kMap}\" was not found."));
                // The quick-save key saves under the name of the last save. In the test city it would replace the player's own save, so the name goes first.
                var name = typeof(MenuUISystem).GetField("m_LastSaveNameBinding", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(City.Sys<MenuUISystem>()) as ValueBinding<string>;
                if (name == null) throw new ToolError("This version of the game keeps the name for quick-save elsewhere, so the test does not start: a quick-save in the test city could replace your own save.");
                name.Update(null);
                if (!TestCity) s_Achievements = Colossal.PSI.Common.PlatformManager.instance.achievementsEnabled;
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = Colossal.TaskManager.instance.EnqueueTask("SaveLoadGame", async () =>
                {
                    s_Loading = true;
                    try
                    {
                        City.Sys<AutoSaveSystem>().Enabled = false;
                        var meta = City.Sys<MapMetadataSystem>();
                        meta.mapName = map.displayName;
                        meta.prefabReferences = map.prefabReferences;
                        var c = City.Sys<CityConfigurationSystem>();
                        c.overrideLoadedOptions = true;
                        c.overrideThemeName = map.theme;
                        c.overrideCityName = kCityName;
                        c.overrideLeftHandTraffic = false;
                        c.overrideNaturalDisasters = false;
                        c.overrideUnlockAll = true;
                        c.overrideUnlimitedMoney = false; // prices are part of the test
                        c.overrideUnlockMapTiles = true;
                        City.Sys<Game.Prefabs.Modes.GameModeSystem>().overrideMode = null;
                        City.Sys<TimeSystem>().startingYear = kYear;
                        bool ok = await GameManager.instance.Load(GameMode.Game, Colossal.Serialization.Entities.Purpose.NewGame, map.metaData);
                        name.Update(null);
                        tcs.TrySetResult(ok);
                    }
                    catch (Exception e) { tcs.TrySetException(e); }
                    finally { s_Loading = false; }
                }, 1);
                return tcs;
            });
            bool loaded = false;
            try { loaded = await done.Task; }
            finally
            {
                if (!loaded) await Work.Run<object>(() => { TestCity = false; Leave(); return null; });
            }
            if (!loaded) throw new ToolError("The game could not load the test map.");
            for (int i = 0; !await Work.Run(() => MainThreadSystem.InCity && TestCity); i++)
            {
                if (i > 240) throw new ToolError("The test city did not open in 2 minutes.");
                await Task.Delay(500);
            }
            await Work.Run<object>(() => { Colossal.PSI.Common.PlatformManager.instance.achievementsEnabled = false; return null; }); // nobody earned them here
        }

        private static async Task Setup(BenchReport r, CancellationToken stop)
        {
            await Main<object>(() =>
            {
                string file = typeof(Mod).Assembly.Location;
                foreach (var asset in AssetDatabase.global.GetAssets<ExecutableAsset>()) if (asset.assembly == typeof(Mod).Assembly) { file = asset.path; break; }
                r.setup["Build"] = !string.IsNullOrEmpty(file) && File.Exists(file) ? "file of " + File.GetLastWriteTime(file).ToString("yyyy-MM-dd HH:mm:ss") : "unknown";
                r.setup["Game"] = Game.Version.current.shortVersion;
                r.setup["Map"] = kMap + ", new city";
                bool? on = AnarchySystem.On;
                r.setup["Anarchy"] = on == null ? "not there" : on.Value ? "on" : "off";
                foreach (var p in OtherMod.States()) r.setup[p.Key == "traffic" ? "Traffic mod" : "Traffic Manager mod"] = p.Value.Type == JTokenType.String ? (string)p.Value : p.Value.ToString(Formatting.None);
                r.setup["Agent and helpers"] = "none: this test uses no AI";
                return null;
            }, stop);
        }
    }
}
