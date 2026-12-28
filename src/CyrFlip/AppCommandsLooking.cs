using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Sza.ClipboardGuard;

namespace CyrFlip
{
    /// <summary>
    /// The verbs that only look, run in the caller's own process (ticket CYRFLP-0224, APP-COMMANDS 0.7 section 11): a
    /// picture of the screens or of one window, the list of windows, waiting for a window, reading a window's visible
    /// texts, waiting for one of its controls (<c>control wait</c>, ticket CYRFLP-0225), the picture checks over the
    /// caller's own files or one named window (<c>picture *</c>, <see cref="AppCommandsPicture"/>, ticket CYRFLP-0228),
    /// and the layout audit of one window (<c>window audit-layout</c>, ticket CYRFLP-0231).
    /// They write nothing but the caller-named <c>--out</c> and <c>--result</c>, read and change nothing the
    /// running copy holds, and send nothing off the machine, so they are <c>forward: never</c> with <c>coldStart:
    /// oneshot</c>: the process a script starts does the work with the script's own rights - the rights any program of the
    /// person already has to take a screenshot or ask UI Automation - touching no pipe, window message or mutex of a
    /// running copy, and the rule-13 setting does not gate them. They keep their honest class, <c>reads-user-data</c>.
    ///
    /// <para>The handlers are the very ones the running copy calls (<see cref="AppCommandsScreenshots"/>,
    /// <see cref="AppCommandsScreenshotExtras"/>, <see cref="AppCommandsWindowInspect"/>) over hosts of this process:
    /// <see cref="OneShotScreenshotHost"/> and the running copy's own live desktop host. What stays behind the setting is
    /// the one option that changes something beyond the caller's file: <c>screenshot full --clipboard</c> (section 11 item
    /// 1, boundary) answers 12 <c>switch-off</c> while the setting is off. Password fields are never read - the window
    /// reader names them <c>password: true</c> and never asks for their value.</para>
    /// </summary>
    internal static class AppCommandsLooking
    {
        /// <summary>The looking verbs of this build. <c>screenshot region</c> (an overlay a person answers) and <c>device screenshot</c> (a command from another device) are not among them.</summary>
        internal static readonly IReadOnlyList<string> Verbs = new[]
        {
            "screenshot full", "screenshot window", "window list", "window wait", "window read", "control wait",
            "picture compare", "picture info", "picture shrink", "picture crop", "picture sheet", "picture find-text",
            "picture annotate",
            "tray list", AppCommandsWindowAudit.Verb, AppCommandsScreen.ListVerb,
        };

