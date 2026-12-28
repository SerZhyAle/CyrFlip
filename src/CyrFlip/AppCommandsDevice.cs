using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>
    /// What the <c>device *</c> verbs need of the running copy (REMOTE-CONTROL rule 19, ticket CYRFLP-0156): the tray's
    /// own balloon, the find-my-device ringer, the keep-awake paths of <see cref="IKeepAwakeCommandsHost"/> the
    /// <c>keepawake set</c> verb already rides, and the standing power wait a <c>device power-cancel</c> stops. The
    /// <c>device screenshot</c> verb of rule 26 (ticket CYRFLP-0158) adds the one freeze of the virtual screen, the
    /// product's own files folder and the capture saver. The seam keeps the handlers pure over parsed arguments, so
    /// the tests need no context and no window.
    /// </summary>
    internal interface IDeviceCommandsHost
    {
        /// <summary>Shows the tray's own balloon - topmost, takes the focus from nothing, sound per <paramref name="sound"/>.</summary>
        void ShowDeviceBalloon(string title, string text, bool sound);

        /// <summary>Starts the find-my-device chime: it repeats on a background thread; a second start replaces the first.</summary>
        void StartDeviceRinger(int seconds);

        /// <summary>Stops the ringer at once.</summary>
        void StopDeviceRinger();

        /// <summary>Whether the chime is running now.</summary>
        bool DeviceRinging { get; }

        /// <summary>The keep-awake paths the tray's two switches own - the same ones <c>keepawake set</c> rides.</summary>
        IKeepAwakeCommandsHost KeepAwake { get; }

        /// <summary>
        /// Registers a local power run's cancellable wait (the dispatcher's own run of a <c>device-power</c> verb); the
        /// remote run's wait is the listener's, registered where <c>device power-cancel</c> reaches it out of band.
        /// </summary>
        RemotePowerWait? BeginPowerWait();

        /// <summary>Cancels the standing power wait, if one stands; the answer says whether it did.</summary>
        bool CancelStandingPowerWait();

        /// <summary>
        /// One freeze of the whole virtual screen for <c>device screenshot</c> (REMOTE-CONTROL rule 26), taken on the
        /// thread the dispatcher holds - the busy check and the <c>BitBlt</c> are one turn, as in every capture.
        /// </summary>
        DeviceScreenFreeze FreezeScreen();

        /// <summary>The product's own files folder - the one the exchange file frames deliver into (rule 26).</summary>
        string FilesFolder { get; }

        /// <summary>The capture saver the screenshot family rides: the CAPTURE-OUTPUT name, the <c>tIME</c> chunk, the budget.</summary>
        ScreenshotSaver ScreenshotSaver { get; }
    }

    /// <summary>The one freeze of the virtual screen a <c>device screenshot</c> request owns (REMOTE-CONTROL rule 26).</summary>
    internal sealed class DeviceScreenFreeze
    {
        public DeviceScreenFreeze(CaptureStart start, Bitmap? frame, DateTime started)
        {
            Start = start;
            Frame = frame;
            Started = started;
        }

        public CaptureStart Start { get; }

        /// <summary>The frozen frame - the caller disposes it, on every path.</summary>
        public Bitmap? Frame { get; }

        /// <summary>The local wall-clock moment the screens were frozen - what the file's name and <c>tIME</c> chunk carry.</summary>
        public DateTime Started { get; }
    }

    /// <summary>
    /// The sixteen Windows <c>device *</c> verbs of REMOTE-CONTROL rule 19's Windows column (tickets CYRFLP-0156 and
    /// CYRFLP-0158): <c>device status</c>, <c>device volume-get</c>, <c>device volume-set</c>, <c>device media-control</c>,
    /// <c>device lock</c>, <c>device screen-off</c>, <c>device keep-awake</c>, <c>device brightness-set</c>,
    /// <c>device notify</c>, <c>device ring</c>, <c>device screenshot</c>, <c>device sleep</c>, <c>device hibernate</c>,
    /// <c>device power-cancel</c>, <c>device restart</c> and <c>device shutdown</c> - each one OS action through the
    /// platform's own API (<see cref="DeviceInterop"/>, the capture core of the screenshot family), never a shell,
    /// never a script. The power six run through <see cref="RemotePowerFlow"/>: the cancellable countdown, the rules 8
    /// and 9 re-check, the strictly non-forced outcomes of rule 22. <c>flashlight</c> and <c>dnd-set</c> are omitted
    /// (rule 20: a platform that cannot run a verb omits it); <c>device exec</c> is 0.12's and outside this build.
    /// </summary>
    internal static class AppCommandsDevice
    {
        public const int MinRingSeconds = 5, DefaultRingSeconds = 15, MaxRingSeconds = 60;

        /// <summary>
        /// Routes one device verb to its handler; every verb of the manifest's device namespace is named here, so the
        /// render gate's "the command code names every verb" holds. The power six block on their countdown (the local
        /// caller runs them on the pool; the remote caller's turn is held by the listener's one worker, rule 12).
        /// </summary>
        public static Task<AppCommandResponse> Run(string verb, AppCommandInvocation invocation, IDeviceCommandsHost host,
            SynchronizationContext? ui, string uiLanguage, Func<string, string> T)
        {
            switch (verb)
            {
                case "device status": return Task.FromResult(Status(T));
                case "device volume-get": return Task.FromResult(VolumeGet(T));
                case "device volume-set": return Task.FromResult(VolumeSet(invocation, T));
                case "device media-control": return Task.FromResult(MediaControl(invocation, T));
                case "device keep-awake": return Task.FromResult(SetDeviceKeepAwake(invocation, host, T));
                case "device brightness-set": return Task.FromResult(Brightness(invocation, T));
                case "device notify": return Task.FromResult(Notify(invocation, host, T));
                case "device ring": return Task.FromResult(Ring(invocation, host, T));
                case "device power-cancel": return Task.FromResult(PowerCancel(host, T));
                case "device screenshot": return Screenshot(host, T);
                case "device lock":
                case "device screen-off":
                case "device sleep":
                case "device hibernate":
                case "device restart":
                case "device shutdown":
                    RemotePowerWait? wait = host.BeginPowerWait();
                    return Task.Run(() =>
                    {
                        try { return RemotePowerFlow.Run(invocation, new RemotePowerWords(), wait, null, ui, uiLanguage, T); }
                        finally { if (wait != null) host.CancelStandingPowerWait(); }
                    });
                default:
                    return Task.FromResult(AppCommandResponse.Refused(AppCommandReasons.UnknownVerb, AppCommandExit.Usage,
                        Localization.Format(T, "Unknown command \"{0}\". Run \"CyrFlip.exe commands\" to see the list.", verb)));
            }
        }

        // ------------------------------------------------------------------ tier 1

        /// <summary><c>device status</c>: battery/charging, uptime/idle, screen/lock, master volume/mute, keep-awake.</summary>
        public static AppCommandResponse Status(Func<string, string> T)
        {
            DeviceInterop.Battery(out int battery, out bool charging);
            bool volumeRead = DeviceInterop.TryGetVolume(out int volume, out bool muted);
            return FormatStatus(battery, charging, DeviceInterop.UptimeSeconds(), DeviceInterop.IdleSeconds(),
                DeviceInterop.ScreenOn(), DeviceInterop.SessionLocked(), volumeRead, volume, muted,
                KeepAwake.KeepSystemAwake || KeepAwake.KeepScreenOn, T);
        }

        /// <summary>Formats the <c>device status</c> answer so every read part is visible even when audio is unavailable.</summary>
        internal static AppCommandResponse FormatStatus(int battery, bool charging, long uptimeSeconds, int idleSeconds,
            bool screenOn, bool locked, bool volumeRead, int volume, bool muted, bool keepAwake, Func<string, string> T)
        {
            var data = new Dictionary<string, object>
            {
                ["batteryPercent"] = battery,
                ["charging"] = charging,
                ["uptimeSeconds"] = uptimeSeconds,
                ["idleSeconds"] = idleSeconds,
                ["screenOn"] = screenOn,
                ["locked"] = locked,
                ["volume"] = volumeRead ? volume : -1,
                ["muted"] = muted,
                ["keepAwake"] = keepAwake,
            };
            var parts = new List<string>(7)
            {
                battery < 0
                    ? T("No battery")
                    : charging
                        ? Localization.Format(T, "Battery {0}% (charging)", battery.ToString(CultureInfo.InvariantCulture))
                        : Localization.Format(T, "Battery {0}%", battery.ToString(CultureInfo.InvariantCulture)),
                Localization.Format(T, "Uptime {0}s", uptimeSeconds.ToString(CultureInfo.InvariantCulture)),
                Localization.Format(T, "Idle {0}s", idleSeconds.ToString(CultureInfo.InvariantCulture)),
                T(screenOn ? "Screen on" : "Screen off"),
                T(locked ? "Locked" : "Unlocked"),
                T(keepAwake ? "Keep-awake on" : "Keep-awake off"),
                !volumeRead
                    ? T("Volume unknown (audio endpoint could not be read)")
                    : muted
                        ? Localization.Format(T, "Volume {0}% (muted)", volume.ToString(CultureInfo.InvariantCulture))
                        : Localization.Format(T, "Volume {0}%", volume.ToString(CultureInfo.InvariantCulture)),
            };
            string message = string.Join("; ", parts);
            if (!volumeRead)
            {
                AppCommandResponse partial = AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, message);
                partial.Data = data;
                return partial;
            }
            return AppCommandResponse.Done(message, data);
        }

        /// <summary><c>device volume-get</c>: the master volume and mute, through Core Audio's endpoint, no elevation.</summary>
        public static AppCommandResponse VolumeGet(Func<string, string> T)
        {
            return DeviceInterop.TryGetVolume(out int volume, out bool muted)
                ? AppCommandResponse.Done(T("Done."), new Dictionary<string, object> { ["volume"] = volume, ["muted"] = muted, ["stream"] = "master" })
                : AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, T("The audio endpoint could not be read."));
        }

        /// <summary><c>device volume-set</c>: an absolute level, a relative delta or the mute state, alone or together.</summary>
        public static AppCommandResponse VolumeSet(AppCommandInvocation invocation, Func<string, string> T)
        {
            int? level = IntOption(invocation, "level", 0, 100);
            int? delta = IntOption(invocation, "delta", -100, 100);
            if (invocation.HasOption("level") && level == null || invocation.HasOption("delta") && delta == null)
                return BadNumber(T);
            bool? mute = invocation.HasOption("mute") ? invocation.Flag("mute") : (bool?)null;
            if (level == null && delta == null && mute == null)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("Name --level, --delta or --mute."));
            return DeviceInterop.TrySetVolume(level, delta, mute, out int newVolume, out bool newMuted)
                ? AppCommandResponse.Done(T("Done."), new Dictionary<string, object> { ["volume"] = newVolume, ["muted"] = newMuted })
                : AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, T("The audio endpoint could not be set."));
        }

        /// <summary><c>device media-control</c>: one media key pressed, the same one a keyboard's media row presses.</summary>
        public static AppCommandResponse MediaControl(AppCommandInvocation invocation, Func<string, string> T)
        {
            string? action = invocation.Option("action");
            byte vk = action == "play-pause" ? DeviceInterop.VkMediaPlayPause
                : action == "next" ? DeviceInterop.VkMediaNextTrack
                : action == "previous" ? DeviceInterop.VkMediaPreviousTrack
                : action == "stop" ? DeviceInterop.VkMediaStop
                : (byte)0;
            if (vk == 0)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("Name one of the four actions."));
            DeviceInterop.MediaKey(vk);
            return AppCommandResponse.Done(T("Done."));
        }

        // ------------------------------------------------------------------ tier 2

        /// <summary><c>device keep-awake</c>: the tray's two switches through their one path, session-only with minutes.</summary>
        public static AppCommandResponse SetDeviceKeepAwake(AppCommandInvocation invocation, IDeviceCommandsHost host, Func<string, string> T)
        {
            bool enabled = invocation.Flag("enabled");
            if (invocation.HasOption("minutes"))
            {
                int? minutes = IntOption(invocation, "minutes", AppCommandsStateSwitches.MinSessionMinutes, AppCommandsStateSwitches.MaxSessionMinutes);
                if (minutes == null)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("--minutes is outside 1 to 480."));
                DateTime expiresUtc = host.KeepAwake.BeginKeepAwakeSession(enabled, enabled, minutes.Value);
                return AppCommandResponse.Done(T("Done."), KeepAwakeData(expiresUtc));
            }
            if (!host.KeepAwake.SetKeepAwakeSwitches(enabled, enabled))
                return AppCommandsStateSwitches.NotSaved(T);
            return AppCommandResponse.Done(T("Done."), KeepAwakeData(null));
        }

        private static Dictionary<string, object> KeepAwakeData(DateTime? expiresUtc)
        {
            var data = new Dictionary<string, object> { ["system"] = KeepAwake.KeepSystemAwake, ["screen"] = KeepAwake.KeepScreenOn };
            if (expiresUtc.HasValue)
                data["expiresUtc"] = expiresUtc.Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            return data;
        }

        /// <summary><c>device brightness-set</c>: the display driver's own WMI brightness method; a machine without it answers failed.</summary>
        public static AppCommandResponse Brightness(AppCommandInvocation invocation, Func<string, string> T)
        {
            int? level = IntOption(invocation, "level", 0, 100);
            if (level == null)
                return BadNumber(T);
            return DeviceInterop.TrySetBrightness(level.Value)
                ? AppCommandResponse.Done(T("Done."), new Dictionary<string, object> { ["level"] = level.Value })
                : AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("This machine does not support the brightness method."));
        }

        /// <summary><c>device notify</c>: the tray's own balloon, sound per <c>--sound</c>.</summary>
        public static AppCommandResponse Notify(AppCommandInvocation invocation, IDeviceCommandsHost host, Func<string, string> T)
        {
            string? text = invocation.Option("text");
            if (text != null && text.Length == 0)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("The text of the notification is empty."));
            host.ShowDeviceBalloon(invocation.Option("title") ?? "CyrFlip", text ?? "", invocation.Flag("sound"));
            return AppCommandResponse.Done(T("Done."));
        }

        /// <summary><c>device ring</c>: the find-my-device chime; one ringer at a time, <c>--stop</c> ends it.</summary>
        public static AppCommandResponse Ring(AppCommandInvocation invocation, IDeviceCommandsHost host, Func<string, string> T)
        {
            if (invocation.Flag("stop"))
            {
                host.StopDeviceRinger();
                return AppCommandResponse.Done(T("Done."), new Dictionary<string, object> { ["ringing"] = false });
            }
            int seconds = DefaultRingSeconds;
            if (invocation.HasOption("seconds"))
            {
                int? asked = IntOption(invocation, "seconds", MinRingSeconds, MaxRingSeconds);
                if (asked == null)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("--seconds is outside 5 to 60."));
                seconds = asked.Value;
            }
            host.StartDeviceRinger(seconds);
            return AppCommandResponse.Done(T("Done."), new Dictionary<string, object> { ["ringing"] = true });
        }

        /// <summary>
        /// <c>device screenshot</c> (REMOTE-CONTROL rule 26, ticket CYRFLP-0158): one freeze of the whole virtual screen
        /// saved as one PNG into the product's own files folder, under the capture's own name with the capture time in
        /// it. The answer carries the file's absolute path alone - the image never travels in <c>data</c> (rule 5's
        /// bound is the point of that). The freeze is taken on the thread the dispatcher holds, as every capture's
        /// busy check is; the encode and the save run on the pool under the saver's budget. A capture already under way
        /// answers <c>busy</c>, a screen that did not answer answers <c>failed</c> with nothing saved.
        /// </summary>
        public static Task<AppCommandResponse> Screenshot(IDeviceCommandsHost host, Func<string, string> T)
        {
            DeviceScreenFreeze freeze = host.FreezeScreen();
            if (freeze.Start == CaptureStart.Busy)
                return Task.FromResult(AppCommandResponse.BusyNow(T("A screen capture is already under way. Finish or cancel it, then try again.")));
            if (freeze.Start != CaptureStart.Started || freeze.Frame == null)
                return Task.FromResult(AppCommandResponse.Failed(AppCommandReasons.CaptureFailed, AppCommandExit.Failed,
                    T("The screen could not be captured. Nothing was saved.")));

            Bitmap frame = freeze.Frame;
            DateTime started = freeze.Started;
            return Task.Run<AppCommandResponse>(() =>
            {
                try
                {
                    byte[] png = ClipboardImage.EncodePng(frame);
                    ScreenshotSaver.SaveToResult saved = host.ScreenshotSaver.SaveToProductFolder(png, started, host.FilesFolder);
                    if (saved.Outcome != ScreenshotSaver.SaveToOutcome.Saved || saved.FilePath == null)
                        return SaveFailed(saved, T);
                    // Rule 26: data holds the path and nothing else - the PNG stays on this PC.
                    return AppCommandResponse.Done(T("Saved the capture."),
                        new Dictionary<string, object> { ["path"] = saved.FilePath });
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    ScreenshotLog.Log("device screenshot failed: " + ex.GetType().Name);
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("The command failed. The log bundle on the About page has the details."));
                }
                finally
                {
                    frame.Dispose();
                }
            });
        }

        private static AppCommandResponse SaveFailed(ScreenshotSaver.SaveToResult saved, Func<string, string> T)
        {
            string message = saved.Outcome == ScreenshotSaver.SaveToOutcome.DiskFull
                ? T("The disk is full. The capture was not saved.")
                : saved.Outcome == ScreenshotSaver.SaveToOutcome.Timeout
                    ? T("The share did not answer in time. The capture was not saved.")
                    : T("The file could not be written. The capture was not saved.");
            return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, message);
        }

        // ------------------------------------------------------------------ tier 3, the cancel

        /// <summary>
        /// <c>device power-cancel</c> through the ordinary queue (no power wait stood when this request arrived): the
        /// answer says whether a wait stood after all. A cancel that arrives while a power request waits never comes
        /// here - <see cref="ExchangeCommandListener"/> admits it out of band (rule 12).
        /// </summary>
        public static AppCommandResponse PowerCancel(IDeviceCommandsHost host, Func<string, string> T)
        {
            bool cancelled = host.CancelStandingPowerWait();
            return AppCommandResponse.Done(T("Done."), new Dictionary<string, object> { ["cancelled"] = cancelled });
        }

        // ------------------------------------------------------------------ the pieces

        private static int? IntOption(AppCommandInvocation invocation, string name, int min, int max)
        {
            string? raw = invocation.Option(name);
            if (raw == null) return null;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < min || value > max) return null;
            return value;
        }

        private static AppCommandResponse BadNumber(Func<string, string> T)
            => AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                T("A number in the request is outside its range."));
    }
}
