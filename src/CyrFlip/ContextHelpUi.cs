using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace CyrFlip
{
    internal static class ContextHelpUi
    {
        private static readonly ConditionalWeakTable<Form, Button> Buttons = new ConditionalWeakTable<Form, Button>();

        private static readonly ConditionalWeakTable<Button, ToolTip> Tips = new ConditionalWeakTable<Button, ToolTip>();

        internal static void RefreshLanguage(ThemedForm form)
        {
            if (!Buttons.TryGetValue(form, out Button? button)) return;
            button.AccessibleName = Localization.Translate(form.HelpLanguage, "Help (F1)");
            if (Tips.TryGetValue(button, out ToolTip? tips)) tips.SetToolTip(button, button.AccessibleName);
        }

        internal static Button Button(Form form)
        {
            string language = form is ThemedForm themed ? themed.HelpLanguage : ContextHelp.ApplicationLanguage();
            // The history strip is keyboard driven and has no other child control: a selectable button there takes
            // the focus on show and after an edit, and Enter opens help instead of the entry (CYRFLP-0426).
            bool focusable = !(form is ClipboardHistoryWindow);
            Button button = focusable ? new Button() : new UnfocusableButton();
            button.Name = "contextHelp"; button.Size = new Size(44, 44); button.AutoSize = false; button.TabStop = focusable;
            button.Margin = Padding.Empty; button.AccessibleName = Localization.Translate(language, "Help (F1)"); button.UseMnemonic = false;
            ButtonGlyphs.Attach(button, AppGlyphs.Help);
            var tips = new ToolTip { ShowAlways = true };
            Tips.Add(button, tips);
            tips.SetToolTip(button, button.AccessibleName);
            button.Disposed += (_, _) => tips.Dispose();
            button.Click += (_, _) => { if (!(form is ScreenshotToolbar)) ContextHelp.Open(form); };
            return button;
        }

        /// <summary>Clickable, but never takes the keyboard focus; F1 is its key.</summary>
        private sealed class UnfocusableButton : Button
        {
            public UnfocusableButton() => SetStyle(ControlStyles.Selectable, false);
        }

        // The strip's and symbols palette's buttons follow their own header / size profile (CYRFLP-0370, CYRFLP-0394).
        private static int EdgeFor(Form form)
            => form is ClipboardHistoryWindow strip ? strip.HelpButtonEdge
             : form is SymbolsWindow symbols ? symbols.HelpButtonEdge
             : form is QuickNotesWindow quick ? quick.HelpButtonEdge
             : Math.Max(44, (int)Math.Round(44.0 * ControlDpi.Authored(form) / 96));

        /// <summary>Resizes the help button of a form already carrying one, after its geometry changed.</summary>
        internal static void Refit(Form form)
        {
            if (!Buttons.TryGetValue(form, out Button? button)) return;
            int edge = EdgeFor(form);
            button.Size = new Size(edge, edge);
            if (ReferenceEquals(button.Parent, form)) PlaceButton(form, button);
        }

        private static void PlaceButton(Form form, Button button)
        {
            button.Location = new Point(form.RightToLeft == RightToLeft.Yes && !form.RightToLeftLayout ? 0 : Math.Max(0, form.ClientSize.Width - button.Width), 0);
            button.BringToFront();
        }

        internal static void Attach(Form form)
        {
            if (Buttons.TryGetValue(form, out _) || form is SettingsForm || form is ScreenshotToolbar || form is TrafficLightWindow) return;
            ContextHelp.Surface? row = ContextHelp.Inventory.surfaces.FirstOrDefault(s => s.type == form.GetType().FullName);
            if (row == null || row.form == "none") return;
            Button button = Button(form);
            Buttons.Add(form, button);
            int edge = EdgeFor(form);
            button.Size = new Size(edge, edge);
            if (form is QuickNotesWindow notes)
            {
                notes.AttachHelpButton(button);
                return;
            }
            if (form is SymbolsWindow symbols)
            {
                symbols.AttachHelpButton(button);
                return;
            }
            if (form is TranslationResultWindow translation)
            {
                translation.AttachHelpButton(button);
                return;
            }
            TableLayoutPanel? table = form.Controls.OfType<TableLayoutPanel>().FirstOrDefault();
            if (row.form != "layer" && table != null)
            {
                table.SuspendLayout();
                int column = table.ColumnCount;
                while (table.ColumnStyles.Count < column) table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                table.ColumnCount = column + 1;
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, edge));
                button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                table.Controls.Add(button, column, 0);
                table.ResumeLayout(true);
                return;
            }
            if (row.form != "layer" && !(form is ClipboardHistoryWindow))
            {
                // A reserved trailing column leaves the first content row and all commands intact.
                // Companion windows keep the user's saved outer size; modal dialogs gain one column.
                form.SuspendLayout();
                Control[] original = form.Controls.Cast<Control>().ToArray();
                var bounds = original.ToDictionary(c => c, c => c.Bounds);
                bool companion = form is QuickNotesWindow || form is SymbolsWindow || form is TranslationResultWindow
#if NETFRAMEWORK
                    || form is ClipboardHistorySearchWindow
#endif
                    ;
                bool auto = form.AutoSize;
                form.AutoSize = false;
                if (!companion) form.ClientSize = new Size(form.ClientSize.Width + edge, form.ClientSize.Height);
                form.Padding = new Padding(form.Padding.Left, form.Padding.Top, form.Padding.Right + edge, form.Padding.Bottom);
                foreach (Control control in original.Where(c => c.Dock == DockStyle.None)) control.Bounds = bounds[control];
                form.AutoSize = auto;
                form.ResumeLayout(true);
            }
            button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            form.Controls.Add(button);
            form.ClientSizeChanged += (_, _) => PlaceButton(form, button);
            form.RightToLeftChanged += (_, _) => PlaceButton(form, button);
            PlaceButton(form, button);
        }

