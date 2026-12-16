using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    internal enum RecordAction
    {
        Start,
        Stop,
        Status,
        Window,
        Region,
    }

    internal interface IRecordCommandHost
    {
        ScreenshotSaver Saver { get; }
        bool IsRemote(string path);
        IReadOnlyList<DesktopWindowInfo> VisibleWindows();
        bool IsWindowElevated(IntPtr window);
        bool TryStartRecording(RecordingStartPlan plan, out string busyMessage);
        RecordStatusSnapshot GetStatus();
        Task<RecordSessionOutcome?> StopRecordingAsync(CancellationToken token);
        Task<RecordSessionOutcome?> WaitRecordingAsync(CancellationToken token);
    }

    /// <summary>
    /// Pure handler for the five <c>record *</c> verbs (<c>record start</c>, <c>record stop</c>,
    /// <c>record status</c>, <c>record window</c>, <c>record region</c>, ticket CYRFLP-0229).
    /// </summary>
    internal static class AppCommandsRecord
    {
        public static RecordAction? ActionOf(string name)
        {
            switch ((name ?? "").ToLowerInvariant())
            {
                case "record start": return RecordAction.Start;
                case "record stop": return RecordAction.Stop;
                case "record status": return RecordAction.Status;
                case "record window": return RecordAction.Window;
                case "record region": return RecordAction.Region;
                default: return null;
            }
        }

        public static async Task<AppCommandResponse> Run(AppCommandInvocation invocation, RecordAction action,
            string workingDir, IRecordCommandHost host, Func<string, string> T, CancellationToken token)
        {
            try
            {
                switch (action)
                {
                    case RecordAction.Status:
                        return HandleStatus(host, T);
                    case RecordAction.Stop:
                        return await HandleStop(host, T, token).ConfigureAwait(false);
                    case RecordAction.Start:
                    case RecordAction.Window:
                    case RecordAction.Region:
                        return await HandleStartOrTimed(invocation, action, workingDir, host, T, token).ConfigureAwait(false);
                    default:
                        return AppCommandResponse.Refused(AppCommandReasons.UnknownVerb, AppCommandExit.Usage,
                            Localization.Format(T, "Unknown command \"{0}\". Run \"CyrFlip.exe commands\" to see the list.", invocation.Spec.Name));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                    T("CyrFlip did not answer in time. It may still be working."));
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                ScreenshotLog.Log("record command failed: " + ex.GetType().Name);
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        private static AppCommandResponse HandleStatus(IRecordCommandHost host, Func<string, string> T)
        {
            RecordStatusSnapshot s = host.GetStatus();
            var data = new Dictionary<string, object>
            {
                ["recording"] = s.State == RecordingLifecycleState.Recording || s.State == RecordingLifecycleState.Finalizing,
                ["state"] = StateName(s.State),
            };
            if (s.RecordingId.Length > 0)
            {
                data["recordingId"] = s.RecordingId;
                data["targetKind"] = s.TargetKind == RecordingTargetKind.Window ? "window" : "region";
                data["format"] = s.Format == RecordingFormat.Mp4 ? "mp4" : "gif";
                data["fps"] = s.Fps;
                data["width"] = s.Width;
                data["height"] = s.Height;
                data["frames"] = s.Frames;
                data["elapsedMs"] = s.ElapsedMs;
                data["outputPath"] = s.OutputPath;
            }
            if (s.LastOutcome != null)
            {
                data["lastOutcome"] = OutcomeToMap(s.LastOutcome);
            }

            string msg = (s.State == RecordingLifecycleState.Recording || s.State == RecordingLifecycleState.Finalizing)
                ? T("A recording is currently running.")
                : T("No recording is currently running.");
            return AppCommandResponse.Done(msg, data);
        }

        private static async Task<AppCommandResponse> HandleStop(IRecordCommandHost host, Func<string, string> T, CancellationToken token)
        {
            RecordSessionOutcome? outcome = await host.StopRecordingAsync(token).ConfigureAwait(false);
            if (outcome == null)
            {
                return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    T("No recording is running right now."));
            }
            return MapOutcome(outcome, T);
        }

        private static async Task<AppCommandResponse> HandleStartOrTimed(AppCommandInvocation invocation, RecordAction action,
            string workingDir, IRecordCommandHost host, Func<string, string> T, CancellationToken token)
        {
            string outArg = invocation.Option("out") ?? "";
            bool overwrite = invocation.Flag("overwrite");
            string? explicitFormat = invocation.Option("format");
            if (!RecordingMath.TryResolveFormat(outArg, explicitFormat, out RecordingFormat format, out bool conflict))
            {
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    conflict
                        ? T("The file extension in --out does not match --format.")
                        : T("Specify an .mp4 or .gif file with --out, or give --format mp4|gif."));
            }

            string? posterArg = invocation.Option("poster");
            bool posterIsJpeg = false;
            if (posterArg != null && !RecordingMath.TryResolvePosterFormat(posterArg, out posterIsJpeg))
            {
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("The --poster file must end in .jpg, .jpeg, or .png."));
            }

            int defaultFps = format == RecordingFormat.Mp4 ? RecordingMath.DefaultMp4Fps : RecordingMath.DefaultGifFps;
            int fps = defaultFps;
            string? rawFps = invocation.Option("fps");
            if (rawFps != null && !(int.TryParse(rawFps.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out fps)
                && fps >= RecordingMath.MinFps && fps <= RecordingMath.MaxFps))
            {
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "The --fps value must be a whole number from {0} to {1}.", RecordingMath.MinFps, RecordingMath.MaxFps));
            }

            int? maxWidth = null;
            string? rawWidth = invocation.Option("width");
            if (rawWidth != null)
            {
                if (!(int.TryParse(rawWidth.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int w)
                    && w >= RecordingMath.MinOutputWidth && w <= RecordingMath.MaxOutputWidth))
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "The --width value must be a whole number from {0} to {1}.", RecordingMath.MinOutputWidth, RecordingMath.MaxOutputWidth));
                }
                maxWidth = w;
            }

            int seconds = RecordingMath.MaxSeconds;
            string? rawSeconds = invocation.Option("seconds");
            if (action == RecordAction.Window || action == RecordAction.Region)
            {
                if (rawSeconds == null || !(int.TryParse(rawSeconds.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds)
                    && seconds >= RecordingMath.MinSeconds && seconds <= RecordingMath.MaxSeconds))
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "The --seconds value must be a whole number from {0} to {1}.", RecordingMath.MinSeconds, RecordingMath.MaxSeconds));
                }
            }
            else if (rawSeconds != null && !(int.TryParse(rawSeconds.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds)
                && seconds >= RecordingMath.MinSeconds && seconds <= RecordingMath.MaxSeconds))
            {
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "The --seconds value must be a whole number from {0} to {1}.", RecordingMath.MinSeconds, RecordingMath.MaxSeconds));
            }

            int? maxBytes = null;
            string? rawMaxBytes = invocation.Option("max-bytes");
            if (rawMaxBytes != null)
            {
                if (format != RecordingFormat.Gif)
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("The --max-bytes option applies only to GIF recordings."));
                }
                if (!(int.TryParse(rawMaxBytes.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mb)
                    && mb >= RecordingMath.MinGifMaxBytes && mb <= RecordingMath.MaxGifMaxBytes))
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "The --max-bytes value must be a whole number from {0} to {1}.", RecordingMath.MinGifMaxBytes, RecordingMath.MaxGifMaxBytes));
                }
                maxBytes = mb;
            }

            // Owner quiz decision (2026-12-15): pointer drawn by default unless --pointer false.
            bool pointer = invocation.HasOption("pointer") ? invocation.Flag("pointer") : true;
            bool clicks = invocation.Flag("clicks");
            bool covered = invocation.Flag("covered");
            bool clientOnly = invocation.Flag("client-only");

            string? regionText = invocation.Option("region");
            bool hasWindowFilter = invocation.Option("window-pid") != null
                || invocation.Option("window-title") != null
                || invocation.Option("program") != null;

            RecordingTargetKind targetKind;
            Rectangle region = Rectangle.Empty;
            uint? pidFilter = null;
            string? titleFilter = null;
            string? programFilter = null;

            if (action == RecordAction.Region)
            {
                if (hasWindowFilter || covered || clientOnly)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Give --region for a region recording; window options cannot be used here."));
                if (regionText == null || !RecordingMath.TryParseRegion(regionText, out region))
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Give --region as x,y,width,height with sides at least 16 pixels."));
                targetKind = RecordingTargetKind.Region;
            }
            else if (action == RecordAction.Window)
            {
                if (regionText != null)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Name a window for a window recording; --region cannot be used here."));
                if (!AppCommandsWindowInspect.TryParseFilters(invocation, requireAtLeastOne: true, T,
                        out pidFilter, out titleFilter, out programFilter, out AppCommandResponse? filterRefusal))
                    return filterRefusal!;
                targetKind = RecordingTargetKind.Window;
            }
            else
            {
                if (regionText != null && hasWindowFilter)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Give either window options or --region, not both."));
                if (regionText == null && !hasWindowFilter)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Name a window with --window-pid/--window-title/--program, or give --region x,y,width,height."));
                if (regionText != null)
                {
                    if (covered || clientOnly)
                        return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                            T("--covered and --client-only can be used only when recording a window."));
                    if (!RecordingMath.TryParseRegion(regionText, out region))
                        return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                            T("Give --region as x,y,width,height with sides at least 16 pixels."));
                    targetKind = RecordingTargetKind.Region;
                }
                else
                {
                    if (!AppCommandsWindowInspect.TryParseFilters(invocation, requireAtLeastOne: true, T,
                            out pidFilter, out titleFilter, out programFilter, out AppCommandResponse? filterRefusal))
                        return filterRefusal!;
                    targetKind = RecordingTargetKind.Window;
                }
            }

            // Target file check (APP-COMMANDS --out discipline, never creates folders, never echoes paths).
            FileTargetCheck outCheck = await CheckFileTarget(outArg, workingDir, overwrite, host, T, token)
                .ConfigureAwait(false);
            if (outCheck.Plan == null)
                return outCheck.Refusal!;
            OutputPlan outPlan = outCheck.Plan;

            OutputPlan? posterPlan = null;
            if (posterArg != null)
            {
                FileTargetCheck posterCheck = await CheckFileTarget(posterArg, workingDir, overwrite, host, T, token)
                    .ConfigureAwait(false);
                if (posterCheck.Plan == null)
                    return posterCheck.Refusal!;
                posterPlan = posterCheck.Plan;
            }

            IntPtr windowHandle = IntPtr.Zero;
            int sourceWidth;
            int sourceHeight;
            if (targetKind == RecordingTargetKind.Window)
            {
                IReadOnlyList<DesktopWindowInfo> all = host.VisibleWindows();
                var matched = new List<DesktopWindowInfo>();
                foreach (DesktopWindowInfo w in all)
                {
                    if (AppCommandsWindowInspect.Matches(w, pidFilter, titleFilter, programFilter))
                        matched.Add(w);
                }
                if (matched.Count == 0)
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("No open window matches. Check the pid, program name, or give a longer part of the window's title."));
                if (matched.Count > 1)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("More than one open window matches. Combine --window-pid, --program, or a longer part of --window-title so only one window is meant."));

                DesktopWindowInfo target = matched[0];
                if (target.Minimized || target.Width <= 0 || target.Height <= 0)
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("The named window is minimized or outside the screens, so there is nothing on the screen to capture. Restore it, then run the command again."));
                if (covered && host.IsWindowElevated(target.Handle))
                    return AppCommandResponse.Refused(AppCommandReasons.Elevation, AppCommandExit.Permission,
                        T("The named window runs as administrator, so CyrFlip cannot capture it behind other windows. Run CyrFlip as administrator, or capture it uncovered without --covered."));

                windowHandle = target.Handle;
                sourceWidth = target.Width;
                sourceHeight = target.Height;
            }
            else
            {
                sourceWidth = region.Width;
                sourceHeight = region.Height;
            }

            Size canvasSize = RecordingMath.ComputeCanvasSize(sourceWidth, sourceHeight, maxWidth, format);
            string recordingId = Guid.NewGuid().ToString("D");

            var plan = new RecordingStartPlan
            {
                RecordingId = recordingId,
                TargetKind = targetKind,
                WindowHandle = windowHandle,
                Region = region,
                Covered = covered,
                ClientOnly = clientOnly,
                Format = format,
                Fps = fps,
                MaxWidth = maxWidth,
                MaxSeconds = seconds,
                Pointer = pointer,
                Clicks = clicks,
                MaxBytes = maxBytes,
                OutputPath = outPlan.Path,
                Overwrite = overwrite,
                PosterPath = posterPlan?.Path,
                PosterIsJpeg = posterIsJpeg,
                CanvasSize = canvasSize,
            };

            if (!host.TryStartRecording(plan, out _))
            {
                return AppCommandResponse.BusyNow(T("Another recording is already in progress. Stop it with \"record stop\" first."));
            }

            if (action == RecordAction.Start)
            {
                var acceptedData = new Dictionary<string, object>
                {
                    ["recordingId"] = recordingId,
                    ["targetKind"] = targetKind == RecordingTargetKind.Window ? "window" : "region",
                    ["format"] = format == RecordingFormat.Mp4 ? "mp4" : "gif",
                    ["fps"] = fps,
                    ["width"] = canvasSize.Width,
                    ["height"] = canvasSize.Height,
                    ["maxSeconds"] = seconds,
                    ["pointer"] = pointer,
                    ["clicks"] = clicks,
                };
                return AppCommandResponse.Accepted(T("Recording started."), acceptedData);
            }

            RecordSessionOutcome? outcome = await host.WaitRecordingAsync(token).ConfigureAwait(false);
            if (outcome == null)
            {
                return AppCommandResponse.Failed(AppCommandReasons.EncodeFailed, AppCommandExit.Failed,
                    T("The recording did not produce any output."));
            }
            return MapOutcome(outcome, T);
        }

        private sealed class FileTargetCheck
        {
            public OutputPlan? Plan { get; set; }
            public AppCommandResponse? Refusal { get; set; }
        }

        private static async Task<FileTargetCheck> CheckFileTarget(string target, string workingDir, bool overwrite,
            IRecordCommandHost host, Func<string, string> T, CancellationToken token)
        {
            IScreenshotFileSystem fs = host.Saver.FileSystem;
            Task<OutputResolution> work = Task.Run(() => OutputPlan.ResolveFile(target, workingDir, overwrite, fs));
            Task winner;
            using (CancellationTokenSource stopTimer = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                winner = await Task.WhenAny(work, Task.Delay(host.Saver.Budget, stopTimer.Token)).ConfigureAwait(false);
                stopTimer.Cancel();
            }
            if (winner != work)
            {
                _ = work.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                return new FileTargetCheck
                {
                    Refusal = token.IsCancellationRequested
                        ? AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                            T("CyrFlip did not answer in time. It may still be working."))
                        : Unreachable(target, workingDir, host, T),
                };
            }
            if (work.Status != TaskStatus.RanToCompletion)
            {
                _ = work.Exception;
                return new FileTargetCheck { Refusal = Unreachable(target, workingDir, host, T) };
            }

            OutputResolution resolution = work.Result;
            if (resolution.Plan != null) return new FileTargetCheck { Plan = resolution.Plan };
            return new FileTargetCheck { Refusal = BuildOutRefusal(resolution, T) };
        }

        private static AppCommandResponse BuildOutRefusal(OutputResolution resolution, Func<string, string> T)
        {
            string message;
            switch (resolution.Problem)
            {
                case OutputProblem.NotAFile:
                    message = T("Give a file path with --out (a folder is not accepted here).");
                    break;
                case OutputProblem.MissingFolder:
                    message = T("The folder in --out does not exist. CyrFlip does not create it.");
                    break;
                case OutputProblem.Exists:
                    message = T("A file with this name already exists. Choose another name, or add --overwrite to replace it.");
                    break;
                default:
                    message = T("--out is not a path Windows accepts here: no device names, no control characters, none of < > \" | * ?, no name ending in a space or a dot (or with a space before its extension), a colon only after the drive letter.");
                    break;
            }
            return new AppCommandResponse
            {
                Status = resolution.Status,
                ExitCode = resolution.ExitCode,
                Reason = resolution.Reason,
                Message = message,
            };
        }

        private static AppCommandResponse Unreachable(string target, string workingDir, IRecordCommandHost host, Func<string, string> T)
        {
            bool remote = IsRemote(target, workingDir, host);
            return remote
                ? AppCommandResponse.Failed(AppCommandReasons.Network, AppCommandExit.Network,
                    T("The share in --out did not answer in time. Nothing was recorded."))
                : AppCommandResponse.Failed(AppCommandReasons.IoError, AppCommandExit.IoError,
                    T("The folder in --out could not be checked. Nothing was recorded."));
        }

        private static bool IsRemote(string target, string workingDir, IRecordCommandHost host)
        {
            if (host.IsRemote(target)) return true;
            bool rooted;
            try { rooted = Path.IsPathRooted(target); }
            catch (ArgumentException) { rooted = true; }
            return !rooted && host.IsRemote(workingDir);
        }

        private static AppCommandResponse MapOutcome(RecordSessionOutcome outcome, Func<string, string> T)
        {
            Dictionary<string, object> data = OutcomeToMap(outcome);
            switch (outcome.Kind)
            {
                case RecordOutcomeKind.Success:
                    return AppCommandResponse.Done(
                        Localization.Format(T, "Saved recording ({0} ms, {1} bytes).", outcome.DurationMs, outcome.SizeBytes), data);
                case RecordOutcomeKind.DiskFull:
                    if (outcome.SavedTo.Length > 0)
                    {
                        var partial = AppCommandResponse.Failed(AppCommandReasons.NoSpace, AppCommandExit.NoSpace,
                            T("The disk became full. The recording was stopped cleanly and what was recorded was saved."));
                        partial.Data = data;
                        return partial;
                    }
                    return AppCommandResponse.Failed(AppCommandReasons.NoSpace, AppCommandExit.NoSpace,
                        T("The disk is full. Nothing was saved."));
                case RecordOutcomeKind.SizeLimit:
                    return AppCommandResponse.Failed(AppCommandReasons.SizeLimit, AppCommandExit.Failed,
                        T("The GIF could not fit within --max-bytes even after reducing colours, frame rate, and scale."));
                case RecordOutcomeKind.TargetMissing:
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("The named window is minimized or outside the screens, so there is nothing on the screen to capture. Restore it, then run the command again."));
                case RecordOutcomeKind.WindowElevated:
                    return AppCommandResponse.Refused(AppCommandReasons.Elevation, AppCommandExit.Permission,
                        T("The named window runs as administrator, so CyrFlip cannot capture it behind other windows. Run CyrFlip as administrator, or capture it uncovered without --covered."));
                case RecordOutcomeKind.CaptureRefused:
                    return AppCommandResponse.Failed(AppCommandReasons.CaptureRefused, AppCommandExit.Failed,
                        T("The named window does not allow direct capture behind other windows, so no recording was saved."));
                case RecordOutcomeKind.IoError:
                    return AppCommandResponse.Failed(AppCommandReasons.IoError, AppCommandExit.IoError,
                        T("The file could not be written. The recording was not saved."));
                default:
                    return AppCommandResponse.Failed(AppCommandReasons.EncodeFailed, AppCommandExit.Failed,
                        T("The recording could not be encoded."));
            }
        }

        private static Dictionary<string, object> OutcomeToMap(RecordSessionOutcome outcome)
        {
            var map = new Dictionary<string, object>
            {
                ["savedTo"] = outcome.SavedTo,
                ["durationMs"] = outcome.DurationMs,
                ["sizeBytes"] = outcome.SizeBytes,
                ["frames"] = outcome.Frames,
                ["width"] = outcome.Width,
                ["height"] = outcome.Height,
                ["format"] = outcome.Format == RecordingFormat.Mp4 ? "mp4" : "gif",
                ["stoppedReason"] = StoppedReasonName(outcome.StoppedReason),
            };
            if (!string.IsNullOrEmpty(outcome.PosterSavedTo))
                map["posterSavedTo"] = outcome.PosterSavedTo!;
            if (outcome.Partial)
                map["partial"] = true;
            return map;
        }

        private static string StateName(RecordingLifecycleState state)
        {
            switch (state)
            {
                case RecordingLifecycleState.Recording: return "recording";
                case RecordingLifecycleState.Finalizing: return "finalizing";
                case RecordingLifecycleState.Completed: return "completed";
                case RecordingLifecycleState.Failed: return "failed";
                default: return "idle";
            }
        }

        private static string StoppedReasonName(RecordingStoppedReason reason)
        {
            switch (reason)
            {
                case RecordingStoppedReason.StoppedEarly: return "stopped";
                case RecordingStoppedReason.WindowClosed: return "window-closed";
                case RecordingStoppedReason.DiskFull: return "disk-full";
                case RecordingStoppedReason.Failed: return "failed";
                default: return "completed";
            }
        }
    }
}
