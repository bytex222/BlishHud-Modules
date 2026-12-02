using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Blish_HUD.Settings;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// Whole-number slider settings that remember their default, which Blish HUD doesn't keep, so
    /// <see cref="SettingsWithValuesView"/> can give them a Default button; and their step, for sliders that only take
    /// every so many values.
    /// </summary>
    internal static class SliderSettings
    {
        private static readonly ConditionalWeakTable<SettingEntry<int>, object> Defaults = new ConditionalWeakTable<SettingEntry<int>, object>();
        private static readonly ConditionalWeakTable<SettingEntry<int>, object> Steps = new ConditionalWeakTable<SettingEntry<int>, object>();

        /// <summary>
        /// Defines a whole-number setting shown as a slider from <paramref name="min"/> to <paramref name="max"/>,
        /// taking only <paramref name="min"/> plus whole <paramref name="step"/>s. A value saved off the steps is moved
        /// to the nearest one.
        /// </summary>
        public static SettingEntry<int> DefineSlider(this SettingCollection settings, string key, int defaultValue,
            Func<string> displayName, Func<string> description, int min, int max, int step = 1)
        {
            var entry = settings.DefineSetting(key, defaultValue, displayName, description);
            entry.SetRange(min, max);
            Defaults.Remove(entry);
            Defaults.Add(entry, defaultValue);
            Steps.Remove(entry);
            if (step > 1)
            {
                Steps.Add(entry, step);
                int snapped = Snap(entry, entry.Value);
                if (snapped != entry.Value) entry.Value = snapped;
            }
            return entry;
        }

        /// <summary>The default the setting was defined with, or null if it wasn't defined by <see cref="DefineSlider"/>.</summary>
        public static int? DefaultOf(SettingEntry<int> entry) => Defaults.TryGetValue(entry, out object value) ? (int)value : (int?)null;

        /// <summary>The setting's step: 1 unless <see cref="DefineSlider"/> gave it one.</summary>
        public static int StepOf(SettingEntry<int> entry) => Steps.TryGetValue(entry, out object value) ? (int)value : 1;

        /// <summary>The value on the setting's steps nearest <paramref name="value"/>, within its range.</summary>
        public static int Snap(SettingEntry<int> entry, int value)
        {
            int step = StepOf(entry);
            var range = entry.GetComplianceRequisite().OfType<IntRangeRangeComplianceRequisite>().FirstOrDefault();
            bool hasRange = range.MaxValue > range.MinValue;
            int min = hasRange ? range.MinValue : int.MinValue, max = hasRange ? range.MaxValue : int.MaxValue;
            if (step > 1)
            {
                long from = hasRange ? min : 0;
                value = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, from + (long)Math.Round((value - from) / (double)step, MidpointRounding.AwayFromZero) * step));
                // The last step that fits, if rounding went past the top.
                if (hasRange && value > max) value -= step;
            }
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
