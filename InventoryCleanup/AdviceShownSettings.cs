using System;
using System.Collections.Generic;
using System.Linq;
using Blish_HUD.Settings;
using Bytex.InventoryCleanup.Advice;
using Bytex.ModuleShared;

namespace Bytex.InventoryCleanup
{
    /// <summary>
    /// A checkbox for each advice: whether an overlay (or the Search) marks items with it. Shown in a collapsible
    /// Advice Shown group, shut at first.
    /// </summary>
    internal sealed class AdviceShownSettings
    {
        private readonly string _prefix;
        private readonly (AdviceKind advice, SettingEntry<bool> entry)[] _entries;

        /// <param name="prefix">Starts each setting's key: "{prefix}Show{advice}".</param>
        /// <param name="description">Each checkbox's tooltip, from the advice's label.</param>
        public AdviceShownSettings(SettingCollection settings, string prefix, IEnumerable<AdviceKind> kinds, Func<AdviceKind, bool> shownAtFirst,
            Func<string, string> description)
        {
            _prefix = prefix;
            _entries = kinds.Select(advice =>
            {
                string label = Advices.Label(advice);
                return (advice, settings.DefineSetting($"{prefix}Show{advice}", shownAtFirst(advice), () => label, () => description(label)));
            }).ToArray();

            // Open or Use was split into Open and Use: each starts as the player had it (once).
            var migrated = settings.DefineSetting($"{prefix}AdviceSplitMigrated", false, () => "", () => "");
            if (!migrated.Value)
            {
                var old = settings.DefineSetting($"{prefix}ShowOpenOrUse", shownAtFirst(AdviceKind.Open), () => "", () => "");
                Set(AdviceKind.Open, old.Value);
                Set(AdviceKind.Use, old.Value);
                migrated.Value = true;
            }
        }

        public IEnumerable<SettingEntry<bool>> Entries => _entries.Select(e => e.entry);

        /// <summary>The advice whose checkbox is off.</summary>
        public AdviceSet Hidden()
        {
            var hidden = AdviceSet.None;
            foreach (var (advice, entry) in _entries)
                if (!entry.Value) hidden = hidden.With(advice);
            return hidden;
        }

        /// <summary>Sets one advice's checkbox, if it has one.</summary>
        public void Set(AdviceKind advice, bool shown)
        {
            foreach (var (a, entry) in _entries)
                if (a == advice) entry.Value = shown;
        }

        /// <summary>The checkboxes as a collapsible group, shut the first time it's shown.</summary>
        public SettingsGroup Group() => new SettingsGroup($"{_prefix}AdviceShown", "Advice Shown", Entries);
    }
}
