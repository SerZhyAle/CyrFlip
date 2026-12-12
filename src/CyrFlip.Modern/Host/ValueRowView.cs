#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Glyphs;
using Sza.UiKit.Host;
using Sza.UiKit.Model;
using Sza.UiKit.Probe;
using Sza.UiKit.Shell;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// The drawing of one <see cref="ValueRowState"/>: the caption (beside its check box when the row has a switch), the value
    /// in the ink of its tone, the buttons, and a muted line underneath. Every style, colour and size is a kit resource, and
    /// the caption shares the kit's own caption column, so the row lines up with the kit rows around it.
    /// </summary>
    internal sealed class ValueRowView : Grid
    {
        /// <summary>The kit gives a caption at most this share of the page before it wraps.</summary>
        private const double CaptionShare = 0.4;
        /// <summary>The least the value and the buttons need beside the caption; below it they go on a line of their own.</summary>
        private const double LineMinimum = 160.0;

        private readonly IValueSlot<ValueRowState> _slot;
        private readonly TextBlock _caption = Text("Theme.TextPrimary", "Metric.Text");
        private readonly CheckBox _switch = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _captionGap = Gap("Metric.Gutter");
        private readonly Grid _line = new Grid { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _value = Text("Theme.TextMuted", "Metric.Text");
        private readonly Border _valueGap = Gap("Metric.Gutter");
        private readonly WrapPanel _buttons = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _detail = Text("Theme.TextMuted", "Metric.TextSmall");
        private readonly Border _detailIndent = Gap("Metric.RowIndent");
        private readonly List<Button> _drawn = new List<Button>();
        private IReadOnlyList<KitCommand> _commands = Array.Empty<KitCommand>();
        private bool _switching;

        internal ValueRowView(IValueSlot<ValueRowState> slot)
        {
            _slot = slot ?? throw new ArgumentNullException(nameof(slot));
            HorizontalAlignment = HorizontalAlignment.Left;
            _detail.HorizontalAlignment = HorizontalAlignment.Left;
            _detail.SetResourceReference(MaxWidthProperty, "Metric.RowMaxWidth");

            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "RowCaption" });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 3; i++) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _switch.SetResourceReference(StyleProperty, "Kit.CheckBox");
            AutomationProperties.SetAutomationId(_switch, "enabled");
            _switch.Click += OnSwitch;

            _line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "CyrFlipRowValue" });
            _line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _value.HorizontalAlignment = HorizontalAlignment.Left;
            Place(_line, _value, 0, 0);
            Place(_line, _valueGap, 0, 1);
            Place(_line, _buttons, 0, 2);

            Place(this, _caption, 0, 0);
            Place(this, _switch, 0, 0);
            Place(this, _captionGap, 0, 1);
            Place(this, _line, 0, 2);
            var under = new Grid();
            under.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            under.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Place(under, _detailIndent, 0, 0);
            Place(under, _detail, 0, 1);
            Place(this, under, 2, 0);
            SetColumnSpan(under, 3);

            _slot.Changed += (_, _) => Show();
            Show();
        }

        protected override Size MeasureOverride(Size constraint)
        {
            if (!double.IsInfinity(constraint.Width))
            {
                double share = constraint.Width * CaptionShare;
                _caption.MaxWidth = _switch.MaxWidth = _value.MaxWidth = share;
                bool narrow = constraint.Width - share < LineMinimum;
                SetRow(_line, narrow ? 1 : 0);
                SetColumn(_line, narrow ? 0 : 2);
                SetColumnSpan(_line, narrow ? 3 : 1);
                _captionGap.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            }
            return base.MeasureOverride(constraint);
        }

        private void Show()
        {
            ValueRowState state = _slot.Value;
            if (state == null) return;
            bool enabled = _slot.IsEnabled;

            bool hasSwitch = state.On.HasValue && state.Toggle != null;
            _switch.Visibility = hasSwitch ? Visibility.Visible : Visibility.Collapsed;
            _caption.Visibility = hasSwitch ? Visibility.Collapsed : Visibility.Visible;
            if (hasSwitch)
            {
                // A text block, not a string: a caption may hold "_", which a string content would read as an access key.
                if (_switch.Content is TextBlock label) label.Text = state.Caption;
                else _switch.Content = new TextBlock { Text = state.Caption, TextWrapping = TextWrapping.Wrap };
                if (!_switching) _switch.IsChecked = state.On;
                AutomationProperties.SetName(_switch, state.Value.Length > 0 ? state.Caption + ", " + state.Value : state.Caption);
            }
            _caption.Text = state.Caption;
            _caption.SetResourceReference(TextBlock.ForegroundProperty, enabled ? "Theme.TextPrimary" : "Theme.TextDisabled");

            _value.Text = state.Value;
            _value.SetResourceReference(TextBlock.ForegroundProperty, enabled ? InkOf(state.Tone) : "Theme.TextDisabled");
            if (state.LtrValue) _value.FlowDirection = FlowDirection.LeftToRight;
            else _value.ClearValue(FlowDirectionProperty);
            _valueGap.Visibility = state.Value.Length > 0 && state.Commands.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            _detail.Text = state.Detail;
            _detail.Visibility = state.Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _detailIndent.Visibility = hasSwitch ? Visibility.Visible : Visibility.Collapsed; // under the caption, not the box

            ShowCommands(state.Commands);
        }

        /// <summary>A plain value takes the accent: CyrFlip's info ink is an amber one can hardly tell from its warning.</summary>
        private static string InkOf(Tone tone) => tone switch
        {
            Tone.Ok => "Theme.SuccessInk",
            Tone.Info => "Theme.Accent",
            Tone.Warning => "Theme.WarningInk",
            Tone.Danger => "Theme.DangerInk",
            _ => "Theme.TextMuted",
        };

        /// <summary>The same buttons keep their elements, and the keyboard focus on them, and only get the new commands.</summary>
        private void ShowCommands(IReadOnlyList<KitCommand> commands)
        {
            bool same = commands.Count == _commands.Count && _drawn.Count == commands.Count
                && commands.Zip(_commands, (a, b) => a.Id == b.Id && a.Caption == b.Caption && a.Glyph == b.Glyph
                    && a.HideCaption == b.HideCaption && a.Rank == b.Rank).All(equal => equal);
            _commands = commands;
            if (!same)
            {
                _buttons.Children.Clear();
                _drawn.Clear();
                for (int i = 0; i < commands.Count; i++)
                {
                    if (i > 0) _buttons.Children.Add(Gap("Metric.Gap"));
                    Button button = ButtonFor(commands[i], i);
                    _drawn.Add(button);
                    _buttons.Children.Add(button);
                }
            }
            CommandContext context = Context();
            for (int i = 0; i < commands.Count; i++)
                _drawn[i].IsEnabled = commands[i].CanRun == null || commands[i].CanRun(context);
        }

        /// <summary>The button the kit draws for a row command: its glyph and caption, or the glyph alone with the caption as
        /// the tooltip.</summary>
        private Button ButtonFor(KitCommand command, int index)
        {
            bool hasGlyph = !string.IsNullOrEmpty(command.Glyph);
            bool bare = command.HideCaption && hasGlyph;
            string plain = KitText.PlainText(command.Caption);

            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (hasGlyph)
            {
                var glyph = new KitGlyph { GlyphId = command.Glyph, VerticalAlignment = VerticalAlignment.Center };
                glyph.SetResourceReference(KitGlyph.SideProperty, "Metric.Glyph");
                ProbeHint.SetAllow(glyph, ProbeAllow.Decorative);
                content.Children.Add(glyph);
                if (!bare) content.Children.Add(Gap("Metric.Gap"));
            }
            if (!bare)
                content.Children.Add(new AccessText { Text = KitText.ToAccessText(command.Caption), VerticalAlignment = VerticalAlignment.Center });

            var button = new Button { Content = content, VerticalAlignment = VerticalAlignment.Center };
            button.SetResourceReference(StyleProperty, bare ? "Shell.HelpMark" : "Kit.RowButton");
            if (bare) button.ToolTip = plain;
            AutomationProperties.SetAutomationId(button, command.Id);
            AutomationProperties.SetName(button, plain);

            bool running = false;
            button.Click += async (_, _) =>
            {
                // Read at click time: a refresh may have handed this button a newer command.
                if (running || index >= _commands.Count) return;
                running = true;
                try { await Run(_commands[index].Run); }
                finally { running = false; }
            };
            return button;
        }

        private async void OnSwitch(object sender, RoutedEventArgs e)
        {
            if (_switching) return;
            _switching = true;
            try { await Run(_slot.Value?.Toggle); }
            finally
            {
                _switching = false;
                Show(); // the page may have refused: a chord that is taken leaves the row off
            }
        }

        private async Task Run(Func<CommandContext, Task>? action)
        {
            if (action == null) return;
            try { await action(Context()); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Trace.TraceWarning("Settings row command failed: " + ex.GetType().Name);
                string? message = KitApp.Host?.Strings?.CommandFailed;
                if (!string.IsNullOrEmpty(message)) _slot.Session?.Notify(message, Tone.Danger);
            }
        }

        private CommandContext Context() => new CommandContext(null!, null!, _slot.Session);

        private static void Place(Grid grid, UIElement element, int row, int column)
        {
            SetRow(element, row);
            SetColumn(element, column);
            grid.Children.Add(element);
        }

        private static TextBlock Text(string ink, string size)
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.ForegroundProperty, ink);
            text.SetResourceReference(TextBlock.FontSizeProperty, size);
            return text;
        }

        private static Border Gap(string metric)
        {
            var gap = new Border { IsHitTestVisible = false };
            gap.SetResourceReference(WidthProperty, metric);
            return gap;
        }
    }
}
#endif