#if !NETFRAMEWORK
        internal static string SurfaceIdForType(string fullTypeName)
            => ContextHelp.SurfaceIdForType(fullTypeName);
#endif
    }

    /// <summary>The capture remains active: this is a child control, never a second window.</summary>
    internal static class CaptureHelpLayer
    {
        private static readonly ConditionalWeakTable<Form, Panel> Layers = new ConditionalWeakTable<Form, Panel>();
        internal static void Toggle(Form form)
        {
            if (Layers.TryGetValue(form, out Panel? open)) { open.Dispose(); return; }
            Control? previous = form.ActiveControl;
            string language = ContextHelp.ApplicationLanguage();
            string T(string key) => Localization.Translate(language, key);
            var panel = new Panel { Name = "captureHelp", Dock = DockStyle.Fill, TabStop = true, BackColor = ThemePalette.Light.SurfaceWindow, AutoScroll = true };
            Layers.Add(form, panel);
            var rows = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12) };
            var instructions = new[] { T("Drag to select or draw. Help does not change the frozen capture."), T("Use the toolbar to choose a shape and colour. Clear removes drawings; Cancel discards the capture."), T("Enter accepts the capture. Escape cancels. Close help first to return to editing.") };
            foreach (string instruction in instructions)
            {
                var marker = new Button { Text = (rows.Controls.Count + 1) + ". " + instruction, AutoSize = true, MinimumSize = new Size(44, 44), MaximumSize = new Size(Math.Max(200, form.ClientSize.Width - 40), 0), TabStop = true };
                marker.AccessibleName = marker.Text;
                rows.Controls.Add(marker);
            }
            var close = new Button { Text = T("Help (F1)"), AutoSize = true, MinimumSize = new Size(44, 44) };
            close.Click += (_, _) => panel.Dispose();
            rows.Controls.Add(close);
            panel.Controls.Add(rows);
            panel.MouseDown += (_, _) => panel.Dispose();
            panel.Disposed += (_, _) => { Layers.Remove(form); if (previous != null && !previous.IsDisposed) previous.Focus(); };
            form.Controls.Add(panel);
            panel.BringToFront();
            ThemeApply.Apply(panel, ThemeApply.PaletteOf(form) ?? ThemePalette.Light);
            rows.Controls[0].Focus();
        }
        internal static bool HandleKey(Form form, Keys key)
        {
            if (!Layers.TryGetValue(form, out Panel? panel)) return false;
            if (key == Keys.Escape || key == Keys.F1) panel.Dispose();
            // Consume editing commands while the read-only explanation has the focus.
            return key != Keys.Tab && key != (Keys.Shift | Keys.Tab);
        }
    }
}
