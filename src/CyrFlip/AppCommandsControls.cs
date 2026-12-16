using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>What a <c>control *</c> verb does to the control it names (ticket CYRFLP-0225).</summary>
    internal enum ControlAction
    {
        Press,
        Choose,
        Tick,
        Untick,
        SetText,
        Expand,
        Collapse,
        ScrollTo,
    }

    /// <summary>The UI Automation abilities of one control, as far as the control verbs use them (ticket CYRFLP-0225).</summary>
    [Flags]
    internal enum ControlAbilities
    {
        None = 0,
        Invoke = 1,
        Select = 2,
        Toggle = 4,
        /// <summary>A value that can be written: a value pattern that is not read-only.</summary>
        Value = 8,
        ExpandCollapse = 16,
        ScrollIntoView = 32,
    }

    internal enum ControlActStatus
    {
        Done,
        Unsupported,
        Disabled,
        Gone,
        Failed,
        TimedOut,
    }

    /// <summary>What the live control did with one action: done (and whether the program had answered), or why not.</summary>
    internal sealed class ControlActOutcome
    {
        private ControlActOutcome(ControlActStatus status, string did, bool settled)
        {
            Status = status;
            Did = did;
            Settled = settled;
        }

        public ControlActStatus Status { get; }
        /// <summary><c>invoked</c>, <c>selected</c>, <c>toggled</c>, <c>set</c>, <c>expanded</c>, <c>collapsed</c> or <c>scrolled</c>.</summary>
        public string Did { get; }
        /// <summary>False when the program had not returned from the call within the settle bound (a modal dialog it opened).</summary>
        public bool Settled { get; }

        public static ControlActOutcome Done(string did, bool settled = true) => new ControlActOutcome(ControlActStatus.Done, did, settled);
        public static ControlActOutcome Not(ControlActStatus status) => new ControlActOutcome(status, "", true);
    }

    /// <summary>
    /// One window's controls as the control verbs see them (ticket CYRFLP-0225): the reader's description of each control
    /// and, beside it, an opaque handle the live host acts through (a UI Automation element there, anything in the tests).
    /// </summary>
    internal sealed class ControlTree
    {
        public ControlTree(WindowReadResult read, IReadOnlyList<object?> handles)
        {
            Read = read;
            Handles = handles;
        }

        public WindowReadResult Read { get; }
        public IReadOnlyList<object?> Handles { get; }
        public WindowReadStatus Status => Read.Status;
        public IReadOnlyList<WindowControlInfo> Controls => Read.Controls;

        public object? HandleAt(int index) => index >= 0 && index < Handles.Count ? Handles[index] : null;

        public static ControlTree Fail(WindowReadStatus status) => new ControlTree(WindowReadResult.Fail(status), Array.Empty<object?>());
    }

    /// <summary>
    /// What the eight action verbs need from the desktop (ticket CYRFLP-0225): the windows, the elevation probe, this
    /// process's id (its own windows are refused), the controls of one window with handles, what a control can do, the
    /// action itself and the control as it looks afterwards. Tests supply a scripted fake.
    /// </summary>
    internal interface IControlCommandHost
    {
        IReadOnlyList<DesktopWindowInfo> VisibleWindows();
        bool IsWindowElevated(IntPtr window);
        uint OwnProcessId { get; }
        ControlTree ReadControls(IntPtr window, CancellationToken token);
        ControlAbilities AbilitiesOf(ControlTree tree, int index);
        ControlActOutcome Act(ControlTree tree, int index, ControlAction action, string? text, CancellationToken token);
        /// <summary>The control as it is now; null when it is gone.</summary>
        WindowControlInfo? Describe(ControlTree tree, int index);
    }

    /// <summary>
    /// Pure control matching for the control verbs (ticket CYRFLP-0225, the owner's choice on approval): the automation id
    /// first, then the visible name - both whole, trimmed and without regard to case - with <c>--kind</c> narrowing both.
    /// A part of a name never selects a control for an action; it only fills the "closest" list of a refusal.
    /// </summary>
    internal static class ControlMatcher
    {
        internal const int MaxCandidates = 5;
        private const int MaxShownNameChars = 60;

        internal static List<int> Find(IReadOnlyList<WindowControlInfo> controls, string query, string? kind)
        {
            string q = (query ?? "").Trim();
            var byId = new List<int>();
            var byName = new List<int>();
            if (q.Length == 0) return byId;
            for (int i = 0; i < controls.Count; i++)
            {
                WindowControlInfo c = controls[i];
                if (!KindMatches(c, kind)) continue;
                if (!string.IsNullOrEmpty(c.AutomationId)
                    && string.Equals(c.AutomationId!.Trim(), q, StringComparison.OrdinalIgnoreCase))
                    byId.Add(i);
                else if (c.Name.Length > 0 && string.Equals(c.Name.Trim(), q, StringComparison.OrdinalIgnoreCase))
                    byName.Add(i);
            }
            return byId.Count > 0 ? byId : byName;
        }

        /// <summary>
        /// The controls a refusal names when nothing matched: a name or automation id that contains the query (or that the
        /// query contains), then - with <c>--kind</c> - the controls of that kind; at most <see cref="MaxCandidates"/>.
        /// </summary>
        internal static List<int> Closest(IReadOnlyList<WindowControlInfo> controls, string query, string? kind)
        {
            string q = (query ?? "").Trim();
            var result = new List<int>();
            if (q.Length > 0)
            {
                for (int i = 0; i < controls.Count && result.Count < MaxCandidates; i++)
                {
                    WindowControlInfo c = controls[i];
                    if (Near(c.Name, q) || Near(c.AutomationId, q)) result.Add(i);
                }
            }
            if (!string.IsNullOrEmpty(kind))
            {
                for (int i = 0; i < controls.Count && result.Count < MaxCandidates; i++)
                {
                    if (!result.Contains(i) && KindMatches(controls[i], kind) && Nameable(controls[i])) result.Add(i);
                }
            }
            return result;
        }

        /// <summary>One control as a refusal names it: <c>button "OK" (id okButton)</c>.</summary>
        internal static string Show(WindowControlInfo c)
        {
            string name = c.Name.Trim();
            if (name.Length > MaxShownNameChars) name = AppCommandsWindowInspect.ClipText(name, MaxShownNameChars) + "..";
            string text = c.Kind + (name.Length > 0 ? " \"" + name + "\"" : "");
            if (!string.IsNullOrEmpty(c.AutomationId))
                text += " (id " + AppCommandsWindowInspect.ClipText(c.AutomationId!.Trim(), MaxShownNameChars) + ")";
            return text;
        }

        internal static string ShowList(IReadOnlyList<WindowControlInfo> controls, IEnumerable<int> indices)
            => string.Join("; ", indices.Take(MaxCandidates).Select(i => Show(controls[i])));

        private static bool KindMatches(WindowControlInfo c, string? kind)
            => string.IsNullOrEmpty(kind) || string.Equals(c.Kind, kind!.Trim(), StringComparison.OrdinalIgnoreCase);

        private static bool Near(string? text, string query)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string t = text!.Trim();
            return t.Length > 0
                && (t.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || (t.Length >= 3 && query.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        private static bool Nameable(WindowControlInfo c) => c.Name.Trim().Length > 0 || !string.IsNullOrEmpty(c.AutomationId);
    }

    /// <summary>
    /// The control verbs (ticket CYRFLP-0225, APP-COMMANDS rule 13): <c>control press</c>, <c>choose</c>, <c>tick</c>,
    /// <c>untick</c>, <c>set-text</c>, <c>expand</c>, <c>collapse</c> and <c>scroll-to</c> do in another program's window
    /// what a person does with its controls, through UI Automation - no mouse moved, no key pressed, the window left where
    /// it is - and <c>control wait</c> waits for a control's state instead of a guessed pause.
    ///
    /// <para>The eight actions act inside another program, so they are <c>writes-user-data</c> and run in the running copy
    /// behind the rule-13 setting (APP-COMMANDS 0.7 section 11's boundary for mutating verbs); <c>control wait</c> only
    /// reads the visible UI Automation tree, as <c>window read</c> does, and is a looking verb in the caller's own process
    /// (<see cref="AppCommandsLooking"/>). A password field is never filled and never read; CyrFlip's own windows and
    /// windows of programs that run as administrator are refused.</para>
    /// </summary>
    internal static class AppCommandsControls
    {
        public const int MaxNameChars = 256;
        public const int MaxValueChars = 256;
        public const int MaxAutomationIdChars = 128;
        /// <summary>How many same-named controls are asked what they can do before the answer is "more than one".</summary>
        private const int MaxAbilityProbes = 10;

        /// <summary>The verb words in <see cref="ControlAction"/> order; also the <c>action</c> member of the answer.</summary>
        private static readonly string[] Words =
        {
            "press", "choose", "tick", "untick", "set-text", "expand", "collapse", "scroll-to",
        };

        public static string WordOf(ControlAction action) => Words[(int)action];

        /// <summary>The action of a <c>control *</c> verb name, or null for <c>control wait</c> and any other verb.</summary>
        public static ControlAction? ActionOf(string verb)
        {
            const string prefix = "control ";
            if (verb == null || !verb.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            int index = Array.IndexOf(Words, verb.Substring(prefix.Length).ToLowerInvariant());
            return index >= 0 ? (ControlAction)index : (ControlAction?)null;
        }

        /// <summary>Whether a control with these abilities can do the action: press is what a click does (invoke, select or toggle).</summary>
        internal static bool Supports(ControlAction action, ControlAbilities abilities, string kind)
        {
            switch (action)
            {
                case ControlAction.Press:
                    return (abilities & (ControlAbilities.Invoke | ControlAbilities.Select | ControlAbilities.Toggle)) != 0;
                case ControlAction.Choose:
                    return (abilities & ControlAbilities.Select) != 0;
                case ControlAction.Tick:
                    return (abilities & ControlAbilities.Toggle) != 0
                        || ((abilities & ControlAbilities.Select) != 0 && IsRadio(kind));
                case ControlAction.Untick:
                    return (abilities & ControlAbilities.Toggle) != 0;
                case ControlAction.SetText:
                    return (abilities & ControlAbilities.Value) != 0;
                case ControlAction.Expand:
                case ControlAction.Collapse:
                    return (abilities & ControlAbilities.ExpandCollapse) != 0;
                default:
                    return (abilities & ControlAbilities.ScrollIntoView) != 0;
            }
        }

        /// <summary>The verb words a control with these abilities answers to, in the manifest's order.</summary>
        internal static List<string> WordsFor(ControlAbilities abilities, string kind)
        {
            var words = new List<string>();
            foreach (ControlAction action in (ControlAction[])Enum.GetValues(typeof(ControlAction)))
                if (Supports(action, abilities, kind)) words.Add(WordOf(action));
            return words;
        }

        /// <summary>
        /// Whether the control already is as the action would leave it, read from the state the reader gave it: a ticked
        /// box is not toggled again, a chosen item not chosen again, an open group not opened again.
        /// </summary>
        internal static bool AlreadySo(ControlAction action, WindowControlInfo c)
        {
            switch (action)
            {
                case ControlAction.Tick:
                    return HasState(c, "on") || (IsRadio(c.Kind) && HasState(c, "selected"));
                case ControlAction.Untick:
                    return HasState(c, "off");
                case ControlAction.Choose:
                    return HasState(c, "selected");
                case ControlAction.Expand:
                    return HasState(c, "expanded");
                case ControlAction.Collapse:
                    return HasState(c, "collapsed");
                default:
                    return false;
            }
        }

        // ------------------------------------------------------------------ the eight actions

        public static AppCommandResponse Act(AppCommandInvocation invocation, ControlAction action,
            IControlCommandHost host, Func<string, string> T, CancellationToken token)
        {
            try
            {
                if (!AppCommandsWindowInspect.TryParseHandleOption(invocation, T, out IntPtr? handleFilter, out AppCommandResponse? refusal))
                    return refusal!;
                if (!AppCommandsWindowInspect.TryParseFilters(invocation, requireAtLeastOne: !handleFilter.HasValue, T,
                        out uint? pidFilter, out string? titleFilter, out string? programFilter, out refusal))
                    return refusal!;
                if (!TryParseControl(invocation, T, out string query, out string? kind, out refusal))
                    return refusal!;
                string? text = action == ControlAction.SetText ? (invocation.Option("text") ?? "") : null;

                // The window: exactly one, not ours, on the screen, not above the caller.
                List<DesktopWindowInfo> matched = handleFilter.HasValue
                    ? AppCommandsWindowInspect.AllDetailsOf(host, pidFilter, programFilter)
                        .Select(d => d.Window)
                        .Where(w => w.Handle == handleFilter.Value && AppCommandsWindowInspect.Matches(w, pidFilter, titleFilter, programFilter))
                        .ToList()
                    : host.VisibleWindows()
                        .Where(w => AppCommandsWindowInspect.Matches(w, pidFilter, titleFilter, programFilter)).ToList();
                if (matched.Count == 0)
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("No open window matches. Check the pid, program name, or give a longer part of the window's title."));
                if (matched.Count > 1)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("More than one open window matches. Combine --window-pid, --program, or a longer part of --window-title so only one window is meant."));
                DesktopWindowInfo target = matched[0];
                if (target.Pid == host.OwnProcessId)
                    return AppCommandResponse.Refused(AppCommandReasons.OwnWindow, AppCommandExit.Permission,
                        T("The named window is CyrFlip's own. CyrFlip does not use its own controls on a command - a person changes its settings."));
                if (target.Minimized)
                    return Minimized(T);
                if (host.IsWindowElevated(target.Handle))
                    return Elevated(T);

                if (token.IsCancellationRequested) return TimedOut(T);
                ControlTree tree = host.ReadControls(target.Handle, token);
                AppCommandResponse? unreadable = Unreadable(tree.Status, T);
                if (unreadable != null) return unreadable;

                // The control: one, by automation id or whole name; several narrow to the visible ones, then to the ones
                // that can do the action.
                IReadOnlyList<WindowControlInfo> controls = tree.Controls;
                List<int> hits = ControlMatcher.Find(controls, query, kind);
                if (hits.Count == 0)
                    return NoControl(controls, query, kind, T);
                if (hits.Count > 1)
                {
                    List<int> visible = hits.Where(i => controls[i].HasBounds && !controls[i].Offscreen).ToList();
                    if (visible.Count > 0) hits = visible;
                }
                if (hits.Count > 1 && hits.Count <= MaxAbilityProbes)
                {
                    List<int> able = hits.Where(i => Supports(action, host.AbilitiesOf(tree, i), controls[i].Kind)).ToList();
                    if (able.Count > 0) hits = able;
                }
                if (hits.Count > 1)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "More than one control matches: {0}. Give its automation id, or add --kind.",
                            ControlMatcher.ShowList(controls, hits)));

                int index = hits[0];
                WindowControlInfo control = controls[index];
                if (action == ControlAction.SetText && control.IsPassword)
                    return PasswordRefused(T);

                ControlAbilities abilities = host.AbilitiesOf(tree, index);
                if (!Supports(action, abilities, control.Kind))
                    return Unsupported(abilities, control.Kind, T);
                if (action != ControlAction.ScrollTo && !control.Enabled)
                    return Disabled(T);

                string shown = ShownName(control);
                if (AlreadySo(action, control))
                    return AppCommandResponse.Done(
                        Localization.Format(T, "Nothing changed: \"{0}\" already was so.", shown),
                        Answer(target, action, "none", changed: false, settled: true, control));

                if (token.IsCancellationRequested) return TimedOut(T);
                ControlActOutcome outcome = host.Act(tree, index, action, text, token);
                switch (outcome.Status)
                {
                    case ControlActStatus.Done:
                        WindowControlInfo? after = outcome.Settled ? host.Describe(tree, index) : null;
                        string message = outcome.Settled
                            ? Localization.Format(T, DoneSentence(action), shown)
                            : Localization.Format(T, "Done with \"{0}\". The program has not finished answering yet - it may have opened a dialog.", shown);
                        return AppCommandResponse.Done(message, Answer(target, action, outcome.Did, changed: true, outcome.Settled, after));
                    case ControlActStatus.Unsupported:
                        return Unsupported(abilities & ~AbilityOf(action), control.Kind, T);
                    case ControlActStatus.Disabled:
                        return Disabled(T);
                    case ControlActStatus.Gone:
                        return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                            T("The control went away before CyrFlip could use it."));
                    case ControlActStatus.TimedOut:
                        return TimedOut(T);
                    default:
                        return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                            T("The control did not take the action."));
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                AppCommandsLog.Log("control " + WordOf(action), "internal", 0,
                    AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, ex.GetType().Name));
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        // ------------------------------------------------------------------ control wait

        /// <summary>
        /// <c>control wait</c>: looks at the window every <see cref="AppCommandsWindowInspect.PollIntervalMs"/> until the
        /// condition holds or <c>--timeout-ms</c> runs out. A window that is not there yet is waited for (and counts as
        /// gone); a minimized one is waited on; two windows, an elevated one, an unreadable one, or - for <c>enabled</c> and
        /// <c>text</c> - two controls answer at once.
        /// </summary>
        public static async Task<AppCommandResponse> Wait(AppCommandInvocation invocation,
            IWindowInspectCommandHost host, Func<string, string> T, CancellationToken token)
        {
            try
            {
                if (!AppCommandsWindowInspect.TryParseHandleOption(invocation, T, out IntPtr? handleFilter, out AppCommandResponse? refusal))
                    return refusal!;
                if (!AppCommandsWindowInspect.TryParseFilters(invocation, requireAtLeastOne: !handleFilter.HasValue, T,
                        out uint? pidFilter, out string? titleFilter, out string? programFilter, out refusal))
                    return refusal!;
                if (!TryParseControl(invocation, T, out string query, out string? kind, out refusal))
                    return refusal!;

                string until = (invocation.Option("until") ?? "").Trim().ToLowerInvariant();
                string? text = invocation.Option("text");
                if (until == "text" && string.IsNullOrEmpty(text))
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Give the text to wait for with --text."));
                if (until != "text" && text != null)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("--text goes only with --until text."));

                int timeoutMs = AppCommandsWindowInspect.DefaultWaitTimeoutMs;
                string? rawTimeout = invocation.Option("timeout-ms");
                if (rawTimeout != null
                    && !(int.TryParse(rawTimeout.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out timeoutMs)
                         && timeoutMs >= AppCommandsWindowInspect.MinWaitTimeoutMs && timeoutMs <= AppCommandsWindowInspect.MaxWaitTimeoutMs))
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "The timeout must be a whole number of milliseconds from {0} to {1}.",
                            AppCommandsWindowInspect.MinWaitTimeoutMs, AppCommandsWindowInspect.MaxWaitTimeoutMs));

                long start = host.ElapsedMs();
                DesktopWindowInfo? lastWindow = null;
                WindowControlInfo? lastControl = null;
                while (true)
                {
                    if (token.IsCancellationRequested) return TimedOut(T);

                    List<DesktopWindowInfo> matched = handleFilter.HasValue
                        ? AppCommandsWindowInspect.AllDetailsOf(host, pidFilter, programFilter)
                            .Select(d => d.Window)
                            .Where(w => w.Handle == handleFilter.Value && AppCommandsWindowInspect.Matches(w, pidFilter, titleFilter, programFilter))
                            .ToList()
                        : host.VisibleWindows()
                            .Where(w => AppCommandsWindowInspect.Matches(w, pidFilter, titleFilter, programFilter)).ToList();
                    if (matched.Count > 1)
                        return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                            T("More than one open window matches. Combine --window-pid, --program, or a longer part of --window-title so only one window is meant."));

                    bool readable = false;
                    lastWindow = matched.Count == 1 ? matched[0] : null;
                    lastControl = null;
                    if (lastWindow != null && !lastWindow.Minimized)
                    {
                        if (host.IsWindowElevated(lastWindow.Handle)) return Elevated(T);
                        WindowReadResult read = host.ReadWindow(lastWindow.Handle, token);
                        if (read.Status == WindowReadStatus.WindowElevated) return Elevated(T);
                        if (read.Status == WindowReadStatus.TimedOut) return TimedOut(T);
                        if (read.Status == WindowReadStatus.ReadFailed)
                            return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                                T("The named window's controls could not be read."));
                        if (read.Status == WindowReadStatus.Ok)
                        {
                            readable = true;
                            IReadOnlyList<WindowControlInfo> controls = read.Controls;
                            List<int> hits = ControlMatcher.Find(controls, query, kind);
                            if (hits.Count > 1 && (until == "enabled" || until == "text"))
                            {
                                List<int> visible = hits.Where(i => controls[i].HasBounds && !controls[i].Offscreen).ToList();
                                if (visible.Count > 0) hits = visible;
                                if (hits.Count > 1)
                                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                                        Localization.Format(T, "More than one control matches: {0}. Give its automation id, or add --kind.",
                                            ControlMatcher.ShowList(controls, hits)));
                            }
                            if (hits.Count > 0) lastControl = controls[hits[0]];
                            if (until == "text" && lastControl != null && lastControl.IsPassword)
                                return PasswordRefused(T);
                        }
                    }

                    bool holds;
                    switch (until)
                    {
                        case "gone":
                            holds = lastWindow == null || (readable && lastControl == null);
                            break;
                        case "enabled":
                            holds = lastControl != null && lastControl.Enabled;
                            break;
                        case "text":
                            holds = lastControl != null && Shows(lastControl, text!);
                            break;
                        default:
                            holds = lastControl != null;
                            break;
                    }

                    long elapsed = Math.Max(0, host.ElapsedMs() - start);
                    if (holds)
                        return AppCommandResponse.Done(T(HeldSentence(until)), WaitAnswer(lastWindow, until, elapsed, lastControl));

                    long remaining = timeoutMs - elapsed;
                    if (remaining <= 0)
                    {
                        AppCommandResponse expired = AppCommandResponse.Failed(AppCommandReasons.NotReached, AppCommandExit.NotReady,
                            T(ExpiredSentence(until)));
                        expired.Data = WaitAnswer(lastWindow, until, elapsed, lastControl);
                        return expired;
                    }

                    int step = (int)Math.Min(Math.Max(1, AppCommandsWindowInspect.PollIntervalMs), remaining);
                    try
                    {
                        await host.DelayAsync(step, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return TimedOut(T);
                    }
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                AppCommandsLog.Log("control wait", "internal", 0,
                    AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, ex.GetType().Name));
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        // ------------------------------------------------------------------ shared pieces

        private static bool TryParseControl(AppCommandInvocation invocation, Func<string, string> T,
            out string query, out string? kind, out AppCommandResponse? refusal)
        {
            refusal = null;
            query = (invocation.Option("control") ?? "").Trim();
            string? rawKind = invocation.Option("kind");
            kind = string.IsNullOrWhiteSpace(rawKind) ? null : rawKind!.Trim();
            if (query.Length == 0)
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("Name the control with --control: its automation id or its name as \"window read\" shows it."));
                return false;
            }
            return true;
        }

        /// <summary>The text condition: the control's value or its name contains the text, without regard to case. A password field never gets here.</summary>
        internal static bool Shows(WindowControlInfo c, string text)
            => (!string.IsNullOrEmpty(c.Value) && c.Value!.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
               || c.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool HasState(WindowControlInfo c, string word)
        {
            if (string.IsNullOrEmpty(c.State)) return false;
            foreach (string part in c.State!.Split(','))
                if (string.Equals(part.Trim(), word, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsRadio(string kind) => string.Equals(kind, "radio", StringComparison.OrdinalIgnoreCase);

        private static ControlAbilities AbilityOf(ControlAction action)
        {
            switch (action)
            {
                case ControlAction.Press: return ControlAbilities.Invoke | ControlAbilities.Select | ControlAbilities.Toggle;
                case ControlAction.Choose: return ControlAbilities.Select;
                case ControlAction.Tick:
                case ControlAction.Untick: return ControlAbilities.Toggle;
                case ControlAction.SetText: return ControlAbilities.Value;
                case ControlAction.Expand:
                case ControlAction.Collapse: return ControlAbilities.ExpandCollapse;
                default: return ControlAbilities.ScrollIntoView;
            }
        }

        private static string ShownName(WindowControlInfo c)
        {
            string name = c.Name.Trim();
            if (name.Length == 0 && !string.IsNullOrEmpty(c.AutomationId)) name = c.AutomationId!.Trim();
            if (name.Length == 0) name = c.Kind;
            return AppCommandsWindowInspect.ClipText(name, 80);
        }

        private static string DoneSentence(ControlAction action)
        {
            switch (action)
            {
                case ControlAction.Press: return "Pressed \"{0}\".";
                case ControlAction.Choose: return "Chose \"{0}\".";
                case ControlAction.Tick: return "Ticked \"{0}\".";
                case ControlAction.Untick: return "Unticked \"{0}\".";
                case ControlAction.SetText: return "Filled in \"{0}\".";
                case ControlAction.Expand: return "Opened \"{0}\".";
                case ControlAction.Collapse: return "Closed \"{0}\". (control)";
                default: return "Scrolled \"{0}\" into view.";
            }
        }

        private static string HeldSentence(string until)
        {
            switch (until)
            {
                case "gone": return "The control is gone.";
                case "enabled": return "The control is enabled.";
                case "text": return "The control shows the text.";
                default: return "The control is there.";
            }
        }

        private static string ExpiredSentence(string until)
        {
            switch (until)
            {
                case "gone": return "The control was still there when the time ran out.";
                case "enabled": return "The control was still disabled when the time ran out.";
                case "text": return "The control did not show the text in time.";
                default: return "The control did not appear in time.";
            }
        }

        private static AppCommandResponse NoControl(IReadOnlyList<WindowControlInfo> controls, string query, string? kind,
            Func<string, string> T)
        {
            List<int> closest = ControlMatcher.Closest(controls, query, kind);
            string message = closest.Count > 0
                ? Localization.Format(T, "No control of that window matches. Closest: {0}.", ControlMatcher.ShowList(controls, closest))
                : T("No control of that window matches. Read the window with \"window read\" to see its controls.");
            return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady, message);
        }

        private static AppCommandResponse Unsupported(ControlAbilities abilities, string kind, Func<string, string> T)
        {
            List<string> words = WordsFor(abilities, kind);
            string message = words.Count > 0
                ? Localization.Format(T, "That control cannot do this. It takes: {0}.", string.Join(", ", words))
                : T("That control takes none of the control commands.");
            return AppCommandResponse.Refused(AppCommandReasons.ActionUnsupported, AppCommandExit.Usage, message);
        }

        private static AppCommandResponse Disabled(Func<string, string> T)
            => AppCommandResponse.Failed(AppCommandReasons.ControlDisabled, AppCommandExit.NotReady,
                T("The control is disabled, so it cannot be used now."));

        private static AppCommandResponse PasswordRefused(Func<string, string> T)
            => AppCommandResponse.Refused(AppCommandReasons.PasswordField, AppCommandExit.Permission,
                T("That is a password field. CyrFlip never fills in or reads a password field."));

        private static AppCommandResponse Minimized(Func<string, string> T)
            => AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                T("The named window is minimized, so CyrFlip cannot use its controls. Restore it, then run the command again."));

        private static AppCommandResponse Elevated(Func<string, string> T)
            => AppCommandResponse.Refused(AppCommandReasons.Elevation, AppCommandExit.Permission,
                T("The named window runs as administrator, so CyrFlip cannot read its controls. Run CyrFlip as administrator, then try again."));

        private static AppCommandResponse TimedOut(Func<string, string> T)
            => AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                T("CyrFlip did not answer in time. It may still be working."));

        private static AppCommandResponse? Unreadable(WindowReadStatus status, Func<string, string> T)
        {
            switch (status)
            {
                case WindowReadStatus.WindowHidden: return Minimized(T);
                case WindowReadStatus.WindowElevated: return Elevated(T);
                case WindowReadStatus.TimedOut: return TimedOut(T);
                case WindowReadStatus.ReadFailed:
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("The named window's controls could not be read."));
                default: return null;
            }
        }

        /// <summary>The control as an answer names it: no geometry, never a password field's value.</summary>
        internal static Dictionary<string, object> ControlMap(WindowControlInfo c)
        {
            var map = new Dictionary<string, object>
            {
                ["kind"] = c.Kind,
                ["name"] = AppCommandsWindowInspect.ClipText(c.Name, MaxNameChars),
                ["enabled"] = c.Enabled,
            };
            if (!string.IsNullOrEmpty(c.AutomationId))
                map["automationId"] = AppCommandsWindowInspect.ClipText(c.AutomationId!, MaxAutomationIdChars);
            if (!string.IsNullOrEmpty(c.State)) map["state"] = c.State!;
            if (c.IsPassword) map["password"] = true;
            else if (!string.IsNullOrEmpty(c.Value)) map["value"] = AppCommandsWindowInspect.ClipText(c.Value!, MaxValueChars);
            if (c.Offscreen) map["offscreen"] = true;
            return map;
        }

        private static Dictionary<string, object> Answer(DesktopWindowInfo window, ControlAction action, string did,
            bool changed, bool settled, WindowControlInfo? control)
        {
            var data = new Dictionary<string, object>
            {
                ["title"] = AppCommandsWindowInspect.ClipTitle(window.Title),
                ["program"] = window.Program,
                ["pid"] = unchecked((int)window.Pid),
                ["action"] = WordOf(action),
                ["did"] = did,
                ["changed"] = changed,
                ["settled"] = settled,
            };
            if (control != null) data["control"] = ControlMap(control);
            return data;
        }

        private static Dictionary<string, object> WaitAnswer(DesktopWindowInfo? window, string until, long elapsed,
            WindowControlInfo? control)
        {
            var data = new Dictionary<string, object>
            {
                ["title"] = window != null ? AppCommandsWindowInspect.ClipTitle(window.Title) : "",
                ["program"] = window != null ? window.Program : "",
                ["pid"] = window != null ? unchecked((int)window.Pid) : 0,
                ["until"] = until,
                ["elapsedMs"] = (int)Math.Min(int.MaxValue, elapsed),
                ["seen"] = control != null,
            };
            if (control != null) data["control"] = ControlMap(control);
            return data;
        }
    }
}
