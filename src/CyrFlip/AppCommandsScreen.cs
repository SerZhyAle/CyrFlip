using System;
using System.Collections.Generic;
using System.Globalization;

namespace CyrFlip
{
    /// <summary>What <c>screen list</c> needs from the desktop (ticket CYRFLP-0232).</summary>
    internal interface IScreenListCommandHost
    {
        ScreenSnapshot ReadSnapshot();
    }

    /// <summary>What <c>screen look</c> and <c>screen restore</c> need from the desktop host (ticket CYRFLP-0232).</summary>
    internal interface IScreenLookCommandHost
    {
        ScreenLookOutcome ApplyTemporaryLook(DesktopLookRequest request, string noticeSummary);
        ScreenRestoreOutcome RestoreDesktopLook();
    }

    /// <summary>
    /// The three screen-setup verbs (ticket CYRFLP-0232, <c>cliVersion</c> 1.17):
    /// <c>screen list</c> (looking verb, <c>forward: never</c>, <c>coldStart: oneshot</c>, <c>reads-user-data</c>),
    /// <c>screen look</c> (temporary desktop look with time limit up to 4 hours / 240 minutes, <c>writes-user-data</c>,
    /// <c>coldStart: refuse</c>, rule-13 gated), and <c>screen restore</c> (<c>writes-user-data</c>,
    /// <c>coldStart: oneshot</c>, idempotent, rule-13 gated).
    /// </summary>
    internal static class AppCommandsScreen
    {
        public const string ListVerb = "screen list";
        public const string LookVerb = "screen look";
        public const string RestoreVerb = "screen restore";

        public const int MinLookMinutes = 1;
        /// <summary>4 hours (owner quiz decision 2026-12-15).</summary>
        public const int MaxLookMinutes = 240;

        // ------------------------------------------------------------------ screen list

        public static AppCommandResponse ScreenList(AppCommandInvocation invocation, IScreenListCommandHost host,
            Func<string, string> T)
        {
            try
            {
                ScreenSnapshot snap = host.ReadSnapshot();
                if (snap.Screens.Count == 0)
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("No displays were reported by Windows."));

                var screens = new object[snap.Screens.Count];
                for (int i = 0; i < snap.Screens.Count; i++)
                    screens[i] = snap.Screens[i].ToMap();

                var data = new Dictionary<string, object>
                {
                    ["count"] = snap.Screens.Count,
                    ["screens"] = screens,
                    ["virtualScreen"] = new Dictionary<string, object>
                    {
                        ["x"] = snap.VirtualX,
                        ["y"] = snap.VirtualY,
                        ["width"] = snap.VirtualWidth,
                        ["height"] = snap.VirtualHeight,
                    },
                    ["appsTheme"] = snap.Look.AppsTheme,
                    ["systemTheme"] = snap.Look.SystemTheme,
                    ["highContrast"] = snap.Look.HighContrast,
                    ["animations"] = snap.Look.Animations,
                    ["temporaryLookActive"] = snap.TemporaryLookActive,
                };
                if (snap.TemporaryLookActive && !string.IsNullOrEmpty(snap.TemporaryLookExpiresUtc))
                    data["temporaryLookExpiresUtc"] = snap.TemporaryLookExpiresUtc!;

                string message = snap.Screens.Count == 1
                    ? T("Found 1 screen.")
                    : Localization.Format(T, "Found {0} screens.", snap.Screens.Count);
                return AppCommandResponse.Done(AppCommandsInspection.ListMessage(message, data,
                    ("screens", new[] { "screen", "device", "primary", "x", "y", "width", "height", "scalePercent" })), data);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return Crashed(ListVerb, ex, T);
            }
        }

        // ------------------------------------------------------------------ screen look

