using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Automation;

namespace CyrFlip
{
    /// <summary>
    /// The live half of the control verbs (ticket CYRFLP-0225): the window's controls with their UI Automation elements
    /// (<see cref="WindowUiaReader"/>'s own walk), what each element can do, the action through its pattern, and the
    /// element as it looks afterwards. No mouse moves and no key is sent; the window is not brought forward.
    ///
    /// <para>A pattern call is made on a background thread of its own and given <see cref="SettleMs"/>: a press that opens
    /// a modal dialog does not return until the dialog closes, so after the bound the answer is "done, not settled" and the
    /// call finishes by itself whenever the program lets it. Runs on any thread but the keyboard hook's.</para>
    /// </summary>
    internal static class WindowUiaActor
    {
        internal const int SettleMs = 5000;
        private const int MaxToggles = 3;

        internal static ControlTree ReadControls(IntPtr hwnd, CancellationToken token)
        {
            var elements = new List<AutomationElement>();
            WindowReadResult read = WindowUiaReader.ReadWindow(hwnd, token, elements);
            if (read.Status != WindowReadStatus.Ok || elements.Count != read.Controls.Count)
                return read.Status == WindowReadStatus.Ok ? ControlTree.Fail(WindowReadStatus.ReadFailed) : ControlTree.Fail(read.Status);
            var handles = new List<object?>(elements.Count);
            foreach (AutomationElement element in elements) handles.Add(element);
            return new ControlTree(read, handles);
        }

        internal static ControlAbilities AbilitiesOf(object? handle)
        {
            if (!(handle is AutomationElement element)) return ControlAbilities.None;
            ControlAbilities abilities = ControlAbilities.None;
            if (Has(element, InvokePattern.Pattern)) abilities |= ControlAbilities.Invoke;
            if (Has(element, SelectionItemPattern.Pattern)) abilities |= ControlAbilities.Select;
            if (Has(element, TogglePattern.Pattern)) abilities |= ControlAbilities.Toggle;
            if (Has(element, ExpandCollapsePattern.Pattern)) abilities |= ControlAbilities.ExpandCollapse;
            if (Has(element, ScrollItemPattern.Pattern)) abilities |= ControlAbilities.ScrollIntoView;
            try
            {
                if (element.TryGetCurrentPattern(ValuePattern.Pattern, out object valueObj)
                    && valueObj is ValuePattern value && !value.Current.IsReadOnly)
                    abilities |= ControlAbilities.Value;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
            return abilities;
        }

        internal static WindowControlInfo? Describe(object? handle)
            => handle is AutomationElement element ? WindowUiaReader.Describe(element, 0) : null;

        /// <summary>
        /// Does the action: the pattern is chosen here, on the caller's thread, so the answer can say what was done even when
        /// the program keeps the call; the call itself runs on its own background thread within <see cref="SettleMs"/>.
        /// </summary>
        internal static ControlActOutcome Act(object? handle, string kind, ControlAction action, string? text, CancellationToken token)
        {
            if (!(handle is AutomationElement element)) return ControlActOutcome.Not(ControlActStatus.Gone);
            ControlAbilities abilities = AbilitiesOf(element);
            string? did = Plan(action, abilities, kind);
            if (did == null) return ControlActOutcome.Not(ControlActStatus.Unsupported);

            ControlActOutcome? result = null;
            var finished = new ManualResetEventSlim(false);
            var worker = new Thread(() =>
            {
                ControlActOutcome outcome;
                try { outcome = Perform(element, action, did, text); }
                catch (ElementNotEnabledException) { outcome = ControlActOutcome.Not(ControlActStatus.Disabled); }
                catch (ElementNotAvailableException) { outcome = ControlActOutcome.Not(ControlActStatus.Gone); }
                catch (InvalidOperationException) { outcome = ControlActOutcome.Not(ControlActStatus.Unsupported); }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    LauncherLog.Log("Command: control " + AppCommandsControls.WordOf(action) + " failed: " + ex.GetType().Name);
                    outcome = ControlActOutcome.Not(ControlActStatus.Failed);
                }
                result = outcome;
                // Never disposed: a call the program kept may finish after the command has answered.
                finished.Set();
            })
            {
                IsBackground = true,
                Name = "CyrFlip control action",
            };
            // UI Automation clients belong on MTA threads; an STA caller waiting on a provider can deadlock.
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();

            int signalled = WaitHandle.WaitAny(new[] { finished.WaitHandle, token.WaitHandle }, SettleMs);
            // The event's set and wait order the write of result before this read.
            if (signalled == 0) return result ?? ControlActOutcome.Not(ControlActStatus.Failed);
            if (signalled == 1) return ControlActOutcome.Not(ControlActStatus.TimedOut);
            return ControlActOutcome.Done(did, settled: false);
        }

