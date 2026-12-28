using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace CyrFlip
{
    /// <summary>The check and rule names of <c>window audit-layout</c> (ticket CYRFLP-0231): what <c>--checks</c>,
    /// <c>--skip</c> and every finding speak.</summary>
    internal static class LayoutAuditNames
    {
        public const string Clipped = "clipped";
        public const string Overlap = "overlap";
        public const string Names = "names";
        public const string Keyboard = "keyboard";
        public const string Contrast = "contrast";

        public static readonly string[] Checks = { Clipped, Overlap, Names, Keyboard, Contrast };
        /// <summary>The owner's choice of 2026-12-15: keyboard order and contrast only when asked.</summary>
        public static readonly string[] DefaultChecks = { Clipped, Overlap, Names };

        public const string TextPastControl = "text-past-control";
        public const string CaptionTooLong = "caption-too-long";
        public const string TextCut = "text-cut";
        public const string ControlsOverlap = "controls-overlap";
        public const string OutsideWindow = "outside-window";
        public const string OutsideContainer = "outside-container";
        public const string UnnamedControl = "unnamed-control";
        public const string OrderJumpsBack = "order-jumps-back";
        public const string LowContrast = "low-contrast";

        public static readonly string[] Rules =
        {
            TextPastControl, CaptionTooLong, TextCut, ControlsOverlap, OutsideWindow, OutsideContainer,
            UnnamedControl, OrderJumpsBack, LowContrast,
        };
    }

    /// <summary>The font a caption is measured with; <see cref="Height"/> is in physical pixels, negative as in LOGFONT (the em height).</summary>
    internal sealed class AuditFont
    {
        public AuditFont(string face, int height, int weight, bool italic, bool exact)
        {
            Face = face;
            Height = height;
            Weight = weight;
            Italic = italic;
            Exact = exact;
        }

        public string Face { get; }
        public int Height { get; }
        public int Weight { get; }
        public bool Italic { get; }
        /// <summary>The control's own font, read from the control - not one guessed for it.</summary>
        public bool Exact { get; }

        public AuditFont Guess() => new AuditFont(Face, Height, Weight, Italic, exact: false);
    }

    /// <summary>One control of the window under audit, with its place in the tree. Rectangles are physical screen pixels.</summary>
    internal sealed class AuditElement
    {
        public AuditElement(string kind, string name, Rectangle bounds)
        {
            Kind = kind;
            Name = name;
            Bounds = bounds;
        }

        public string Kind { get; }
        public string Name { get; }
        public Rectangle Bounds { get; }
        public string? AutomationId { get; set; }
        public bool Enabled { get; set; } = true;
        public bool Offscreen { get; set; }
        public bool Focusable { get; set; }
        /// <summary>It scrolls its contents: a child reaching past it is scrolled, not cut off.</summary>
        public bool Scrolls { get => ScrollsAcross || ScrollsDown; set => ScrollsAcross = ScrollsDown = value; }
        public bool ScrollsAcross { get; set; }
        public bool ScrollsDown { get; set; }
        /// <summary>A native child window: what reaches past it is not drawn.</summary>
        public bool ClipsChildren { get; set; }
        /// <summary>The text the control itself draws, when known: a Win32 or WinForms window text, a combobox's value.
        /// Null for a control whose text is a child element (WPF) or that draws none we know of.</summary>
        public string? Caption { get; set; }
        public AuditFont? Font { get; set; }
        /// <summary>The control goes on to further lines when a caption does not fit one.</summary>
        public bool Wraps { get; set; }
        /// <summary>The control ends a long caption with an ellipsis itself - shortened on purpose.</summary>
        public bool TrimsCaption { get; set; }
        public AuditElement? Parent { get; private set; }
        public List<AuditElement> Children { get; } = new List<AuditElement>();

        public AuditElement Add(AuditElement child)
        {
            child.Parent = this;
            Children.Add(child);
            return child;
        }
    }

    /// <summary>One window as read for an audit: the controls in reading order (pre-order of their tree).</summary>
    internal sealed class LayoutSnapshot
    {
        public LayoutSnapshot(Rectangle window, double scale, bool rightToLeft, IReadOnlyList<AuditElement> elements, bool truncated)
        {
            Window = window;
            Scale = scale <= 0 ? 1 : scale;
            RightToLeft = rightToLeft;
            Elements = elements;
            Truncated = truncated;
        }

        /// <summary>The window's visible frame.</summary>
        public Rectangle Window { get; }
        /// <summary>Physical pixels per 96-dpi pixel.</summary>
        public double Scale { get; }
        public bool RightToLeft { get; }
        public IReadOnlyList<AuditElement> Elements { get; }
        public bool Truncated { get; }
    }

    /// <summary>One fault. <see cref="Other"/> is the second control of an overlap or of a keyboard jump.</summary>
    internal sealed class LayoutFinding
    {
        public LayoutFinding(string check, string rule, AuditElement element, Rectangle area)
        {
            Check = check;
            Rule = rule;
            Element = element;
            Area = area;
        }

        public string Check { get; }
        public string Rule { get; }
        public AuditElement Element { get; }
        public Rectangle Area { get; }
        public AuditElement? Other { get; set; }
        /// <summary>The caption's width or height the control would need, and what it has.</summary>
        public int NeedPx { get; set; }
        public int HavePx { get; set; }
        public double Ratio { get; set; }
        public double Required { get; set; }
    }

    internal sealed class LayoutAuditResult
    {
        public List<LayoutFinding> Findings { get; } = new List<LayoutFinding>();
        /// <summary>Captions found ending in an ellipsis: shortened on purpose, reported as a number only.</summary>
        public int Shortened { get; set; }
        /// <summary>Checks, or parts of one, that needed the window's picture and could not have it.</summary>
        public List<string> NotChecked { get; } = new List<string>();
    }

    /// <summary>
    /// The five checks of <c>window audit-layout</c> (ticket CYRFLP-0231) over a <see cref="LayoutSnapshot"/>, the
    /// window's picture and a text measurer. No window, no screen, no font of its own: every answer is a function of
    /// what it is given.
    /// </summary>
    internal static class LayoutAuditRules
    {
        private static readonly HashSet<string> Widgets = new HashSet<string>(StringComparer.Ordinal)
        {
            "button", "checkbox", "radio", "edit", "password", "combobox", "text", "link", "switch", "slider",
            "spinner", "tab", "progress", "list", "table", "tree",
        };

        private static readonly HashSet<string> Interactive = new HashSet<string>(StringComparer.Ordinal)
        {
            "button", "checkbox", "radio", "edit", "password", "combobox", "slider", "spinner", "tab", "menu-item",
            "list-item", "tree-item", "link", "switch",
        };

        /// <summary>Controls whose caption arrives as a child text element (WPF and XAML).</summary>
        internal static readonly HashSet<string> CaptionOwners = new HashSet<string>(StringComparer.Ordinal)
        {
            "button", "checkbox", "radio", "tab", "link", "switch", "group", "text", "heading", "list-item",
            "tree-item", "menu-item", "combobox",
        };

        private static readonly HashSet<string> Containers = new HashSet<string>(StringComparer.Ordinal)
        {
            "group", "pane", "custom", "toolbar", "status-bar", "tab-list",
        };

        /// <summary>Their insides are one control to a person: no names, stops or overlaps are asked of the parts.</summary>
        private static readonly HashSet<string> Composites = new HashSet<string>(StringComparer.Ordinal)
        {
            "combobox", "spinner", "slider",
        };

        private const int MaxPerRule = 100;
        private const double GuessedFontMargin = 0.12;

        public static LayoutAuditResult Run(LayoutSnapshot snapshot, ICollection<string> checks, ICollection<string> skip,
            Func<string, AuditFont, int, Size> measure, PixelImage? picture, Point pictureOrigin)
        {
            var result = new LayoutAuditResult();
            if (checks.Contains(LayoutAuditNames.Clipped))
            {
                Clipped(snapshot, measure, picture, pictureOrigin, result);
                if (picture == null) result.NotChecked.Add(LayoutAuditNames.Clipped + ": no picture");
            }
            if (checks.Contains(LayoutAuditNames.Overlap)) Overlap(snapshot, result);
            if (checks.Contains(LayoutAuditNames.Names)) Names(snapshot, result);
            if (checks.Contains(LayoutAuditNames.Keyboard)) Keyboard(snapshot, result);
            if (checks.Contains(LayoutAuditNames.Contrast))
            {
                if (picture == null) result.NotChecked.Add(LayoutAuditNames.Contrast + ": no picture");
                else Contrast(snapshot, picture, pictureOrigin, result);
            }

            if (skip.Count > 0) result.Findings.RemoveAll(f => skip.Contains(f.Rule));
            foreach (string rule in LayoutAuditNames.Rules)
            {
                int seen = 0;
                result.Findings.RemoveAll(f => f.Rule == rule && ++seen > MaxPerRule);
            }
            return result;
        }

        // ------------------------------------------------------------------ the tree

        private static bool HasAncestor(AuditElement e, HashSet<string> kinds)
        {
            for (AuditElement? p = e.Parent; p != null; p = p.Parent)
                if (kinds.Contains(p.Kind)) return true;
            return false;
        }

        private static bool InScroller(AuditElement e)
        {
            for (AuditElement? p = e.Parent; p != null; p = p.Parent)
                if (p.Scrolls) return true;
            return false;
        }

        /// <summary>Past the window's edge on an axis that no ancestor can scroll back into view.</summary>
        private static bool PastWindow(AuditElement e, Rectangle window, int tolerance)
        {
            bool across = false, down = false;
            for (AuditElement? p = e.Parent; p != null; p = p.Parent)
            {
                across |= p.ScrollsAcross;
                down |= p.ScrollsDown;
            }
            Rectangle r = e.Bounds;
            return !across && (r.Left < window.Left - tolerance || r.Right > window.Right + tolerance)
                || !down && (r.Top < window.Top - tolerance || r.Bottom > window.Bottom + tolerance);
        }

        /// <summary>The part of the control its scrolling and clipping ancestors let a person see.</summary>
        private static Rectangle Effective(AuditElement e)
        {
            Rectangle r = e.Bounds;
            for (AuditElement? p = e.Parent; p != null; p = p.Parent)
                if ((p.Scrolls || p.ClipsChildren) && p.Bounds.Width > 0 && p.Bounds.Height > 0)
                    r = Rectangle.Intersect(r, p.Bounds);
            return r;
        }

        private static bool Shown(AuditElement e)
        {
            if (e.Offscreen || e.Bounds.Width <= 0 || e.Bounds.Height <= 0) return false;
            Rectangle r = Effective(e);
            return r.Width > 0 && r.Height > 0;
        }

        private static bool EnabledThroughout(AuditElement e)
        {
            for (AuditElement? p = e; p != null; p = p.Parent)
                if (!p.Enabled) return false;
            return true;
        }

        private static int Tolerance(LayoutSnapshot s) => Math.Max(2, (int)Math.Round(2 * s.Scale));

        private static bool Past(Rectangle inner, Rectangle outer, int tolerance)
            => inner.Right > outer.Right + tolerance || inner.Left < outer.Left - tolerance
               || inner.Bottom > outer.Bottom + tolerance || inner.Top < outer.Top - tolerance;

        // ------------------------------------------------------------------ clipped

        private static void Clipped(LayoutSnapshot s, Func<string, AuditFont, int, Size> measure, PixelImage? picture,
            Point origin, LayoutAuditResult result)
        {
            var reported = new HashSet<AuditElement>();

            // 1. A caption's own element reaching past its control is a fact, not a measurement.
            foreach (AuditElement text in s.Elements)
            {
                AuditElement? owner = text.Parent;
                if (text.Kind != "text" || owner == null || !CaptionOwners.Contains(owner.Kind)) continue;
                if (!Shown(text) || !Shown(owner) || InScroller(text) && !InScroller(owner)) continue;
                int across = Tolerance(s);
                int down = Math.Max(4, text.Bounds.Height / 4);
                Rectangle t = text.Bounds, o = owner.Bounds;
                bool sideways = t.Right > o.Right + across || t.Left < o.Left - across;
                bool vertically = t.Bottom > o.Bottom + down || t.Top < o.Top - down;
                if (!sideways && !vertically) continue;
                if (!reported.Add(owner)) continue;
                reported.Add(text);
                result.Findings.Add(new LayoutFinding(LayoutAuditNames.Clipped, LayoutAuditNames.TextPastControl, owner,
                    Rectangle.Union(o, t))
                {
                    NeedPx = sideways ? t.Width : t.Height,
                    HavePx = sideways ? o.Width : o.Height,
                });
            }

            double drawn = DrawScale(s, measure);
            double calibration = drawn * Calibrate(s, measure, picture, origin, drawn);

            foreach (AuditElement e in s.Elements)
            {
                if (reported.Contains(e) || !Shown(e) || e.Font == null) continue;
                if (e.Caption != null) MeasuredCaption(s, e, measure, drawn, calibration, picture, origin, result);
                else if (e.Kind == "text" && e.Name.Length > 0 && (e.Parent == null || !reported.Contains(e.Parent)))
                    DrawnText(s, e, measure, drawn, calibration, picture, origin, result);
            }
        }

        /// <summary>A control that draws its own caption: does the caption, in the control's font, fit the control?</summary>
        private static void MeasuredCaption(LayoutSnapshot s, AuditElement e, Func<string, AuditFont, int, Size> measure,
            double drawn, double calibration, PixelImage? picture, Point origin, LayoutAuditResult result)
        {
            string caption = e.Caption!.Trim();
            if (caption.Length == 0) return;
            Chrome(e.Kind, out int chromeWidth, out int chromeHeight);
            if (chromeWidth < 0) return;
            AuditFont font = e.Font!;
            double k = font.Exact ? 1 : calibration;
            double shrink = font.Exact ? 1 : drawn; // A guessed font's window draws frames and lines this much smaller.
            int availableWidth = e.Bounds.Width - (int)Math.Round(chromeWidth * s.Scale * shrink);
            int availableHeight = e.Bounds.Height - (int)Math.Round(chromeHeight * s.Scale * shrink);
            if (availableWidth <= 0 || availableHeight <= 0) return;

            Size line = measure(caption, font, 0);
            if (line.Height <= 0) return;
            double margin = font.Exact ? Math.Max(2, 0.02 * availableWidth) : Math.Max(2, 0.06 * availableWidth);
            bool severalLines = e.Wraps && availableHeight >= line.Height * shrink * 1.6;
            int need, have;
            if (severalLines)
            {
                Size wrapped = measure(caption, font, Math.Max(1, (int)(availableWidth / k)));
                if (wrapped.Width * k > availableWidth + margin) { need = (int)Math.Ceiling(wrapped.Width * k); have = availableWidth; }
                else if (wrapped.Height * shrink > availableHeight + line.Height * shrink * 0.3)
                {
                    need = (int)Math.Ceiling(wrapped.Height * shrink);
                    have = availableHeight;
                }
                else return;
            }
            else
            {
                if (line.Width * k <= availableWidth + margin) return;
                need = (int)Math.Ceiling(line.Width * k);
                have = availableWidth;
            }

            if (e.TrimsCaption) { result.Shortened++; return; }
            if (picture != null)
            {
                Rectangle seen = InPicture(picture, Effective(e), origin);
                if (LayoutAuditPixels.EndsWithEllipsis(picture, seen)) { result.Shortened++; return; }
                // A guessed font on a one-line control: a picture with plenty of room on both sides overrules it.
                if (!font.Exact && !e.Wraps
                    && LayoutAuditPixels.InkBox(picture, seen, out Rectangle ink)
                    && ink.Left - seen.Left > seen.Width * 0.15 && seen.Right - ink.Right > seen.Width * 0.15)
                    return;
            }

            result.Findings.Add(new LayoutFinding(LayoutAuditNames.Clipped, LayoutAuditNames.CaptionTooLong, e, e.Bounds)
            { NeedPx = need, HavePx = have });
        }

        /// <summary>
        /// A text element with no font of its own (WPF): its rectangle is the caption's full size unless the layout
        /// narrowed or stretched it. Too narrow for the caption, or sized to it with part of it not drawn, is a cut.
        /// </summary>
        private static void DrawnText(LayoutSnapshot s, AuditElement e, Func<string, AuditFont, int, Size> measure,
            double drawn, double calibration, PixelImage? picture, Point origin, LayoutAuditResult result)
        {
            Size line = measure(e.Name, e.Font!, 0);
            if (line.Height <= 0 || e.Bounds.Height >= line.Height * drawn * 1.6 || e.Name.IndexOf('\n') >= 0) return;
            // A container's edge already cuts it; the overlap check reports that.
            double needed = line.Width * calibration;
            Rectangle visible = Effective(e);
            if (visible != e.Bounds) return; // Partly scrolled out of view.

            bool tooNarrow = needed > e.Bounds.Width * (1 + GuessedFontMargin) + 2;
            // Sized to its caption, not a slot the caption is aligned in.
            // One character (a sort mark) has side bearings: ink narrower than its box proves no cut.
            bool textSized = new StringInfo(e.Name).LengthInTextElements > 1
                && needed >= e.Bounds.Width * 0.95 && needed <= e.Bounds.Width * 1.1;
            if (!tooNarrow && !textSized) return;

            string rule;
            if (picture != null)
            {
                Rectangle seen = InPicture(picture, e.Bounds, origin);
                if (seen.Width < e.Bounds.Width - 1) return; // Partly outside the picture: nothing to compare.
                if (LayoutAuditPixels.EndsWithEllipsis(picture, seen)) { result.Shortened++; return; }
                if (tooNarrow) rule = LayoutAuditNames.CaptionTooLong;
                else
                {
                    if (!LayoutAuditPixels.InkBox(picture, seen, out Rectangle ink)) return;
                    double missing = Math.Max(4 * s.Scale, 0.07 * e.Bounds.Width);
                    if (ink.Width >= Math.Min(e.Bounds.Width - missing, needed * 0.95)) return;
                    rule = LayoutAuditNames.TextCut;
                }
            }
            else if (tooNarrow) rule = LayoutAuditNames.CaptionTooLong;
            else return;

            result.Findings.Add(new LayoutFinding(LayoutAuditNames.Clipped, rule, e, e.Bounds)
            { NeedPx = (int)Math.Ceiling(needed), HavePx = e.Bounds.Width });
        }

        /// <summary>
        /// How much smaller than the guessed font the window draws its text (an own interface size below 100%): a text
        /// element is as tall as its line, whatever its width was cut to. 1 unless the median is clearly smaller.
        /// </summary>
        private static double DrawScale(LayoutSnapshot s, Func<string, AuditFont, int, Size> measure)
        {
            var ratios = new List<double>();
            foreach (AuditElement e in s.Elements)
            {
                if (ratios.Count >= 40) break;
                if (e.Kind != "text" || e.Caption != null || e.Font == null || e.Font.Exact) continue;
                if (e.Name.Length == 0 || e.Name.IndexOf('\n') >= 0 || !Shown(e) || Effective(e) != e.Bounds) continue;
                Size line = measure(e.Name, e.Font, 0);
                if (line.Height <= 0) continue;
                double ratio = (double)e.Bounds.Height / line.Height;
                if (ratio >= 0.5 && ratio < 1.6) ratios.Add(ratio);
            }
            if (ratios.Count < 2) return 1;
            ratios.Sort();
            double median = ratios[ratios.Count / 2];
            return median < 0.9 ? median : 1;
        }

        /// <summary>
        /// How much wider the window really draws than the guessed font measures: the median over captions that plainly
        /// fit - a WPF text element's own width, or the drawn width inside a control with room to spare.
        /// </summary>
        private static double Calibrate(LayoutSnapshot s, Func<string, AuditFont, int, Size> measure, PixelImage? picture,
            Point origin, double drawn)
        {
            var ratios = new List<double>();
            foreach (AuditElement e in s.Elements)
            {
                if (ratios.Count >= 40) break;
                if (!Shown(e) || e.Font == null || e.Font.Exact) continue;
                string text = e.Caption ?? (e.Kind == "text" ? e.Name : "");
                if (text.Length < 3 || text.IndexOf('\n') >= 0) continue;
                Size line = measure(text, e.Font, 0);
                if (line.Width <= 0 || e.Bounds.Height >= line.Height * 3) continue;

                double width = 0;
                if (picture != null)
                {
                    Rectangle seen = InPicture(picture, Effective(e), origin);
                    // A control's glyph and frame are ink too: only a plain text is measured by its picture.
                    if (e.Kind == "text" && LayoutAuditPixels.InkBox(picture, seen, out Rectangle ink)
                        && ink.Right < seen.Right - 3)
                        width = ink.Width;
                }
                else if (e.Caption == null) width = e.Bounds.Width;
                double ratio = width / (line.Width * drawn);
                if (ratio >= 0.8 && ratio <= 1.25) ratios.Add(ratio);
            }
            if (ratios.Count < 2) return 1;
            ratios.Sort();
            return ratios[ratios.Count / 2];
        }

        /// <summary>The room a control's frame and glyph take from its caption, in 96-dpi pixels; -1 for a kind not measured.</summary>
        private static void Chrome(string kind, out int width, out int height)
        {
            switch (kind)
            {
                case "button": width = 6; height = 6; break;
                case "checkbox":
                case "radio": width = 17; height = 0; break;
                case "combobox": width = 22; height = 4; break;
                case "tab": width = 6; height = 0; break;
                case "group": width = 16; height = 0; break;
                case "text":
                case "heading":
                case "link": width = 0; height = 0; break;
                default: width = -1; height = -1; break;
            }
        }

        // ------------------------------------------------------------------ overlap

        private static void Overlap(LayoutSnapshot s, LayoutAuditResult result)
        {
            int tolerance = Tolerance(s);
            List<AuditElement> widgets = s.Elements
                .Where(e => Widgets.Contains(e.Kind) && Shown(e) && !HasAncestor(e, Widgets)).ToList();

            for (int i = 0; i < widgets.Count; i++)
            {
                for (int j = i + 1; j < widgets.Count; j++)
                {
                    AuditElement a = widgets[i], b = widgets[j];
                    Rectangle both = Rectangle.Intersect(Effective(a), Effective(b));
                    if (both.Width <= tolerance || both.Height <= tolerance) continue;
                    if (a.Kind == "tab" && b.Kind == "tab") continue;
                    if (IsPlaceholder(a, b) || IsPlaceholder(b, a)) continue;
                    if (a.Bounds == b.Bounds && a.Name == b.Name) continue; // One control reported twice.
                    result.Findings.Add(new LayoutFinding(LayoutAuditNames.Overlap, LayoutAuditNames.ControlsOverlap, b, both)
                    { Other = a });
                }
            }

            foreach (AuditElement e in s.Elements)
            {
                if (!(Widgets.Contains(e.Kind) || e.Kind == "group") || !Shown(e)) continue;
                // Inside a list or a table only what a person operates is still asked to stay within the window.
                bool nested = HasAncestor(e, Widgets);
                if (nested && (!Interactive.Contains(e.Kind) || HasAncestor(e, Composites))) continue;
                // A caption's element is the clipped check's matter.
                if (e.Kind == "text" && e.Parent != null && CaptionOwners.Contains(e.Parent.Kind)) continue;

                if (PastWindow(e, s.Window, tolerance))
                {
                    result.Findings.Add(new LayoutFinding(LayoutAuditNames.Overlap, LayoutAuditNames.OutsideWindow, e, e.Bounds));
                    continue;
                }
                if (nested || InScroller(e)) continue;
                AuditElement? parent = e.Parent;
                if (parent == null || !Containers.Contains(parent.Kind) || parent.Bounds.Width <= 0 || parent.Bounds.Height <= 0) continue;
                if (Past(e.Bounds, parent.Bounds, tolerance))
                    result.Findings.Add(new LayoutFinding(LayoutAuditNames.Overlap, LayoutAuditNames.OutsideContainer, e, e.Bounds)
                    { Other = parent });
            }
        }

        /// <summary>A hint text drawn over an empty edit box on purpose.</summary>
        private static bool IsPlaceholder(AuditElement text, AuditElement box)
            => text.Kind == "text" && (box.Kind == "edit" || box.Kind == "password" || box.Kind == "combobox")
               && box.Bounds.Contains(text.Bounds);

        // ------------------------------------------------------------------ names

        private static void Names(LayoutSnapshot s, LayoutAuditResult result)
        {
            foreach (AuditElement e in s.Elements)
            {
                if (!Interactive.Contains(e.Kind) || !Shown(e) || HasAncestor(e, Composites)) continue;
                if (e.Name.Trim().Length > 0) continue;
                result.Findings.Add(new LayoutFinding(LayoutAuditNames.Names, LayoutAuditNames.UnnamedControl, e, e.Bounds));
            }
        }

        // ------------------------------------------------------------------ keyboard order

        private static void Keyboard(LayoutSnapshot s, LayoutAuditResult result)
        {
            int tolerance = Tolerance(s);
            List<AuditElement> stops = s.Elements
                .Where(e => e.Focusable && e.Enabled && Shown(e) && !HasAncestor(e, Composites)
                    && !((Containers.Contains(e.Kind) || e.Kind == "window" || e.Kind == "document" || e.Kind == "list")
                         && HasFocusableDescendant(e)))
                .ToList();

            var jumps = new List<(LayoutFinding Finding, int Distance)>();
            for (int i = 1; i <= stops.Count && stops.Count > 1; i++)
            {
                // The last pair closes the cycle: from the last stop back to the first.
                AuditElement before = stops[i - 1], next = stops[i % stops.Count];
                Rectangle a = Effective(before), b = Effective(next);
                if (a.Contains(b) || b.Contains(a)) continue;

                // Entirely above, and not the top of the next column on the reading side.
                bool nextColumn = s.RightToLeft ? b.Right <= a.Left + tolerance : b.Left >= a.Right - tolerance;
                bool above = b.Bottom <= a.Top + tolerance && !nextColumn;
                int shared = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                bool sameRow = shared > Math.Min(a.Height, b.Height) / 2;
                bool backwards = sameRow && (s.RightToLeft ? b.Left >= a.Right - tolerance : b.Right <= a.Left + tolerance);
                if (!above && !backwards) continue;

                jumps.Add((new LayoutFinding(LayoutAuditNames.Keyboard, LayoutAuditNames.OrderJumpsBack, next, next.Bounds)
                { Other = before }, Math.Max(0, a.Top - b.Top) * 4 + Math.Abs(a.Left - b.Left)));
            }

            // Tab goes round, so a right order has exactly one way back - wherever in the cycle the window's list
            // happens to begin. Only more than one is a fault, and the longest of them is that way back.
            if (jumps.Count < 2) return;
            int wrap = 0;
            for (int i = 1; i < jumps.Count; i++)
                if (jumps[i].Distance > jumps[wrap].Distance) wrap = i;
            jumps.RemoveAt(wrap);
            result.Findings.AddRange(jumps.Select(j => j.Finding));
        }

        private static bool HasFocusableDescendant(AuditElement e)
        {
            foreach (AuditElement child in e.Children)
                if (child.Focusable && child.Enabled && !child.Offscreen || HasFocusableDescendant(child)) return true;
            return false;
        }

        // ------------------------------------------------------------------ contrast

        private static void Contrast(LayoutSnapshot s, PixelImage picture, Point origin, LayoutAuditResult result)
        {
            foreach (AuditElement e in s.Elements)
            {
                bool drawsCaption = e.Caption != null && e.Caption.Trim().Length > 0
                    && (e.Kind == "button" || e.Kind == "checkbox" || e.Kind == "radio" || e.Kind == "link"
                        || e.Kind == "combobox" || e.Kind == "text");
                bool textElement = e.Kind == "text" && e.Name.Trim().Length > 0;
                if (!(drawsCaption || textElement) || !Shown(e) || !EnabledThroughout(e)) continue;

                Rectangle area = InPicture(picture, Rectangle.Intersect(Effective(e), s.Window), origin);
                int frame = (int)Math.Round(3 * s.Scale);
                int glyph = (int)Math.Round(18 * s.Scale);
                if (e.Kind == "button") area.Inflate(-frame, -frame);
                if (e.Kind == "checkbox" || e.Kind == "radio")
                    area = new Rectangle(s.RightToLeft ? area.X : area.X + glyph, area.Y, area.Width - glyph, area.Height);
                if (e.Kind == "combobox")
                {
                    area.Inflate(-frame, -frame);
                    area = new Rectangle(s.RightToLeft ? area.X + glyph : area.X, area.Y, area.Width - glyph, area.Height);
                }
                if (!LayoutAuditPixels.TextContrast(picture, area, out double ratio, out int lineHeight)) continue;

                // Large text (18 pt, a line of ink about 22 pixels high at 96 dpi) needs 3:1, ordinary text 4.5:1.
                double required = lineHeight >= 22 * s.Scale ? 3.0 : 4.5;
                if (ratio >= required - 0.05) continue;
                result.Findings.Add(new LayoutFinding(LayoutAuditNames.Contrast, LayoutAuditNames.LowContrast, e, e.Bounds)
                { Ratio = Math.Round(ratio, 2), Required = required });
            }
        }

        private static Rectangle InPicture(PixelImage picture, Rectangle onScreen, Point origin)
        {
            var r = new Rectangle(onScreen.X - origin.X, onScreen.Y - origin.Y, onScreen.Width, onScreen.Height);
            return Rectangle.Intersect(r, new Rectangle(0, 0, picture.Width, picture.Height));
        }
    }

    /// <summary>The pixel work of the layout checks: where a text's ink is, whether it ends in an ellipsis, and its contrast.</summary>
    internal static class LayoutAuditPixels
    {
        /// <summary>A luma step (of 255) that separates ink from the background.</summary>
        private const int InkStep = 40;
        /// <summary>A stronger step for the ellipsis, so subpixel fringes do not join its dots.</summary>
        private const int DotStep = 80;

        private static int Luma(int argb)
            => (((argb >> 16) & 255) * 299 + ((argb >> 8) & 255) * 587 + (argb & 255) * 114) / 1000;

        private static double Channel(int value)
        {
            double c = value / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        internal static double RelativeLuminance(int argb)
            => 0.2126 * Channel((argb >> 16) & 255) + 0.7152 * Channel((argb >> 8) & 255) + 0.0722 * Channel(argb & 255);

        internal static double ContrastRatio(int first, int second)
        {
            double a = RelativeLuminance(first), b = RelativeLuminance(second);
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }

        /// <summary>The commonest colour of an area, as the average of the pixels that share its coarse bin.</summary>
        internal static int Background(PixelImage picture, Rectangle area)
        {
            var counts = new int[4096];
            for (int y = area.Top; y < area.Bottom; y++)
                for (int x = area.Left; x < area.Right; x++)
                    counts[Bin(picture.At(x, y))]++;
            int best = 0;
            for (int i = 1; i < counts.Length; i++)
                if (counts[i] > counts[best]) best = i;

            long r = 0, g = 0, b = 0, n = 0;
            for (int y = area.Top; y < area.Bottom; y++)
            {
                for (int x = area.Left; x < area.Right; x++)
                {
                    int p = picture.At(x, y);
                    if (Bin(p) != best) continue;
                    r += (p >> 16) & 255;
                    g += (p >> 8) & 255;
                    b += p & 255;
                    n++;
                }
            }
            return n == 0 ? 0 : unchecked((int)0xFF000000) | (int)(r / n) << 16 | (int)(g / n) << 8 | (int)(b / n);
        }

        private static int Bin(int argb) => ((argb >> 20) & 15) << 8 | ((argb >> 12) & 15) << 4 | ((argb >> 4) & 15);

        /// <summary>
        /// The box of everything drawn over the background. A line across the whole area - a control's frame or an
        /// underline - is not text and is left out.
        /// </summary>
        internal static bool InkBox(PixelImage picture, Rectangle area, out Rectangle ink)
        {
            ink = Rectangle.Empty;
            if (area.Width < 2 || area.Height < 2) return false;
            bool[] map = InkMap(picture, area, InkStep);
            int left = int.MaxValue, right = -1, top = int.MaxValue, bottom = -1;
            for (int y = 0; y < area.Height; y++)
            {
                for (int x = 0; x < area.Width; x++)
                {
                    if (!map[y * area.Width + x]) continue;
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }
            }
            if (right < 0) return false;
            ink = new Rectangle(area.X + left, area.Y + top, right - left + 1, bottom - top + 1);
            return true;
        }

        private static bool[] InkMap(PixelImage picture, Rectangle area, int step)
        {
            int background = Luma(Background(picture, area));
            var map = new bool[area.Width * area.Height];
            for (int y = 0; y < area.Height; y++)
                for (int x = 0; x < area.Width; x++)
                    map[y * area.Width + x] = Math.Abs(Luma(picture.At(area.X + x, area.Y + y)) - background) > step;

            for (int y = 0; y < area.Height; y++)
            {
                int n = 0;
                for (int x = 0; x < area.Width; x++) if (map[y * area.Width + x]) n++;
                if (n >= area.Width * 0.95)
                    for (int x = 0; x < area.Width; x++) map[y * area.Width + x] = false;
            }
            for (int x = 0; x < area.Width; x++)
            {
                int n = 0;
                for (int y = 0; y < area.Height; y++) if (map[y * area.Width + x]) n++;
                if (n >= area.Height * 0.95)
                    for (int y = 0; y < area.Height; y++) map[y * area.Width + x] = false;
            }
            return map;
        }

        /// <summary>
        /// Three small marks of one size on the baseline at the right or the left end of the text (a right-to-left
        /// caption is shortened on the left).
        /// </summary>
        internal static bool EndsWithEllipsis(PixelImage picture, Rectangle area)
        {
            if (area.Width < 8 || area.Height < 6) return false;
            bool[] map = InkMap(picture, area, DotStep);
            var runs = new List<(int Start, int Width, int Top, int Bottom)>();
            int top = int.MaxValue, bottom = -1;
            int start = -1, runTop = int.MaxValue, runBottom = -1;
            for (int x = 0; x <= area.Width; x++)
            {
                int columnTop = -1, columnBottom = -1;
                if (x < area.Width)
                {
                    for (int y = 0; y < area.Height; y++)
                    {
                        if (!map[y * area.Width + x]) continue;
                        if (columnTop < 0) columnTop = y;
                        columnBottom = y;
                    }
                }
                if (columnTop >= 0)
                {
                    if (start < 0) start = x;
                    runTop = Math.Min(runTop, columnTop);
                    runBottom = Math.Max(runBottom, columnBottom);
                    top = Math.Min(top, columnTop);
                    bottom = Math.Max(bottom, columnBottom);
                }
                else if (start >= 0)
                {
                    runs.Add((start, x - start, runTop, runBottom));
                    start = -1;
                    runTop = int.MaxValue;
                    runBottom = -1;
                }
            }
            if (runs.Count < 4) return false; // Some text, then the three dots.

            int lineHeight = bottom - top + 1;
            return IsDots(runs, runs.Count - 3, top, lineHeight) || IsDots(runs, 0, top, lineHeight);
        }

        private static bool IsDots(List<(int Start, int Width, int Top, int Bottom)> runs, int first, int top, int lineHeight)
        {
            var a = runs[first];
            var b = runs[first + 1];
            var c = runs[first + 2];
            int most = Math.Max(2, (int)Math.Round(lineHeight * 0.28));
            foreach (var dot in new[] { a, b, c })
            {
                if (dot.Width > most || dot.Bottom - dot.Top + 1 > most) return false;
                if (dot.Top < top + lineHeight * 0.45) return false;
            }
            int gap1 = b.Start - (a.Start + a.Width), gap2 = c.Start - (b.Start + b.Width);
            return Math.Abs(a.Width - b.Width) <= 1 && Math.Abs(b.Width - c.Width) <= 1
                   && Math.Abs(a.Top - c.Top) <= 1 && Math.Abs(gap1 - gap2) <= 2 && gap1 <= most * 2 + 1;
        }

        /// <summary>
        /// The contrast of the area's text against its background, and the height of its first line of ink. The text's
        /// colour is that of its strongest strokes (the 95th percentile), so anti-aliased edges do not read as pale text.
        /// False when the area holds too little ink to judge.
        /// </summary>
        internal static bool TextContrast(PixelImage picture, Rectangle area, out double ratio, out int lineHeight)
        {
            ratio = 0;
            lineHeight = 0;
            if (area.Width < 4 || area.Height < 4) return false;
            int background = Background(picture, area);
            double backgroundLuminance = RelativeLuminance(background);
            var ratios = new List<double>();
            bool inLine = false, lineDone = false;
            for (int y = area.Top; y < area.Bottom; y++)
            {
                bool rowHasInk = false;
                for (int x = area.Left; x < area.Right; x++)
                {
                    double l = RelativeLuminance(picture.At(x, y));
                    double r = (Math.Max(l, backgroundLuminance) + 0.05) / (Math.Min(l, backgroundLuminance) + 0.05);
                    if (r <= 1.2) continue;
                    ratios.Add(r);
                    rowHasInk = true;
                }
                if (lineDone) continue;
                if (rowHasInk) { lineHeight++; inLine = true; }
                else if (inLine) lineDone = true;
            }
            if (ratios.Count < 12 || ratios.Count < area.Width * area.Height * 0.005) return false;
            ratios.Sort();
            ratio = ratios[Math.Min(ratios.Count - 1, (int)(ratios.Count * 0.95))];
            return true;
        }
    }
}
