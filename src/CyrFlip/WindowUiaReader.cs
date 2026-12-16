using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Windows.Automation;

namespace CyrFlip
{
    /// <summary>
    /// Reads visible UI Automation elements in reading order for <c>window read</c> and
    /// <c>screenshot window --control</c> (ticket CYRFLP-0204). Runs on a pool thread with bounded traversal;
    /// password fields are named with <c>password: true</c> and their value is never queried or emitted.
    /// </summary>
    internal static class WindowUiaReader
    {
        internal const int MaxDepth = 16;
        internal const int MaxVisitedNodes = 2500;
        internal const int MaxEmittedControls = 500;
        internal const int MaxChildrenPerNode = 200;

        /// <summary>
        /// Reads the window's controls. With <paramref name="elements"/> the walk also hands back the UI Automation element
        /// of each control it reports, at the same index - what the control verbs act through (ticket CYRFLP-0225).
        /// </summary>
        internal static WindowReadResult ReadWindow(IntPtr hwnd, CancellationToken token, List<AutomationElement>? elements = null)
        {
            if (hwnd == IntPtr.Zero
                || !WindowInterop.IsWindow(hwnd)
                || !WindowInterop.IsWindowVisible(hwnd)
                || WindowInterop.IsIconic(hwnd))
            {
                return WindowReadResult.Fail(WindowReadStatus.WindowHidden);
            }
            if (WindowInterop.DwmGetWindowAttribute(hwnd, WindowInterop.DWMWA_CLOAKED,
                    out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return WindowReadResult.Fail(WindowReadStatus.WindowHidden);
            }
            if (CyrFlipContext.IsWindowElevated(hwnd))
            {
                return WindowReadResult.Fail(WindowReadStatus.WindowElevated);
            }

            AutomationElement? root;
            try
            {
                root = AutomationElement.FromHandle(hwnd);
            }
            catch (UnauthorizedAccessException)
            {
                return WindowReadResult.Fail(WindowReadStatus.WindowElevated);
            }
            catch (ElementNotAvailableException)
            {
                return WindowReadResult.Fail(WindowReadStatus.WindowHidden);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return WindowReadResult.Fail(WindowReadStatus.ReadFailed);
            }

            if (root == null) return WindowReadResult.Fail(WindowReadStatus.ReadFailed);

            TreeWalker walker = TreeWalker.ControlViewWalker;
            var controls = new List<WindowControlInfo>();
            var stack = new Stack<NodeEntry>();
            bool traversalTruncated = false;
            int visited = 0;

            PushChildren(root, 0, walker, stack, token, ref traversalTruncated);
            if (token.IsCancellationRequested) return WindowReadResult.Fail(WindowReadStatus.TimedOut);

            while (stack.Count > 0)
            {
                if (token.IsCancellationRequested)
                    return WindowReadResult.Fail(WindowReadStatus.TimedOut);

                if (visited >= MaxVisitedNodes || controls.Count >= MaxEmittedControls)
                {
                    traversalTruncated = true;
                    break;
                }

                NodeEntry entry = stack.Pop();
                visited++;

                WindowControlInfo? info = TryReadElement(entry.Element, entry.Depth, out bool skipSubtree);
                if (skipSubtree) continue;

                if (info != null && !IsAnonymousEmptyContainer(info))
                {
                    controls.Add(info);
                    elements?.Add(entry.Element);
                    if (controls.Count >= MaxEmittedControls)
                    {
                        traversalTruncated = true;
                        break;
                    }
                }

                if (entry.Depth < MaxDepth)
                {
                    PushChildren(entry.Element, entry.Depth + 1, walker, stack, token, ref traversalTruncated);
                    if (token.IsCancellationRequested)
                        return WindowReadResult.Fail(WindowReadStatus.TimedOut);
                }
            }

            return WindowReadResult.Ok(controls, traversalTruncated);
        }

        private static void PushChildren(AutomationElement parent, int childDepth, TreeWalker walker,
            Stack<NodeEntry> stack, CancellationToken token, ref bool traversalTruncated)
        {
            var children = new List<AutomationElement>();
            try
            {
                AutomationElement? child = walker.GetFirstChild(parent);
                while (child != null)
                {
                    if (token.IsCancellationRequested) return;
                    if (children.Count >= MaxChildrenPerNode)
                    {
                        traversalTruncated = true;
                        break;
                    }
                    children.Add(child);
                    child = walker.GetNextSibling(child);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                // A disappearing or misbehaving node stops only its own child walk.
            }

            for (int i = children.Count - 1; i >= 0; i--)
            {
                stack.Push(new NodeEntry(children[i], childDepth));
            }
        }

        /// <summary>
        /// One element as the reader describes it, read now (ticket CYRFLP-0225: the control after an action); null when the
        /// element is gone - a vanished element would otherwise read as a password field, the reader's cautious default.
        /// </summary>
        internal static WindowControlInfo? Describe(AutomationElement element, int depth)
        {
            try
            {
                if (element.Current.ProcessId == 0) return null;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return null;
            }
            return TryReadElement(element, depth, out _);
        }

        private static WindowControlInfo? TryReadElement(AutomationElement element, int depth, out bool skipSubtree)
        {
            skipSubtree = false;
            try
            {
                ControlType? controlType = SafeGet(() => element.Current.ControlType, null);
                if (controlType == ControlType.ScrollBar
                    || controlType == ControlType.Thumb
                    || controlType == ControlType.Separator)
                {
                    skipSubtree = true;
                    return null;
                }

                // Check password flag before touching any value pattern; on failure, stay conservative.
                bool isPassword = SafeGet(() => element.Current.IsPassword, true);
                string name = (SafeGet(() => element.Current.Name, "") ?? "").Trim();
                string automationId = (SafeGet(() => element.Current.AutomationId, "") ?? "").Trim();
                bool enabled = SafeGet(() => element.Current.IsEnabled, true);
                bool offscreen = SafeGet(() => element.Current.IsOffscreen, false);
                string localizedType = (SafeGet(() => element.Current.LocalizedControlType, "") ?? "").Trim();

                int x = 0, y = 0, width = 0, height = 0;
                System.Windows.Rect rect = SafeGet(() => element.Current.BoundingRectangle, System.Windows.Rect.Empty);
                if (TryValidBounds(rect, out int rx, out int ry, out int rw, out int rh))
                {
                    x = rx;
                    y = ry;
                    width = rw;
                    height = rh;
                }

                string? state = ReadState(element, out bool hasToggle);
                string kind = NormalizeKind(controlType, localizedType, isPassword, hasToggle);
                string? value = isPassword ? null : ReadValue(element);

                return new WindowControlInfo(
                    kind,
                    name,
                    depth,
                    enabled,
                    isPassword,
                    value,
                    state,
                    automationId.Length > 0 ? automationId : null,
                    x, y, width, height,
                    offscreen);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return null;
            }
        }

        private static string? ReadState(AutomationElement element, out bool hasToggle)
        {
            hasToggle = false;
            var states = new List<string>(3);

            try
            {
                if (element.TryGetCurrentPattern(TogglePattern.Pattern, out object toggleObj)
                    && toggleObj is TogglePattern toggle)
                {
                    hasToggle = true;
                    switch (toggle.Current.ToggleState)
                    {
                        case ToggleState.On: states.Add("on"); break;
                        case ToggleState.Off: states.Add("off"); break;
                        case ToggleState.Indeterminate: states.Add("indeterminate"); break;
                    }
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { }

            try
            {
                if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object selObj)
                    && selObj is SelectionItemPattern sel)
                {
                    states.Add(sel.Current.IsSelected ? "selected" : "unselected");
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { }

            try
            {
                if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object expObj)
                    && expObj is ExpandCollapsePattern exp)
                {
                    switch (exp.Current.ExpandCollapseState)
                    {
                        case ExpandCollapseState.Expanded: states.Add("expanded"); break;
                        case ExpandCollapseState.Collapsed: states.Add("collapsed"); break;
                        case ExpandCollapseState.PartiallyExpanded: states.Add("partially-expanded"); break;
                    }
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { }

            return states.Count > 0 ? string.Join(", ", states) : null;
        }

        private static string? ReadValue(AutomationElement element)
        {
            try
            {
                if (element.TryGetCurrentPattern(ValuePattern.Pattern, out object valObj)
                    && valObj is ValuePattern val)
                {
                    string? text = val.Current.Value;
                    if (!string.IsNullOrEmpty(text)) return text;
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { }

            try
            {
                if (element.TryGetCurrentPattern(RangeValuePattern.Pattern, out object rangeObj)
                    && rangeObj is RangeValuePattern range)
                {
                    double v = range.Current.Value;
                    if (!double.IsNaN(v) && !double.IsInfinity(v))
                        return v.ToString(CultureInfo.InvariantCulture);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { }

            return null;
        }

        internal static string NormalizeKind(ControlType? controlType, string localizedType,
            bool isPassword, bool hasToggle)
        {
            if (isPassword) return "password";
            if (controlType == null) return "custom";
            if (controlType == ControlType.Header || controlType == ControlType.HeaderItem) return "heading";
            if (controlType == ControlType.Text && string.Equals(localizedType, "heading", StringComparison.OrdinalIgnoreCase))
                return "heading";
            if (controlType == ControlType.Custom && hasToggle) return "switch";
            if (controlType == ControlType.Button || controlType == ControlType.SplitButton) return "button";
            if (controlType == ControlType.CheckBox) return "checkbox";
            if (controlType == ControlType.RadioButton) return "radio";
            if (controlType == ControlType.Edit) return "edit";
            if (controlType == ControlType.Text) return "text";
            if (controlType == ControlType.Group) return "group";
            if (controlType == ControlType.Pane) return "pane";
            if (controlType == ControlType.Tab) return "tab-list";
            if (controlType == ControlType.TabItem) return "tab";
            if (controlType == ControlType.ComboBox) return "combobox";
            if (controlType == ControlType.List) return "list";
            if (controlType == ControlType.ListItem) return "list-item";
            if (controlType == ControlType.Tree) return "tree";
            if (controlType == ControlType.TreeItem) return "tree-item";
            if (controlType == ControlType.Menu || controlType == ControlType.MenuBar) return "menu";
            if (controlType == ControlType.MenuItem) return "menu-item";
            if (controlType == ControlType.Hyperlink) return "link";
            if (controlType == ControlType.Slider) return "slider";
            if (controlType == ControlType.Spinner) return "spinner";
            if (controlType == ControlType.ProgressBar) return "progress";
            if (controlType == ControlType.StatusBar) return "status-bar";
            if (controlType == ControlType.ToolBar) return "toolbar";
            if (controlType == ControlType.Table || controlType == ControlType.DataGrid) return "table";
            if (controlType == ControlType.DataItem) return "row";
            if (controlType == ControlType.Document) return "document";
            if (controlType == ControlType.Window) return "window";
            if (controlType == ControlType.Custom) return "custom";

            string prog = controlType.ProgrammaticName ?? "";
            const string prefix = "ControlType.";
            if (prog.StartsWith(prefix, StringComparison.Ordinal))
                prog = prog.Substring(prefix.Length);
            return prog.Length > 0 ? prog.ToLowerInvariant() : "custom";
        }

        private static bool IsAnonymousEmptyContainer(WindowControlInfo info)
        {
            if (info.Name.Length > 0 || !string.IsNullOrEmpty(info.State)
                || !string.IsNullOrEmpty(info.Value) || !string.IsNullOrEmpty(info.AutomationId))
                return false;
            return info.Kind == "window" || info.Kind == "pane" || info.Kind == "group" || info.Kind == "custom";
        }

        internal static bool TryValidBounds(System.Windows.Rect rect, out int x, out int y, out int width, out int height)
        {
            x = 0; y = 0; width = 0; height = 0;
            if (rect.IsEmpty) return false;
            if (double.IsNaN(rect.X) || double.IsInfinity(rect.X)
                || double.IsNaN(rect.Y) || double.IsInfinity(rect.Y)
                || double.IsNaN(rect.Width) || double.IsInfinity(rect.Width)
                || double.IsNaN(rect.Height) || double.IsInfinity(rect.Height))
                return false;
            if (rect.Width <= 0 || rect.Height <= 0) return false;
            if (rect.X < -32768 || rect.Y < -32768 || rect.Width > 32768 || rect.Height > 32768) return false;
            x = (int)Math.Round(rect.X);
            y = (int)Math.Round(rect.Y);
            width = (int)Math.Round(rect.Width);
            height = (int)Math.Round(rect.Height);
            return width > 0 && height > 0;
        }

        private static T SafeGet<T>(Func<T> getter, T fallback)
        {
            try { return getter(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return fallback; }
        }

        private readonly struct NodeEntry
        {
            public NodeEntry(AutomationElement element, int depth)
            {
                Element = element;
                Depth = depth;
            }

            public AutomationElement Element { get; }
            public int Depth { get; }
        }
    }
}
