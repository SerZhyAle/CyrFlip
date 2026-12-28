#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CyrFlip.Modern.Host;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    /// <summary>One choice offered from a row's edit menu (for example the mouse chord's six fixed choices).</summary>
    internal sealed class ValueRowOption
    {
        internal ValueRowOption(string caption, bool selected, Func<CommandContext, Task> select)
        {
            Caption = caption ?? "";
            Selected = selected;
            Select = select ?? throw new ArgumentNullException(nameof(select));
        }

        internal string Caption { get; }
        internal bool Selected { get; }
        internal Func<CommandContext, Task> Select { get; }
    }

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

        /// <summary>The vocabulary glyph before the caption; empty draws none.</summary>
        internal string Glyph { get; init; } = "";

        /// <summary>A hairline under the row, for a list whose entries run to several lines.</summary>
        internal bool Separated { get; init; }

        /// <summary>The chord or the state the row is about. It is said here once - never again in a caption or a button.</summary>
        internal string Value { get; }

        /// <summary>The ink of <see cref="Value"/>: Info for a value in force, Neutral (muted) for one that is off or not set.</summary>
        internal Tone Tone { get; }

        /// <summary>The value is a chord: it keeps its left-to-right order in a right-to-left language.</summary>
        internal bool LtrValue { get; init; }

        /// <summary>Dims the caption to the muted ink while the row is inactive (for example, its module or master switch is off).</summary>
        internal bool Dimmed { get; init; }

        /// <summary>The muted line under the row; empty draws none.</summary>
        internal string Detail { get; init; } = "";

        /// <summary>Optional small link drawn inline right after <see cref="Detail"/> on the line under the row.</summary>
        internal KitCommand? DetailLink { get; init; }

        /// <summary>Hover tooltip for the row (used for technical ids kept out of view); empty clears it.</summary>
        internal string ToolTip { get; init; } = "";

        /// <summary>The state of the row's own switch; null for a row without one.</summary>
        internal bool? On { get; init; }

        /// <summary>Flips the switch and refreshes the page. The page may refuse, so the box shows what the refresh reads.</summary>
        internal Func<CommandContext, Task>? Toggle { get; init; }

        internal IReadOnlyList<KitCommand> Commands { get; init; } = Array.Empty<KitCommand>();

        /// <summary>Optional menu choices opened by the row's <c>edit</c> button instead of running its command directly.</summary>
        internal IReadOnlyList<ValueRowOption>? Options { get; init; }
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
