using System;
using System.Collections.Generic;
using Colossal.Localization;
using Game.Modding;
using Game.SceneFlow;

namespace CityMcp
{
    /// <summary>
    /// The mod's page in the game's own Options menu. Each public property is one line on it. The values live in config.json (Config) and
    /// nowhere else, so the page and the file never disagree.
    /// </summary>
    public sealed class OptionsPage : ModSetting
    {
        private OptionsPage(IMod mod) : base(mod) { }

        /// <summary>Off: prompts need no Subcontracting Office. Read a few times per second by Office.Tick, so it counts at once.</summary>
        public bool OfficeRequired { get => Mod.config.officeRequired; set => Mod.config.officeRequired = value; }

        public override void SetDefaults() => OfficeRequired = new Config().officeRequired;

        /// <summary>The game calls this after each change on the page. Its own settings files are not used.</summary>
        public override void ApplyAndSave()
        {
            Apply();
            Mod.config.Save();
        }

        /// <summary>Null when the page could not be made: the mod works without it, and config.json still has the setting.</summary>
        public static OptionsPage Add(IMod mod)
        {
            try
            {
                var page = new OptionsPage(mod);
                var words = new Dictionary<string, string>
                {
                    [page.GetSettingsLocaleID()] = "Subcontractor",
                    [page.GetOptionLabelLocaleID(nameof(OfficeRequired))] = "Require a " + Contract.OfficeName,
                    [page.GetOptionDescLocaleID(nameof(OfficeRequired))] = "On: the agent takes new prompts only while the city has a working " + Contract.OfficeName + ". Off: it works in every city from the start, without the office. You can still build one."
                };
                var lm = GameManager.instance.localizationManager;
                foreach (var locale in lm.GetSupportedLocales()) lm.AddSource(locale, new MemorySource(words)); // English for all, until there are translations
                page.RegisterInOptionsUI();
                return page;
            }
            catch (Exception e) { Mod.log.Warn("No page in the game's Options menu: " + e.Message); return null; }
        }
    }
}