        /// <summary>The <c>did</c> word of the pattern the action will use; null when the control has none of them.</summary>
        private static string? Plan(ControlAction action, ControlAbilities abilities, string kind)
        {
            bool invoke = (abilities & ControlAbilities.Invoke) != 0;
            bool select = (abilities & ControlAbilities.Select) != 0;
            bool toggle = (abilities & ControlAbilities.Toggle) != 0;
            switch (action)
            {
                case ControlAction.Press:
                    return invoke ? "invoked" : select ? "selected" : toggle ? "toggled" : null;
                case ControlAction.Choose:
                    return select ? "selected" : null;
                case ControlAction.Tick:
                    return toggle ? "toggled"
                        : select && string.Equals(kind, "radio", StringComparison.OrdinalIgnoreCase) ? "selected" : null;
                case ControlAction.Untick:
                    return toggle ? "toggled" : null;
                case ControlAction.SetText:
                    return (abilities & ControlAbilities.Value) != 0 ? "set" : null;
                case ControlAction.Expand:
                    return (abilities & ControlAbilities.ExpandCollapse) != 0 ? "expanded" : null;
                case ControlAction.Collapse:
                    return (abilities & ControlAbilities.ExpandCollapse) != 0 ? "collapsed" : null;
                default:
                    return (abilities & ControlAbilities.ScrollIntoView) != 0 ? "scrolled" : null;
            }
        }

        private static ControlActOutcome Perform(AutomationElement element, ControlAction action, string did, string? text)
        {
            switch (did)
            {
                case "invoked":
                    ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    break;
                case "selected":
                    ((SelectionItemPattern)element.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                    break;
                case "toggled":
                    var toggle = (TogglePattern)element.GetCurrentPattern(TogglePattern.Pattern);
                    if (action == ControlAction.Press)
                    {
                        toggle.Toggle();
                        break;
                    }
                    // Tick and untick: a three-state box goes round on, off, indeterminate, so toggle until it is there.
                    ToggleState want = action == ControlAction.Tick ? ToggleState.On : ToggleState.Off;
                    for (int i = 0; i < MaxToggles && toggle.Current.ToggleState != want; i++) toggle.Toggle();
                    if (toggle.Current.ToggleState != want) return ControlActOutcome.Not(ControlActStatus.Failed);
                    break;
                case "set":
                    var value = (ValuePattern)element.GetCurrentPattern(ValuePattern.Pattern);
                    if (value.Current.IsReadOnly) return ControlActOutcome.Not(ControlActStatus.Unsupported);
                    value.SetValue(text ?? "");
                    break;
                case "expanded":
                    ((ExpandCollapsePattern)element.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                    break;
                case "collapsed":
                    ((ExpandCollapsePattern)element.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Collapse();
                    break;
                default:
                    ((ScrollItemPattern)element.GetCurrentPattern(ScrollItemPattern.Pattern)).ScrollIntoView();
                    break;
            }
            return ControlActOutcome.Done(did);
        }

        private static bool Has(AutomationElement element, AutomationPattern pattern)
        {
            try { return element.TryGetCurrentPattern(pattern, out _); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return false; }
        }
    }
}