        public static bool IsLookingVerb(string name)
        {
            foreach (string verb in Verbs)
                if (string.Equals(verb, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>The option of a looking verb that changes the person's state beyond <c>--out</c>: the clipboard of <c>screenshot full</c>.</summary>
        internal static bool ChangesSomething(AppCommandInvocation invocation)
            => string.Equals(invocation.Spec.Name, "screenshot full", StringComparison.OrdinalIgnoreCase) && invocation.Flag("clipboard");

        /// <summary>
        /// One looking verb, in this process, answered within the manifest's bound. <paramref name="externalCommandsOn"/>
        /// is asked only when the request carries an option that changes something (<see cref="ChangesSomething"/>).
        /// </summary>
        public static AppCommandResponse Run(AppCommandInvocation invocation, string workingDir,
            IScreenshotExtrasCommandHost screenshots, IWindowInspectCommandHost windows, Func<bool> externalCommandsOn,
            Func<string, string> T, IPictureCommandHost? pictures = null, IScreenListCommandHost? screenList = null)
        {
            if (ChangesSomething(invocation))
            {
                AppCommandResponse? refusal = AppCommandVerbs.RiskGate(invocation.Spec, externalCommandsOn(), legacy: false, T);
                if (refusal != null) return refusal;
            }

            int bound = invocation.Spec.TimeoutMs > 0 ? invocation.Spec.TimeoutMs : 10000;
            // The token ends the work a second before the bound, as the running copy's dispatch does; it is left to the
            // process end when the work overran, since the work may still hold it.
            var cancel = new CancellationTokenSource(Math.Max(1000, bound - 1000));
            CancellationToken token = cancel.Token;
            try
            {
                // On the pool: this process has no UI thread, and no awaited continuation may come back to the thread
                // Main runs on.
                Task<AppCommandResponse> work = Task.Run(() => Start(invocation, workingDir, screenshots, windows, pictures, screenList, T, token));
                if (work.Wait(bound))
                {
                    cancel.Dispose();
                    return work.Result;
                }
            }
            catch (Exception ex)
            {
                ScreenshotLog.Log("looking command failed: " + (ex.InnerException ?? ex).GetType().Name);
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
            return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                T("CyrFlip did not answer in time. It may still be working."));
        }

        private static Task<AppCommandResponse> Start(AppCommandInvocation invocation, string workingDir,
            IScreenshotExtrasCommandHost screenshots, IWindowInspectCommandHost windows, IPictureCommandHost? pictures,
            IScreenListCommandHost? screenList, Func<string, string> T, CancellationToken token)
        {
            if (AppCommandsPicture.IsPictureVerb(invocation.Spec.Name))
                return Task.FromResult(AppCommandsPicture.Run(invocation, workingDir,
                    pictures ?? new CyrFlipContext.PictureCommandHost(), T, token));
            switch (invocation.Spec.Name.ToLowerInvariant())
            {
                case "screenshot full":
                    return AppCommandsScreenshots.ScreenshotFull(invocation, workingDir, screenshots, T, token);
                case "screenshot window":
                    return AppCommandsScreenshotExtras.ScreenshotWindow(invocation, workingDir, screenshots, T, token);
                case "window list":
                    return Task.FromResult(AppCommandsWindowInspect.WindowList(invocation, windows, T));
                case "window wait":
                    return AppCommandsWindowInspect.WindowWait(invocation, windows, T, token);
                case "window read":
                    return Task.FromResult(AppCommandsWindowInspect.WindowRead(invocation, windows, T, token));
                case AppCommandsWindowAudit.Verb:
                    // Ticket CYRFLP-0231: it reads the window, its picture and fonts, and changes nothing.
                    return Task.FromResult(AppCommandsWindowAudit.Run(invocation, workingDir,
                        (windows as IWindowAuditCommandHost) ?? new CyrFlipContext.WindowAuditHost(windows), T, token));
                case "control wait":
                    // Ticket CYRFLP-0225: it reads what window read reads, again and again, and acts on nothing.
                    return AppCommandsControls.Wait(invocation, windows, T, token);
                case "tray list":
                    // Ticket CYRFLP-0230: lists notification-area icons without touching any program or taskbar state.
                    return Task.FromResult(AppCommandsTray.TrayList(invocation,
                        (windows as ITrayInspectHost) ?? new CyrFlipContext.TrayInspectHost(), T));
                case AppCommandsScreen.ListVerb:
                    // Ticket CYRFLP-0232: reports monitor geometry, DPI scaling, and live Windows visual settings.
                    return Task.FromResult(AppCommandsScreen.ScreenList(invocation,
                        screenList ?? CyrFlipContext.OneShotScreenListHost.Instance, T));
                default:
                    return Task.FromResult(AppCommandResponse.Refused(AppCommandReasons.UnknownVerb, AppCommandExit.Usage,
                        Localization.Format(T, "Unknown command \"{0}\". Run \"CyrFlip.exe commands\" to see the list.", invocation.Spec.Name)));
            }
        }

        /// <summary>
        /// The rule-13 setting as the person left it, read as the one value: a looking verb decides before anything else
        /// is loaded, like the role decision itself (rule 6). Anything unreadable is off.
        /// </summary>
        internal static bool ExternalCommandsOn()
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\CyrFlip");
                object? value = key?.GetValue("EnableExternalCommands");
                if (value is int number) return number != 0;
                if (value is string text && bool.TryParse(text.Trim(), out bool flag)) return flag;
                return false;
            }
            catch (Exception ex)
            {
                LauncherLog.Log("Command: setting not read: " + ex.GetType().Name);
                return false;
            }
        }
    }

    /// <summary>
    /// The screenshot host of a looking verb run in the caller's own process (ticket CYRFLP-0224): the same capture cores
    /// the running copy uses (<see cref="ScreenCapture"/>, <see cref="CyrFlipContext.CaptureWindowOnScreen"/>,
    /// <see cref="CyrFlipContext.CaptureWindowCovered"/>, <see cref="WindowUiaReader"/>) without the running copy's state:
    /// there is no UI thread here, so "UI thread" work runs where it is asked; there is no capture overlay, so nothing is
    /// ever busy; the overlay verbs are never routed here. The usage counter stays the running copy's.
    /// </summary>
    internal sealed class OneShotScreenshotHost : IScreenshotExtrasCommandHost
    {
        public ScreenshotSaver Saver { get; } = new ScreenshotSaver();

