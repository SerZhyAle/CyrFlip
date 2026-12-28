using System;
using System.Collections.Generic;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The selection probe's decision logic, exercised without touching a real window: which source
    /// wins, that "cannot tell" never becomes "nothing selected", and - the rule this menu's worst
    /// bug came from - that one source's "nothing here" cannot overrule another's sighting.
    /// </summary>
    public class SelectionProbeTests
    {
        private static Func<SelectionAnswer> Source(SelectionAnswer answer, List<string>? log = null, string name = "")
            => () => { log?.Add(name); return answer; };

        private static Func<SelectionAnswer> Present(string? text = null, List<string>? log = null, string name = "")
            => Source(SelectionAnswer.Present(text), log, name);

        private static Func<SelectionAnswer> Absent(List<string>? log = null, string name = "")
            => Source(SelectionAnswer.Absent, log, name);

        private static Func<SelectionAnswer> Unknown(List<string>? log = null, string name = "")
            => Source(SelectionAnswer.Unknown, log, name);

        [Fact]
        public void EverySourceIsAskedAndASightingWins()
        {
            var calls = new List<string>();
            SelectionSnapshot snapshot = SelectionProbe.Decide(new[]
            {
                Unknown(calls, "edit"),
                Present("https://example.com", calls, "ia2"),
                Absent(calls, "uia"),
            });

            Assert.Equal(SelectionState.Present, snapshot.State);
            Assert.Equal("https://example.com", snapshot.Text);
            Assert.Equal(new[] { "edit", "ia2", "uia" }, calls);
        }

        /// <summary>
        /// The Chromium case, measured live: IA2 answers about the element under the pointer, which
        /// in a page is one node of the selection - a styled word, a highlighted run - so the first
        /// text to arrive was a single character of a selected paragraph. No source says it is giving
        /// a fragment, so length is the only honest tie-break.
        /// </summary>
        [Fact]
        public void TheLongestTextWinsBecauseASourceMayReturnOneNodeOfTheSelection()
        {
            SelectionSnapshot snapshot = SelectionProbe.Decide(new[]
            {
                Present("м", null, "ia2 under the pointer"),
                Present("открой https://example.com/ потом", null, "uia over the document"),
                Present("com", null, "a later fragment"),
            });

            Assert.Equal("открой https://example.com/ потом", snapshot.Text);
        }

        /// <summary>
        /// The bug this rule exists for: in read-only text - a page, a chat transcript, a log - the
        /// selection is under the pointer while the focus sits in some other control, so the first
        /// source answers confidently about the wrong element and Copy went grey beside a live
        /// selection. A sighting by any source is therefore final.
        /// </summary>
        [Fact]
        public void NoSourceCanVetoAnotherSourcesSighting()
        {
            var calls = new List<string>();
            SelectionSnapshot snapshot = SelectionProbe.Decide(new[]
            {
                Absent(calls, "focused edit says empty"),
                Present("selected", calls, "the element under the pointer"),
            });

            Assert.Equal(SelectionState.Present, snapshot.State);
            Assert.Equal("selected", snapshot.Text);
        }

        /// <summary>A sighting without text keeps looking - some sources answer the state only.</summary>
        [Fact]
        public void TheTextMayComeFromALaterSourceThanTheVerdict()
        {
            var calls = new List<string>();
            SelectionSnapshot snapshot = SelectionProbe.Decide(new[]
            {
                Present(null, calls, "state only"),
                Absent(calls, "a stale element"),
                Present("C:\\tools\\notes.txt", calls, "text at last"),
            });

            Assert.Equal(SelectionState.Present, snapshot.State);
            Assert.Equal("C:\\tools\\notes.txt", snapshot.Text);
            Assert.Equal(3, calls.Count);
        }

        [Fact]
        public void AbsentIsTheVerdictOnlyWhenEverySourceAgrees()
        {
            SelectionSnapshot snapshot = SelectionProbe.Decide(new[]
            {
                Unknown(), Absent(), Unknown(),
            });

            Assert.Equal(SelectionState.Absent, snapshot.State);
            Assert.Null(snapshot.Text);
        }

        [Fact]
        public void AllSilentMeansUnknown()
        {
            Assert.Equal(SelectionState.Unknown, SelectionProbe.Decide(new[]
            {
                Unknown(), Unknown(), Unknown(),
            }).State);
        }

        [Fact]
        public void NoSourcesAtAllMeansUnknown()
        {
            Assert.Equal(SelectionState.Unknown, SelectionProbe.Decide(new Func<SelectionAnswer>[0]).State);
            Assert.Equal(SelectionState.Unknown, SelectionProbe.Decide(null!).State);
        }

        /// <summary>A cross-process call that blows up is a source that does not know, not a verdict.</summary>
        [Fact]
        public void AThrowingSourceIsSkippedNotFatal()
        {
            var calls = new List<string>();
            SelectionSnapshot snapshot = SelectionProbe.Decide(new Func<SelectionAnswer>[]
            {
                () => throw new InvalidOperationException("COM said no"),
                Absent(calls, "ia2"),
            });

            Assert.Equal(SelectionState.Absent, snapshot.State);
            Assert.Equal(new[] { "ia2" }, calls);
        }

        [Fact]
        public void EveryThrowingSourceStillEndsAtUnknown()
        {
            Assert.Equal(SelectionState.Unknown, SelectionProbe.Decide(new Func<SelectionAnswer>[]
            {
                () => throw new InvalidOperationException(),
                () => throw new NotSupportedException(),
            }).State);
        }

        /// <summary>An empty string is not text; it must not read as "the selection is empty".</summary>
        [Fact]
        public void AnEmptyTextIsTreatedAsNoTextAtAll()
        {
            SelectionSnapshot snapshot = SelectionProbe.Decide(new[] { Present("") });

            Assert.Equal(SelectionState.Present, snapshot.State);
            Assert.Null(snapshot.Text);
        }

        /// <summary>
        /// EM_GETSEL sent to a window that is not an edit control reaches DefWindowProc and comes back
        /// as 0 - a confident, wrong "nothing selected". Hence the class gate.
        /// </summary>
        [Theory]
        [InlineData("Edit", true)]
        [InlineData("edit", true)]
        [InlineData("RichEdit20W", true)]
        [InlineData("RICHEDIT50W", true)]
        [InlineData("RichEditD2DPT", true)]   // Windows 11 Notepad / WordPad
        [InlineData("Chrome_RenderWidgetHostHWND", false)]
        [InlineData("Notepad", false)]
        [InlineData("Microsoft.UI.Content.DesktopChildSiteBridge", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void OnlyEditClassesAreTrustedWithEmGetSel(string? className, bool trusted)
            => Assert.Equal(trusted, SelectionProbe.IsEditClass(className));

        /// <summary>
        /// The budget is what the user's own button-hold pays for, and the wait is what the UI thread
        /// - which the keyboard hook shares - may lose to it. Windows drops a low-level hook that
        /// overruns ~300 ms, so the second number has to stay well clear of it.
        /// </summary>
        [Fact]
        public void TheProbeNeverCostsTheHookItsDeadline()
        {
            Assert.InRange(SelectionProbe.BudgetMs, 50, 400);
            Assert.InRange(SelectionProbe.MaxWaitMs, 20, 150);
            Assert.True(SelectionProbe.MaxWaitMs < SelectionProbe.BudgetMs);
        }

        // ---- EM_GETSEL (ticket S0008, LS-7 and LS-8) ---------------------------------------

        /// <summary>
        /// The documented -1 ("a position above 65535") must be Unknown, not start == end == 0xFFFF,
        /// which read as a confident Absent beside a live selection; a high word at or above 0x8000
        /// must unpack rather than overflow.
        /// </summary>
        [Fact]
        public void EmGetSelUnpacksFromTheLowThirtyTwoBits()
        {
            Assert.False(SelectionProbe.TryUnpackSelection(-1L, out _, out _));
            Assert.False(SelectionProbe.TryUnpackSelection(0xFFFFFFFFL, out _, out _));

            Assert.True(SelectionProbe.TryUnpackSelection(0x8000_0001L, out int start, out int end));
            Assert.Equal(1, start);
            Assert.Equal(0x8000, end);

            Assert.True(SelectionProbe.TryUnpackSelection((12L << 16) | 5L, out start, out end));
            Assert.Equal(5, start);
            Assert.Equal(12, end);
        }

        [Fact]
        public void AnEmGetSelOfMinusOneIsUnknownNotAbsent()
            => Assert.Equal(SelectionState.Unknown,
                SelectionProbe.EditAnswer("Edit", -1L, (_, _) => "never read").State);

        /// <summary>
        /// A RichEdit counts a paragraph end as one character while WM_GETTEXT returns CRLF, so its
        /// offsets point at the wrong text - which is as long as the right one and would win the
        /// "longest" rule. It gives the verdict only, and the text is left to UIA/IA2.
        /// </summary>
        [Fact]
        public void ARichEditGivesTheVerdictWithoutText()
        {
            bool read = false;
            SelectionAnswer answer = SelectionProbe.EditAnswer("RICHEDIT50W", (9L << 16) | 2L,
                (_, _) => { read = true; return "shifted"; });
            Assert.Equal(SelectionState.Present, answer.State);
            Assert.Null(answer.Text);
            Assert.False(read);
        }

        [Fact]
        public void APlainEditStillHandsOverItsText()
        {
            SelectionAnswer answer = SelectionProbe.EditAnswer("Edit", (9L << 16) | 2L, (s, e) => s + ".." + e);
            Assert.Equal(SelectionState.Present, answer.State);
            Assert.Equal("2..9", answer.Text);
            Assert.Equal(SelectionState.Absent, SelectionProbe.EditAnswer("Edit", (4L << 16) | 4L, (_, _) => "x").State);
            Assert.Equal(SelectionState.Unknown, SelectionProbe.EditAnswer("Chrome_WidgetWin_1", (9L << 16) | 2L, (_, _) => "x").State);
        }

        /// <summary>
        /// S0066 L-4 (LK-3a-04): the probe runs on one thread, and one hung cross-process call inside
        /// it parked that thread for the rest of the session - every later chord answered Unknown
        /// after its 90 ms cap, silently. The watchdog replaces a worker that has been inside a probe
        /// for too long and abandons the parked one; the replacement must answer the next chord.
        /// The hung provider here is a probe function that never returns - exactly what a wedged
        /// IAccessible2 call looks like from this side.
        /// </summary>
        [Fact]
        public void AWedgedProbeWorkerIsReplacedSoTheNextChordIsAnswered()
        {
            var wedge = new System.Threading.ManualResetEventSlim(false);
            int probes = 0;
            using (var worker = new SelectionProbe.Worker(
                (x, y) =>
                {
                    if (System.Threading.Interlocked.Increment(ref probes) == 1)
                        wedge.Wait(30000);   // the first provider never answers
                    return new SelectionSnapshot(SelectionState.Present, "recovered");
                },
                watchdogAfterMs: 400))
            {
                var first = worker.Request(1, 1);
                first.Collect();
                Assert.Equal(1, probes);   // the first probe ran and wedged

                // Before the watchdog this request was answered Unknown by the deadline, forever:
                // the only worker was inside the hung call.
                var second = worker.Request(2, 2);
                Assert.True(SpinUntil(() => second.Collect().State == SelectionState.Present, 10000),
                    "the replacement never answered the chord");
                Assert.Equal(2, probes);
                Assert.Equal(1, worker.AbandonedLoopsForTest);
            }
            wedge.Set();
        }

        /// <summary>
        /// The cap of the same watchdog (S0066 L-4): a provider that hangs <i>every</i> probe must not
        /// accumulate replacement workers without end. Three abandoned loops is the cap; after it,
        /// the watchdog stops replacing and the menu keeps answering Unknown, as before.
        /// </summary>
        [Fact]
        public void TheWatchdogNeverAbandonsMoreThanThreeWorkers()
        {
            var wedge = new System.Threading.ManualResetEventSlim(false);
            using (var worker = new SelectionProbe.Worker(
                (x, y) => { wedge.Wait(30000); return SelectionSnapshot.Unknown; },
                watchdogAfterMs: 250))
            {
                for (int i = 0; i < 12; i++)
                {
                    worker.Request(i, i).Collect();
                    System.Threading.Thread.Sleep(200);
                }
                Assert.Equal(SelectionProbe.Worker.MaxAbandonedLoops, worker.AbandonedLoopsForTest);
            }
            wedge.Set();
        }

        // ---- The per-source diagnostics line (S0133) ---------------------------------------

        /// <summary>
        /// One line per opening names every source's own verdict, in asking order, and a character
        /// count - never the text - wherever a source could read it. This is the instrument that
        /// makes a greyed-menu report explainable from the log: the aggregate verdict cannot say
        /// which source answered what.
        /// </summary>
        [Fact]
        public void TheDiagnosticsLineNamesEverySourceVerdictAndCountsOnly()
        {
            var answers = new List<SelectionSourceAnswer>
            {
                new SelectionSourceAnswer("edit@pointer", SelectionState.Unknown, null),
                new SelectionSourceAnswer("ia2@pointer", SelectionState.Present, 42),
                new SelectionSourceAnswer("uia@focus", SelectionState.Absent, null),
            };
            var snapshot = new SelectionSnapshot(SelectionState.Present, "read", null, answers);

            Assert.Equal("edit@pointer=Unknown, ia2@pointer=Present(42), uia@focus=Absent",
                TextMenuLog.DescribeSources(snapshot));
        }

        /// <summary>An opening whose probe did not finish has nothing honest to report about greying.</summary>
        [Fact]
        public void AnUnansweredProbeReportsNoSourcesRatherThanGuessing()
            => Assert.Equal("n/a", TextMenuLog.DescribeSources(SelectionSnapshot.Unknown));

        // ---- Chromium read-only selection probe fixes ------------------------------------

        /// <summary>
        /// Measured live in VS Code's chat view and editor: a single hit-tested IA2 node reports
        /// nSelections == 0 for a selection spanning other nodes or containers. Degrading that
        /// pointer-only "nothing" to Unknown keeps Copy enabled while ia2@focus stays Absent.
        /// </summary>
        [Fact]
        public void Ia2PointerNothingDegradesToUnknownWhileFocusStaysAbsent()
        {
            Assert.Equal(SelectionState.Unknown, SelectionProbe.FromPointerIa2(Ia2Caret.Ia2Selection.Nothing).State);
            Assert.Equal(SelectionState.Unknown, SelectionProbe.FromPointerIa2(Ia2Caret.Ia2Selection.Unknown).State);

            SelectionAnswer present = SelectionProbe.FromPointerIa2(Ia2Caret.Ia2Selection.Selected("chat"));
            Assert.Equal(SelectionState.Present, present.State);
            Assert.Equal("chat", present.Text);

            Assert.Equal(SelectionState.Absent, SelectionProbe.FromAnswer(Ia2Caret.Ia2Selection.Nothing).State);

            SelectionSnapshot combined = SelectionProbe.Decide(new Func<SelectionAnswer>[]
            {
                Unknown(),
                () => SelectionProbe.FromPointerIa2(Ia2Caret.Ia2Selection.Nothing),
                Unknown(),
            });
            Assert.Equal(SelectionState.Unknown, combined.State);
        }

        /// <summary>
        /// In Chromium/Electron read-only views (such as VS Code's chat transcript), leaf text nodes
        /// sit well beyond four hops below the Document node that exposes TextPattern.
        /// </summary>
        [Fact]
        public void FindAncestorPatternReachesDeepDocumentPastFourHops()
        {
            var doc = new FakeUiaNode("doc-pattern");
            FakeUiaNode current = doc;
            for (int i = 0; i < 9; i++)
                current = new FakeUiaNode(null, current);

            string? found = SelectionProbe.FindAncestorPattern(
                current,
                node => node.Pattern,
                node => node.IsBoundary,
                node => node.Parent);

            Assert.Equal("doc-pattern", found);
        }

        [Fact]
        public void FindAncestorPatternStopsAtWindowBoundary()
        {
            var desktop = new FakeUiaNode("desktop-pattern");
            var window = new FakeUiaNode(null, desktop, isBoundary: true);
            var pane = new FakeUiaNode(null, window);
            var leaf = new FakeUiaNode(null, pane);

            bool inspectedDesktop = false;
            string? found = SelectionProbe.FindAncestorPattern(
                leaf,
                node =>
                {
                    if (ReferenceEquals(node, desktop)) inspectedDesktop = true;
                    return node.Pattern;
                },
                node => node.IsBoundary,
                node => node.Parent);

            Assert.Null(found);
            Assert.False(inspectedDesktop);
        }

        [Fact]
        public void FindAncestorPatternHonoursDepthCapAndThrowingParent()
        {
            var root = new FakeUiaNode("root-pattern");
            FakeUiaNode deep = root;
            for (int i = 0; i < 6; i++)
                deep = new FakeUiaNode(null, deep);

            int visited = 0;
            string? capped = SelectionProbe.FindAncestorPattern(
                deep,
                node => { visited++; return node.Pattern; },
                node => node.IsBoundary,
                node => node.Parent,
                maxDepth: 5);
            Assert.Null(capped);
            Assert.Equal(5, visited);

            var leafWithThrowingParent = new FakeUiaNode(null, root);
            string? parentFailed = SelectionProbe.FindAncestorPattern(
                leafWithThrowingParent,
                node => node.Pattern,
                node => node.IsBoundary,
                _ => throw new InvalidOperationException("detached"));
            Assert.Null(parentFailed);

            var leafWithThrowingPattern = new FakeUiaNode("ignored", root);
            string? survivedPatternThrow = SelectionProbe.FindAncestorPattern(
                leafWithThrowingPattern,
                node => ReferenceEquals(node, leafWithThrowingPattern)
                    ? throw new InvalidOperationException("pattern unavailable")
                    : node.Pattern,
                node => node.IsBoundary,
                node => node.Parent);
            Assert.Equal("root-pattern", survivedPatternThrow);
        }

        // ---- VS Code non-Screen-Reader Monaco editor selection (CYRFLP-0087) ---------------

        [Theory]
        [InlineData("Chrome_WidgetWin_1", @"C:\Users\u\AppData\Local\Programs\Microsoft VS Code\Code.exe", true)]
        [InlineData("Chrome_RenderWidgetHostHWND", @"C:\Users\u\AppData\Local\Programs\cursor\Cursor.exe", true)]
        [InlineData("Edit", @"C:\Users\u\AppData\Local\Programs\Microsoft VS Code\Code.exe", false)]
        [InlineData("RichEditD2DPT", @"C:\Windows\System32\notepad.exe", false)]
        [InlineData("Chrome_WidgetWin_1", @"C:\Program Files\Google\Chrome\Application\chrome.exe", false)]
        [InlineData("Chrome_WidgetWin_1", "", false)]
        public void VsCodeNonEditSurfacesDegradeAbsentToUnknown(string className, string imagePath, bool expected)
            => Assert.Equal(expected, SelectionProbe.IsUntrustedAbsentHost(className, imagePath));

        [Fact]
        public void FinalizeVerdictDegradesAbsentOnlyForUntrustedHostAndPreservesPresentAndTrace()
        {
            var trace = new List<SelectionSourceAnswer>
            {
                new SelectionSourceAnswer("edit@pointer", SelectionState.Unknown, null),
                new SelectionSourceAnswer("ia2@focus", SelectionState.Absent, null),
                new SelectionSourceAnswer("uia@pointer", SelectionState.Absent, null),
                new SelectionSourceAnswer("uia@focus", SelectionState.Absent, null),
            };

            SelectionSnapshot degraded = SelectionProbe.FinalizeVerdict(
                new SelectionSnapshot(SelectionState.Absent, null, null, trace), untrustedAbsent: true);
            Assert.Equal(SelectionState.Unknown, degraded.State);
            Assert.Same(trace, degraded.SourceAnswers);

            SelectionSnapshot trustedAbsent = SelectionProbe.FinalizeVerdict(
                new SelectionSnapshot(SelectionState.Absent, null, null, trace), untrustedAbsent: false);
            Assert.Equal(SelectionState.Absent, trustedAbsent.State);
            Assert.Same(trace, trustedAbsent.SourceAnswers);

            SelectionSnapshot present = SelectionProbe.FinalizeVerdict(
                new SelectionSnapshot(SelectionState.Present, "selected", null, trace), untrustedAbsent: true);
            Assert.Equal(SelectionState.Present, present.State);
            Assert.Equal("selected", present.Text);
            Assert.Same(trace, present.SourceAnswers);

            SelectionSnapshot unknown = SelectionProbe.FinalizeVerdict(
                new SelectionSnapshot(SelectionState.Unknown, null, null, trace), untrustedAbsent: true);
            Assert.Equal(SelectionState.Unknown, unknown.State);
            Assert.Same(trace, unknown.SourceAnswers);
        }

        private sealed class FakeUiaNode
        {
            public readonly string? Pattern;
            public readonly FakeUiaNode? Parent;
            public readonly bool IsBoundary;

            public FakeUiaNode(string? pattern, FakeUiaNode? parent = null, bool isBoundary = false)
            {
                Pattern = pattern;
                Parent = parent;
                IsBoundary = isBoundary;
            }
        }

        private static bool SpinUntil(Func<bool> condition, int timeoutMs)
        {
            int waited = 0;
            while (!condition())
            {
                if (waited >= timeoutMs) return false;
                System.Threading.Thread.Sleep(20);
                waited += 20;
            }
            return true;
        }
    }
}
