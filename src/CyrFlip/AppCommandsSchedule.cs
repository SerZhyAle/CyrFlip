using System;
#if !NETFRAMEWORK
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CyrFlip.Modern.Host;
using Sza.ScheduledKit;
#endif

namespace CyrFlip
{
    /// <summary>
    /// The five schedule verbs (ticket CYRFLP-0258, APP-COMMANDS): the answers are the shared scheduled library's own, the
    /// ones the Share Manager gives; this class maps a reason to its exit code. The library is x64 only.
    /// </summary>
    internal static class AppCommandsSchedule
    {
        public const string ListVerb = "schedule list";
        public const string HistoryVerb = "schedule history";
        public const string AddVerb = "schedule add";
        public const string RemoveVerb = "schedule remove";
        public const string RunVerb = "schedule run";
        public const string OpenVerb = "schedule open";
        public const string ServiceStatusVerb = "schedule service status";
        public const string ServiceRegisterVerb = "schedule service register";
        public const string ServiceRemoveVerb = "schedule service remove";

        /// <summary>The two verbs that only read: they need no scheduler and no running copy.</summary>
        public static bool IsRead(string verb) => verb == ListVerb || verb == HistoryVerb;

        public static bool IsServiceVerb(string verb)
            => verb == ServiceStatusVerb || verb == ServiceRegisterVerb || verb == ServiceRemoveVerb;

        /// <summary>The switch is off: the list is neither read nor created (SCHEDULED-OPERATIONS C15).</summary>
        public static AppCommandResponse Off(Func<string, string> T)
            => AppCommandVerbs.ModuleOff(T("Scheduled file operations are switched off. Turn them on in the settings of CyrFlip."));

#if NETFRAMEWORK
        public static AppCommandResponse NotInThisEdition(Func<string, string> T)
            => AppCommandVerbs.ModuleOff(T("Scheduled file operations are not part of this edition of CyrFlip."));
#else
        /// <summary>A read with no running session: a dormant one - no election, no timer, nothing run.</summary>
        public static AppCommandResponse ReadDormant(AppCommandInvocation invocation, string? uiLanguage, Func<string, string> T,
            bool installHost)
        {
            try
            {
                if (installHost)
                    ScheduledKitHost.Install(new CyrFlipScheduledHost(() => true, () => uiLanguage, _ => { }, _ => { }),
                        CyrFlipScheduledHost.ProductId);
                using var session = new ScheduledKitSession();
                return Read(invocation, session, T);
            }
            catch (Exception ex) { return Broken(invocation, ex, T); }
        }

        /// <summary><c>schedule list</c> and <c>schedule history</c> over a session, started or not.</summary>
        public static AppCommandResponse Read(AppCommandInvocation invocation, ScheduledKitSession session, Func<string, string> T)
        {
            try
            {
                if (invocation.Spec.Name == ListVerb)
                {
                    ScheduledListAnswer list = session.ReadScheduleList();
                    string header = Localization.Format(T, "Scheduled operations listed: {0}.", list.Operations.Count);
                    AppCommandResponse answer = From(list, header, T);
                    if (list.Succeeded)
                        answer.Message = AppCommandsInspection.ListMessage(header, answer.Data as IDictionary<string, object>,
                            ("operations", new[] { "id", "name", "action", "source", "destination", "enabled", "nextRun", "lastResult" }));
                    return answer;
                }
                string? last = invocation.Option("last");
                ScheduledHistoryAnswer history = session.ReadScheduleHistory(invocation.Option("operation"),
                    last == null ? ScheduledKitSession.DefaultHistoryLast : int.Parse(last, System.Globalization.CultureInfo.InvariantCulture));
                return From(history, Localization.Format(T, "Log entries listed: {0}.", history.Entries.Count), T,
                    withData: history.Succeeded);
            }
            catch (Exception ex) { return Broken(invocation, ex, T); }
        }

