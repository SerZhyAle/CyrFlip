using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CyrFlip
{
    /// <summary>
    /// The fixed words of the External control window that are values rather than captions (REMOTE-CONTROL rule 18,
    /// `WINDOW.md` sections 4 and 6, ticket CYRFLP-0142): the caption of a risk class, the word of a log line's outcome,
    /// the short summary of each remote verb in CyrFlip's own words, a program's name for a person (`DEVICE-EXCHANGE`
    /// item CX) and the T5 line made from a line of <c>remote-commands.log</c>. Pure: every value is an English key that
    /// the caller translates, so the whole table is testable without a window.
    /// </summary>
    internal static class RemoteControlWords
    {
        public static string VerbId(string verb) => verb.Replace(' ', '-');

        public static string ArgumentElementId(string verb, string argument) => "arg." + VerbId(verb) + "." + argument;

        public static string DeviceIdAt(int index) => "device." + (index + 1).ToString(CultureInfo.InvariantCulture);

        public static string PanelGroupElementId(string id) => id == RemoteControlPanel.GroupProgram ? "g-program" : id;

        public static string ThisDeviceStateId(RemoteThisDeviceState state)
        {
            switch (state)
            {
                case RemoteThisDeviceState.Off: return "state-off";
                case RemoteThisDeviceState.NoServer: return "state-no-server";
                case RemoteThisDeviceState.SignIn: return "state-sign-in";
                case RemoteThisDeviceState.SessionReplaced: return "state-session-replaced";
                case RemoteThisDeviceState.Offline: return "state-offline";
                default: return "state-ready";
            }
        }

        /// <summary>The caption key of a risk class (`class-*`).</summary>
        public static string ClassCaption(string riskClass)
        {
            switch (riskClass)
            {
                case "safe": return "Safe commands";
                case "reads-user-data": return "Commands that read your data";
                case "writes-user-data": return "Commands that change your data";
                case "leaves-machine": return "Commands that send your data off this device";
                case RemoteControl.DevicePowerClass: return "Commands that control this device's power and screen";
                case RemoteControl.RunsCodeClass: return "Commands that run your terminal text on this device";
                default: return riskClass;
            }
        }

        /// <summary>Controller-side risk class wording without "this device" (<c>WINDOW.md</c> 0.17/0.20 section 6).</summary>
        public static string ControllerClassCaption(string riskClass)
        {
            switch (riskClass)
            {
                case "safe": return "Safe commands";
                case "reads-user-data": return "Commands that read your data";
                case "writes-user-data": return "Commands that change your data";
                case "leaves-machine": return "Commands that send your data off the device";
                case RemoteControl.DevicePowerClass: return "Commands that control the device's power and screen";
                case RemoteControl.RunsCodeClass: return "Commands that run your terminal text on the device";
                default: return riskClass;
            }
        }

        /// <summary>The outcome words of a log line (`WINDOW.md` section 6), keyed by the answer's reason or status.</summary>
        private static readonly Dictionary<string, string> Outcomes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["done"] = "done",
            ["accepted"] = "accepted",
            ["busy"] = "busy",
            ["failed"] = "failed",
            ["not-permitted"] = "not allowed",
            ["declined"] = "declined",
            ["expired"] = "too late",
            ["unknown-verb"] = "no such command",
            ["bad-argument"] = "wrong arguments",
            ["sealed-failed"] = "could not be opened",
            [RemoteControl.PowerCancelled] = "cancelled on the device",
            ["timeout"] = "no answer in time",
            [RemoteControl.NoReply] = "no reply",
            [RemoteControl.AskWithdrawn] = "question withdrawn",
        };

        /// <summary>The English outcome word for a logged <c>status</c> or <c>status:reason</c>, and whether it is a key of the table.</summary>
        public static string OutcomeKey(string logged, out bool known)
        {
            string status = logged, reason = "";
            int colon = logged.IndexOf(':');
            if (colon >= 0) { status = logged.Substring(0, colon); reason = logged.Substring(colon + 1); }
            if (reason.Length > 0 && Outcomes.TryGetValue(reason, out string? byReason)) { known = true; return byReason; }
            if (Outcomes.TryGetValue(status, out string? byStatus)) { known = true; return byStatus; }
            // Any other reason is shown with the word of its answer's status (section 6, last line).
            known = false;
            return status;
        }

        /// <summary>The short summary of a remote verb, in CyrFlip's words (an English key); the verb itself when it has none.</summary>
        public static string VerbSummary(string verb)
        {
            switch (verb)
            {
                case "commands": return "List the commands CyrFlip accepts";
                case "version": return "Tell the version";
                case "status": return "Tell whether CyrFlip is ready";
                case "show": return "Open the settings";
                case "quit": return "Close CyrFlip";
                case "layout list": return "List the keyboard layouts";
                case "layout current": return "Tell the current keyboard layout";
                case "hotkeys pause": return "Pause or resume the key combinations";
                case "keepawake set": return "Keep this PC awake";
                // The program's own "normal" verbs of REMOTE-CONTROL 0.12 rule 6 (ticket CYRFLP-0158): window control of
                // the running program and the layout/flip actions that make sense remotely.
                case "symbols show": return "Open the symbols window";
                case "trafficlight show": return "Open the traffic light board";
                case "note show": return "Open the quick notes";
                case "clipboard-history show": return "Open the clipboard history";
                case "layout switch": return "Switch the keyboard layout";
                case "text convert": return "Convert a text between layouts";
                case "text flip-case": return "Flip the case of a text";
                // The Windows device verbs of REMOTE-CONTROL rule 19 (ticket CYRFLP-0156): a product words its own
                // summary; the verb set and the args are the contract's.
                case "device status": return "Report the device's state";
                case "device volume-get": return "Tell the volume";
                case "device volume-set": return "Set the volume";
                case "device media-control": return "Press a media key";
                case "device lock": return "Lock the device";
                case "device screen-off": return "Turn the screen off";
                case "device keep-awake": return "Keep the device awake";
                case "device brightness-set": return "Set the screen brightness";
                case "device notify": return "Show a notification";
                case "device ask": return "Ask a question";
                case "device ask-cancel": return "Withdraw question";
                case "device ring": return "Ring the device";
                case "device screenshot": return "Take a screenshot of the device";
                case "device sleep": return "Sleep";
                case "device hibernate": return "Hibernate";
                case "device power-cancel": return "Cancel the power action";
                case "device restart": return "Restart";
                case "device shutdown": return "Shut down";
                // The exchange-function verbs of REMOTE-CONTROL 0.15 rule 29 (ticket CYRFLP-0179).
                case "exchange status": return "Check the exchange connection";
                case "share list": return "Show shared folders";
                case "resource list": return "Show connected sources";
                case "share add": return "Share a folder";
                case "share remove": return "Stop sharing a folder";
                case "broadcast list": return "Show active broadcasts";
                case "broadcast stop": return "Stop a broadcast";
                case "schedule list": return "Show scheduled tasks";
                case "schedule history": return "Show scheduled task history";
                case "schedule run": return "Run a scheduled task now";
                case "schedule add": return "Add a scheduled task";
                case "schedule remove": return "Remove a scheduled task";
                default: return verb;
            }
        }

        /// <summary>A sent line's words for a verb whose own summary names CyrFlip: the target may be another program.</summary>
        private static string? ControllerSummaryKey(string verb)
        {
            switch (verb)
            {
                case "commands": return "List the commands the program accepts";
                case "status": return "Tell whether the program is ready";
                default: return null;
            }
        }

        /// <summary>Whether <see cref="VerbSummary"/> has a summary of its own for <paramref name="verb"/> (then it is translated).</summary>
        public static bool HasSummary(string verb) => VerbSummary(verb) != verb;

        /// <summary>
        /// Short controller-facing caption key (<c>remote.title</c>, &lt;= 40 chars, verb-first, no option names)
        /// for CyrFlip's own non-standardized remote verbs (<c>REMOTE-CONTROL</c> 0.20 rule 7); null for
        /// standardized verbs already named in <c>WINDOW.md</c> section 6.
        /// </summary>
        public static string? RemoteTitleKey(string verb)
        {
            switch (verb)
            {
                case "layout list": return "List keyboard layouts";
                case "layout current": return "Show current layout";
                case "layout switch": return "Switch keyboard layout";
                case "text convert": return "Convert text layout";
                case "text flip-case": return "Flip text case";
                case "note show": return "Open quick notes";
                case "clipboard-history show": return "Open clipboard history";
                case "hotkeys pause": return "Pause hotkeys";
                case "symbols show": return "Open symbols window";
                case "trafficlight show": return "Open traffic light";
                case "keepawake set": return "Keep awake";
                default: return null;
            }
        }

        /// <summary>Localized plain-word argument title key for CyrFlip's remote manifest entries (rule 7).</summary>
        public static string? RemoteArgTitleKey(string verb, string argName)
        {
            switch (argName)
            {
                case "lang": return "Language";
                case "title": return "Title";
                case "text": return "Text";
                case "minutes": return "Minutes";
                case "seconds": return "Seconds";
                case "delay-seconds": return "In, seconds";
                case "to": return verb == "text convert" ? "To layout" : "Target layout";
                case "from": return "From layout";
                case "symbols": return "Convert symbols";
                case "new": return "New note";
                case "page": return "Settings page";
                case "paused": return "Pause";
                case "system": return "Keep system awake";
                case "screen": return "Keep screen on";
                case "sound": return "Play sound";
                case "level": return "Level";
                case "delta": return "Change";
                case "mute": return "Mute";
                case "stream": return "Stream";
                case "action": return "Action";
                case "enabled": return "Enabled";
                case "stop": return "Stop (broadcast)";
                default: return null;
            }
        }

        /// <summary>Standardized single-caption verbs of <c>WINDOW.md</c> 0.20 section 6, in the person's language.</summary>
        public static string? StandardizedControllerCaption(string verb, Func<string, string> translate)
        {
            switch (verb)
            {
                case "show": return translate("Show the window");
                case "quit": return translate("Close the program");
                case "device lock": return translate("Lock");
                case "device screen-off": return translate("Turn the screen off");
                case "device keep-awake": return translate("Keep awake");
                case "device flashlight": return translate("Flashlight");
                case "device power-cancel": return translate("Cancel it");
                case "device sleep": return translate("Sleep");
                case "device hibernate": return translate("Hibernate");
                case "device restart": return translate("Restart");
                case "device shutdown": return translate("Shut down");
                case "device ring": return translate("Ring");
                case "device notify": return translate("Show a message");
                case "device ask": return translate("Ask a question");
                case "device ask-cancel": return translate("Withdraw question");
                case "device screenshot": return translate("Screenshot");
                case "device dnd-set": return translate("Do not disturb");
                case "broadcast list":
                case "share list":
                case "schedule list": return translate("Show");
                case "broadcast stop": return translate("Stop (broadcast)");
                case "share add": return translate("Share a folder");
                case "share remove": return translate("Stop sharing");
                case "schedule history": return translate("History");
                case "schedule add": return translate("Add");
                case "schedule run": return translate("Run now");
                case "schedule remove": return translate("Remove");
                case "resource list": return translate("Connected sources");
                case "device exec": return translate("Run a command");
                default: return null;
            }
        }

        /// <summary>
        /// Reduces a developer summary or title to its first sentence on one line, capped at
        /// <paramref name="maxLength"/> characters (<c>REMOTE-CONTROL</c> 0.20 rule 14 fallback).
        /// </summary>
        public static string FirstSentenceOneLine(string? text, int maxLength = 80)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var sb = new System.Text.StringBuilder(text!.Length);
            bool space = true;
            foreach (char ch in text)
            {
                if (char.IsControl(ch) || ch == '\u00A0' || char.IsWhiteSpace(ch))
                {
                    if (!space) { sb.Append(' '); space = true; }
                }
                else
                {
                    sb.Append(ch);
                    space = false;
                }
            }
            string one = sb.ToString().Trim();
            if (one.Length == 0) return "";
            int dot = one.IndexOf(". ", StringComparison.Ordinal);
            int bang = one.IndexOf("! ", StringComparison.Ordinal);
            int quest = one.IndexOf("? ", StringComparison.Ordinal);
            int cut = -1;
            if (dot >= 0) cut = dot;
            if (bang >= 0 && (cut < 0 || bang < cut)) cut = bang + 1;
            if (quest >= 0 && (cut < 0 || quest < cut)) cut = quest + 1;
            if (cut > 0) one = one.Substring(0, cut).TrimEnd();
            else if (one.EndsWith(".", StringComparison.Ordinal) && one.Length > 1 && !one.EndsWith("..", StringComparison.Ordinal))
                one = one.Substring(0, one.Length - 1);
            if (one.Length <= maxLength) return one;
            return maxLength > 2 ? one.Substring(0, maxLength - 2).TrimEnd() + ".." : one.Substring(0, maxLength);
        }

        /// <summary>
        /// Plain-word caption for a target verb in C2 (<c>REMOTE-CONTROL</c> 0.20 rules 7 &amp; 14):
        /// standardized section 6 table first, then target <c>remote.title</c>, then first-sentence <c>summary</c>
        /// fallback; never shows CyrFlip's own program name or <c>--</c> option names.
        /// </summary>
        public static string ControllerVerbLine(RemoteTargetVerb verb, Func<string, string> translate)
        {
            string? standard = StandardizedControllerCaption(verb.Name, translate);
            if (standard != null) return standard;
            if (!string.IsNullOrWhiteSpace(verb.RemoteTitle))
                return FirstSentenceOneLine(verb.RemoteTitle, 40);
            if (!string.IsNullOrWhiteSpace(verb.Summary))
                return FirstSentenceOneLine(verb.Summary, 60);
            return verb.Name;
        }

        /// <summary>
        /// Plain-word caption for an argument field in C2 (<c>WINDOW.md</c> 0.20 section 6 and rule 7):
        /// standardized section 6 field name, else manifest <c>arg.title</c>, else known plain-word key, else
        /// humanized field name (never <c>--name</c>).
        /// </summary>
        public static string ArgCaption(string argName, Func<string, string> translate, string? manifestTitle = null)
        {
            switch (argName)
            {
                case "title": return translate("Title");
                case "text": return translate("Text");
                case "minutes": return translate("Minutes");
                case "seconds": return translate("Seconds");
                case "delay-seconds": return translate("In, seconds");
                case "folder": return translate("Folder on that device");
                case "for": return translate("For whom");
                case "command": return translate("Command");
                case "question": return translate("Question");
                case "options": return translate("Answers");
                case "timeout-seconds": return translate("Wait, seconds");
            }
            if (!string.IsNullOrWhiteSpace(manifestTitle))
                return FirstSentenceOneLine(manifestTitle, 40);
            switch (argName)
            {
                case "name": return translate("Name");
                case "id": return translate("Task or item");
                case "timeout": return translate("Timeout");
                case "enabled": return translate("Enabled");
                case "sound": return translate("Play sound");
                case "stop": return translate("Stop (broadcast)");
                case "level": return translate("Level");
                case "delta": return translate("Change");
                case "mute": return translate("Mute");
                case "stream": return translate("Stream");
                case "action": return translate("Action");
                case "to": return translate("To layout");
                case "from": return translate("From layout");
                case "symbols": return translate("Convert symbols");
                case "new": return translate("New note");
                case "paused": return translate("Pause");
                case "system": return translate("Keep system awake");
                case "screen": return translate("Keep screen on");
                case "page": return translate("Settings page");
                default:
                    string plain = argName.Replace('-', ' ').Trim();
                    return plain.Length == 0 ? argName : char.ToUpperInvariant(plain[0]) + plain.Substring(1);
            }
        }

        /// <summary>Whether C2 asks the controller's person before sending <paramref name="verb"/> (rule 14 / 25).</summary>
        public static bool RequiresControllerConfirmation(RemoteTargetVerb verb)
            => (verb.Risk != "safe" && verb.Risk != "reads-user-data") || verb.Confirm == RemoteControl.ConfirmDevice;

        /// <summary>Whether the controller's send confirmation is marked dangerous.</summary>
        public static bool IsDangerousControllerConfirmation(RemoteTargetVerb verb)
            => verb.Risk == RemoteControl.DevicePowerClass || verb.Risk == "leaves-machine" || verb.Confirm == RemoteControl.ConfirmDevice;

        /// <summary>A program's name for a person (`DEVICE-EXCHANGE` item CX): never translated; an unknown value shown raw.</summary>
        public static string ProgramName(string product)
        {
            switch (product)
            {
                case "fms-android": return "FastMediaSorter";
                case "fms-wear": return "FastMediaSorter";
                case "fms-windows": return "Fast Media Sorter & Sharing for Windows";
                case "fms-web": return "FastMediaSorter for Web";
                case "streamsplayer-windows":
                case "streamsplayer-android":
                case "streamsplayer-wear": return "StreamsPlayer";
                case "cyrflip-windows": return "CyrFlip";
                case "filedo-windows": return "FileDO Commander";
                default:
                    string raw = RemoteCommandsLog.Clean(product, 40);
                    return raw == "?" ? "" : raw;
            }
        }

        /// <summary>
        /// A controller's name as the window and the prompt show it: one line, no control or format character - the
        /// bidi overrides and marks included, which could reorder the words around it - at most 40 characters.
        /// </summary>
        public static string CleanName(string? name) => RemoteCommandsLog.Clean(name, ExchangeClient.MaxDeviceNameChars);

        private static string StripTrailingShortId(string device)
        {
            int idOpen = device.LastIndexOf(" (", StringComparison.Ordinal);
            if (idOpen <= 0 || !device.EndsWith(")", StringComparison.Ordinal)) return device;
            string token = device.Substring(idOpen + 2, device.Length - idOpen - 3);
            // Never strip a known program-name suffix (e.g. " (CyrFlip)") when no trailing short-id token is present.
            if (string.Equals(token, ExchangeDeviceName.ShortProgramName, StringComparison.OrdinalIgnoreCase))
                return device;
            return IsShortIdToken(token) ? device.Substring(0, idOpen) : device;
        }

        private static bool IsShortIdToken(string token)
        {
            if (token.Length == 0 || token.Length > 8) return false;
            if (token == "?") return true;
            for (int i = 0; i < token.Length; i++)
            {
                char c = token[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) return false;
            }
            return true;
        }

        private static string ExtractProduct(string[] parts, int startIndex)
        {
            for (int i = startIndex; i < parts.Length; i++)
            {
                if (parts[i].StartsWith("product=", StringComparison.Ordinal))
                    return ProgramName(parts[i].Substring("product=".Length));
            }
            return "";
        }

        private static string FormatLogDevice(string device, string program)
            => program.Length > 0 ? device + " - " + program : device;

        /// <summary>
        /// The T5 line of one line of the log (`WINDOW.md` section 4 T5): <c>{time} {deviceName} - {verb summary}: {outcome}</c>,
        /// the outcome in the words of section 6. A box that did not open shows its clear sender marked unverified. A line
        /// of another shape is shown as it is.
        /// </summary>
        public static string Display(string line, Func<string, string> translate)
        {
            string[] parts = line.Split(new[] { " | " }, StringSplitOptions.None);
            if (parts.Length < 2) return line;
            string time = parts[0];
            if (DateTime.TryParseExact(parts[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at))
                time = at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            if (parts[1].StartsWith("sealed-failed", StringComparison.Ordinal))
            {
                string from = parts.Length > 2 ? parts[2] : "";
                if (from.StartsWith("from ", StringComparison.Ordinal)) from = from.Substring(5);
                int mark = from.IndexOf(" (unverified)", StringComparison.Ordinal);
                if (mark >= 0) from = from.Substring(0, mark);
                return time + " " + from + " (" + translate("unverified") + ") - ?: " + translate("could not be opened");
            }
            if (parts[1] == "new-device" && parts.Length >= 4)
            {
                string who = FormatLogDevice(StripTrailingShortId(parts[2]), ExtractProduct(parts, 4));
                return time + " " + Localization.Format(translate, "{0} got the access set for new devices: {1}.", who,
                    string.Join(", ", parts[3].Split(',').Select(c => translate(ClassCaption(c)))));
            }
            if (parts.Length < 5) return line;
            string device = FormatLogDevice(StripTrailingShortId(parts[1]), ExtractProduct(parts, 5));
            string verb = parts[2];
            string summary = HasSummary(verb) ? translate(VerbSummary(verb)) : verb;
            string outcome = OutcomeKey(parts[4], out bool known);
            return time + " " + device + " - " + summary + ": " + (known ? translate(outcome) : outcome);
        }

        /// <summary>The T5 lines, newest first.</summary>
        public static List<string> Recent(IReadOnlyList<string> oldestFirst, Func<string, string> translate)
            => oldestFirst.Reverse().Select(l => Display(l, translate)).ToList();

        /// <summary>
        /// Formats a C3 sent-command line (<c>WINDOW.md</c> 0.20 section 4 C3): same shape as T5, using
        /// controller-side captions so <c>quit</c>/<c>show</c> never read "Close CyrFlip" / "Open the settings".
        /// </summary>
        public static string DisplaySent(string line, Func<string, string> translate)
        {
            string[] parts = line.Split(new[] { " | " }, StringSplitOptions.None);
            if (parts.Length < 5) return Display(line, translate);
            string time = parts[0];
            if (DateTime.TryParseExact(parts[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at))
                time = at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            string device = FormatLogDevice(StripTrailingShortId(parts[1]), ExtractProduct(parts, 5));
            string verb = parts[2];
            string? neutral = ControllerSummaryKey(verb);
            string summary = StandardizedControllerCaption(verb, translate)
                ?? (neutral != null ? translate(neutral) : null)
                ?? (HasSummary(verb) ? translate(VerbSummary(verb)) : verb);
            string outcome = OutcomeKey(parts[4], out bool known);
            return time + " " + device + " - " + summary + ": " + (known ? translate(outcome) : outcome);
        }

        /// <summary>The verbs of a manifest another device may ask, in the manifest's order (T4).</summary>
        public static List<AppCommandSpec> RemoteVerbs(AppCommandManifest manifest)
            => manifest.Commands.Where(c => c.RemoteConfirm != null).ToList();

        /// <summary>T4's rows under one heading per class, classes in the fixed order, verbs in the manifest's order.</summary>
        public static List<IGrouping<string, AppCommandSpec>> RemoteVerbsByClass(AppCommandManifest manifest)
            => RemoteVerbs(manifest).GroupBy(c => c.Risk, StringComparer.Ordinal)
                .OrderBy(g => RemoteControl.Classes.ToList().IndexOf(g.Key)).ToList();

        /// <summary>The state line of T1, also shown under the view switch of "Control others".</summary>
        public static string ThisDeviceStateLine(RemoteThisDeviceState state)
        {
            switch (state)
            {
                case RemoteThisDeviceState.Off: return "Off. Commands from other devices are not accepted.";
                case RemoteThisDeviceState.NoServer: return "No connected exchange server carries commands.";
                case RemoteThisDeviceState.SignIn: return "Sign in to this account again to accept commands.";
                case RemoteThisDeviceState.SessionReplaced: return "This device is connected from another copy of the program. Close the other copy to restore the connection here.";
                case RemoteThisDeviceState.Offline: return "On. The exchange server cannot be reached right now.";
                default: return "On. The devices you allow can send commands now.";
            }
        }

        /// <summary>C1 when this PC has no exchange account in use at all: say where to sign in first.</summary>
        public const string NoAccountLine = "Sign in to an exchange server first, on the Exchange server page of the settings.";

        /// <summary>
        /// Presence text of a device in External control (<c>WINDOW.md</c> 0.22 section 4 T3/C1 and section 6, case W19;
        /// <c>DEVICE-EXCHANGE</c> 1.34 item HN): online, else <c>offline-since</c> for a device that declares
        /// <c>command-v1</c> (C1 and target-capable T3 rows) or <c>last-seen</c> for an offline controller-only device in T3.
        /// Reads <c>lastSeen</c> only and returns empty when absent.
        /// </summary>
        public static string Presence(bool online, long lastSeenUtcTicks, bool commandCapable, Func<string, string> translate, CultureInfo? culture = null)
        {
            if (online) return translate("Online");
            if (lastSeenUtcTicks <= 0) return "";
            string when = new DateTime(lastSeenUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("g", culture ?? CultureInfo.CurrentCulture);
            return commandCapable
                ? Localization.Format(translate, "Offline since {0}", when)
                : Localization.Format(translate, "Last seen {0}", when);
        }

        /// <summary>The risk classes in which <paramref name="manifest"/> has a remote verb, in the fixed order of section 4 T3.</summary>
        public static List<string> ShownClasses(AppCommandManifest manifest)
        {
            var risks = new HashSet<string>(RemoteVerbs(manifest).Select(c => c.Risk), StringComparer.Ordinal);
            return RemoteControl.Classes.Where(risks.Contains).ToList();
        }
    }
}
