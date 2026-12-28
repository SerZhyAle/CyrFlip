using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// Whether the focused control currently holds a text selection. Deliberately three-valued:
    /// there is no universal API for this question, and pretending "we could not tell" means "no"
    /// would grey out working commands - the one failure the user notices immediately.
    /// </summary>
    internal enum SelectionState
    {
        /// <summary>Something is selected.</summary>
        Present,
        /// <summary>Every source that could answer says nothing is selected.</summary>
        Absent,
        /// <summary>No source could tell. Treated as <see cref="Present"/> by the menu - see remarks.</summary>
        Unknown,
    }

    /// <summary>One source's answer: the state it is sure of, plus the selected text if it hands it over.</summary>
    internal readonly struct SelectionAnswer
    {
        public readonly SelectionState State;
        /// <summary>The selected text when this source could read it without touching the clipboard.</summary>
        public readonly string? Text;

        private SelectionAnswer(SelectionState state, string? text)
        {
            State = state;
            Text = string.IsNullOrEmpty(text) ? null : text;
        }

        public static readonly SelectionAnswer Unknown = new SelectionAnswer(SelectionState.Unknown, null);
        public static readonly SelectionAnswer Absent = new SelectionAnswer(SelectionState.Absent, null);
        public static SelectionAnswer Present(string? text = null) => new SelectionAnswer(SelectionState.Present, text);
    }

    /// <summary>
    /// One source's answer as the menu's diagnostics line reports it (S0133): the source's fixed
    /// name, the state it answered, and - when it handed text over - the character count. The count
    /// only, never the text: <c>context-menu.log</c> records the shape of a selection, not its content.
    /// </summary>
    internal readonly struct SelectionSourceAnswer
    {
        public readonly string Source;
        public readonly SelectionState State;
        /// <summary>Characters the source could read, or null when it read none.</summary>
        public readonly int? TextChars;

        internal SelectionSourceAnswer(string source, SelectionState state, int? textChars)
        {
            Source = source;
            State = state;
            TextChars = textChars;
        }
    }

    /// <summary>What one probe found: the verdict and, when a source gave it, the selected text.</summary>
    internal sealed class SelectionSnapshot
    {
        public SelectionSnapshot(SelectionState state, string? text = null, LaunchTarget? launch = null,
            IReadOnlyList<SelectionSourceAnswer>? sourceAnswers = null)
        {
            State = state;
            Text = string.IsNullOrEmpty(text) ? null : text;
            Launch = launch;
            SourceAnswers = sourceAnswers;
        }

        public SelectionState State { get; }

        /// <summary>
        /// What <see cref="LaunchTargets"/> made of <see cref="Text"/>, parsed on the probe's own
        /// thread (ticket S0008, LS-1): deciding whether a path exists is file-system work, and the
        /// UI thread that draws the menu is the one both low-level hooks live on.
        /// </summary>
        public LaunchTarget? Launch { get; }

        /// <summary>
        /// The selection itself when it could be read through the accessibility stack - null
        /// otherwise, which is an ordinary outcome, not a failure. It is what "Launch" parses; every
        /// other command works on the real selection through the usual synthesized Ctrl+C.
        /// </summary>
        public string? Text { get; }

        /// <summary>
        /// Each source's own answer, in asking order, when the probe finished collecting (S0133) -
        /// verdicts and counts, never text. Null on a snapshot the probe did not answer (the pre-probe
        /// Unknown), which is how the diagnostics line avoids guessing about a greyed menu.
        /// </summary>
        public IReadOnlyList<SelectionSourceAnswer>? SourceAnswers { get; }

        /// <summary>
        /// The read stopped at the cap, so <see cref="Text"/> is a prefix of the selection rather
        /// than the selection. The menu says so with a "+" instead of printing the ceiling as a fact.
        /// </summary>
        public bool Truncated => Text != null && Text.Length >= SelectionProbe.MaxTextChars;

        public static readonly SelectionSnapshot Unknown = new SelectionSnapshot(SelectionState.Unknown);

        /// <summary>The same snapshot with the text's launch target attached - the trace travels with it.</summary>
        public SelectionSnapshot WithLaunch(LaunchTarget? launch) => new SelectionSnapshot(State, Text, launch, SourceAnswers);
    }

    /// <summary>
    /// Answers "is there a selection right now, and what does it say?" for the text context menu
    /// (spec §6), by asking the same accessibility stack that already carries the caret overlay.
    /// Each source is asked twice over: about the <b>focused</b> element and about the element
    /// <b>under the pointer</b>.
    ///
    ///   1. <c>EM_GETSEL</c> on the window - classic Edit/RichEdit controls, microseconds.
    ///   2. IAccessible2 <c>nSelections</c>/<c>selection</c>/<c>text</c> (<see cref="Ia2Caret"/>) - Chromium/Electron.
    ///   3. managed UIA <c>TextPattern.GetSelection</c> - WinUI/UWP/WPF.
    ///
    /// The Win32 source is gated on the window class: <c>EM_GETSEL</c> sent to something that is not
    /// an edit control reaches <c>DefWindowProc</c> and comes back as 0, i.e. a confident, wrong
    /// "nothing is selected".
    ///
    /// <b>Why the pointer is asked at all.</b> Every source used to describe the focused element
    /// alone, and the menu greyed Copy on the first definite answer it got. Read-only text is
    /// precisely where that goes wrong: a page, a chat transcript, a log view, a PDF - the selection
    /// is under the pointer while the keyboard focus sits in a search box, a container node or
    /// nowhere useful, so a source would confidently report "nothing selected" about an element the
    /// user was not pointing at, and Copy went grey beside a live selection.
    ///
    /// <b>No source may veto another's sighting.</b> A <see cref="SelectionState.Present"/> from any
    /// source wins; <see cref="SelectionState.Absent"/> is the verdict only when every source that
    /// could answer at all agreed there is nothing. Being wrong in that direction costs a command
    /// that runs and quietly does nothing - the behaviour every CyrFlip operation already has
    /// ("no selection → no-op", spec §5.3) - while the other direction is a visible bug.
    ///
    /// <b>What this never does:</b> probe by synthesizing Ctrl+C. That would put the text on the
    /// clipboard purely to draw a menu, and the clipboard history - which by design drops nothing -
    /// would record it as an ordinary copy.
    /// </summary>
    internal static class SelectionProbe
    {
        /// <summary>How long the probe may keep working before whatever it has is final.</summary>
        public const int BudgetMs = 250;

        /// <summary>
        /// The longest <see cref="Run.Collect"/> will block the UI thread. It is far below the
        /// budget on purpose: the keyboard hook shares this thread, and Windows drops a low-level
        /// hook that overruns <c>LowLevelHooksTimeout</c> (~300 ms). A probe that has not finished
        /// by then simply answers Unknown, i.e. everything enabled.
        /// </summary>
        public const int MaxWaitMs = 90;

        /// <summary>
        /// Longest selection carried back. It is no longer "enough for a link" but "enough to count":
        /// the menu prints the size of the selection, and a ceiling the user can reach silently turns
        /// that number into a lie. 64K of text costs nothing to carry and is read on the probe's own
        /// thread; past it the counts are printed with a "+" (see <see cref="SelectionStats.Format"/>).
        /// </summary>
        public const int MaxTextChars = 65536;

        /// <summary>
        /// Maximum parent hops when walking UIA ancestors from a hit-tested leaf to its enclosing
        /// <c>TextPattern</c> container (e.g. Chromium's <c>Document</c>).
        /// </summary>
        internal const int MaxUiaAncestorDepth = 24;

        private const uint SendTimeoutMs = 100;

        /// <summary>
        /// The decision itself, kept free of interop so it can be unit-tested: ask every source, let
        /// any sighting win, and keep the <b>longest</b> text anyone handed over.
        ///
        /// <b>Longest, not first</b>, because a source can answer about one node rather than about
        /// the selection: measured on Chromium, IA2 hands back only the part of the selection inside
        /// the element under the pointer - a run of syntax-highlighted code, a single styled word -
        /// so the first text to arrive was routinely one character of a selected paragraph. Since no
        /// source announces that it is giving a fragment, the only honest tie-break is length. Every
        /// source is therefore asked, which the probe can afford: it runs on its own thread while the
        /// user is still holding the button, and <see cref="Run.Collect"/> caps what the UI thread
        /// can lose to it regardless.
        /// </summary>
        internal static SelectionSnapshot Decide(IEnumerable<Func<SelectionAnswer>> sources)
        {
            if (sources == null) return SelectionSnapshot.Unknown;

            bool present = false, absent = false;
            string? text = null;
            foreach (Func<SelectionAnswer> source in sources)
            {
                SelectionAnswer answer;
                try { answer = source(); }
                catch { continue; } // a source that throws is a source that does not know

                if (answer.State == SelectionState.Present)
                {
                    present = true;
                    if (answer.Text != null && (text == null || answer.Text.Length > text.Length))
                        text = answer.Text;
                }
                else if (answer.State == SelectionState.Absent)
                {
                    absent = true;
                }
            }

            if (present) return new SelectionSnapshot(SelectionState.Present, text);
            return new SelectionSnapshot(absent ? SelectionState.Absent : SelectionState.Unknown);
        }

        /// <summary>
        /// Ask the real sources about the focused element and about the element under
        /// (<paramref name="x"/>, <paramref name="y"/>). Must run on an MTA thread - see <see cref="Worker"/>.
        /// Each source records its answer into the trace, so the menu's log line can name every
        /// source's own verdict for this opening (S0133) instead of only the aggregate one.
        /// </summary>
        public static SelectionSnapshot Probe(int x, int y)
        {
            IntPtr pointerWindow = WindowFromPoint(new POINT { X = x, Y = y });
            IntPtr focusWindow = FocusedWindow();
            bool untrustedAbsent = IsUntrustedAbsentWindow(pointerWindow) || IsUntrustedAbsentWindow(focusWindow);
            var trace = new List<SelectionSourceAnswer>();
            SelectionSnapshot answered = Decide(Sources(x, y, pointerWindow, focusWindow, trace));
            return FinalizeVerdict(new SelectionSnapshot(answered.State, answered.Text, null, trace), untrustedAbsent);
        }

        /// <summary>
        /// True when <paramref name="className"/> belongs to a non-Win32-edit surface inside a VS Code-family
        /// editor (<see cref="EditorCaretSignal.EditorProcesses"/>). Unless Screen Reader Optimized mode is on,
        /// Monaco renders selections visually without syncing them into its hidden textarea, so IA2 and UIA
        /// both report a confident <see cref="SelectionState.Absent"/> beside a live selection (CYRFLP-0087).
        /// Native Win32 Edit/RichEdit controls (such as file dialogs) keep trusting <c>EM_GETSEL</c>.
        /// </summary>
        internal static bool IsUntrustedAbsentHost(string? className, string? imagePath)
            => !IsEditClass(className) && EditorCaretSignal.IsEditorImage(imagePath);

        /// <summary>
        /// Degrade an aggregate <see cref="SelectionState.Absent"/> verdict to <see cref="SelectionState.Unknown"/>
        /// when the target host cannot reliably report "nothing selected" through accessibility. Preserves
        /// <see cref="SelectionState.Present"/> (including text/stats when Screen Reader mode is on) and keeps
        /// the raw per-source trace intact for <c>context-menu.log</c>.
        /// </summary>
        internal static SelectionSnapshot FinalizeVerdict(SelectionSnapshot snapshot, bool untrustedAbsent)
        {
            if (!untrustedAbsent || snapshot.State != SelectionState.Absent)
                return snapshot;
            return new SelectionSnapshot(SelectionState.Unknown, snapshot.Text, snapshot.Launch, snapshot.SourceAnswers);
        }

        private static bool IsUntrustedAbsentWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            return IsUntrustedAbsentHost(ClassNameOf(hwnd), EditorCaretSignal.ProcessImagePath(hwnd));
        }

        /// <summary>
        /// The source list, cheapest and most likely first. The pointer comes before the focus in
        /// each pair: the menu opens over the text the user means, and that is the element whose
        /// answer describes it. The names are what the diagnostics line prints: one label per
        /// source, stable across releases so two recordings of the same window stay comparable.
        /// </summary>
        private static IEnumerable<Func<SelectionAnswer>> Sources(
            int x, int y, IntPtr pointerWindow, IntPtr focusWindow, List<SelectionSourceAnswer> trace)
        {
            yield return Traced(trace, "edit@pointer", () => FromEditControl(pointerWindow));
            if (focusWindow != pointerWindow)
                yield return Traced(trace, "edit@focus", () => FromEditControl(focusWindow));
            yield return Traced(trace, "ia2@pointer", () => FromPointerIa2(Ia2Caret.ReadSelectionAt(x, y)));
            yield return Traced(trace, "ia2@focus", () => FromAnswer(Ia2Caret.ReadFocusedSelection()));
            yield return Traced(trace, "uia@pointer", () => FromUia(AutomationElementAt(x, y)));
            yield return Traced(trace, "uia@focus", () => FromUia(AutomationElement.FocusedElement));
        }

        /// <summary>
        /// Record one source's answer for the diagnostics line. A source that throws is recorded as
        /// <see cref="SelectionState.Unknown"/> and answered as such - the same verdict
        /// <see cref="Decide"/> gives a throwing source anyway - so the trace documents the decision
        /// and never changes it. The character count is the shape of what the source read; the text
        /// itself never leaves the probe.
        /// </summary>
        private static Func<SelectionAnswer> Traced(List<SelectionSourceAnswer> trace, string source, Func<SelectionAnswer> ask)
        {
            return () =>
            {
                SelectionAnswer answer;
                try { answer = ask(); }
                catch { answer = SelectionAnswer.Unknown; }
                trace.Add(new SelectionSourceAnswer(source, answer.State, answer.Text?.Length));
                return answer;
            };
        }

        private static LaunchTarget? ParseLaunchTarget(string text)
            => LaunchTargets.TryParse(text, out LaunchTarget? launch) ? launch : null;

        /// <summary>
        /// The one thread every probe runs on, created with the mouse hook and stopped with it
        /// (ticket S0030 HT-3). The hook callback used to <b>create and start</b> a thread per chord
        /// press - usually sub-millisecond, but thread creation is exactly what stalls under memory
        /// pressure, inside a callback Windows drops after ~300 ms. Now the callback only stamps the
        /// request (<see cref="Request"/>: time, position) and sets an event; this worker, already
        /// running, does the probing. A request that is overtaken before the worker reaches it - the
        /// fast second click of a double click - is answered Unknown at once instead of being probed
        /// by a second thread nobody reads any more.
        /// </summary>
        internal sealed class Worker : IDisposable
        {
            /// <summary>
            /// How long a loop may be inside one probe before the watchdog presumes it wedged in a
            /// hung cross-process call (S0066 L-4 / LK-3a-04): far above a healthy probe, far below
            /// the "no call timeout" decision of S0011, which this does not reopen.
            /// </summary>
            internal const int DefaultWatchdogAfterMs = 5000;
            /// <summary>At most this many wedged loops are ever parked (S0066 L-4): a loop that
            /// escapes its hang gives its slot in the cap back.</summary>
            internal const int MaxAbandonedLoops = 3;

            private readonly AutoResetEvent _signal = new AutoResetEvent(false);
            private readonly Func<int, int, SelectionSnapshot> _probe;
            private readonly Func<string, LaunchTarget?> _parse;
            private readonly object _gate = new object();
            private Run? _pending;
            private volatile bool _stopped;
            private readonly int _watchdogAfterMs;
            private System.Threading.Timer? _watchdog;
            private LoopState _loop;
            private int _abandonedLoops;

            /// <summary>Test seam: how many loops the watchdog currently counts as parked.</summary>
            internal int AbandonedLoopsForTest => Volatile.Read(ref _abandonedLoops);

            /// <summary>
            /// One probe loop. A worker wedged inside a hung call keeps its own stop flag, so it can
            /// be told to stand down and abandoned without stopping the worker as a whole.
            /// </summary>
            private sealed class LoopState
            {
                internal volatile bool Running = true;
                /// <summary>Set when the watchdog gave up on this loop: it decrements the cap when it exits.</summary>
                internal bool Abandoned;
                internal int LastActivityMs = Environment.TickCount;
            }

            /// <param name="probe">Replaces the real <see cref="Probe"/> in tests.</param>
            /// <param name="parse">Replaces the real launch-target parse in tests.</param>
            /// <param name="watchdogAfterMs">Test seam for <see cref="DefaultWatchdogAfterMs"/>.</param>
            internal Worker(Func<int, int, SelectionSnapshot>? probe = null, Func<string, LaunchTarget?>? parse = null,
                int? watchdogAfterMs = null)
            {
                _probe = probe ?? Probe;
                _parse = parse ?? ParseLaunchTarget;
                _watchdogAfterMs = watchdogAfterMs ?? DefaultWatchdogAfterMs;
                lock (_gate) _loop = StartLoop();
                // A watchdog replaces a wedged loop instead of letting one hung provider answer
                // "Unknown" for the rest of the session (S0066 L-4).
                _watchdog = new System.Threading.Timer(WatchdogTick, null,
                    _watchdogAfterMs, Math.Max(100, _watchdogAfterMs / 2));
            }

            private LoopState StartLoop()
            {
                var state = new LoopState();
                var thread = new Thread(() => Loop(state)) { IsBackground = true, Name = "CyrFlip selection probe" };
                // COM here is cross-process UIA/IAccessible2, exactly as in CaretOverlay's tracker.
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
                return state;
            }

            private void WatchdogTick(object? state)
            {
                try
                {
                    lock (_gate)
                    {
                        if (_stopped) return;
                        LoopState current = _loop;
                        if (Environment.TickCount - Volatile.Read(ref current.LastActivityMs) < _watchdogAfterMs) return;
                        if (Volatile.Read(ref _abandonedLoops) >= MaxAbandonedLoops) return;
                        current.Running = false;   // it exits if its hung call ever returns
                        current.Abandoned = true;
                        Interlocked.Increment(ref _abandonedLoops);
                        _loop = StartLoop();
                    }
                }
                catch { /* a timer callback must never throw: on net48 it ends the process */ }
            }

            /// <summary>
            /// Called from the hook callback when the chord goes <b>down</b>, read with
            /// <see cref="Run.Collect"/> when it comes <b>up</b>, so the 80-150 ms a user spends
            /// holding the button pays for the cross-process calls. Stamps and signals - nothing else.
            /// </summary>
            internal Run Request(int x, int y)
            {
                var run = new Run(x, y, _probe, _parse);
                Run? overtaken;
                lock (_gate)
                {
                    overtaken = _pending;
                    _pending = run;
                }
                overtaken?.Abandon();
                if (_stopped) run.Abandon();
                else _signal.Set();
                return run;
            }

            private void Loop(LoopState state)
            {
                try
                {
                    while (state.Running && !_stopped)
                    {
                        // Refreshed even while idle (the wait below times out on purpose): silence
                        // inside Execute is a wedge; silence while waiting is just an idle worker.
                        Volatile.Write(ref state.LastActivityMs, Environment.TickCount);
                        _signal.WaitOne(Math.Max(100, _watchdogAfterMs / 2));
                        Run? run;
                        lock (_gate)
                        {
                            run = _pending;
                            _pending = null;
                        }
                        if (_stopped || !state.Running) { run?.Abandon(); break; }
                        Volatile.Write(ref state.LastActivityMs, Environment.TickCount);
                        run?.Execute();
                    }
                }
                finally
                {
                    // A parked loop that escapes its hang gives its slot in the cap back.
                    if (state.Abandoned) Interlocked.Decrement(ref _abandonedLoops);
                }
            }

            public void Dispose()
            {
                _stopped = true;
                _watchdog?.Dispose();
                try { _signal.Set(); } catch (ObjectDisposedException) { }
            }
        }

        /// <summary>A probe requested; <see cref="Collect"/> takes whatever it has by the deadline.</summary>
        internal sealed class Run
        {
            private readonly ManualResetEventSlim _done = new ManualResetEventSlim(false);
            private readonly int _startedAt = Environment.TickCount;
            private readonly int _x, _y;
            private readonly Func<int, int, SelectionSnapshot> _probe;
            private readonly Func<string, LaunchTarget?> _parse;
            private SelectionSnapshot _snapshot = SelectionSnapshot.Unknown;

            internal Run(int x, int y, Func<int, int, SelectionSnapshot> probe, Func<string, LaunchTarget?>? parse = null)
            {
                _x = x; _y = y; _probe = probe; _parse = parse ?? ParseLaunchTarget;
            }

            /// <summary>Never probed (overtaken, or the worker stopped): Unknown, at once.</summary>
            internal void Abandon() => _done.Set();

            /// <summary>Test seam: wait for the answer without the UI thread's cap.</summary>
            internal bool WaitDone(int milliseconds) => _done.Wait(milliseconds);

            internal void Execute()
            {
                try
                {
                    SelectionSnapshot snapshot = _probe(_x, _y);
                    // Published before the parse (S0034 LS2-5): a parse still asking a slow disk
                    // when Collect gives up must cost only the launch item, not the verdict and the
                    // counts the probe already has.
                    Volatile.Write(ref _snapshot, snapshot);
                    // Here, not when the menu is built: the parse may ask the disk whether a path
                    // exists, and that must never happen on the hooks' thread.
                    LaunchTarget? launch = snapshot.Text != null ? _parse(snapshot.Text) : null;
                    if (launch != null)
                        Volatile.Write(ref _snapshot, snapshot.WithLaunch(launch));
                }
                catch { /* stays Unknown - the menu shows everything enabled */ }
                finally { _done.Set(); }
            }

            /// <summary>
            /// The answer, waiting out at most the remainder of <see cref="BudgetMs"/> counted from
            /// the moment the chord went down, and never more than <see cref="MaxWaitMs"/> in one go.
            /// A probe that has not finished by then is Unknown.
            /// </summary>
            public SelectionSnapshot Collect()
            {
                int left = Math.Min(MaxWaitMs, BudgetMs - unchecked(Environment.TickCount - _startedAt));
                if (left > 0) _done.Wait(left);
                return Volatile.Read(ref _snapshot);
            }
        }

        // ---- Sources ---------------------------------------------------------------------

        /// <summary>
        /// Classic Win32 edit controls. <c>EM_GETSEL</c> with both out-pointers null returns the range
        /// packed into the result, so nothing has to be marshalled into the other process; the text
        /// then comes from <c>WM_GETTEXT</c>, which USER32 marshals across processes for us.
        /// </summary>
        private static SelectionAnswer FromEditControl(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return SelectionAnswer.Unknown;
            string className = ClassNameOf(hwnd);
            if (!IsEditClass(className)) return SelectionAnswer.Unknown;

            if (SendMessageTimeout(hwnd, EM_GETSEL, IntPtr.Zero, IntPtr.Zero,
                    SMTO_ABORTIFHUNG, SendTimeoutMs, out IntPtr result) == IntPtr.Zero)
                return SelectionAnswer.Unknown; // the app is hung or refused - do not guess

            return EditAnswer(className, result.ToInt64(), (start, end) => SelectedTextOf(hwnd, start, end));
        }

        /// <summary>
        /// The verdict of one <c>EM_GETSEL</c> reply, free of interop so it can be unit-tested.
        ///
        /// A <b>RichEdit</b> gives the verdict and nothing else (S0008 LS-7): its <c>EM_GETSEL</c>
        /// counts a paragraph end as one character (CR) while <c>WM_GETTEXT</c> hands back CRLF, so the
        /// offsets drift by one per preceding line break. The wrong text is as long as the right one,
        /// and this source comes first, so the "longest wins" rule would let it beat UIA's correct
        /// text - and the menu would offer to run, and count, text that is not selected.
        /// </summary>
        internal static SelectionAnswer EditAnswer(string? className, long packed, Func<int, int, string?> readText)
        {
            if (!IsEditClass(className)) return SelectionAnswer.Unknown;
            if (!TryUnpackSelection(packed, out int start, out int end)) return SelectionAnswer.Unknown;
            if (start == end) return SelectionAnswer.Absent;
            if (IsRichEditClass(className)) return SelectionAnswer.Present();
            return SelectionAnswer.Present(readText(start, end));
        }

        /// <summary>
        /// Unpack <c>EM_GETSEL</c>'s packed reply (S0008 LS-8). The low 32 bits are the whole answer;
        /// a zero-extended reply whose high word is ≥ 0x8000 used to overflow <c>ToInt32</c>, and the
        /// documented <c>-1</c> - "a position above 65535, look elsewhere" - used to unpack to
        /// start == end == 0xFFFF, i.e. a confident Absent beside a live selection. It is Unknown.
        /// </summary>
        internal static bool TryUnpackSelection(long packed, out int start, out int end)
        {
            long low = packed & 0xFFFFFFFFL;
            start = end = 0;
            if (low == 0xFFFFFFFFL) return false;
            start = (int)(low & 0xFFFF);
            end = (int)((low >> 16) & 0xFFFF);
            return true;
        }

        internal static bool IsRichEditClass(string? className)
            => !string.IsNullOrEmpty(className) && className!.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The text between two offsets of an edit control. Best effort: the state above is the
        /// answer, this is the bonus that lets "Launch" read a link out of the selection.
        /// </summary>
        private static string? SelectedTextOf(IntPtr hwnd, int start, int end)
        {
            if (SendMessageTimeout(hwnd, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero,
                    SMTO_ABORTIFHUNG, SendTimeoutMs, out IntPtr lengthResult) == IntPtr.Zero)
                return null;

            int length = lengthResult.ToInt32();
            // A whole document has to travel through the buffer to reach the selection, so a big
            // control is simply not read: the selection is still Present, just not quoted.
            if (length <= 0 || length > 64 * 1024 || end > length) return null;

            var buffer = new StringBuilder(length + 1);
            if (SendMessageTimeoutText(hwnd, WM_GETTEXT, new IntPtr(buffer.Capacity), buffer,
                    SMTO_ABORTIFHUNG, SendTimeoutMs, out _) == IntPtr.Zero)
                return null;

            string all = buffer.ToString();
            if (end > all.Length) return null;
            return Cap(all.Substring(start, end - start));
        }

        /// <summary>
        /// IAccessible2 - the only source that answers inside Chromium/Electron (the VS Code chat
        /// box, browsers, and every page of text a browser shows), exactly as for the caret.
        /// </summary>
        internal static SelectionAnswer FromAnswer(Ia2Caret.Ia2Selection selection)
        {
            if (!selection.Known) return SelectionAnswer.Unknown;
            return selection.HasSelection ? SelectionAnswer.Present(Cap(selection.Text)) : SelectionAnswer.Absent;
        }

        /// <summary>
        /// IAccessible2 at the <b>pointer</b>: a single hit-tested node in Chromium/Electron reports
        /// only selections intersecting that node, not the window or document - measured live in VS Code's
        /// chat view and editor, <c>ia2@pointer</c> returned <c>nSelections == 0</c> over live selections.
        /// A sighting still counts as <see cref="SelectionState.Present"/> and supplies text, while
        /// "nothing on this hit-tested element" degrades to <see cref="SelectionState.Unknown"/> instead
        /// of voting <see cref="SelectionState.Absent"/>.
        /// </summary>
        internal static SelectionAnswer FromPointerIa2(Ia2Caret.Ia2Selection selection)
        {
            if (!selection.Known || !selection.HasSelection) return SelectionAnswer.Unknown;
            return SelectionAnswer.Present(Cap(selection.Text));
        }

        /// <summary>
        /// Managed UIA. A text control with no selection reports one <b>degenerate</b> range (the
        /// caret), which is the difference between "nothing selected" and "cannot tell".
        /// </summary>
        private static SelectionAnswer FromUia(AutomationElement? element)
        {
            if (element == null) return SelectionAnswer.Unknown;

            TextPattern? pattern = TextPatternOf(element);
            if (pattern == null) return SelectionAnswer.Unknown;

            TextPatternRange[] selection = pattern.GetSelection();
            if (selection == null || selection.Length == 0)
                return SelectionAnswer.Unknown; // provider quirk, not an answer

            TextPatternRange range = selection[0];
            if (selection.Length == 1
                && range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) == 0)
                return SelectionAnswer.Absent;

            string? text = null;
            try { text = Cap(range.GetText(MaxTextChars)); } catch { /* the state is the answer */ }
            return SelectionAnswer.Present(text);
        }

        /// <summary>
        /// The element under the pointer carries the text pattern only in the simple cases; in a
        /// Chromium/Electron document (such as VS Code's chat view) a leaf text or code node sits well
        /// beyond four parents below the <c>Document</c> that exposes <c>TextPattern</c>. Walk ancestors
        /// up to <see cref="MaxUiaAncestorDepth"/>, stopping at the enclosing window boundary so the walk
        /// never leaves the target window for the desktop root.
        /// </summary>
        private static TextPattern? TextPatternOf(AutomationElement element)
            => FindAncestorPattern(
                element,
                node => node.TryGetCurrentPattern(TextPattern.Pattern, out object pattern) ? (TextPattern)pattern : null,
                IsUiaWalkBoundary,
                node => TreeWalker.ControlViewWalker.GetParent(node),
                MaxUiaAncestorDepth);

        private static bool IsUiaWalkBoundary(AutomationElement element)
            => element.Current.ControlType == ControlType.Window;

        /// <summary>
        /// Pure ancestor walk behind <see cref="TextPatternOf"/>, extracted so deep-tree traversal,
        /// window-boundary stopping, depth capping and provider exceptions are unit-tested without UIA.
        /// </summary>
        internal static TPattern? FindAncestorPattern<TNode, TPattern>(
            TNode? start,
            Func<TNode, TPattern?> tryPattern,
            Func<TNode, bool> isBoundary,
            Func<TNode, TNode?> getParent,
            int maxDepth = MaxUiaAncestorDepth)
            where TNode : class
            where TPattern : class
        {
            TNode? current = start;
            for (int depth = 0; depth < maxDepth && current != null; depth++)
            {
                TPattern? pattern;
                try { pattern = tryPattern(current); }
                catch { pattern = null; }
                if (pattern != null) return pattern;

                bool stop;
                try { stop = isBoundary(current); }
                catch { stop = true; }
                if (stop) return null;

                try { current = getParent(current); }
                catch { return null; }
            }
            return null;
        }

        private static AutomationElement? AutomationElementAt(int x, int y)
        {
            try { return AutomationElement.FromPoint(new System.Windows.Point(x, y)); }
            catch { return null; }
        }

        // ---- Helpers ---------------------------------------------------------------------

        private static string? Cap(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            return text!.Length <= MaxTextChars ? text : text.Substring(0, MaxTextChars);
        }

        /// <summary>
        /// Whether <c>EM_GETSEL</c> may be trusted for this window class. Everything else has to go
        /// through the accessibility sources, because a non-edit window answers 0 to it.
        /// </summary>
        internal static bool IsEditClass(string? className)
        {
            if (string.IsNullOrEmpty(className)) return false;
            // "Edit" covers the plain control; "RichEdit20W"/"RICHEDIT50W"/"RichEditD2DPT" (Windows 11
            // WordPad and Notepad) all share the prefix.
            return className!.Equals("Edit", StringComparison.OrdinalIgnoreCase)
                || className.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);
        }

        private static IntPtr FocusedWindow()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return IntPtr.Zero;
            uint tid = GetWindowThreadProcessId(fg, out _);
            var gti = new GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(GUITHREADINFO)) };
            return (GetGUIThreadInfo(tid, ref gti) && gti.hwndFocus != IntPtr.Zero) ? gti.hwndFocus : fg;
        }

        private static string ClassNameOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            int length = GetClassName(hwnd, sb, sb.Capacity);
            return length > 0 ? sb.ToString() : "";
        }
    }
}
