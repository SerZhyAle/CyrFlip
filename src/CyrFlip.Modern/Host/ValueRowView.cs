#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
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
        /// <summary>The narrowest a value is wrapped to so that the row's buttons stay on one line.</summary>
        private const double ValueMinimum = 110.0;

        private readonly IValueSlot<ValueRowState> _slot;
        private readonly TextBlock _caption = Text("Theme.TextPrimary", "Metric.Text");
        private readonly KitGlyph _mark = new KitGlyph { VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _markGap = Gap("Metric.Gap");
        private readonly Border _separator = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 4), IsHitTestVisible = false };
        private readonly CheckBox _switch = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _captionGap = Gap("Metric.Gutter");
        private readonly Grid _line = new Grid { VerticalAlignment = VerticalAlignment.Center };
        private readonly ColumnDefinition _valueColumn = new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "CyrFlipRowValue" };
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
            for (int i = 0; i < 4; i++) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _switch.SetResourceReference(StyleProperty, "Kit.CheckBox");
            AutomationProperties.SetAutomationId(_switch, "enabled");
            _switch.Click += OnSwitch;

            for (int i = 0; i < 2; i++) _line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _line.ColumnDefinitions.Add(_valueColumn);
            _line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _value.HorizontalAlignment = HorizontalAlignment.Left;
            Place(_line, _value, 0, 0);
            Place(_line, _valueGap, 0, 1);
            Place(_line, _buttons, 0, 2);

            _mark.SetResourceReference(KitGlyph.SideProperty, "Metric.Glyph");
            ProbeHint.SetAllow(_mark, ProbeAllow.Decorative);
            var captionHost = new DockPanel();
            DockPanel.SetDock(_mark, Dock.Left);
            DockPanel.SetDock(_markGap, Dock.Left);
            captionHost.Children.Add(_mark);
            captionHost.Children.Add(_markGap);
            captionHost.Children.Add(_caption);
            Place(this, captionHost, 0, 0);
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
            _separator.SetResourceReference(Border.BackgroundProperty, "Theme.BorderDim");
            Place(this, _separator, 3, 0);
            SetColumnSpan(_separator, 3);

            _slot.Changed += (_, _) => Show();
            Show();
        }

        protected override Size MeasureOverride(Size constraint)
        {
            double share = constraint.Width * CaptionShare;
            bool beside = false;
            if (!double.IsInfinity(constraint.Width))
            {
                _caption.MaxWidth = _switch.MaxWidth = share;
                double widest = WidestButton();
                // A caption column that leaves a whole button no room sends the line below it as well (CYRFLP-0362).
                bool narrow = constraint.Width - share < LineMinimum
                    || constraint.Width - CaptionWidth() - _captionGap.DesiredSize.Width < widest;
                SetRow(_line, narrow ? 1 : 0);
                SetColumn(_line, narrow ? 0 : 2);
                SetColumnSpan(_line, narrow ? 3 : 1);
                _captionGap.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
                if (narrow) _value.MaxWidth = share;
                else beside = true;
                PlaceButtons(narrow ? constraint.Width : constraint.Width - CaptionWidth() - _captionGap.DesiredSize.Width, widest);
            }
            Size size = base.MeasureOverride(constraint);
            if (beside)
            {
                // Set only on a change: the new width brings one more layout pass, which then finds it in place.
                double value = ValueWidth(constraint.Width, share);
                if (Math.Abs(value - _value.MaxWidth) > 0.5 || double.IsInfinity(_value.MaxWidth)) _value.MaxWidth = value;
            }
            return size;
        }

        /// <summary>A long value wraps before the buttons do: a second line of buttons doubles the row's height
        /// (CYRFLP-0360). Where even a narrow value leaves them no room, the value keeps its share and they wrap.</summary>
        private double ValueWidth(double width, double share)
        {
            double buttons = 0;
            foreach (UIElement child in _buttons.Children) buttons += child.DesiredSize.Width;
            if (buttons <= 0 || Grid.GetRow(_buttons) == 1) return share;
            double left = width - CaptionWidth() - _captionGap.DesiredSize.Width - _valueGap.DesiredSize.Width - buttons;
            return left >= ValueMinimum ? Math.Min(share, left) : share;
        }

        /// <summary>The caption column is shared with the other rows, so it may be wider than this row's own caption.</summary>
        private double CaptionWidth()
        {
            FrameworkElement caption = _switch.Visibility == Visibility.Visible ? _switch : _caption;
            return Math.Max(caption.DesiredSize.Width, ColumnDefinitions[0].ActualWidth);
        }

        private double WidestButton()
        {
            double widest = 0;
            foreach (Button button in _drawn) widest = Math.Max(widest, ((WholeButton)button).NaturalWidth);
            return widest;
        }

        /// <summary>A button wider than what the value column leaves would be cut at the row's edge: the buttons then
        /// take the line under the value (CYRFLP-0362).</summary>
        private void PlaceButtons(double lineWidth, double widest)
        {
            double value = _value.Visibility == Visibility.Visible
                ? Math.Max(Math.Min(ValueMinimum, _value.DesiredSize.Width), _valueColumn.ActualWidth)
                : 0;
            bool under = value > 0 && lineWidth - value - _valueGap.DesiredSize.Width < widest;
            SetRow(_buttons, under ? 1 : 0);
            SetColumn(_buttons, under ? 0 : 2);
            SetColumnSpan(_buttons, under ? 3 : 1);
        }

        private void Show()
        {
            ValueRowState state = _slot.Value;
            if (state == null) return;
            bool enabled = _slot.IsEnabled;

            bool hasSwitch = state.On.HasValue && state.Toggle != null;
            string captionInk = !enabled ? "Theme.TextDisabled" : state.Dimmed ? "Theme.TextMuted" : "Theme.TextPrimary";
            _switch.Visibility = hasSwitch ? Visibility.Visible : Visibility.Collapsed;
            _caption.Visibility = hasSwitch ? Visibility.Collapsed : Visibility.Visible;
            if (hasSwitch)
            {
                // A text block, not a string: a caption may hold "_", which a string content would read as an access key.
                if (_switch.Content is not TextBlock label)
                {
                    label = new TextBlock { TextWrapping = TextWrapping.Wrap };
                    _switch.Content = label;
                }
                label.Text = state.Caption;
                label.SetResourceReference(TextBlock.ForegroundProperty, captionInk);
                if (!_switching) _switch.IsChecked = state.On;
                AutomationProperties.SetName(_switch, state.Value.Length > 0 ? state.Caption + ", " + state.Value : state.Caption);
            }
            _mark.GlyphId = state.Glyph;
            _mark.Visibility = _markGap.Visibility = state.Glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _separator.Visibility = state.Separated ? Visibility.Visible : Visibility.Collapsed;
            _caption.Text = state.Caption;
            _caption.SetResourceReference(TextBlock.ForegroundProperty, captionInk);

            bool hasValue = state.Value.Length > 0;
            _value.Text = state.Value;
            _value.Visibility = hasValue ? Visibility.Visible : Visibility.Collapsed;
            _valueColumn.SharedSizeGroup = hasValue ? "CyrFlipRowValue" : null;
            _valueColumn.Width = hasValue ? GridLength.Auto : new GridLength(0);
            _value.SetResourceReference(TextBlock.ForegroundProperty, enabled ? InkOf(state.Tone) : "Theme.TextDisabled");
            if (state.LtrValue) _value.FlowDirection = FlowDirection.LeftToRight;
            else _value.ClearValue(FlowDirectionProperty);
            _valueGap.Visibility = hasValue && state.Commands.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            bool hasDetail = state.Detail.Length > 0;
            bool hasDetailLink = state.DetailLink != null;
            _detail.Inlines.Clear();
            if (hasDetail) _detail.Inlines.Add(new Run(state.Detail));
            if (hasDetailLink)
            {
                if (hasDetail) _detail.Inlines.Add(new Run("  "));
                KitCommand linkCommand = state.DetailLink!;
                string plainLink = KitText.PlainText(linkCommand.Caption);
                var link = new Hyperlink(new Run(plainLink))
                {
                    TextDecorations = TextDecorations.Underline,
                    IsEnabled = enabled,
                };
                link.SetResourceReference(TextElement.ForegroundProperty, enabled ? "Theme.Accent" : "Theme.TextDisabled");
                AutomationProperties.SetAutomationId(link, linkCommand.Id);
                AutomationProperties.SetName(link, plainLink);
                bool linkRunning = false;
                link.Click += async (_, _) =>
                {
                    if (linkRunning) return;
                    linkRunning = true;
                    try { await Run(_slot.Value?.DetailLink?.Run); }
                    finally { linkRunning = false; }
                };
                _detail.Inlines.Add(link);
            }
            _detail.Visibility = (hasDetail || hasDetailLink) ? Visibility.Visible : Visibility.Collapsed;
            _detailIndent.Visibility = hasSwitch ? Visibility.Visible : Visibility.Collapsed; // under the caption, not the box

            if (state.ToolTip.Length > 0)
            {
                ToolTip = state.ToolTip;
                // A transparent brush lets WPF raise the tooltip across empty gaps between caption and buttons.
                Background = System.Windows.Media.Brushes.Transparent;
            }
            else
            {
                ClearValue(ToolTipProperty);
                ClearValue(BackgroundProperty);
            }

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

            var button = new WholeButton { Content = content, VerticalAlignment = VerticalAlignment.Center };
            button.SetResourceReference(StyleProperty, bare ? "Shell.HelpMark" : "Kit.RowButton");
            if (bare) button.ToolTip = plain;
            AutomationProperties.SetAutomationId(button, command.Id);
            AutomationProperties.SetName(button, plain);

            bool running = false;
            button.Click += async (_, _) =>
            {
                // Read at click time: a refresh may have handed this button a newer command or choice list.
                if (running || index >= _commands.Count) return;
                IReadOnlyList<ValueRowOption>? options = _slot.Value?.Options;
                if (options != null && options.Count > 0 && _commands[index].Id == "edit")
                {
                    OpenOptionsMenu(button, options);
                    return;
                }
                running = true;
                try { await Run(_commands[index].Run); }
                finally { running = false; }
            };
            return button;
        }

        private void OpenOptionsMenu(Button anchor, IReadOnlyList<ValueRowOption> options)
        {
            var menu = new ContextMenu
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom,
            };
            foreach (ValueRowOption option in options)
            {
                ValueRowOption chosen = option;
                var item = new MenuItem { Header = chosen.Caption, IsChecked = chosen.Selected };
                item.Click += async (_, _) => await Run(chosen.Select);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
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

        /// <summary>Remembers the width its content asks for: <see cref="UIElement.DesiredSize"/> is cut down to the room
        /// it was offered, which hides exactly the case where the button does not fit.</summary>
        private sealed class WholeButton : Button
        {
            internal double NaturalWidth { get; private set; }

            protected override Size MeasureOverride(Size constraint)
            {
                Size size = base.MeasureOverride(new Size(double.PositiveInfinity, constraint.Height));
                NaturalWidth = size.Width + Margin.Left + Margin.Right;
                return size;
            }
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
