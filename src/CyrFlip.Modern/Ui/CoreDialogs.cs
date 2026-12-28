#if !NETFRAMEWORK
using System;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Sza.UiKit.Dialogs;
using Sza.UiKit.Model;
using CyrFlip.Modern.Host;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// Declarative <c>Sza.UiKit</c> builders for core, progress, notice, consent, and single-field dialogs.
    /// </summary>
    internal static class ConfirmDialogSpec
    {
        // buttonsKind: 0 = OK, 1 = OKCancel, 4 = YesNo (matches System.Windows.Forms.MessageBoxButtons)
        // iconKind: 16 = Error, 32 = Question, 48 = Warning, 64 = Information
        public static string Show(IntPtr ownerHandle, string language, string message, int buttonsKind, int iconKind, bool danger)
        {
            string T(string en) => Localization.Translate(language, en);
            var dialog = new QuestionDialog("confirm-dialog", "CyrFlip", message)
            {
                Severity = MapSeverity(iconKind),
            };

            switch (buttonsKind)
            {
                case 4: // YesNo
                    dialog.Answers = new[]
                    {
                        new DialogAnswer("no", T("No"), AnswerRole.Cancel)
                        {
                            Glyph = AppGlyphs.Cancel,
                            IsDefault = danger,
                        },
                        new DialogAnswer("yes", T("Yes"), danger ? AnswerRole.Destructive : AnswerRole.Affirmative)
                        {
                            Glyph = AppGlyphs.Confirm,
                            IsDefault = !danger,
                        },
                    };
                    break;
                case 1: // OKCancel
                    dialog.Answers = new[]
                    {
                        new DialogAnswer("cancel", T("Cancel"), AnswerRole.Cancel)
                        {
                            Glyph = AppGlyphs.Cancel,
                            IsDefault = danger,
                        },
                        new DialogAnswer("ok", T("OK"), danger ? AnswerRole.Destructive : AnswerRole.Affirmative)
                        {
                            Glyph = AppGlyphs.Confirm,
                            IsDefault = !danger,
                        },
                    };
                    break;
                default: // OK
                    dialog.Answers = new[]
                    {
                        new DialogAnswer("ok", T("OK"), AnswerRole.Cancel)
                        {
                            Glyph = AppGlyphs.Confirm,
                            IsDefault = true,
                        },
                    };
                    break;
            }

            KitBootstrap.Ensure(language: language);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.AnswerId ?? "";
        }

        public static bool ShowEqualChoice(IntPtr ownerHandle, string language, string message,
            string yesCaption, string notNowCaption)
        {
            var dialog = new QuestionDialog("remote-onboarding-dialog", "CyrFlip", message)
            {
                Severity = Tone.Info,
                Answers = new[]
                {
                    new DialogAnswer("not-now", notNowCaption, AnswerRole.Cancel)
                    {
                        Glyph = AppGlyphs.Cancel,
                        IsDefault = false,
                    },
                    new DialogAnswer("yes", yesCaption, AnswerRole.Other)
                    {
                        Glyph = AppGlyphs.Confirm,
                        IsDefault = false,
                    },
                },
            };

            KitBootstrap.Ensure(language: language);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.AnswerId == "yes";
        }

        public static bool ShowRemoteSend(IntPtr ownerHandle, string language, string title, string body, bool danger)
        {
            string T(string en) => Localization.Translate(language, en);
            var dialog = new QuestionDialog("remote-send-dialog", title, body)
            {
                Severity = danger ? Tone.Warning : Tone.Info,
                Answers = new[]
                {
                    new DialogAnswer("cancel", T("Cancel"), AnswerRole.Cancel)
                    {
                        Glyph = AppGlyphs.Cancel,
                        IsDefault = danger,
                    },
                    new DialogAnswer("send", T("Send"), danger ? AnswerRole.Destructive : AnswerRole.Affirmative)
                    {
                        Glyph = AppGlyphs.Run,
                        IsDefault = !danger,
                    },
                },
            };

            KitBootstrap.Ensure(language: language);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.AnswerId == "send";
        }

        public static bool ShowAlwaysAllow(IntPtr ownerHandle, string language, string title, string body)
        {
            string T(string en) => Localization.Translate(language, en);
            var dialog = new QuestionDialog("remote-always-dialog", title, body)
            {
                Severity = Tone.Warning,
                Answers = new[]
                {
                    new DialogAnswer("cancel", T("Cancel"), AnswerRole.Cancel)
                    {
                        Glyph = AppGlyphs.Cancel,
                        IsDefault = true,
                    },
                    new DialogAnswer("always", T("Always allow"), AnswerRole.Destructive)
                    {
                        Glyph = AppGlyphs.Confirm,
                        IsDefault = false,
                    },
                },
            };

            KitBootstrap.Ensure(language: language);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.AnswerId == "always";
        }

        public static string ShowFailure(IntPtr ownerHandle, string language, string message, bool canRetry, Action openLogFolder)
        {
            string T(string en) => Localization.Translate(language, en);
            var answers = new System.Collections.Generic.List<DialogAnswer>
            {
                new DialogAnswer("cancel", T("Close"), AnswerRole.Cancel)
                {
                    Glyph = AppGlyphs.Cancel,
                    IsDefault = !canRetry,
                },
                new DialogAnswer("logs", T("Open log folder"), AnswerRole.Other)
                {
                    Glyph = AppGlyphs.Folder,
                    OnPress = openLogFolder,
                },
            };
            if (canRetry)
            {
                answers.Add(new DialogAnswer("retry", T("Retry"), AnswerRole.Affirmative)
                {
                    Glyph = AppGlyphs.Refresh,
                    IsDefault = true,
                });
            }

            var dialog = new QuestionDialog("confirm-dialog", "CyrFlip", message)
            {
                Severity = Tone.Warning,
                Answers = answers.ToArray(),
            };

            KitBootstrap.Ensure(language: language);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.AnswerId ?? "";
        }

        private static Tone MapSeverity(int iconKind) => iconKind switch
        {
            16 => Tone.Danger,
            48 => Tone.Warning,
            64 => Tone.Info,
            32 => Tone.Info,
            _ => Tone.Neutral,
        };
    }

    internal static class BackupRestoreDialogSpec
    {
        public static string Show(IntPtr ownerHandle, string language, string backupDate)
        {
            QuestionDialog dialog = Build(language, backupDate);
            KitBootstrap.Ensure(language: language);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.AnswerId ?? "cancel";
        }

        internal static QuestionDialog Build(string language, string backupDate)
        {
            string T(string en) => Localization.Translate(language, en);
            string message = Localization.Format(T,
                "A settings backup from {0} was found. Restore it? Everything in it will be applied: shortcuts, the traffic-light targets, the quick-launch scenarios and all the other settings.",
                backupDate);

            return new QuestionDialog("backup-restore-dialog", "CyrFlip", message)
            {
                HelpSurface = "backup-restore-dialog",
                Width = DialogWidth.Medium,
                Severity = Tone.Info,
                Answers = new[]
                {
                    new DialogAnswer("cancel", T("Not now"), AnswerRole.Cancel)
                    {
                        Glyph = AppGlyphs.Cancel,
                        IsDefault = true,
                    },
                    new DialogAnswer("no", T("No - start fresh"), AnswerRole.Negative)
                    {
                        Glyph = AppGlyphs.Reset,
                    },
                    new DialogAnswer("yes", T("Restore"), AnswerRole.Affirmative)
                    {
                        Glyph = AppGlyphs.Confirm,
                    },
                },
            };
        }
    }

    internal static class BusyDialogSpec
    {
        public static void RunModal(IntPtr ownerHandle, string language, Task task, BusyJob? job)
        {
            string T(string en) => Localization.Translate(language, en);
            string defaultText = T("Please wait, CyrFlip is processing the data..");
            string cancellingText = T("Cancelling..");

            var dialog = new ProgressDialog("busy-dialog", "CyrFlip", async (sink, ct) =>
            {
                using CancellationTokenRegistration reg = ct.Register(() => job?.RequestCancel());
                while (!task.IsCompleted)
                {
                    if (job != null)
                    {
                        BusyView view = job.Snapshot();
                        string caption = view.Caption(defaultText, cancellingText);
                        double? fraction = view.Determinate && !view.CancelRequested ? view.Fraction : null;
                        sink.Report(fraction, caption);
                    }
                    await Task.WhenAny(task, Task.Delay(BusyDialog.PollMs)).ConfigureAwait(false);
                }
                job?.Finish();
                return job != null && job.CancelRequested
                    ? JobResult.Cancelled
                    : JobResult.Done("", null);
            })
            {
                Subject = defaultText,
                CanCancel = job?.Cancellable ?? false,
                CloseWhenDone = true,
            };

            KitBootstrap.Ensure(language: language);
            KitDialogs.Show(ownerHandle, dialog);
        }
    }

    internal sealed class SettingsLoadingNoticeView : IDisposable
    {
        private readonly string _text;
        private IDisposable? _handle;

        public SettingsLoadingNoticeView(string language)
        {
            _text = Localization.Translate(language, "Loading settings..");
            KitBootstrap.Ensure(language: language);
        }

        public string MessageText => _text;
        public bool IsDisposed { get; private set; }

        public void ShowCentered(Rectangle workArea)
        {
            if (IsDisposed) return;
            _handle?.Dispose();
            var anchor = new Rectangle(
                workArea.Left + workArea.Width / 2,
                workArea.Top + workArea.Height / 2,
                1, 1);
            _handle = KitNotices.Show(new NoticeSpec("settings-loading-notice", NoticeKind.Toast, () => _text)
            {
                Look = NoticeLook.Card,
                Tone = Tone.Info,
                Timeout = TimeSpan.Zero,
                Anchor = () => anchor,
            });
            KitBootstrap.FlushRender();
        }

        public void Close() => Dispose();

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            _handle?.Dispose();
            _handle = null;
        }
    }

    internal sealed class RemoteConsentNoticeView : IDisposable
    {
        private readonly string _language;
        private readonly RemoteConsentPending _pending;
        private readonly string _title;
        private readonly string _body;
        private readonly Action<bool> _onSettled;
        private IDisposable? _handle;
        private bool _settled;

        public RemoteConsentNoticeView(string language, RemoteConsentPending pending, string title, string body, Action<bool> onSettled)
        {
            _language = language;
            _pending = pending;
            _title = title;
            _body = body;
            _onSettled = onSettled;
            KitBootstrap.Ensure(language: language);
        }

        public bool IsDisposed { get; private set; }

        public void Show()
        {
            if (IsDisposed || _handle != null) return;
            string T(string en) => Localization.Translate(_language, en);

            TimeSpan remaining = _pending.DeadlineUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                Settle(false, fromDismiss: false);
                return;
            }

            var spec = new NoticeSpec("remote-consent-prompt", NoticeKind.Consent, () =>
            {
                int left = Math.Max(0, (int)Math.Ceiling((_pending.DeadlineUtc - DateTime.UtcNow).TotalSeconds));
                if (left == 0 && !_settled)
                    Settle(false, fromDismiss: false);
                string kindLine = Localization.Format(T, "Kind: {0}", T(RemoteControlWords.ClassCaption(_pending.Risk)));
                string countdownLine = Localization.Format(T,
                    "Answer within {0} s. Without an answer the command is not run.",
                    left.ToString(CultureInfo.InvariantCulture));
                return _title + Environment.NewLine + _body + Environment.NewLine + kindLine + Environment.NewLine + countdownLine;
            })
            {
                Tone = Tone.Warning,
                Timeout = remaining,
                Commands = new[]
                {
                    new KitCommand("remote-consent.decline", T("Decline"), _ =>
                    {
                        Settle(false, fromDismiss: false);
                        return Task.CompletedTask;
                    }) { Rank = CommandRank.Primary },
                    new KitCommand("remote-consent.allow", T("Allow"), _ =>
                    {
                        Settle(true, fromDismiss: false);
                        return Task.CompletedTask;
                    }),
                },
            };

            _handle = KitNotices.Show(spec);
        }

        public void Dismiss()
        {
            _settled = true;
            Dispose();
        }

        private void Settle(bool allowed, bool fromDismiss)
        {
            if (_settled) return;
            _settled = true;
            if (!fromDismiss)
                _onSettled(allowed);
            Dispose();
        }

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            _handle?.Dispose();
            _handle = null;
        }
    }

    internal sealed class RemotePowerCountdownNoticeView : IDisposable
    {
        private readonly string _language;
        private readonly RemotePowerWords _words;
        private readonly Action _onCancel;
        private IDisposable? _handle;

        public RemotePowerCountdownNoticeView(string language, RemotePowerWords words, Action onCancel)
        {
            _language = language;
            _words = words;
            _onCancel = onCancel;
            KitBootstrap.Ensure(language: language);
        }

        public bool IsDisposed { get; private set; }

        public void Show()
        {
            if (IsDisposed || _handle != null) return;
            string T(string en) => Localization.Translate(_language, en);

            TimeSpan remaining = _words.EndsAtUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero) remaining = TimeSpan.FromSeconds(1);

            var spec = new NoticeSpec("remote-power-countdown", NoticeKind.Consent, () =>
            {
                int left = Math.Max(0, (int)Math.Ceiling((_words.EndsAtUtc - DateTime.UtcNow).TotalSeconds));
                string titleLine = Localization.Format(T, "{0} asks to {1}", _words.RequesterName, T(_words.ActionWord));
                string countdownLine = Localization.Format(T, "Runs in {0} s. Cancel to stop it.",
                    left.ToString(CultureInfo.InvariantCulture));
                return titleLine + Environment.NewLine + countdownLine;
            })
            {
                Tone = Tone.Warning,
                Timeout = remaining + TimeSpan.FromSeconds(1),
                Commands = new[]
                {
                    new KitCommand("remote-power.cancel", T("Cancel"), _ =>
                    {
                        _onCancel();
                        Dispose();
                        return Task.CompletedTask;
                    }) { Rank = CommandRank.Primary },
                },
            };

            _handle = KitNotices.Show(spec);
        }

        public void Dismiss() => Dispose();

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            _handle?.Dispose();
            _handle = null;
        }
    }

    internal sealed class CircleActionNoticeView : IDisposable
    {
        private readonly string _noticeId;
        private readonly string _message;
        private readonly string _actionId;
        private readonly string _actionCaption;
        private readonly Action _onAction;
        private IDisposable? _handle;
        private bool _invoked;

        public CircleActionNoticeView(string language, string noticeId, string message, string actionId, string actionCaption, Action onAction)
        {
            _noticeId = string.IsNullOrWhiteSpace(noticeId) ? "circle-action-notice" : noticeId;
            _message = message ?? "";
            _actionId = string.IsNullOrWhiteSpace(actionId) ? "notice-action" : actionId;
            _actionCaption = actionCaption ?? "";
            _onAction = onAction ?? throw new ArgumentNullException(nameof(onAction));
            KitBootstrap.Ensure(language: language);
        }

        public bool IsDisposed { get; private set; }

        public void Show()
        {
            if (IsDisposed || _handle != null) return;
            var spec = new NoticeSpec(_noticeId, NoticeKind.Consent, () => _message)
            {
                Tone = Tone.Info,
                Timeout = TimeSpan.FromSeconds(15),
                Commands = new[]
                {
                    new KitCommand(_actionId, _actionCaption, _ =>
                    {
                        if (!_invoked)
                        {
                            _invoked = true;
                            Dispose();
                            _onAction();
                        }
                        return Task.CompletedTask;
                    }),
                },
            };
            _handle = KitNotices.Show(spec);
        }

        public void Dismiss() => Dispose();

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            _handle?.Dispose();
            _handle = null;
        }
    }

    internal sealed class RemoteNewDeviceNoticeView : IDisposable
    {
        private readonly string _language;
        private readonly string _message;
        private readonly Action<bool> _onSettled;
        private IDisposable? _handle;
        private bool _settled;

        public RemoteNewDeviceNoticeView(string language, string message, Action<bool> onSettled)
        {
            _language = language;
            _message = message;
            _onSettled = onSettled;
            KitBootstrap.Ensure(language: language);
        }

        public bool IsDisposed { get; private set; }

        public void Show()
        {
            if (IsDisposed || _handle != null) return;
            string T(string en) => Localization.Translate(_language, en);
            var spec = new NoticeSpec("remote-new-device-offer", NoticeKind.Consent, () => _message)
            {
                Tone = Tone.Info,
                Timeout = TimeSpan.Zero,
                Commands = new[]
                {
                    new KitCommand("remote-new-device.not-now", T("Not now"), _ =>
                    {
                        Settle(false, fromDismiss: false);
                        return Task.CompletedTask;
                    }),
                    new KitCommand("remote-new-device.yes", T("Yes"), _ =>
                    {
                        Settle(true, fromDismiss: false);
                        return Task.CompletedTask;
                    }),
                },
            };
            _handle = KitNotices.Show(spec);
        }

        public void Dismiss()
        {
            _settled = true;
            Dispose();
        }

        private void Settle(bool allowed, bool fromDismiss)
        {
            if (_settled) return;
            _settled = true;
            if (!fromDismiss)
                _onSettled(allowed);
            Dispose();
        }

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            _handle?.Dispose();
            _handle = null;
        }
    }

    /// <summary>
    /// The link prompt of a yt-dlp scenario. A link is long and is checked by eye before the download starts, so
    /// the whole of it is on screen: the kit caps a one-line field at 240 units, therefore the field is a wrapping
    /// one in a wide one-column frame, and the unnamed group draws no header repeating the window title. Enter
    /// still starts the download (<see cref="ToolWindowHostBridge.AttachEnterAnswers"/>).
    /// </summary>
    internal static class YtDlpLinkDialogSpec
    {
        internal const string DialogId = "yt-dlp-link-dialog";

        public static bool Show(IntPtr ownerHandle, string language, out string? link)
        {
            string T(string en) => Localization.Translate(language, en);
            string? captured = null;
            var draft = new DraftValues();

            var linkRow = new TextSetting("link", T("Link to download:"))
            {
                Read = () => "",
                Write = v => captured = (v ?? "").Trim(),
                LtrValue = true,
                Lines = 2,
            };

            var group = new SettingGroup("yt-dlp", "")
            {
                Collapsible = false,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                Rows = new SettingBase[] { linkRow },
            };

            var dialog = new EditorDialog(DialogId, T("yt-dlp download"), new[] { group }, (values, _) =>
            {
                string val = (values.IsChanged("link") ? values.Get<string>("link") : "")?.Trim() ?? "";
                if (val.Length == 0)
                    return Task.FromResult(DraftResult.Refused(T("Link to download:"), "link"));
                captured = val;
                return Task.FromResult(DraftResult.Applied);
            })
            {
                HelpSurface = DialogId,
                Width = DialogWidth.Wide,
                Flow = GroupFlow.OneColumn,
                SaveCaption = T("Start"),
                InitialFocus = "link",
                Draft = draft,
                Validate = values =>
                {
                    string val = (values.IsChanged("link") ? values.Get<string>("link") : "")?.Trim() ?? "";
                    return val.Length == 0
                        ? DraftResult.Refused(T("Link to download:"), "link")
                        : DraftResult.Applied;
                },
            };

            KitBootstrap.Ensure(language: language);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            if (outcome.IsAffirmative && !string.IsNullOrEmpty(captured))
            {
                link = captured;
                return true;
            }
            link = null;
            return false;
        }
    }

    /// <summary>
    /// Custom timed Keep-Awake dialog opened from the tray menu's "Keep awake for..." submenu.
    /// </summary>
    internal static class KeepAwakeTimerDialogSpec
    {
        internal const string DialogId = "keep-awake-timer-dialog";

        public static bool Show(IntPtr ownerHandle, string language, out int minutes, out bool keepScreen)
        {
            string T(string en) => Localization.Translate(language, en);
            int capturedMinutes = 60;
            bool capturedScreen = true;
            var draft = new DraftValues();

            var minutesRow = new TextSetting("minutes", T("Duration (minutes):"))
            {
                Description = T("Session-only (1-480 minutes). Restores your saved switches when the timer ends."),
                Read = () => "60",
                Write = v => { if (KeepAwake.TryParseTimerMinutes(v, out int parsed)) capturedMinutes = parsed; },
                LtrValue = true,
            };

            var scopeRow = new ChoiceSetting("scope", T("Keep awake:"))
            {
                Style = ChoiceStyle.DropDown,
                Choices = () => new[]
                {
                    new ChoiceItem("both", T("PC and screen")),
                    new ChoiceItem("system", T("PC only")),
                },
                Read = () => "both",
                Write = v => capturedScreen = !string.Equals(v, "system", StringComparison.Ordinal),
            };

            var group = new SettingGroup("keep-awake-timer", "")
            {
                Collapsible = false,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                Rows = new SettingBase[] { minutesRow, scopeRow },
            };

            var dialog = new EditorDialog(DialogId, T("Timed keep-awake"), new[] { group }, (values, _) =>
            {
                string raw = values.IsChanged("minutes") ? (values.Get<string>("minutes") ?? "") : "60";
                if (!KeepAwake.TryParseTimerMinutes(raw, out int parsed))
                    return Task.FromResult(DraftResult.Refused(T("Enter a duration from 1 to 480 minutes."), "minutes"));
                string scope = values.IsChanged("scope") ? (values.Get<string>("scope") ?? "both") : "both";
                capturedMinutes = parsed;
                capturedScreen = !string.Equals(scope, "system", StringComparison.Ordinal);
                return Task.FromResult(DraftResult.Applied);
            })
            {
                HelpSurface = DialogId,
                Flow = GroupFlow.OneColumn,
                SaveCaption = T("Start timer"),
                InitialFocus = "minutes",
                Draft = draft,
                Validate = values =>
                {
                    string raw = values.IsChanged("minutes") ? (values.Get<string>("minutes") ?? "") : "60";
                    return KeepAwake.TryParseTimerMinutes(raw, out _)
                        ? DraftResult.Applied
                        : DraftResult.Refused(T("Enter a duration from 1 to 480 minutes."), "minutes");
                },
            };

            KitBootstrap.Ensure(language: language);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            if (outcome.IsAffirmative)
            {
                minutes = capturedMinutes;
                keepScreen = capturedScreen;
                return true;
            }
            minutes = 0;
            keepScreen = true;
            return false;
        }
    }
}
#endif
