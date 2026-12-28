using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// S0061 (ER-1) - the ratchet behind the catch census. On 2026-10-11 the product held 446 `catch`
    /// sites, 209 of them with an empty or comment-only body (PLAN/S0061.../research/ER-1_census_*.csv
    /// classifies every one: handled by design, nothing lost, or a user action lost without a word).
    /// This gate does not ask for any of them to go; it asks that **no new one arrives unreviewed**.
    ///
    /// A file may not hold more silent catches than its reviewed count below. A new swallow is either
    /// logged / surfaced (preferred - see FailureCause and the DiagnosticLog wrappers), or its reason is
    /// written next to it AND the file's count here is raised in the same change, which is the review.
    /// Lowering a count after removing a swallow is the same one-line edit.
    /// </summary>
    public class ErrorBoundaryGateTests
    {
        private static readonly string Src = Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "src", "CyrFlip"));

        // catch [ (type [name]) ] [ when (...) ] { <whitespace and comments only> }
        private static readonly Regex Silent = new Regex(
            @"\bcatch\b\s*(\([^)]*\))?\s*(when\s*\([^)]*\))?\s*\{(\s|//[^\r\n]*|/\*.*?\*/)*\}",
            RegexOptions.Singleline | RegexOptions.Compiled);

        /// <summary>The number of silent catch clauses in a piece of C# source.</summary>
        internal static int CountSilent(string source) => Silent.Matches(source).Count;

        // Reviewed 2026-10-11 (S0061 ER-1); +6 raised by S0066 L-4/L-7/L-8 (a watchdog timer
        // callback, a kill-loop tail, an exit-time courtesy and erase progress guards - each with
        // its reason written beside it). File name -> silent catches.
        private static readonly Dictionary<string, int> Reviewed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            // +2 (S0069): SaveTrafficLightWindow and SaveTrafficLightVisible - the same "a registry that cannot be
            // written costs this one cheap value" shape as every incremental save above.
            // +1 (reviewed 2026-12-07, release 26.12.7.1150): the External control window's bounds - a position that
            // cannot be written opens the window at its default place next time, as the catch's own comment says.
            // +1 (reviewed 2026-12-23, CYRFLP-0415): SaveSymbolsHideTypable is one more incremental save of a single
            // window preference - a value that cannot be written costs only that choice at the next opening.
            { "AppConfig.cs", 23 },
            // +1 each (S0120 / S0121, reviewed 2026-11-19): the command's own write path deletes its dot-temp file
            // after a failed write - a best effort, the write's own failure is the answer the caller gets, and the
            // only thing a log line could add is the caller's folder, which app-commands.log never carries.
            { "AppCommandsClipboardExchange.cs", 1 },
            { "AppCommandsNotes.cs", 1 },
            { "AppShortcuts.cs", 2 },
            { "BackupRestoreDialog.cs", 1 },
            // +1 each for BusyDialog and ConfirmDialog (reviewed 2026-12-12): the file holds both editions now, and the
            // 64-bit half repeats a catch of the 32-bit one for the same reason - the fault of the awaited work is
            // rethrown to the caller, and a log folder Explorer would not open leaves the error box on the screen.
            { "BusyDialog.cs", 4 },
            { "ButtonGlyphs.cs", 1 },
            { "CaretDiagnostics.cs", 2 },
            { "CaretOverlay.cs", 6 },
            { "ChordMatcher.cs", 1 },
            { "ClipboardFlipLog.cs", 1 },
            // +1 (2026-12-23, CYRFLP-0464): a failed retry of the backlog - the record was counted and reported when it
            // first failed, and it stays queued for the next try.
            // -1 (2026-12-28, CYRFLP-0588): TryPurge logs rewrite/temp-delete failures and uses Sza.AtomicFile.
            { "ClipboardHistoryJournal.cs", 7 },
            { "ClipboardHistoryLog.cs", 1 },
            { "ClipboardHistorySearchWindow.cs", 3 },
            { "ClipboardHistoryService.cs", 4 },
            { "ClipboardHistoryWindow.cs", 1 },
            { "ClipboardOwner.cs", 2 },
            { "CollapsibleGroup.cs", 1 },
            { "ConfirmDialog.cs", 4 },
            // +1 (2026-12-23, CYRFLP-0382): stopping the scheduled worker at session end - nothing may throw out of there.
            // +1 (2026-12-24, CYRFLP-0521): OnSaveReported (CYRFLP-0463) advisory tray balloon while the tray icon is being torn down.
            // -2 (2026-12-28, CYRFLP-0622): two silent catches removed from CyrFlipContext.cs.
            { "CyrFlipContext.cs", 19 },
            // Reviewed 2026-12-23 (CYRFLP-0382): best-effort removal of the temporary file after the answer is already decided.
            { "AppCommandsLayoutText.cs", 1 },
            // Reviewed 2026-12-16 (CYRFLP-0242 release): monitor lookup during window capture can race with display changes; leave screen=0 rather than failing.
            { "CyrFlipContext.AppCommandsWindowInspect.cs", 1 },
            { "CyrFlipContext.ExchangeClipboard.cs", 3 },
            // Reviewed 2026-12-27 (CYRFLP-0611): Cancel() during DisposePersonalAccess shutdown may race with disposal; nothing may throw from Dispose.
            { "CyrFlipContext.PersonalAccess.cs", 1 },
            { "CyrFlipExchangeWriter.cs", 1 },
            { "DataFolderMigration.cs", 1 },
            // Reviewed 2026-12-24 (CYRFLP-0521): embedded PowerShell catch {} text inside BuildPowerShellScript string literal
            // (matched by regex), best-effort error-file cleanup in finally, and best-effort process.Kill() on timeout.
            { "DefenderExclusion.cs", 3 },
            // Reviewed 2026-12-16 (CYRFLP-0242 release): best-effort temp/restore cleanup and Win32 Personalize/SPI fallbacks to safe defaults.
            { "DesktopLookStore.cs", 5 },
            // Reviewed 2026-12-16 (CYRFLP-0242 release): process lookup fallback when process exited or access denied.
            { "DeviceInterop.cs", 1 },
            { "DiagnosticLog.cs", 2 },
            { "DiagnosticRedactor.cs", 1 },
            { "EditorCaretSignal.cs", 1 },
            { "ExchangeAccountDialog.cs", 2 },
            { "ExchangeAccountEntry.cs", 1 },
            // Reviewed 2026-12-27 (CYRFLP-0606): SecureDeleteFile best-effort zero-fill and File.Delete cleanup
            // (IOException/UnauthorizedAccessException) must not mask the caller's failure or fail cleanup.
            { "ExchangeCircleLink.cs", 4 },
            // Reviewed 2026-12-27 (CYRFLP-0606): DpapiRegistryCircleSecretStore.Delete mirrors ExchangeAccountEntry.cs;
            // best-effort registry cleanup must not throw or leak secret identifiers.
            { "ExchangeCircleSecrets.cs", 1 },
            { "ExchangeClipboardIo.cs", 1 },
            { "ExchangeClipboardService.cs", 1 },
            { "ExchangeConnection.cs", 2 },
            { "ExchangeClipboardLog.cs", 2 },
            // Reviewed 2026-12-07 (release 26.12.7.1150): the listener's read loop ends on ObjectDisposedException when
            // its stream is closed at shutdown, and the session's finally awaits a heartbeat it has just cancelled -
            // both are the normal end of the work, and the handler's own faults go to RemoteCommandsLog.Fault.
            { "ExchangeCommandListener.cs", 2 },
            { "ExchangeExportDialog.cs", 1 },
            { "FaultContainment.cs", 2 },
            { "HotkeyDialog.cs", 1 },
            { "Ia2Caret.cs", 3 },
            { "InputLayouts.cs", 6 },
            { "KeyboardHook.cs", 1 },
            { "LanguageHotkeys.cs", 4 },
            { "LauncherBrand.cs", 3 },
            { "LauncherExecution.cs", 3 },
            { "LauncherIconResolver.cs", 1 },
            // +1 (reviewed 2026-12-16, CYRFLP-0242 release): best-effort pipe dispose/disconnect on listener exit and shutdown.
            { "LauncherIpc.cs", 6 },
            { "LauncherJumpList.cs", 2 },
            { "LauncherScenarioDialog.cs", 1 },
            { "LauncherShortcutIcons.cs", 1 },
            { "LaunchTarget.cs", 2 },
            // Reviewed 2026-12-16 (CYRFLP-0242 release): optional Win32 SystemParametersInfoForDpi entry point absent on older OS; falls back to 96-DPI Segoe UI.
            { "LayoutAuditReader.cs", 1 },
            { "LayoutConversionDialog.cs", 1 },
            { "LayoutIdentity.cs", 1 },
            { "LayoutPickerDialog.cs", 1 },
            // -1 (2026-12-28, CYRFLP-0588): WriteFileAtomic uses Sza.AtomicFile and logs failures to TrayLog.
            { "LayoutPublisher.cs", 1 },
            { "MailSender.cs", 1 },
            { "MarkerSize.cs", 3 },
            { "MouseHook.cs", 1 },
            { "OllamaClient.cs", 4 },
            { "OllamaManager.cs", 7 },
            // S0065: +1 the crash.log line of the unobserved-task observer, +1 the fatal box's
            // language fallback - both comment-only by the same reason as Fatal's own catches.
            { "Program.cs", 4 },
            { "QuickNotesService.cs", 3 },
            { "QuickNotesStore.cs", 4 },
            { "QuickNotesWindow.cs", 7 },
            // Reviewed 2026-12-07 (release 26.12.7.1150): the remote commands log is a diagnostic - a log that cannot be
            // written or read never stops a command, each catch says so beside it (the TrafficLightLog reason).
            { "RemoteCommandsLog.cs", 3 },
            // Reviewed 2026-12-07 (release 26.12.7.1150): a malformed stored answer ring or grant list reads as empty -
            // the safe side, since no grant means no remote command runs (REMOTE-CONTROL rule 9).
            { "RemoteControl.cs", 4 },
            // Reviewed 2026-12-12: an unreadable onboarding value reads as "nothing asked yet" - the safe side again, a
            // question may come once more and nothing is granted; a log line here would redraw the window that parses it.
            { "RemoteControlOnboarding.cs", 1 },
            { "ScreenCapture.cs", 1 },
            // Reviewed 2026-12-16 (CYRFLP-0242 release): best-effort SPI animation, monitor map, and DisplayConfig DPI queries fall back to MonitorFromPoint / defaults.
            { "ScreenInfoProbe.cs", 3 },
            { "ScreenshotFolderOpener.cs", 1 },
            { "ScreenshotLog.cs", 1 },
            // +1 (S0110, reviewed 2026-11-19): SaveTo's temp-file cleanup, the same best effort as Save's own; the
            // save's outcome is what the caller is told, and a stray ~ file is all a failed cleanup leaves.
            { "ScreenshotSaver.cs", 3 },
            { "SelectionProbe.cs", 4 },
            // +1 (2026-12-28, CYRFLP-0622): StartCleanup handoff catch so one failed shutdown step leaves the rest available.
            { "SessionEndWatcher.cs", 8 },
            { "SettingsBackup.cs", 1 },
            { "SettingsForm.cs", 11 },
            { "SettingsForm.ExchangeServer.cs", 1 },
            { "SettingsLoadingNotice.cs", 1 },
            { "SupportBundle.cs", 2 },
            { "SupportBundleDialog.cs", 2 },
            // Reviewed 2026-12-24 (CYRFLP-0521): OpenFolder shell launch, partial registry rollback, and temp probe-file cleanup;
            // each catch carries its reason beside it.
            { "TempFolderManager.cs", 3 },
            { "ThemeApply.cs", 1 },
            { "ThemeManager.cs", 1 },
            { "ThemeWin32.cs", 9 },
            { "TlsPolicy.cs", 1 },
            { "TranslationDialog.cs", 1 },
            { "TranslationProfile.cs", 1 },
            { "TranslationResultWindow.cs", 1 },
            { "TranslationService.cs", 2 },
            { "TrafficLightLog.cs", 1 },   // a diagnostic that fails must not throw into the code it describes
            // Reviewed 2026-12-24 (CYRFLP-0521): best-effort temp cleanup after logged summary-write fault and best-effort Delete on Stop.
            { "TrafficLightSummaryFile.cs", 2 },
            { "TrayLog.cs", 1 },
            { "UiaCaretCom.cs", 1 },
            // S0067 follow-up: +1 LoadAppIcon - a failed read of the embedded app-ico resource is
            // decoration lost, the tour reads fine without the mark (the same best-effort as
            // LauncherBrand's three).
            { "WelcomeDialog.cs", 2 },
            // Reviewed 2026-12-16 (CYRFLP-0242 release): monitor lookup race during window arrange falls back to unknown screen rather than failing.
            { "WindowArranger.cs", 1 },
            // +1 (reviewed 2026-12-07, release 26.12.7.1150): the dialog's font shrink - a font that cannot be built
            // keeps the authored one, a small dialog beats none (the catch's own comment).
            { "YtDlpLinkDialog.cs", 2 },
        };

        [Fact]
        public void NoFileGainsASilentCatchWithoutReview()
        {
            var problems = new List<string>();
            foreach (string file in Directory.GetFiles(Src, "*.cs"))
            {
                string name = Path.GetFileName(file);
                int actual = CountSilent(File.ReadAllText(file));
                int reviewed = Reviewed.TryGetValue(name, out int n) ? n : 0;
                if (actual > reviewed)
                    problems.Add(name + ": " + actual + " silent catch bodies, " + reviewed + " reviewed");
            }
            Assert.True(problems.Count == 0,
                "A catch with an empty or comment-only body was added. Log it or tell the user (FailureCause, the DiagnosticLog wrappers), "
                + "or state why it is right and raise the file's reviewed count in ErrorBoundaryGateTests:" + Environment.NewLine
                + string.Join(Environment.NewLine, problems));
        }

        /// <summary>
        /// The guard fact (a gate that cannot fail is a finding): the scanner counts what it claims to,
        /// including the shapes the census met - an empty body, a comment-only body, a typed catch, a
        /// filtered one - and does not count a body that does something.
        /// </summary>
        [Theory]
        [InlineData("try { Run(); } catch { }", 1)]
        [InlineData("try { Run(); } catch (Exception) { /* best effort */ }", 1)]
        [InlineData("try { Run(); } catch (IOException ex) { // the file is gone" + "\n" + "}", 1)]
        [InlineData("try { Run(); } catch (IOException ex) when (ex.HResult == 32) { }", 1)]
        [InlineData("try { Run(); } catch { Log(); }", 0)]
        [InlineData("try { Run(); } catch (Exception ex) { return false; }", 0)]
        [InlineData("try { A(); } catch { } try { B(); } catch (Exception) { }", 2)]
        public void TheScannerCountsSilentCatches(string source, int expected)
        {
            Assert.Equal(expected, CountSilent(source));
        }

        /// <summary>
        /// The reviewed table itself must not drift into a file that no longer exists or a count the tree
        /// does not reach any more - a stale entry is headroom for the next unreviewed swallow.
        /// </summary>
        [Fact]
        public void TheReviewedTableHasNoHeadroomLeft()
        {
            var stale = new List<string>();
            foreach (KeyValuePair<string, int> pair in Reviewed)
            {
                string path = Path.Combine(Src, pair.Key);
                int actual = File.Exists(path) ? CountSilent(File.ReadAllText(path)) : 0;
                if (actual < pair.Value) stale.Add(pair.Key + ": reviewed " + pair.Value + ", now " + actual);
            }
            Assert.True(stale.Count == 0,
                "Silent catches were removed - lower these counts so the headroom is not reused:" + Environment.NewLine + string.Join(Environment.NewLine, stale));
        }
    }
}
