using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>Validated plan handed to <see cref="IRecordCommandHost.StartRecording"/> (ticket CYRFLP-0229).</summary>
    internal sealed class RecordingStartPlan
    {
        public string RecordingId { get; set; } = "";
        public RecordingTargetKind TargetKind { get; set; }
        public IntPtr WindowHandle { get; set; }
        public Rectangle Region { get; set; }
        public bool Covered { get; set; }
        public bool ClientOnly { get; set; }
        public RecordingFormat Format { get; set; }
        public int Fps { get; set; }
        public int? MaxWidth { get; set; }
        public int MaxSeconds { get; set; }
        public bool Pointer { get; set; }
        public bool Clicks { get; set; }
        public int? MaxBytes { get; set; }
        public string OutputPath { get; set; } = "";
        public bool Overwrite { get; set; }
        public string? PosterPath { get; set; }
        public bool PosterIsJpeg { get; set; }
        public Size CanvasSize { get; set; }
    }

    internal enum RecordOutcomeKind
    {
        Success,
        DiskFull,
        SizeLimit,
        TargetMissing,
        WindowElevated,
        CaptureRefused,
        EncodeFailed,
        IoError,
    }

    internal sealed class RecordSessionOutcome
    {
        public RecordOutcomeKind Kind { get; set; }
        public string SavedTo { get; set; } = "";
        public int DurationMs { get; set; }
        public long SizeBytes { get; set; }
        public int Frames { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public RecordingFormat Format { get; set; }
        public RecordingStoppedReason StoppedReason { get; set; }
        public string? PosterSavedTo { get; set; }
        public bool Partial { get; set; }
        public string Detail { get; set; } = "";
    }

    internal sealed class RecordStatusSnapshot
    {
        public RecordingLifecycleState State { get; set; }
        public string RecordingId { get; set; } = "";
        public RecordingTargetKind TargetKind { get; set; }
        public RecordingFormat Format { get; set; }
        public int Fps { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int Frames { get; set; }
        public int ElapsedMs { get; set; }
        public string OutputPath { get; set; } = "";
        public RecordSessionOutcome? LastOutcome { get; set; }
    }

    /// <summary>
    /// Live window-following / screen-region recorder (ticket CYRFLP-0229). Runs on a dedicated MTA background
    /// thread so neither the UI thread nor the keyboard hook blocks, shows a capture-excluded
    /// <see cref="RecordingIndicatorForm"/> dot at the recorded area's corner, and writes either H.264 MP4 via
    /// <see cref="MediaFoundationMp4Writer"/> or size-limited GIF89a via <see cref="AnimatedGifEncoder"/>.
    /// </summary>
    internal sealed class ScreenRecorder : IDisposable
    {
        private const int HrDiskFull1 = unchecked((int)0x80070070);
        private const int HrDiskFull2 = unchecked((int)0x80070027);
        private const int Win32DiskFull = 112;
        private const long MaxRawGifBufferBytes = 256L * 1024 * 1024;

        private readonly SynchronizationContext? _ui;
        private readonly object _gate = new object();
        private bool _disposed;

        private Session? _active;
        private RecordStatusSnapshot _lastSnapshot = new RecordStatusSnapshot { State = RecordingLifecycleState.Idle };

        public ScreenRecorder(SynchronizationContext? ui)
        {
            _ui = ui;
        }

        public bool TryStart(RecordingStartPlan plan, out string busyMessage)
        {
            busyMessage = "";
            lock (_gate)
            {
                if (_disposed)
                {
                    busyMessage = "CyrFlip is closing.";
                    return false;
                }
                if (_active != null && !_active.CompletedTask.IsCompleted)
                {
                    busyMessage = "A recording is already in progress.";
                    return false;
                }

                var session = new Session(this, plan);
                _active = session;
                _lastSnapshot = new RecordStatusSnapshot
                {
                    State = RecordingLifecycleState.Recording,
                    RecordingId = plan.RecordingId,
                    TargetKind = plan.TargetKind,
                    Format = plan.Format,
                    Fps = plan.Fps,
                    Width = plan.CanvasSize.Width,
                    Height = plan.CanvasSize.Height,
                    OutputPath = plan.OutputPath,
                };
                session.Start();
                return true;
            }
        }

        public RecordStatusSnapshot GetStatus()
        {
            lock (_gate)
            {
                if (_active != null)
                {
                    return _active.Snapshot();
                }
                return _lastSnapshot;
            }
        }

        public async Task<RecordSessionOutcome?> WaitAsync(CancellationToken token)
        {
            Session? session;
            lock (_gate)
            {
                session = _active;
            }
            if (session == null) return _lastSnapshot.LastOutcome;
            RecordSessionOutcome outcome = await AwaitSessionAsync(session, token).ConfigureAwait(false);
            lock (_gate)
            {
                if (ReferenceEquals(_active, session))
                {
                    _lastSnapshot = session.Snapshot();
                    _active = null;
                }
            }
            return outcome;
        }

        public async Task<RecordSessionOutcome?> StopAsync(CancellationToken token)
        {
            Session? session;
            lock (_gate)
            {
                session = _active;
            }
            if (session == null) return null;
            session.RequestStop(RecordingStoppedReason.StoppedEarly);
            RecordSessionOutcome outcome = await AwaitSessionAsync(session, token).ConfigureAwait(false);
            lock (_gate)
            {
                if (ReferenceEquals(_active, session))
                {
                    _lastSnapshot = session.Snapshot();
                    _active = null;
                }
            }
            return outcome;
        }

        private static async Task<RecordSessionOutcome> AwaitSessionAsync(Session session, CancellationToken token)
        {
            var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelTcs.TrySetResult(true)))
            {
                Task winner = await Task.WhenAny(session.CompletedTask, cancelTcs.Task).ConfigureAwait(false);
                if (winner != session.CompletedTask)
                    throw new OperationCanceledException(token);
                return await session.CompletedTask.ConfigureAwait(false);
            }
        }

        private void OnSessionCompleted(Session session, RecordSessionOutcome outcome)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_active, session))
                {
                    _lastSnapshot = session.Snapshot();
                }
                else
                {
                    _lastSnapshot.LastOutcome = outcome;
                }
            }
        }

        public void Dispose()
        {
            Session? session;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                session = _active;
            }
            if (session != null)
            {
                session.RequestStop(RecordingStoppedReason.StoppedEarly);
                try { session.CompletedTask.Wait(3000); }
                catch (Exception ex) { ScreenshotLog.Log("ScreenRecorder dispose wait: " + ex.GetType().Name); }
            }
        }

        private sealed class Session
        {
            private readonly ScreenRecorder _owner;
            private readonly RecordingStartPlan _plan;
            private readonly TaskCompletionSource<RecordSessionOutcome> _tcs =
                new TaskCompletionSource<RecordSessionOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly ManualResetEventSlim _stopEvent = new ManualResetEventSlim(false);
            private readonly Stopwatch _clock = new Stopwatch();
            private readonly object _clickGate = new object();
            private readonly List<ClickMark> _clicks = new List<ClickMark>();

            private RecordingLifecycleState _state = RecordingLifecycleState.Recording;
            private int _frames;
            private int _actualWidth;
            private int _actualHeight;
            private int _requestedReason = -1;
            private RecordSessionOutcome? _outcome;

            private RecordingIndicatorForm? _dot;
            private LowLevelMouseProc? _mouseProc;
            private IntPtr _mouseHook;

            public Session(ScreenRecorder owner, RecordingStartPlan plan)
            {
                _owner = owner;
                _plan = plan;
                _actualWidth = plan.CanvasSize.Width;
                _actualHeight = plan.CanvasSize.Height;
            }

            public Task<RecordSessionOutcome> CompletedTask => _tcs.Task;

            public void RequestStop(RecordingStoppedReason reason)
            {
                Interlocked.CompareExchange(ref _requestedReason, (int)reason, -1);
                _stopEvent.Set();
            }

            public RecordStatusSnapshot Snapshot() => new RecordStatusSnapshot
            {
                State = _state,
                RecordingId = _plan.RecordingId,
                TargetKind = _plan.TargetKind,
                Format = _plan.Format,
                Fps = _plan.Fps,
                Width = _actualWidth,
                Height = _actualHeight,
                Frames = Volatile.Read(ref _frames),
                ElapsedMs = (int)Math.Min(int.MaxValue, _clock.ElapsedMilliseconds),
                OutputPath = _plan.OutputPath,
                LastOutcome = _outcome,
            };

            public void Start()
            {
                var thread = new Thread(RunLoop)
                {
                    IsBackground = true,
                    Name = "CyrFlip.ScreenRecorder",
                };
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
            }

            private void RunLoop()
            {
                string targetDir = Path.GetDirectoryName(_plan.OutputPath) ?? "";
                string tempOut = _plan.OutputPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                string? tempPoster = _plan.PosterPath != null
                    ? _plan.PosterPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp"
                    : null;

                MediaFoundationMp4Writer? mp4 = null;
                List<GifFrame>? gifFrames = _plan.Format == RecordingFormat.Gif ? new List<GifFrame>() : null;
                long rawGifBytes = 0;

                int canvasW = _plan.CanvasSize.Width;
                int canvasH = _plan.CanvasSize.Height;
                Bitmap? canvas = null;
                Bitmap? firstFrame = null;
                Bitmap? lastSourceFrame = null;
                byte[]? frameBgra = null;

                Rectangle lastTrackedRect = Rectangle.Empty;
                Rectangle initialArea = _plan.TargetKind == RecordingTargetKind.Region
                    ? _plan.Region
                    : ResolveLiveWindowBounds(_plan.WindowHandle, _plan.ClientOnly, _plan.Covered);
                if (initialArea.Width <= 0 || initialArea.Height <= 0)
                    initialArea = ScreenCapture.VirtualScreen;

                RecordingStoppedReason stopReason = RecordingStoppedReason.Completed;
                RecordOutcomeKind failureKind = RecordOutcomeKind.Success;
                string failureDetail = "";

                try
                {
                    ShowIndicatorAndHook(initialArea);

                    if (_plan.Format == RecordingFormat.Mp4)
                    {
                        mp4 = new MediaFoundationMp4Writer(tempOut, canvasW, canvasH, _plan.Fps);
                    }

                    canvas = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppRgb);
                    frameBgra = new byte[canvasW * canvasH * 4];
                    long frameDuration100Ns = 10_000_000L / Math.Max(1, _plan.Fps);
                    int delayCs = Math.Max(2, (int)Math.Round(100.0 / Math.Max(1, _plan.Fps)));
                    long maxMs = (long)_plan.MaxSeconds * 1000L;
                    long reserveBytes = _plan.Format == RecordingFormat.Mp4
                        ? RecordingMath.Mp4DiskReserveBytes
                        : RecordingMath.GifDiskReserveBytes;

                    _clock.Start();
                    int frameIndex = 0;

                    while (true)
                    {
                        if (_stopEvent.IsSet)
                        {
                            int req = Volatile.Read(ref _requestedReason);
                            stopReason = req >= 0 ? (RecordingStoppedReason)req : RecordingStoppedReason.StoppedEarly;
                            break;
                        }

                        long nowMs = _clock.ElapsedMilliseconds;
                        if (nowMs >= maxMs)
                        {
                            stopReason = RecordingStoppedReason.Completed;
                            break;
                        }

                        if (!HasDiskSpace(targetDir, reserveBytes))
                        {
                            stopReason = RecordingStoppedReason.DiskFull;
                            break;
                        }

                        Rectangle captureRect;
                        Bitmap? captured = null;

                        if (_plan.TargetKind == RecordingTargetKind.Region)
                        {
                            captureRect = _plan.Region;
                            captured = ScreenCapture.Grab(captureRect);
                        }
                        else
                        {
                            if (!IsWindow(_plan.WindowHandle))
                            {
                                stopReason = RecordingStoppedReason.WindowClosed;
                                if (frameIndex == 0) failureKind = RecordOutcomeKind.TargetMissing;
                                break;
                            }

                            if (_plan.Covered)
                            {
                                CaptureStart start = CyrFlipContext.CaptureWindowCovered(_plan.WindowHandle, out captured, out _);
                                if (start == CaptureStart.Started && captured != null)
                                {
                                    captureRect = ResolveLiveWindowBounds(_plan.WindowHandle, _plan.ClientOnly, covered: true);
                                    if (captureRect.Width <= 0 || captureRect.Height <= 0)
                                        captureRect = new Rectangle(0, 0, captured.Width, captured.Height);
                                    if (_plan.ClientOnly)
                                    {
                                        Rectangle clientCropped = CropBitmapToClient(_plan.WindowHandle, captured, out Rectangle clientScreen);
                                        if (clientCropped.Width > 0 && clientCropped.Height > 0)
                                        {
                                            Bitmap sub = ScreenCapture.Crop(captured, new Rectangle(0, 0, captured.Width, captured.Height), clientCropped);
                                            captured.Dispose();
                                            captured = sub;
                                            captureRect = clientScreen;
                                        }
                                    }
                                }
                                else if (frameIndex == 0 && start == CaptureStart.WindowElevated)
                                {
                                    stopReason = RecordingStoppedReason.Failed;
                                    failureKind = RecordOutcomeKind.WindowElevated;
                                    break;
                                }
                                else if (frameIndex == 0 && start == CaptureStart.CoveredRefused)
                                {
                                    stopReason = RecordingStoppedReason.Failed;
                                    failureKind = RecordOutcomeKind.CaptureRefused;
                                    break;
                                }
                                else
                                {
                                    captureRect = lastTrackedRect;
                                }
                            }
                            else
                            {
                                captureRect = ResolveLiveWindowBounds(_plan.WindowHandle, _plan.ClientOnly, covered: false);
                                if (captureRect.Width > 0 && captureRect.Height > 0)
                                {
                                    captured = ScreenCapture.Grab(captureRect);
                                }
                            }

                            if (captureRect.Width > 0 && captureRect.Height > 0 && captureRect != lastTrackedRect)
                            {
                                lastTrackedRect = captureRect;
                                MoveIndicator(captureRect);
                            }
                        }

                        if (captured != null)
                        {
                            lastSourceFrame?.Dispose();
                            lastSourceFrame = captured;
                        }
                        else if (lastSourceFrame != null)
                        {
                            captured = lastSourceFrame;
                            if (captureRect.Width <= 0 || captureRect.Height <= 0)
                                captureRect = lastTrackedRect;
                        }
                        else
                        {
                            if (frameIndex == 0)
                            {
                                stopReason = RecordingStoppedReason.Failed;
                                failureKind = RecordOutcomeKind.TargetMissing;
                            }
                            break;
                        }

                        Rectangle destRect = RecordingMath.ComputeLetterboxRect(captured.Width, captured.Height, canvasW, canvasH);
                        using (Graphics g = Graphics.FromImage(canvas))
                        {
                            g.Clear(ThemePalette.Dark.AccentInk);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(captured, destRect);

                            if (_plan.Pointer)
                            {
                                DrawMouseCursor(g, captureRect, destRect);
                            }
                            if (_plan.Clicks)
                            {
                                List<ClickMark> snapshot = SnapshotRecentClicks(nowMs);
                                RecordingMath.DrawClickRings(g, snapshot, captureRect, destRect, nowMs);
                            }
                        }

                        if (_plan.PosterPath != null && firstFrame == null)
                        {
                            firstFrame = new Bitmap(canvas);
                        }

                        CopyCanvasBgra(canvas, canvasW, canvasH, frameBgra);

                        if (_plan.Format == RecordingFormat.Mp4 && mp4 != null)
                        {
                            try
                            {
                                mp4.WriteBgraFrame(frameBgra, canvasW * 4, frameIndex * frameDuration100Ns, frameDuration100Ns);
                            }
                            catch (RecordingDiskFullException ex)
                            {
                                ScreenshotLog.Log("Recording MP4 disk full: " + ex.GetType().Name);
                                stopReason = RecordingStoppedReason.DiskFull;
                                break;
                            }
                        }
                        else if (gifFrames != null)
                        {
                            var copy = new byte[frameBgra.Length];
                            Buffer.BlockCopy(frameBgra, 0, copy, 0, frameBgra.Length);
                            gifFrames.Add(new GifFrame(copy, canvasW, canvasH, delayCs));
                            rawGifBytes += copy.Length;
                            if (rawGifBytes >= MaxRawGifBufferBytes)
                            {
                                stopReason = RecordingStoppedReason.Completed;
                                frameIndex++;
                                Interlocked.Exchange(ref _frames, frameIndex);
                                break;
                            }
                        }

                        frameIndex++;
                        Interlocked.Exchange(ref _frames, frameIndex);

                        long targetNextMs = (long)Math.Round(frameIndex * (1000.0 / Math.Max(1, _plan.Fps)));
                        int waitMs = (int)Math.Max(1, Math.Min(1000, targetNextMs - _clock.ElapsedMilliseconds));
                        if (targetNextMs > _clock.ElapsedMilliseconds)
                        {
                            _stopEvent.Wait(waitMs);
                        }
                    }

                    _clock.Stop();
                    _state = RecordingLifecycleState.Finalizing;

                    int durationMs = (int)Math.Min(int.MaxValue, Math.Max(_clock.ElapsedMilliseconds,
                        _frames > 0 ? (long)Math.Round(_frames * 1000.0 / Math.Max(1, _plan.Fps)) : 0L));

                    if (_frames == 0)
                    {
                        if (failureKind == RecordOutcomeKind.Success)
                            failureKind = stopReason == RecordingStoppedReason.DiskFull
                                ? RecordOutcomeKind.DiskFull
                                : RecordOutcomeKind.EncodeFailed;
                        _state = RecordingLifecycleState.Failed;
                        _outcome = new RecordSessionOutcome
                        {
                            Kind = failureKind,
                            DurationMs = durationMs,
                            Frames = 0,
                            Width = canvasW,
                            Height = canvasH,
                            Format = _plan.Format,
                            StoppedReason = stopReason,
                            Detail = failureDetail,
                        };
                        return;
                    }

                    long finalBytes = 0;
                    int finalW = canvasW;
                    int finalH = canvasH;
                    int finalFrames = _frames;

                    if (_plan.Format == RecordingFormat.Mp4 && mp4 != null)
                    {
                        try
                        {
                            mp4.FinalizeVideo();
                        }
                        catch (RecordingDiskFullException ex)
                        {
                            ScreenshotLog.Log("MP4 finalize disk full: " + ex.GetType().Name);
                            stopReason = RecordingStoppedReason.DiskFull;
                        }
                        mp4.Dispose();
                        mp4 = null;

                        if (!File.Exists(tempOut) || new FileInfo(tempOut).Length == 0)
                        {
                            _state = RecordingLifecycleState.Failed;
                            _outcome = new RecordSessionOutcome
                            {
                                Kind = stopReason == RecordingStoppedReason.DiskFull ? RecordOutcomeKind.DiskFull : RecordOutcomeKind.EncodeFailed,
                                DurationMs = durationMs,
                                Frames = finalFrames,
                                Width = finalW,
                                Height = finalH,
                                Format = _plan.Format,
                                StoppedReason = stopReason,
                            };
                            return;
                        }

                        MoveIntoPlace(tempOut, _plan.OutputPath, _plan.Overwrite);
                        finalBytes = new FileInfo(_plan.OutputPath).Length;
                    }
                    else if (gifFrames != null)
                    {
                        if (!AnimatedGifEncoder.EncodeWithinLimit(gifFrames, _plan.MaxBytes,
                                out byte[] gifBytes, out finalW, out finalH, out finalFrames))
                        {
                            _state = RecordingLifecycleState.Failed;
                            _outcome = new RecordSessionOutcome
                            {
                                Kind = RecordOutcomeKind.SizeLimit,
                                DurationMs = durationMs,
                                Frames = gifFrames.Count,
                                Width = canvasW,
                                Height = canvasH,
                                Format = RecordingFormat.Gif,
                                StoppedReason = stopReason,
                            };
                            return;
                        }

                        _actualWidth = finalW;
                        _actualHeight = finalH;
                        try
                        {
                            using (var fs = new FileStream(tempOut, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            {
                                fs.Write(gifBytes, 0, gifBytes.Length);
                                fs.Flush(flushToDisk: true);
                            }
                            MoveIntoPlace(tempOut, _plan.OutputPath, _plan.Overwrite);
                            finalBytes = gifBytes.Length;
                        }
                        catch (IOException ex) when (IsDiskFullIo(ex))
                        {
                            ScreenshotLog.Log("GIF write disk full: " + ex.GetType().Name);
                            _state = RecordingLifecycleState.Failed;
                            _outcome = new RecordSessionOutcome
                            {
                                Kind = RecordOutcomeKind.DiskFull,
                                DurationMs = durationMs,
                                Frames = finalFrames,
                                Width = finalW,
                                Height = finalH,
                                Format = RecordingFormat.Gif,
                                StoppedReason = RecordingStoppedReason.DiskFull,
                            };
                            return;
                        }
                    }

                    string? savedPoster = null;
                    if (_plan.PosterPath != null && tempPoster != null && firstFrame != null)
                    {
                        try
                        {
                            SavePoster(firstFrame, tempPoster, _plan.PosterPath, _plan.PosterIsJpeg, _plan.Overwrite);
                            savedPoster = _plan.PosterPath;
                        }
                        catch (Exception ex) when (!(ex is OutOfMemoryException))
                        {
                            ScreenshotLog.Log("Recording poster save failed: " + ex.GetType().Name);
                        }
                    }

                    bool isDiskFull = stopReason == RecordingStoppedReason.DiskFull;
                    _state = RecordingLifecycleState.Completed;
                    _outcome = new RecordSessionOutcome
                    {
                        Kind = isDiskFull ? RecordOutcomeKind.DiskFull : RecordOutcomeKind.Success,
                        SavedTo = _plan.OutputPath,
                        DurationMs = durationMs,
                        SizeBytes = finalBytes,
                        Frames = finalFrames,
                        Width = finalW,
                        Height = finalH,
                        Format = _plan.Format,
                        StoppedReason = stopReason,
                        PosterSavedTo = savedPoster,
                        Partial = isDiskFull,
                    };
                }
                catch (IOException ex)
                {
                    ScreenshotLog.Log("Recording I/O error: " + ex.GetType().Name);
                    _state = RecordingLifecycleState.Failed;
                    _outcome = new RecordSessionOutcome
                    {
                        Kind = IsDiskFullIo(ex) ? RecordOutcomeKind.DiskFull : RecordOutcomeKind.IoError,
                        DurationMs = (int)Math.Min(int.MaxValue, _clock.ElapsedMilliseconds),
                        Frames = _frames,
                        Width = canvasW,
                        Height = canvasH,
                        Format = _plan.Format,
                        StoppedReason = RecordingStoppedReason.Failed,
                        Detail = ex.GetType().Name,
                    };
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    ScreenshotLog.Log("Recording failed: " + ex.GetType().Name);
                    _state = RecordingLifecycleState.Failed;
                    _outcome = new RecordSessionOutcome
                    {
                        Kind = RecordOutcomeKind.EncodeFailed,
                        DurationMs = (int)Math.Min(int.MaxValue, _clock.ElapsedMilliseconds),
                        Frames = _frames,
                        Width = canvasW,
                        Height = canvasH,
                        Format = _plan.Format,
                        StoppedReason = RecordingStoppedReason.Failed,
                        Detail = ex.GetType().Name,
                    };
                }
                finally
                {
                    HideIndicatorAndHook();
                    mp4?.Dispose();
                    canvas?.Dispose();
                    firstFrame?.Dispose();
                    lastSourceFrame?.Dispose();
                    CleanupTemp(tempOut);
                    if (tempPoster != null) CleanupTemp(tempPoster);
                    _stopEvent.Dispose();

                    RecordSessionOutcome finalOutcome = _outcome ?? new RecordSessionOutcome
                    {
                        Kind = RecordOutcomeKind.EncodeFailed,
                        Format = _plan.Format,
                        StoppedReason = RecordingStoppedReason.Failed,
                    };
                    _owner.OnSessionCompleted(this, finalOutcome);
                    _tcs.TrySetResult(finalOutcome);
                }
            }

            private void ShowIndicatorAndHook(Rectangle initialArea)
            {
                SynchronizationContext? ui = _owner._ui;
                if (ui == null) return;
                using var ready = new ManualResetEventSlim(false);
                ui.Post(_ =>
                {
                    try
                    {
                        var dot = new RecordingIndicatorForm();
                        dot.ShowAt(initialArea, ScreenCapture.VirtualScreen);
                        _dot = dot;

                        if (_plan.Clicks)
                        {
                            _mouseProc = MouseCallback;
                            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(null), 0);
                        }
                    }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        ScreenshotLog.Log("Recording indicator/hook start failed: " + ex.GetType().Name);
                    }
                    finally
                    {
                        ready.Set();
                    }
                }, null);
                ready.Wait(1000);
            }

            private void MoveIndicator(Rectangle area)
            {
                SynchronizationContext? ui = _owner._ui;
                if (ui == null) return;
                ui.Post(_ =>
                {
                    RecordingIndicatorForm? dot = _dot;
                    if (dot != null && !dot.IsDisposed)
                    {
                        dot.MoveTo(area, ScreenCapture.VirtualScreen);
                    }
                }, null);
            }

            private void HideIndicatorAndHook()
            {
                SynchronizationContext? ui = _owner._ui;
                if (ui == null) return;
                using var done = new ManualResetEventSlim(false);
                ui.Post(_ =>
                {
                    try
                    {
                        if (_mouseHook != IntPtr.Zero)
                        {
                            UnhookWindowsHookEx(_mouseHook);
                            _mouseHook = IntPtr.Zero;
                        }
                        _mouseProc = null;
                        if (_dot != null)
                        {
                            if (!_dot.IsDisposed) _dot.Close();
                            _dot.Dispose();
                            _dot = null;
                        }
                    }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        ScreenshotLog.Log("Recording indicator/hook stop failed: " + ex.GetType().Name);
                    }
                    finally
                    {
                        done.Set();
                    }
                }, null);
                done.Wait(1000);
            }

            private IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
            {
                try
                {
                    if (nCode >= 0)
                    {
                        int msg = (int)wParam;
                        InputMouseButton? btn = null;
                        if (msg == WM_LBUTTONDOWN) btn = InputMouseButton.Left;
                        else if (msg == WM_RBUTTONDOWN) btn = InputMouseButton.Right;
                        else if (msg == WM_MBUTTONDOWN) btn = InputMouseButton.Middle;

                        if (btn.HasValue)
                        {
                            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                            long elapsed = _clock.ElapsedMilliseconds;
                            lock (_clickGate)
                            {
                                _clicks.Add(new ClickMark(data.pt.X, data.pt.Y, btn.Value, elapsed));
                                if (_clicks.Count > 64) _clicks.RemoveAt(0);
                            }
                        }
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }
                return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            }

            private List<ClickMark> SnapshotRecentClicks(long nowMs)
            {
                lock (_clickGate)
                {
                    _clicks.RemoveAll(c => nowMs - c.ElapsedMs > RecordingMath.ClickRingDurationMs);
                    return new List<ClickMark>(_clicks);
                }
            }

            private static Rectangle ResolveLiveWindowBounds(IntPtr hwnd, bool clientOnly, bool covered)
            {
                if (!IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd))
                    return Rectangle.Empty;
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return Rectangle.Empty;

                Rectangle raw;
                if (clientOnly)
                {
                    if (!GetClientRect(hwnd, out RECT cr)) return Rectangle.Empty;
                    var topLeft = new POINT { X = cr.Left, Y = cr.Top };
                    if (!ClientToScreen(hwnd, ref topLeft)) return Rectangle.Empty;
                    raw = new Rectangle(topLeft.X, topLeft.Y, cr.Right - cr.Left, cr.Bottom - cr.Top);
                }
                else
                {
                    RECT wr;
                    if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out wr, Marshal.SizeOf(typeof(RECT))) != 0
                        && !GetWindowRect(hwnd, out wr))
                        return Rectangle.Empty;
                    raw = new Rectangle(wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top);
                }
                if (raw.Width <= 0 || raw.Height <= 0) return Rectangle.Empty;
                return covered ? raw : ScreenCapture.ClampToVirtualScreen(raw, ScreenCapture.VirtualScreen);
            }

            private static Rectangle CropBitmapToClient(IntPtr hwnd, Bitmap captured, out Rectangle clientScreen)
            {
                clientScreen = Rectangle.Empty;
                if (!GetClientRect(hwnd, out RECT cr)) return Rectangle.Empty;
                var topLeft = new POINT { X = cr.Left, Y = cr.Top };
                if (!ClientToScreen(hwnd, ref topLeft)) return Rectangle.Empty;
                clientScreen = new Rectangle(topLeft.X, topLeft.Y, cr.Right - cr.Left, cr.Bottom - cr.Top);
                Rectangle winBounds = ResolveLiveWindowBounds(hwnd, clientOnly: false, covered: true);
                if (winBounds.Width <= 0 || winBounds.Height <= 0) return Rectangle.Empty;
                var rel = new Rectangle(clientScreen.X - winBounds.X, clientScreen.Y - winBounds.Y,
                    clientScreen.Width, clientScreen.Height);
                rel.Intersect(new Rectangle(0, 0, captured.Width, captured.Height));
                return rel;
            }

            private static void DrawMouseCursor(Graphics g, Rectangle captureRect, Rectangle destRect)
            {
                if (captureRect.Width <= 0 || captureRect.Height <= 0 || destRect.Width <= 0 || destRect.Height <= 0)
                    return;

                var ci = new CURSORINFO { cbSize = Marshal.SizeOf(typeof(CURSORINFO)) };
                if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
                    return;

                int hotX = 0, hotY = 0;
                if (GetIconInfo(ci.hCursor, out ICONINFO ii))
                {
                    hotX = ii.xHotspot;
                    hotY = ii.yHotspot;
                    if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                    if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                }

                if (!captureRect.Contains(ci.ptScreenPos.X, ci.ptScreenPos.Y))
                    return;

                double sx = destRect.Width / (double)captureRect.Width;
                double sy = destRect.Height / (double)captureRect.Height;
                int drawX = destRect.X + (int)Math.Round((ci.ptScreenPos.X - hotX - captureRect.X) * sx);
                int drawY = destRect.Y + (int)Math.Round((ci.ptScreenPos.Y - hotY - captureRect.Y) * sy);

                IntPtr hdc = g.GetHdc();
                try
                {
                    DrawIconEx(hdc, drawX, drawY, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            private static void CopyCanvasBgra(Bitmap canvas, int width, int height, byte[] dst)
            {
                BitmapData data = canvas.LockBits(new Rectangle(0, 0, width, height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                try
                {
                    int rowBytes = width * 4;
                    if (data.Stride == rowBytes)
                    {
                        Marshal.Copy(data.Scan0, dst, 0, dst.Length);
                    }
                    else
                    {
                        for (int y = 0; y < height; y++)
                            Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), dst, y * rowBytes, rowBytes);
                    }
                }
                finally
                {
                    canvas.UnlockBits(data);
                }
            }

            private static bool HasDiskSpace(string directory, long reserveBytes)
            {
                if (string.IsNullOrEmpty(directory)) return true;
                if (!GetDiskFreeSpaceEx(directory, out ulong freeBytes, out _, out _))
                    return true; // If OS query cannot determine free space, let write fail natively.
                return freeBytes >= (ulong)reserveBytes;
            }

            private static void MoveIntoPlace(string tempPath, string targetPath, bool overwrite)
            {
                uint flags = MOVEFILE_WRITE_THROUGH | (overwrite ? MOVEFILE_REPLACE_EXISTING : 0u);
                if (!MoveFileEx(tempPath, targetPath, flags))
                    throw new IOException("MoveFileEx failed", Marshal.GetLastWin32Error());
            }

            private static void SavePoster(Bitmap frame, string tempPath, string targetPath, bool isJpeg, bool overwrite)
            {
                if (isJpeg)
                {
                    using var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    frame.Save(fs, ImageFormat.Jpeg);
                    fs.Flush(flushToDisk: true);
                }
                else
                {
                    byte[] png = ClipboardImage.EncodePng(frame);
                    using var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    fs.Write(png, 0, png.Length);
                    fs.Flush(flushToDisk: true);
                }
                MoveIntoPlace(tempPath, targetPath, overwrite);
            }

            private static bool IsDiskFullIo(IOException ex)
            {
                int hr = ex.HResult;
                int low = hr & 0xFFFF;
                return hr == HrDiskFull1 || hr == HrDiskFull2 || low == Win32DiskFull || low == 0x27;
            }

            private static void CleanupTemp(string path)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    ScreenshotLog.Log("Recording temp cleanup failed: " + ex.GetType().Name);
                }
            }
        }
    }
}
