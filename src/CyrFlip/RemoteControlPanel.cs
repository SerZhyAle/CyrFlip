using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CyrFlip
{
    internal enum PanelItemKind
    {
        Button,
        FormTrigger,
        VolumeSlider,
        BrightnessSlider,
    }

    internal sealed class PanelItem
    {
        public PanelItemKind Kind { get; set; }
        public RemoteTargetVerb Verb { get; set; } = null!;
        public string Caption { get; set; } = "";
        public string ActionKey { get; set; } = "";
        public Dictionary<string, string>? FixedArgs { get; set; }
        public int SliderValue { get; set; }
        public bool IsFallbackSummary { get; set; }
    }

    internal sealed class PanelGroup
    {
        public string Id { get; set; } = "";
        public string Heading { get; set; } = "";
        public List<PanelItem> Items { get; } = new List<PanelItem>();
        public string? ActiveListVerb { get; set; }
    }

    internal sealed class PanelModel
    {
        public List<PanelGroup> Groups { get; } = new List<PanelGroup>();
        public List<PanelItem> Disallowed { get; } = new List<PanelItem>();
    }

    internal sealed class PanelRowAction
    {
        public RemoteTargetVerb Verb { get; set; } = null!;
        public string Caption { get; set; } = "";
        public Dictionary<string, string> Args { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    internal sealed class PanelListRow
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public List<PanelRowAction> Actions { get; } = new List<PanelRowAction>();
    }

    internal sealed class PanelConfirmation
    {
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public bool IsDangerous { get; set; }
    }

    /// <summary>
    /// Pure C1/C2 panel model for <c>REMOTE-CONTROL</c> 0.20 (<c>WINDOW.md</c> section 4 C1/C2):
    /// intent-grouped one-press commands, sliders, inline argument forms, list-row actions,
    /// disabled <c>not-allowed-there</c> commands, C1 state formatting, and high-risk confirmation copy.
    /// </summary>
    internal static class RemoteControlPanel
    {
        public const string GroupSound = "g-sound";
        public const string GroupScreen = "g-screen";
        public const string GroupPower = "g-power";
        public const string GroupFind = "g-find";
        public const string GroupProgram = "program";
        public const string GroupBroadcasts = "g-broadcasts";
        public const string GroupShares = "g-shares";
        public const string GroupSchedule = "g-schedule";
        public const string GroupTerminal = "g-terminal";

        private static readonly string[] GroupOrder =
        {
            GroupSound, GroupScreen, GroupPower, GroupFind, GroupProgram,
            GroupBroadcasts, GroupShares, GroupSchedule, GroupTerminal,
        };

        private static readonly HashSet<string> OmittedVerbs = new HashSet<string>(StringComparer.Ordinal)
        {
            "commands", "version", "status", "exchange status", "device status", "device volume-get",
        };

        private static readonly HashSet<string> RowActionVerbs = new HashSet<string>(StringComparer.Ordinal)
        {
            "broadcast stop", "share remove", "schedule run", "schedule remove",
        };

        private static readonly HashSet<string> OnePressVerbs = new HashSet<string>(StringComparer.Ordinal)
        {
            "device lock", "device screen-off", "device sleep", "device hibernate", "device restart",
            "device shutdown", "device power-cancel", "device ask-cancel", "device ring", "device screenshot",
            "show", "quit", "broadcast list", "share list", "schedule list", "schedule history", "resource list",
        };

        private static readonly Dictionary<string, int> PowerSortOrder = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["device power-cancel"] = 0,
            ["device lock"] = 1,
            ["device sleep"] = 2,
            ["device hibernate"] = 3,
            ["device restart"] = 4,
            ["device shutdown"] = 5,
        };

        public static string GroupIdOf(string verbName)
        {
            switch (verbName)
            {
                case "device media-control":
                case "device volume-set":
                case "device volume-get":
                    return GroupSound;
                case "device brightness-set":
                case "device screen-off":
                case "device keep-awake":
                case "device flashlight":
                    return GroupScreen;
                case "device power-cancel":
                case "device lock":
                case "device sleep":
                case "device hibernate":
                case "device restart":
                case "device shutdown":
                    return GroupPower;
                case "device ring":
                case "device notify":
                case "device ask":
                case "device ask-cancel":
                case "device screenshot":
                case "device dnd-set":
                    return GroupFind;
                case "broadcast list":
                case "broadcast stop":
                    return GroupBroadcasts;
                case "share list":
                case "share add":
                case "share remove":
                    return GroupShares;
                case "schedule list":
                case "schedule history":
                case "schedule add":
                case "schedule run":
                case "schedule remove":
                    return GroupSchedule;
                case "device exec":
                    return GroupTerminal;
                default:
                    return GroupProgram;
            }
        }

        public static string GroupHeading(string groupId, RemoteController.RemoteTargetDevice device, Func<string, string> translate)
        {
            switch (groupId)
            {
                case GroupSound: return translate("Sound");
                case GroupScreen: return translate("Screen");
                case GroupPower: return translate("Power");
                case GroupFind: return translate("Find and notify");
                case GroupBroadcasts: return translate("Broadcasts");
                case GroupShares: return translate("Shared folders");
                case GroupSchedule: return translate("Schedule");
                case GroupTerminal: return translate("Terminal");
                default:
                    string program = RemoteControlWords.ProgramName(device.Product);
                    if (program.Length > 0) return program;
                    string clean = RemoteControlWords.CleanName(device.Name);
                    return clean.Length > 0 ? clean : translate("Device");
            }
        }

        public static PanelModel BuildPanel(RemoteController.RemoteTargetDevice device, bool powerCountdownActive, Func<string, string> translate)
            => BuildPanel(device, powerCountdownActive, activeAskQuestionId: null, translate);

        public static PanelModel BuildPanel(RemoteController.RemoteTargetDevice device, bool powerCountdownActive,
            string? activeAskQuestionId, Func<string, string> translate)
        {
            var model = new PanelModel();
            var buckets = new Dictionary<string, List<PanelItem>>(StringComparer.Ordinal);
            foreach (string g in GroupOrder) buckets[g] = new List<PanelItem>();

            foreach (RemoteTargetVerb verb in device.Verbs)
            {
                if (OmittedVerbs.Contains(verb.Name)) continue;
                if (verb.Name == "device power-cancel" && !powerCountdownActive) continue;
                if (verb.Name == "device ask-cancel" && string.IsNullOrEmpty(activeAskQuestionId)) continue;

                if (string.Equals(verb.RemoteAccess, RemoteControl.ConsentNone, StringComparison.Ordinal))
                {
                    model.Disallowed.Add(DisallowedItemOf(verb, translate));
                    continue;
                }

                if (RowActionVerbs.Contains(verb.Name)) continue;

                string groupId = GroupIdOf(verb.Name);
                List<PanelItem> items = buckets[groupId];

                if (verb.Name == "device ask-cancel")
                {
                    items.Add(new PanelItem
                    {
                        Kind = PanelItemKind.Button,
                        Verb = verb,
                        Caption = RemoteControlWords.ControllerVerbLine(verb, translate),
                        ActionKey = "device ask-cancel",
                        FixedArgs = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["question-id"] = activeAskQuestionId!,
                        },
                    });
                    continue;
                }

                if (verb.Name == "device media-control")
                {
                    AddMediaButtons(items, verb, translate);
                    continue;
                }
                if (verb.Name == "device volume-set")
                {
                    items.Add(new PanelItem
                    {
                        Kind = PanelItemKind.VolumeSlider,
                        Verb = verb,
                        Caption = translate("Volume"),
                        ActionKey = "device volume-set",
                        SliderValue = ClampPercent(device.VolumePercent ?? 50),
                    });
                    bool nextMute = !(device.VolumeMuted ?? false);
                    items.Add(new PanelItem
                    {
                        Kind = PanelItemKind.Button,
                        Verb = verb,
                        Caption = translate("Mute"),
                        ActionKey = "device volume-set.mute",
                        FixedArgs = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["mute"] = nextMute ? "true" : "false",
                        },
                    });
                    continue;
                }
                if (verb.Name == "device brightness-set")
                {
                    items.Add(new PanelItem
                    {
                        Kind = PanelItemKind.BrightnessSlider,
                        Verb = verb,
                        Caption = translate("Brightness"),
                        ActionKey = "device brightness-set",
                        SliderValue = ClampPercent(device.BrightnessPercent ?? 70),
                    });
                    continue;
                }

                string caption = RemoteControlWords.ControllerVerbLine(verb, translate);
                bool hasStandardOrTitle = RemoteControlWords.StandardizedControllerCaption(verb.Name, translate) != null
                    || !string.IsNullOrWhiteSpace(verb.RemoteTitle);
                bool opensForm = !OnePressVerbs.Contains(verb.Name) && verb.Args.Any(a => a.Required);
                items.Add(new PanelItem
                {
                    Kind = opensForm ? PanelItemKind.FormTrigger : PanelItemKind.Button,
                    Verb = verb,
                    Caption = opensForm ? caption + ".." : caption,
                    ActionKey = verb.Name,
                    IsFallbackSummary = !hasStandardOrTitle,
                });
            }

            foreach (string groupId in GroupOrder)
            {
                List<PanelItem> items = buckets[groupId];
                if (items.Count == 0) continue;

                if (groupId == GroupPower)
                {
                    items = items
                        .OrderBy(i => PowerSortOrder.TryGetValue(i.Verb.Name, out int rank) ? rank : 99)
                        .ToList();
                }
                else if (groupId == GroupFind)
                {
                    items = items
                        .Where(i => i.Verb.Name == "device ask-cancel")
                        .Concat(items.Where(i => i.Verb.Name != "device ask-cancel"))
                        .ToList();
                }
                else if (groupId == GroupProgram)
                {
                    items = items
                        .Where(i => !i.IsFallbackSummary)
                        .Concat(items.Where(i => i.IsFallbackSummary))
                        .ToList();
                }

                var group = new PanelGroup
                {
                    Id = groupId,
                    Heading = GroupHeading(groupId, device, translate),
                    ActiveListVerb = ListVerbOfGroup(groupId),
                };
                group.Items.AddRange(items);
                model.Groups.Add(group);
            }
            return model;
        }

        private static PanelItem DisallowedItemOf(RemoteTargetVerb verb, Func<string, string> translate)
        {
            string caption;
            if (verb.Name == "device media-control")
                caption = string.Join(", ", translate("Previous"), translate("Pause"), translate("Next (media)"), translate("Stop (media)"));
            else if (verb.Name == "device volume-set")
                caption = translate("Volume") + ", " + translate("Mute");
            else if (verb.Name == "device brightness-set")
                caption = translate("Brightness");
            else
            {
                caption = RemoteControlWords.ControllerVerbLine(verb, translate);
                if (!OnePressVerbs.Contains(verb.Name) && verb.Args.Any(a => a.Required))
                    caption += "..";
            }
            return new PanelItem
            {
                Kind = PanelItemKind.Button,
                Verb = verb,
                Caption = caption,
                ActionKey = "disallowed." + verb.Name,
            };
        }

        private static void AddMediaButtons(List<PanelItem> items, RemoteTargetVerb verb, Func<string, string> translate)
        {
            (string Key, string Action)[] buttons =
            {
                ("Previous", "previous"),
                ("Pause", "play-pause"),
                ("Next (media)", "next"),
                ("Stop (media)", "stop"),
            };
            foreach ((string key, string action) in buttons)
            {
                items.Add(new PanelItem
                {
                    Kind = PanelItemKind.Button,
                    Verb = verb,
                    Caption = translate(key),
                    ActionKey = "device media-control." + action,
                    FixedArgs = new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = action },
                });
            }
        }

        private static string? ListVerbOfGroup(string groupId)
        {
            switch (groupId)
            {
                case GroupBroadcasts: return "broadcast list";
                case GroupShares: return "share list";
                case GroupSchedule: return "schedule list";
                default: return null;
            }
        }

        /// <summary>Sorts C1 targets with reachable (online) devices first and unreachable (offline) devices last.</summary>
        public static List<RemoteTargetRowView> SortTargets(IEnumerable<RemoteTargetRowView> targets)
            => targets.OrderByDescending(t => t.Device.Online).ToList();

        /// <summary>
        /// C1 state line filled from <c>status</c>, <c>exchange status</c>, and <c>device status</c>
        /// (<c>WINDOW.md</c> 0.23 section 4 C1); omitted/refused parts are left out cleanly.
        /// </summary>
        public static string FormatStateLine(RemoteController.RemoteTargetDevice device, Func<string, string> translate)
        {
            var parts = new List<string>();
            if (device.StatusData != null)
            {
                bool listens = device.StatusData.TryGetValue("remoteCommands", out object? on) && on is bool b && b;
                parts.Add(translate(listens ? "Running; commands on" : "Running; commands off"));
            }
            if (device.DeviceStatusData != null)
            {
                if (TryInt(device.DeviceStatusData, "batteryPercent", out int battery) && battery >= 0 && battery <= 100)
                    parts.Add(Localization.Format(translate, "Battery {0}%", battery.ToString(CultureInfo.InvariantCulture)));
                if (TryBool(device.DeviceStatusData, "locked", out bool locked) && locked)
                    parts.Add(translate("Locked"));
                else if (TryBool(device.DeviceStatusData, "screenOn", out bool screenOn))
                    parts.Add(translate(screenOn ? "Screen on" : "Screen off"));
                if (TryBool(device.DeviceStatusData, "muted", out bool muted) && muted)
                    parts.Add(translate("Muted"));
                else if (TryInt(device.DeviceStatusData, "volume", out int vol) && vol >= 0 && vol <= 100)
                    parts.Add(Localization.Format(translate, "Volume {0}%", vol.ToString(CultureInfo.InvariantCulture)));
            }
            if (device.ExchangeStatusData != null
                && device.ExchangeStatusData.TryGetValue("connected", out object? connObj)
                && connObj is bool isConnected && isConnected
                && device.ExchangeStatusData.TryGetValue("server", out object? srv)
                && srv is string serverText)
            {
                string host = ExtractExchangeHost(serverText);
                if (host.Length > 0)
                {
                    string connectedText = Localization.Format(translate, "connected to {0}", host);
                    if (parts.Count == 0 && connectedText.Length > 0)
                        connectedText = char.ToUpper(connectedText[0], CultureInfo.CurrentCulture) + connectedText.Substring(1);
                    parts.Add(connectedText);
                }
            }
            return string.Join(" - ", parts);
        }

        internal static string ExtractExchangeHost(string serverText)
        {
            if (string.IsNullOrWhiteSpace(serverText)) return "";
            string s = serverText.Trim();
            if (s.StartsWith("[", StringComparison.Ordinal))
            {
                int closeIdx = s.IndexOf(']');
                return closeIdx > 1 ? s.Substring(1, closeIdx - 1).Trim() : "";
            }
            int firstColon = s.IndexOf(':');
            if (firstColon < 0) return s;
            int lastColon = s.LastIndexOf(':');
            return firstColon == lastColon ? s.Substring(0, firstColon).Trim() : s;
        }

        public static List<PanelListRow> ParseListRows(string listVerb, Dictionary<string, object>? data,
            IReadOnlyList<RemoteTargetVerb> targetVerbs, Func<string, string> translate)
        {
            var rows = new List<PanelListRow>();
            if (data == null) return rows;
            object[]? items = FindArray(data);
            if (items == null) return rows;

            foreach (object entry in items)
            {
                string id = "";
                string label = "";
                if (entry is string plain)
                {
                    id = plain;
                    label = plain;
                }
                else if (entry is Dictionary<string, object> map)
                {
                    id = FirstString(map, "id", "name", "shareId", "taskId", "broadcastId", "key");
                    label = FirstString(map, "title", "name", "label", "folder", "path", "source", "summary");
                    if (label.Length == 0) label = id;
                    if (id.Length == 0) id = label;
                }
                if (id.Length == 0 && label.Length == 0) continue;

                var row = new PanelListRow { Id = id, Label = RemoteControlWords.FirstSentenceOneLine(label, 80) };
                AddRowActions(row, listVerb, id, targetVerbs, translate);
                rows.Add(row);
            }
            return rows;
        }

        private static void AddRowActions(PanelListRow row, string listVerb, string id,
            IReadOnlyList<RemoteTargetVerb> targetVerbs, Func<string, string> translate)
        {
            void TryAdd(string verbName, string captionKey, string defaultArg)
            {
                RemoteTargetVerb? verb = targetVerbs.FirstOrDefault(v => string.Equals(v.Name, verbName, StringComparison.Ordinal));
                if (verb == null || string.Equals(verb.RemoteAccess, RemoteControl.ConsentNone, StringComparison.Ordinal)) return;
                string argName = verb.Args.FirstOrDefault(a => a.Required)?.Name ?? defaultArg;
                row.Actions.Add(new PanelRowAction
                {
                    Verb = verb,
                    Caption = translate(captionKey),
                    Args = new Dictionary<string, string>(StringComparer.Ordinal) { [argName] = id },
                });
            }

            switch (listVerb)
            {
                case "broadcast list":
                    TryAdd("broadcast stop", "Stop (broadcast)", "id");
                    break;
                case "share list":
                    TryAdd("share remove", "Stop sharing", "name");
                    break;
                case "schedule list":
                    TryAdd("schedule run", "Run now", "id");
                    TryAdd("schedule remove", "Remove", "id");
                    break;
            }
        }

        /// <summary>Visible C2 form arguments for <paramref name="verb"/>: hides auto-generated <c>question-id</c> on <c>device ask</c>.</summary>
        public static List<RemoteTargetArg> FormArgsOf(RemoteTargetVerb verb)
        {
            if (verb == null) return new List<RemoteTargetArg>();
            if (!string.Equals(verb.Name, "device ask", StringComparison.Ordinal))
                return verb.Args.ToList();
            return verb.Args.Where(a => !string.Equals(a.Name, "question-id", StringComparison.Ordinal)).ToList();
        }

        /// <summary>
        /// Validates and prepares form arguments before sending (<c>REMOTE-CONTROL</c> 0.24/0.25 rule 30):
        /// for <c>device ask</c>, enforces question length (1..200), 2..4 distinct non-empty options (1..40 chars each),
        /// optional <c>timeout-seconds</c> (10..3600), and fills <c>question-id</c> automatically when absent.
        /// </summary>
        public static bool PrepareFormArgs(RemoteTargetVerb verb, Dictionary<string, string> rawValues, Func<string, string> translate,
            out Dictionary<string, string> prepared, out string? errorMessage)
        {
            prepared = new Dictionary<string, string>(StringComparer.Ordinal);
            errorMessage = null;
            foreach (KeyValuePair<string, string> pair in rawValues)
                if (!string.IsNullOrEmpty(pair.Value)) prepared[pair.Key] = pair.Value;

            if (!string.Equals(verb.Name, "device ask", StringComparison.Ordinal))
                return true;

            string question = prepared.TryGetValue("question", out string? rawQuestion) ? rawQuestion.Trim() : "";
            if (question.Length == 0 || question.Length > 200)
            {
                errorMessage = translate("Enter a question (1 to 200 characters).");
                return false;
            }
            prepared["question"] = question;

            string rawOptions = prepared.TryGetValue("options", out string? optsText) ? optsText : "";
            string[] options = RemoteController.ParseStringArray(rawOptions);
            var distinct = new HashSet<string>(options, StringComparer.Ordinal);
            if (options.Length < 2 || options.Length > 4 || distinct.Count != options.Length || options.Any(o => o.Length > 40))
            {
                errorMessage = translate("Enter 2 to 4 distinct answers (up to 40 characters each).");
                return false;
            }
            prepared["options"] = string.Join("\n", options);

            if (prepared.TryGetValue("timeout-seconds", out string? rawTimeout) && rawTimeout.Trim().Length > 0)
            {
                if (!int.TryParse(rawTimeout.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int secs)
                    || secs < RemoteControl.MinAskTimeoutSeconds || secs > RemoteControl.MaxAskTimeoutSeconds)
                {
                    errorMessage = translate("Wait time must be between 10 and 3600 seconds.");
                    return false;
                }
                prepared["timeout-seconds"] = secs.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                prepared.Remove("timeout-seconds");
            }

            if (!prepared.TryGetValue("question-id", out string? qid) || !RemoteControl.IsRequestId(qid))
                prepared["question-id"] = "q-" + Guid.NewGuid().ToString("N").Substring(0, 12);

            return true;
        }

        /// <summary>Whether a panel button stays enabled while its group is waiting (out-of-band cancel verbs).</summary>
        public static bool IsOutOfBandCancelVerb(string verbName)
            => string.Equals(verbName, "device power-cancel", StringComparison.Ordinal)
               || string.Equals(verbName, "device ask-cancel", StringComparison.Ordinal);

        /// <summary>
        /// Formats a target answer under its group (<c>WINDOW.md</c> 0.20 section 4 C2):
        /// outcome words or GE refusal + next step or readable data; never the target's raw <c>message</c>.
        /// </summary>
        public static string FormatAnswer(RemoteTargetAnswer answer, Func<string, string> translate)
        {
            if (answer.TimedOut || answer.Reason == "timeout") return translate("no answer in time");
            string outcome = RemoteControlWords.OutcomeKey(answer.Outcome, out bool known);
            string word = known ? translate(outcome) : outcome;
            if (answer.Status == "refused")
            {
                if (answer.Reason == RemoteControl.NotPermitted) return word + " - " + translate("Turn on listening on that device");
                if (answer.Reason == RemoteControl.Declined) return word + " - " + translate("Confirm on that device");
                return word;
            }
            if ((answer.Status == "done" || answer.Status == "accepted") && answer.Data != null && answer.Data.Count > 0)
            {
                if (answer.Verb == "device ask"
                    && answer.Data.TryGetValue("answer", out object? rawChoice)
                    && rawChoice is string chosen && chosen.Length > 0)
                {
                    return word + " - " + chosen;
                }
                if (answer.Verb == "device screenshot"
                    && answer.Data.TryGetValue("path", out object? rawPath)
                    && rawPath is string path && path.Length > 0)
                {
                    return Localization.Format(translate, "Saved on that device: {0}", path);
                }
                if (answer.Verb == "device exec"
                    && answer.Data.TryGetValue("output", out object? rawOut)
                    && rawOut is string output)
                {
                    string oneLine = RemoteControlWords.FirstSentenceOneLine(output, 160);
                    return oneLine.Length > 0 ? word + " - " + oneLine : word;
                }
                return word + " - " + string.Join(", ", answer.Data.Take(6)
                    .Select(p => p.Key + ": " + Convert.ToString(p.Value, CultureInfo.InvariantCulture)));
            }
            return word;
        }

        /// <summary>
        /// Builds the controller-side confirmation copy (<c>WINDOW.md</c> 0.17/0.20 section 4 C2):
        /// <c>send-title-named</c>, controller class wording without "this device", and
        /// <c>send-restart-after-sign-in</c> when <c>device restart</c> carries <c>entry.remote.returns</c> <c>after-sign-in</c>.
        /// </summary>
        public static PanelConfirmation BuildConfirmation(RemoteTargetVerb verb, string actionCaption, string deviceName, Func<string, string> translate)
        {
            string cleanDevice = RemoteControlWords.CleanName(deviceName);
            string title = Localization.Format(translate, "{0}: {1}?", actionCaption, cleanDevice);
            var body = new List<string>
            {
                translate(RemoteControlWords.ControllerClassCaption(verb.Risk)),
            };
            if (verb.Confirm == RemoteControl.ConfirmDevice)
                body.Add(translate("Confirm on that device"));
            if (verb.Name == "device restart"
                && string.Equals(verb.RemoteReturns, "after-sign-in", StringComparison.Ordinal))
            {
                body.Add(translate("After the restart it is out of reach until somebody signs in on it."));
            }
            return new PanelConfirmation
            {
                Title = title,
                Body = string.Join("\n\n", body),
                IsDangerous = RemoteControlWords.IsDangerousControllerConfirmation(verb)
                    || verb.Risk == RemoteControl.RunsCodeClass,
            };
        }

        private static int ClampPercent(int value) => Math.Max(0, Math.Min(100, value));

        private static bool TryInt(Dictionary<string, object> data, string key, out int value)
        {
            value = 0;
            if (!data.TryGetValue(key, out object? raw) || raw == null) return false;
            if (raw is int i) { value = i; return true; }
            if (raw is long l && l >= int.MinValue && l <= int.MaxValue) { value = (int)l; return true; }
            return int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryBool(Dictionary<string, object> data, string key, out bool value)
        {
            value = false;
            if (!data.TryGetValue(key, out object? raw) || raw == null) return false;
            if (raw is bool b) { value = b; return true; }
            return bool.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), out value);
        }

        private static object[]? FindArray(Dictionary<string, object> data)
        {
            foreach (string key in new[] { "broadcasts", "shares", "schedules", "tasks", "items", "rows", "entries", "list" })
                if (data.TryGetValue(key, out object? val) && val is object[] arr) return arr;
            foreach (object val in data.Values)
                if (val is object[] arr) return arr;
            return null;
        }

        private static string FirstString(Dictionary<string, object> map, params string[] keys)
        {
            foreach (string key in keys)
                if (map.TryGetValue(key, out object? val) && val != null)
                {
                    string? s = Convert.ToString(val, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(s)) return s!.Trim();
                }
            return "";
        }
    }
}
