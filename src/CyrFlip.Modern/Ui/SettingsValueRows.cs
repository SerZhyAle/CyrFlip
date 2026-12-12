#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CyrFlip.Modern.Host;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    /// <summary>What one row of a settings list shows: the caption, its value in an ink of its own, an optional switch and
    /// the row's buttons (CYRFLP-0182).</summary>
    internal sealed class ValueRowState
    {
        internal ValueRowState(string caption, string value, Tone tone)
        {
            Caption = caption ?? "";
            Value = value ?? "";
            Tone = tone;
        }

        internal string Caption { get; }

        /// <summary>The chord or the state the row is about. It is said here once - never again in a caption or a button.</summary>
        internal string Value { get; }

        /// <summary>The ink of <see cref="Value"/>: Info for a value in force, Neutral (muted) for one that is off or not set.</summary>
        internal Tone Tone { get; }

        /// <summary>The value is a chord: it keeps its left-to-right order in a right-to-left language.</summary>
        internal bool LtrValue { get; init; }

        /// <summary>The muted line under the row; empty draws none.</summary>
        internal string Detail { get; init; } = "";

        /// <summary>The state of the row's own switch; null for a row without one.</summary>
        internal bool? On { get; init; }

        /// <summary>Flips the switch and refreshes the page. The page may refuse, so the box shows what the refresh reads.</summary>
        internal Func<CommandContext, Task>? Toggle { get; init; }

        internal IReadOnlyList<KitCommand> Commands { get; init; } = Array.Empty<KitCommand>();
    }

    /// <summary>
    /// The rows of the settings lists - hotkeys, conversions, translation directions, language shortcuts, traffic-light
    /// targets. The kit keeps a row's first descriptor across a refresh and its <c>ActionSetting</c> has neither a value nor a
    /// drawn switch, so the state lives here: <c>DynamicRows</c> runs before the rows are re-read, stores the new state under
    /// the row id, and the kept row reads it.
    /// </summary>
    internal sealed class ValueRows
    {
        private readonly Dictionary<string, ValueRowState> _latest = new Dictionary<string, ValueRowState>(StringComparer.Ordinal);

        /// <summary>Call it from <c>DynamicRows</c>, once per row and refresh. The setting has no caption of its own: the row
        /// draws the live one.</summary>
        internal SettingBase Row(string id, ValueRowState state)
        {
            _latest[id] = state;
            return new CustomValueSetting<ValueRowState>(id, "")
            {
                Apply = ApplyMode.AtOnce,
                Read = () => _latest[id],
                Create = slot => new ValueRowView(slot),
            };
        }
    }
}
#endif