        /// <summary>
        /// <c>schedule add</c>, <c>remove</c> and <c>run</c> over the started session. Call on the UI thread: the library
        /// takes the request there; a <c>--wait</c> run completes the task later.
        /// </summary>
        public static async Task<AppCommandResponse> ChangeAsync(AppCommandInvocation invocation, string workingDir,
            ScheduledKitSession session, Func<string, string> T)
        {
            try
            {
                switch (invocation.Spec.Name)
                {
                    case AddVerb:
                        string source = Folder(invocation.Option("source"), workingDir);
                        if (source.Length == 0) return BadValue("--source", T);
                        string destination = Folder(invocation.Option("destination"), workingDir);
                        if (destination.Length == 0) return BadValue("--destination", T);
                        ScheduledAddAnswer added = session.AddBackup(new ScheduledBackupRequest
                        {
                            Action = invocation.Option("action")!.ToLowerInvariant(),
                            Source = source,
                            Destination = destination,
                            Daily = invocation.Option("daily")!,
                            Name = invocation.Option("name"),
                            Keep = Count(invocation.Option("keep")),
                            KeepDays = Count(invocation.Option("keep-days")),
                            KeepMonthly = invocation.Flag("keep-monthly"),
                            SkipLinks = invocation.Option("skip-links") == null ? (bool?)null : invocation.Flag("skip-links"),
                        });
                        return From(added, added.Message, T);
                    case RemoveVerb:
                        ScheduledRemoveAnswer removed = session.RemoveOperation(invocation.Option("target") ?? "");
                        return From(removed, removed.Message, T);
                    default:
                        bool wait = invocation.Flag("wait");
                        Task<ScheduledRunAnswer> running = invocation.Flag("all")
                            ? session.RunAllScheduledAsync(wait)
                            : session.RunScheduledAsync(invocation.Option("target") ?? "", wait);
                        ScheduledRunAnswer run = await running.ConfigureAwait(false);
                        AppCommandResponse response = From(run, run.Message, T);
                        return run.Queued && run.Succeeded ? AppCommandResponse.Accepted(run.Message, response.Data) : response;
                }
            }
            catch (Exception ex) { return Broken(invocation, ex, T); }
        }

        /// <summary>
        /// An answer that would not fit one response line is refused, never cut - except the history (CYRFLP-0530), which
        /// stays readable: the newest entries that fit, or the newest one with a shorter <c>leftOut</c>, and says so.
        /// </summary>
        public static AppCommandResponse Bounded(AppCommandResponse response, Func<string, string> T)
            => Fits(response) || CutHistory(response, T)
                ? response
                : AppCommandResponse.Failed("response-too-large", AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));

        private static bool Fits(AppCommandResponse response)
            => Encoding.UTF8.GetByteCount(AppCommandProtocol.Serialize(response)) <= AppCommandLine.MaxRequestBytes;

        /// <summary>Cuts a history answer in place; false when this is no history or nothing of it fits.</summary>
        private static bool CutHistory(AppCommandResponse response, Func<string, string> T)
        {
            if (!(response.Data is IDictionary<string, object> data) || !data.TryGetValue("entries", out object? value)
                || !(value is object[] entries) || entries.Length == 0)
                return false;
            data["truncated"] = true;

            bool Keep(object[] kept)
            {
                data["entries"] = kept;
                response.Message = Localization.Format(T,
                    "Log entries listed: {0}. The rest did not fit into one answer.", kept.Length);
                return Fits(response);
            }

            int count = Longest(entries.Length, n => Keep(entries.Take(n).ToArray()));
            if (count > 0) return Keep(entries.Take(count).ToArray());

            if (!(entries[0] is IDictionary<string, object> newest) || !newest.TryGetValue("leftOut", out object? list)
                || !(list is object[] leftOut))
                return false;
            var entry = new Dictionary<string, object>(newest);
            bool KeepPaths(int n)
            {
                entry["leftOut"] = leftOut.Take(n).ToArray();
                return Keep(new object[] { entry });
            }
            return KeepPaths(Longest(leftOut.Length, KeepPaths));
        }