        public static AppCommandResponse ScreenLook(AppCommandInvocation invocation, IScreenLookCommandHost host,
            Func<string, string> T)
        {
            try
            {
                string? rawMinutes = invocation.Option("minutes");
                if (rawMinutes == null
                    || !int.TryParse(rawMinutes, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes)
                    || minutes < MinLookMinutes || minutes > MaxLookMinutes)
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "The --minutes must be a whole number from {0} to {1}.",
                            MinLookMinutes, MaxLookMinutes));
                }

                string? theme = invocation.Option("theme");
                string? appsTheme = invocation.Option("apps-theme");
                string? systemTheme = invocation.Option("system-theme");
                if (theme != null && (appsTheme != null || systemTheme != null))
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Do not combine --theme with --apps-theme or --system-theme."));
                }

                bool? appsLight = theme != null ? IsLight(theme) : appsTheme != null ? IsLight(appsTheme) : null;
                bool? systemLight = theme != null ? IsLight(theme) : systemTheme != null ? IsLight(systemTheme) : null;
                bool? highContrast = AppCommandsStateSwitches.OptionalBool(invocation, "high-contrast");
                bool? animations = AppCommandsStateSwitches.OptionalBool(invocation, "animations");

                var request = new DesktopLookRequest(appsLight, systemLight, highContrast, animations, minutes);
                if (!request.HasAnyChange)
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Give at least one of --theme, --apps-theme, --system-theme, --high-contrast or --animations."));
                }

                string noticeSummary = DescribeChanges(request, theme != null, T);
                ScreenLookOutcome outcome = host.ApplyTemporaryLook(request, noticeSummary);
                string expiresUtc = CyrFlipExchangeWriter.Date(outcome.ExpiresUtc);
                string expiresLocal = outcome.ExpiresUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

                var data = new Dictionary<string, object>
                {
                    ["appsTheme"] = outcome.LiveState.AppsTheme,
                    ["systemTheme"] = outcome.LiveState.SystemTheme,
                    ["highContrast"] = outcome.LiveState.HighContrast,
                    ["animations"] = outcome.LiveState.Animations,
                    ["minutes"] = minutes,
                    ["expiresUtc"] = expiresUtc,
                    ["changed"] = outcome.ChangedKeys,
                };
                string message = Localization.Format(T, "Temporary desktop look applied for {0} minutes (until {1}).",
                    minutes, expiresLocal);
                return AppCommandResponse.Done(message, data);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return Crashed(LookVerb, ex, T);
            }
        }

        // ------------------------------------------------------------------ screen restore

        public static AppCommandResponse ScreenRestore(IScreenLookCommandHost host, Func<string, string> T)
        {
            try
            {
                ScreenRestoreOutcome outcome = host.RestoreDesktopLook();
                var data = new Dictionary<string, object>
                {
                    ["restored"] = outcome.Restored,
                    ["appsTheme"] = outcome.LiveState.AppsTheme,
                    ["systemTheme"] = outcome.LiveState.SystemTheme,
                    ["highContrast"] = outcome.LiveState.HighContrast,
                    ["animations"] = outcome.LiveState.Animations,
                };
                string message = outcome.Restored
                    ? T("The earlier desktop look is back.")
                    : T("No temporary desktop look is active.");
                return AppCommandResponse.Done(message, data);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return Crashed(RestoreVerb, ex, T);
            }
        }

        // ------------------------------------------------------------------ helpers

        internal static string DescribeChanges(DesktopLookRequest request, bool combinedTheme, Func<string, string> T)
        {
            var parts = new List<string>(4);
            if (combinedTheme && request.AppsLight.HasValue)
            {
                parts.Add(T(request.AppsLight.Value ? "light" : "dark"));
            }
            else
            {
                if (request.AppsLight.HasValue)
                    parts.Add(T(request.AppsLight.Value ? "apps light" : "apps dark"));
                if (request.SystemLight.HasValue)
                    parts.Add(T(request.SystemLight.Value ? "Windows light" : "Windows dark"));
            }
            if (request.HighContrast.HasValue)
                parts.Add(T(request.HighContrast.Value ? "high contrast on" : "high contrast off"));
            if (request.Animations.HasValue)
                parts.Add(T(request.Animations.Value ? "animations on" : "animations off"));
            return string.Join(", ", parts);
        }

        private static bool IsLight(string value)
            => string.Equals(value, "light", StringComparison.OrdinalIgnoreCase);

        private static AppCommandResponse Crashed(string verb, Exception ex, Func<string, string> T)
        {
            LauncherLog.Log("Command: " + verb + " failed: " + ex.GetType().Name);
            return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                T("The command failed. The log bundle on the About page has the details."));
        }
    }
}