        /// <summary>Never called: <c>screenshot region</c> needs the running copy's overlay and is never run here.</summary>
        public CaptureStart StartRegion(Action<CaptureResult> done) => CaptureStart.OverlayFailed;

        public CaptureStart StartFull(Action<CaptureResult> done)
        {
            // CAPTURE-OUTPUT rule 3: the name carries the moment of the freeze.
            DateTime started = DateTime.Now;
            Rectangle screen = ScreenCapture.VirtualScreen;
            Bitmap? frame = ScreenCapture.Grab(screen);
            if (frame == null) return CaptureStart.GrabFailed;
            done(new CaptureResult(new BitmapPicture(frame), started));
            return CaptureStart.Started;
        }

        public void CancelRegion() { }

        public bool PutOnClipboard(byte[] png, byte[] dib)
        {
            try { return Win32Clipboard.TrySetImage(png, dib); }
            catch { return false; /* a held clipboard is an answer, never a crash */ }
        }

        /// <summary><c>ScreenshotCount</c> lives in the running copy's memory; a second writer of it would be overwritten by the copy's next save.</summary>
        public void CountScreenshot() { }

        /// <summary>This process ends with the answer; its large objects go with it.</summary>
        public void Compact() { }

        public Task DelayAsync(int milliseconds, CancellationToken token) => Task.Delay(milliseconds, token);

        public Task<T> RunOnUi<T>(Func<T> work)
        {
            var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try { source.TrySetResult(work()); }
            catch (Exception ex) { source.TrySetException(ex); }
            return source.Task;
        }

        public bool IsRemote(string path) => LaunchTargets.IsRemotePath(path);

        public IReadOnlyList<SelectionWindow> TopLevelWindows() => CyrFlipContext.TopLevelWindows();

        /// <summary>Never asked: <c>--annotate</c> belongs to <c>screenshot region</c>.</summary>
        public bool AnnotateEnabled => false;

        public bool IsCaptureBusy => false;

        public CaptureStart StartWindow(IntPtr window, Action<CaptureResult> done, bool clientOnly = false)
            => Deliver(CyrFlipContext.CaptureWindowOnScreen(window, out Bitmap? cropped, out DateTime started, clientOnly: clientOnly), cropped, started, done);

        public CaptureStart StartWindowCovered(IntPtr window, Action<CaptureResult> done, bool clientOnly = false)
            => Deliver(CyrFlipContext.CaptureWindowCovered(window, out Bitmap? cropped, out DateTime started, clientOnly: clientOnly), cropped, started, done);

        public WindowReadResult ReadWindowControls(IntPtr window, CancellationToken token)
            => WindowUiaReader.ReadWindow(window, token);

        public CaptureStart StartWindowRegion(IntPtr window, Rectangle controlScreenRect, Action<CaptureResult> done, bool clientOnly = false)
            => Deliver(CyrFlipContext.CaptureWindowOnScreen(window, out Bitmap? cropped, out DateTime started, controlScreenRect, clientOnly),
                cropped, started, done);

        public CaptureStart StartWindowRegionCovered(IntPtr window, Rectangle controlScreenRect, Action<CaptureResult> done, bool clientOnly = false)
            => Deliver(CyrFlipContext.CaptureWindowCovered(window, out Bitmap? cropped, out DateTime started, controlScreenRect, clientOnly: clientOnly),
                cropped, started, done);

        /// <summary>Never called: the annotate run is <c>screenshot region</c>'s.</summary>
        public CaptureStart StartRegionAnnotate(Action<CaptureResult> done, Action<bool> editing) => CaptureStart.OverlayFailed;

        public void CancelAnnotateRun() { }

        private static CaptureStart Deliver(CaptureStart start, Bitmap? cropped, DateTime started, Action<CaptureResult> done)
        {
            if (start == CaptureStart.Started) done(new CaptureResult(new BitmapPicture(cropped!), started));
            else cropped?.Dispose();
            return start;
        }
    }
}
