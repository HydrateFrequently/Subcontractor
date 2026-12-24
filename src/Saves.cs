using Game.UI;
using Game.Assets;
using System;
using System.Threading.Tasks;
using Colossal.IO.AssetDatabase;
using Game.SceneFlow;
using Game.UI.Menu;
using UnityEngine;

namespace CityMcp
{
    public static class Saves
    {
        private static readonly object s_Lock = new object();
        private static Guid s_City;
        private static readonly System.Diagnostics.Stopwatch s_Watch = System.Diagnostics.Stopwatch.StartNew(); // not changed by the system clock
        private static double s_LastWrite = double.MinValue, s_LastSave = double.MinValue;
        private static Task s_Backup = Task.CompletedTask;

        /// <summary>A city was loaded or closed. The id of a city stays the same in all its saves, so the next change needs a new backup in any case.</summary>
        internal static void Forget() { lock (s_Lock) { s_City = default; s_LastWrite = double.MinValue; } }

        /// <summary>Waits for a backup save before the first change of a building session.</summary>
        public static async Task BeforeWrite()
        {
            if (!Mod.config.backupSave || Bench.TestCity) return; // the test city is made anew for each run
            var city = await MainThreadSystem.City(() => Game.PSI.Telemetry.GetCurrentSession());
            Task t;
            lock (s_Lock)
            {
                bool due = s_Backup.IsFaulted || city != s_City || (s_Watch.Elapsed.TotalSeconds - s_LastWrite) / 60 > Mod.config.backupIdleMinutes;
                if (due) s_Backup = Save("Subcontractor backup " + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                s_City = city;
                s_LastWrite = s_Watch.Elapsed.TotalSeconds;
                t = s_Backup;
            }
            try { await t; }
            catch (Exception e) { throw new ToolError("The backup save failed, so nothing was changed: " + e.Message); }
            Chat.SetBackup(t is Task<string> done ? done.Result : "");
        }

        /// <summary>Loads the backup again. Only the player's button calls this; there is no tool for it. Main thread.</summary>
        public static void RestoreBackup(string asked)
        {
            string name = Chat.Backup;
            if (name == "" || name != asked || !MainThreadSystem.InCity || Chat.Busy) return;
            SaveGameMetadata found = null;
            foreach (var m in AssetDatabase.user.GetAssets<SaveGameMetadata>()) if (m.isValidSaveGame && m.target.displayName == name) { found = m; break; }
            if (found == null) { Chat.Note($"The save \"{name}\" was not found. Use the game's own Load menu."); return; }
            Pairing.StopWork(); // allowed again when the load has ended, also for programs that do not use the chat
            _ = Colossal.TaskManager.instance.EnqueueTask("SaveLoadGame", async () =>
            {
                try
                {
                    // The same steps as the game's own Continue button.
                    var info = found.target;
                    var map = City.Sys<MapMetadataSystem>();
                    map.mapName = info.mapName;
                    map.prefabReferences = info.prefabReferences;
                    City.Sys<Game.Prefabs.Modes.GameModeSystem>().overrideMode = info.gameMode;
                    if (!await GameManager.instance.Load(Game.GameMode.Game, Colossal.Serialization.Entities.Purpose.LoadGame, found)) throw new Exception("the game could not load it");
                    Chat.Note($"Loaded \"{name}\".", "fee");
                }
                catch (Exception e) { Mod.log.Error(e, "restore backup"); Chat.Note("The backup was not loaded: " + e.Message); }
                finally { Pairing.ResumeWork(); }
            }, 1);
        }

        private const int kMaxSaves = 20;
        private static int s_Saves;

        /// <summary>A save that the agent asked for. Limited, so it cannot fill the disk.</summary>
        public static Task<string> SaveForAgent(string name)
        {
            lock (s_Lock)
            {
                if (s_Saves >= kMaxSaves) throw new ToolError($"The agent may make {kMaxSaves} saves per game start. Ask the player to save.");
                if (s_Watch.Elapsed.TotalSeconds - s_LastSave < 30) throw new ToolError("Wait 30 seconds between saves.");
                s_Saves++;
                s_LastSave = s_Watch.Elapsed.TotalSeconds;
            }
            return Save(name);
        }

        /// <summary>A save of this name is on disk. Main thread.</summary>
        public static bool ExistsNow(string name)
        {
            var db = AssetDatabase.user;
            return db.Exists<PackageAsset>(SaveHelpers.GetAssetDataPath<SaveGameMetadata>(db, name), out _);
        }

        public static async Task<string> Save(string name)
        {
            var clean = name.ToCharArray();
            for (int i = 0; i < clean.Length; i++)
                if (clean[i] < ' ' || "\\/:*?\"<>|".IndexOf(clean[i]) >= 0 || Array.IndexOf(System.IO.Path.GetInvalidFileNameChars(), clean[i]) >= 0) clean[i] = '_';
            name = new string(clean).Trim().Trim('.', ' ');
            if (name.Length == 0 || name.Length > 100) throw new ToolError("The save name must have 1 to 100 characters.");
            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) throw new ToolError("Windows reserves this name. Choose another one.");
            var started = await MainThreadSystem.City(() =>
            {
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = Colossal.TaskManager.instance.EnqueueTask("SaveLoadGame", async () =>
                {
                    try
                    {
                        var db = AssetDatabase.user;
                        if (db.Exists<PackageAsset>(SaveHelpers.GetAssetDataPath<SaveGameMetadata>(db, name), out _))
                            throw new ToolError($"A save named \"{name}\" already exists. Choose another name.");
                        var info = City.Sys<MenuUISystem>().GetSaveInfo(false);
                        done.TrySetResult(await GameManager.instance.Save(name, info, db, (ScreenCaptureHelper.AsyncRequest)null));
                    }
                    catch (Exception e) { done.TrySetException(e); }
                }, 1);
                return done;
            });
            if (await Task.WhenAny(started.Task, Task.Delay(180000)) != started.Task) throw new ToolError("The save did not finish in 3 minutes.");
            if (!await started.Task) throw new ToolError("The game reported that the save failed.");
            return name;
        }
    }
}