        /// <summary>The largest n of 1..max that fits, 0 when none does; a longer prefix never takes fewer bytes.</summary>
        private static int Longest(int max, Func<int, bool> fits)
        {
            int low = 0, high = max;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (fits(middle)) low = middle;
                else high = middle - 1;
            }
            return low;
        }

        private static AppCommandResponse From(ScheduledCommandAnswer answer, string message, Func<string, string> T, bool withData = true)
        {
            var data = withData ? Plain(answer.Members()) as Dictionary<string, object> : null;
            if (answer.Succeeded) return AppCommandResponse.Done(message, data);
            string text = answer.BadToken.Length > 0 ? BadValue(answer.BadToken, T).Message : answer.Message;
            AppCommandResponse refused;
            switch (answer.Reason)
            {
                case AppCommandReasons.BadArgument: refused = AppCommandResponse.Refused(answer.Reason, AppCommandExit.Usage, text); break;
                case AppCommandReasons.Busy: refused = AppCommandResponse.BusyNow(text); break;
                case AppCommandReasons.TargetMissing: refused = AppCommandResponse.Failed(answer.Reason, AppCommandExit.NotReady, text); break;
                case AppCommandReasons.Cancelled: refused = AppCommandResponse.Failed(answer.Reason, AppCommandExit.Cancelled, text); break;
                case AppCommandReasons.NoSpace: refused = AppCommandResponse.Failed(answer.Reason, AppCommandExit.NoSpace, text); break;
                case AppCommandReasons.Network: refused = AppCommandResponse.Failed(answer.Reason, AppCommandExit.Network, text); break;
                default: refused = AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, text); break;
            }
            refused.Data = data;
            return refused;
        }

        internal static AppCommandResponse BadValue(string token, Func<string, string> T)
            => AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                Localization.Format(T, "The option \"{0}\" does not take this value.", token));

        private static AppCommandResponse Broken(AppCommandInvocation invocation, Exception ex, Func<string, string> T)
        {
            LauncherLog.Log("Command: " + invocation.Spec.Name + " failed: " + ex.GetType().Name);
            return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                T("The command failed. The log bundle on the About page has the details."));
        }

        /// <summary>The library's ordered name/value pairs, nested rows included, as the response's objects.</summary>
        private static object? Plain(object? value)
        {
            if (value is IEnumerable<KeyValuePair<string, object>> pairs)
                return pairs.ToDictionary(p => p.Key, p => Plain(p.Value)!);
            if (value is IEnumerable items && !(value is string))
                return items.Cast<object>().Select(Plain).ToArray();
            return value;
        }

        /// <summary>A folder as the caller meant it: relative to the caller's current directory; empty when unreadable.</summary>
        private static string Folder(string? value, string workingDir)
        {
            string text = (value ?? "").Trim().Trim('"');
            if (text.Length == 0) return "";
            try
            {
                if (Path.IsPathFullyQualified(text)) return Path.GetFullPath(text);
                return workingDir.Length == 0 ? "" : Path.GetFullPath(text, workingDir);
            }
            catch (Exception) { return ""; }
        }

        /// <summary>
        /// Resolves <c>--folder</c> for <c>schedule open</c>: returns <c>null</c> when absent, <c>""</c> when invalid,
        /// or the canonical folder path (resolving an existing file to its parent folder first).
        /// </summary>
        internal static string? ResolveOpenFolder(string? rawFolder, string workingDir,
            Func<string, bool>? fileExists = null, Func<string, string?>? getParent = null,
            Func<string, string, string>? canonicalize = null)
        {
            if (rawFolder == null) return null;
            string candidate = Folder(rawFolder, workingDir);
            if (candidate.Length == 0) return "";
            if ((fileExists ?? File.Exists)(candidate))
            {
                candidate = (getParent ?? Path.GetDirectoryName)(candidate) ?? "";
                if (candidate.Length == 0) return "";
            }
            Func<string, string, string> canon = canonicalize ?? ((raw, wd) => ScheduledKitSession.CanonicalFolder(raw, wd));
            return canon(candidate, workingDir);
        }

        public static AppCommandResponse RunService(AppCommandInvocation invocation, Func<string, string> T,
            bool workerEnabled = true, string? uiLanguage = null, bool installHost = false)
        {
            if (PackageInfo.IsPackaged)
                return AppCommandVerbs.ModuleOff(T("Scheduled file operations service mode is not part of the Store edition of CyrFlip."));
            try
            {
                if (installHost)
                    ScheduledKitHost.Install(new CyrFlipScheduledHost(() => workerEnabled, () => uiLanguage, _ => { }, _ => { }),
                        CyrFlipScheduledHost.ProductId);
                string verb = invocation.Spec.Name;
                if (verb == ServiceStatusVerb)
                {
                    ScheduledServiceInfo info = ScheduledServiceRegistration.QueryStatus();
                    return AppCommandResponse.Done(info.State.ToString(), new Dictionary<string, object>
                    {
                        ["state"] = info.State.ToString(),
                        ["product"] = info.Product ?? "",
                        ["errorCode"] = info.ErrorCode
                    });
                }
                if (verb == ServiceRegisterVerb)
                {
                    ScheduledServiceResult res = ScheduledServiceRegistration.Register(CyrFlipScheduledHost.ProductId);

                    return res.Success
                        ? AppCommandResponse.Done(res.Message ?? "", new Dictionary<string, object> { ["registered"] = true, ["message"] = res.Message ?? "" })
                        : AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, res.Message ?? T("Registration failed."));
                }
                if (verb == ServiceRemoveVerb)
                {
                    ScheduledServiceResult res = ScheduledServiceRegistration.Remove(CyrFlipScheduledHost.ProductId);

                    return res.Success
                        ? AppCommandResponse.Done(res.Message ?? "", new Dictionary<string, object> { ["removed"] = true, ["message"] = res.Message ?? "" })
                        : AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, res.Message ?? T("Removal failed."));
                }
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage, T("Unknown command."));
            }
            catch (Exception ex) { return Broken(invocation, ex, T); }
        }

        private static int? Count(string? value)
            => value == null ? (int?)null : int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
#endif
    }
}
