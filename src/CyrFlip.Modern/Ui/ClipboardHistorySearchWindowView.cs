#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CyrFlip.Modern.Host;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// Declarative <c>Sza.UiKit</c> presentation for <see cref="ClipboardHistorySearchWindow"/>:
    /// 150 ms debounced background full-text search with instant Pinned-only and Program filters over a snapshot,
    /// one-click Clear filters empty state, <see cref="ListPage"/> results rendering only
    /// <see cref="ClipboardHistoryEntry.Preview"/>, opt-in direct paste + on-demand Shift+Enter / Paste now,
    /// keyboard parity (Enter/Shift+Enter/Delete/Esc/Up/Down), optional exchange export/import commands,
    /// and 13-language live refresh (CYRFLP-0200).
    /// </summary>
    internal sealed class ClipboardHistorySearchWindowView : IDisposable
    {
        private const int DebounceMs = 150;
        private const string AllProgramsChoiceId = "*all*";
        private const int DefaultWidthPx = 760;
        private const int DefaultHeightPx = 500;
        private const int MinWidthPx = 500;
        private const int MinHeightPx = 320;

        private readonly ClipboardHistoryService _service;
        private readonly Action<IntPtr, bool>? _exchange;
        private readonly Func<bool> _directPasteEnabled;
        private readonly Action? _pasteCopiedToPreviousWindow;
        private readonly CompanionToolWindow? _tool;
        private readonly DispatcherTimer? _debounce;

        private string _language;
        private string _queryText = "";
        private bool _pinnedOnly;
        private string _sourceApp = "";
        private string _hintText = "";
        private bool _restoreError;
        private ClipboardHistoryEntry[] _matches = Array.Empty<ClipboardHistoryEntry>();
        private string[] _programs = Array.Empty<string>();
        private CancellationTokenSource? _search;
        private bool _historySubscribed;

        internal ClipboardHistorySearchWindowView(
            ClipboardHistoryService service,
            string language,
            Action<IntPtr, bool>? exchange = null,
            Func<bool>? directPasteEnabled = null,
            Action? pasteCopiedToPreviousWindow = null)
            : this(service, language, exchange, directPasteEnabled, pasteCopiedToPreviousWindow, headless: false)
        {
        }

        internal static ClipboardHistorySearchWindowView CreateHeadlessForTest(
            ClipboardHistoryService service,
            string language,
            Action<IntPtr, bool>? exchange = null,
            Func<bool>? directPasteEnabled = null,
            Action? pasteCopiedToPreviousWindow = null)
            => new ClipboardHistorySearchWindowView(service, language, exchange, directPasteEnabled, pasteCopiedToPreviousWindow, headless: true);

        private ClipboardHistorySearchWindowView(
            ClipboardHistoryService service,
            string language,
            Action<IntPtr, bool>? exchange,
            Func<bool>? directPasteEnabled,
            Action? pasteCopiedToPreviousWindow,
            bool headless)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _language = string.IsNullOrWhiteSpace(language) ? Localization.DefaultLanguage() : language;
            _exchange = exchange;
            _directPasteEnabled = directPasteEnabled ?? (() => false);
            _pasteCopiedToPreviousWindow = pasteCopiedToPreviousWindow;

            if (headless)
            {
                ApplySnapshotSync();
                return;
            }

            _tool = new CompanionToolWindow(_language, new ToolWindowOptions
            {
                Id = "clipboard-history-search-window",
                HelpSurface = "clipboard-history-search-window",
                PlacementKey = "clipboard-history-search-window",
                RegistryTypeName = nameof(ClipboardHistorySearchWindow),
                Title = () => T("Search history"),
                PageFactory = CreatePageNode,
                InitialWidth = DefaultWidthPx,
                InitialHeight = DefaultHeightPx,
                MinimumWidth = MinWidthPx,
                MinimumHeight = MinHeightPx,
                ShowInTaskbar = true,
                ShowActivated = true,
                TopMost = true,
                CloseToHide = false,
                EscapeCloses = true,
                CenterOnScreen = true,
            });

            _debounce = new DispatcherTimer(DispatcherPriority.Background, _tool.Window.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(DebounceMs),
            };
            _debounce.Tick += (_, _) =>
            {
                _debounce.Stop();
                RefreshResults();
            };

            ToolWindowHostBridge.AttachQueryTextChanged(_tool.Window, OnQueryChanged);
            ToolWindowHostBridge.AttachSearchDownUpNavigation(
                _tool.Window,
                () => _matches.Length > 0,
                () => _matches.Length > 0 ? _matches[0].Uuid : null);
            ToolWindowHostBridge.AttachSearchEnterShortcuts(
                _tool.Window,
                _directPasteEnabled,
                key => RestoreEntry(FindMatchByKey(key)),
                key => PasteEntry(FindMatchByKey(key)),
                () => _matches.Length > 0 ? _matches[0].Uuid : null);

            _service.Changed += OnHistoryChanged;
            _historySubscribed = true;

            _tool.Window.Loaded += (_, _) =>
            {
                ToolWindowHostBridge.FocusFirstEditableTextBox(_tool.Window);
                RefreshResults();
            };
            _tool.Closed += OnClosed;

            RefreshResults();
        }

        internal bool IsDisposed => _tool?.IsDisposed ?? false;

        internal IntPtr Handle => _tool?.Handle ?? IntPtr.Zero;

        internal WindowState WindowState
        {
            get => _tool?.WindowState ?? WindowState.Normal;
            set { if (_tool != null) _tool.WindowState = value; }
        }

        internal event EventHandler? Closed;

        internal void Show() => _tool?.Show();

        internal void Close() => _tool?.Close();

        internal void Activate()
        {
            if (_tool != null) ToolWindowHostBridge.ActivateWindow(_tool.Window);
        }

        internal void ApplyLanguage(string language)
        {
            if (string.IsNullOrWhiteSpace(language) || string.Equals(_language, language, StringComparison.Ordinal))
                return;
            _language = language;
            _tool?.ApplyLanguage(language);
            ScheduleRefresh();
        }

        internal void RefreshDirectPasteMode()
        {
            if (_tool == null || IsDisposed) return;
            _tool.Window.Navigate("clipboard-history-search", null!);
        }

        public void Dispose()
        {
            CleanupSearchAndSubscription();
            _tool?.Dispose();
        }

        private PageNode CreatePageNode()
            => new PageNode("clipboard-history-search", T("Search history"), AppGlyphs.Search)
            {
                HelpId = "clipboard-history-search-window",
                Content = BuildPage,
            };

        internal ListPage BuildPage()
        {
            var queryRow = new TextSetting("search.query", T("Search:"))
            {
                Apply = ApplyMode.AtOnce,
                Read = () => _queryText,
                Write = value => OnQueryChanged(value ?? ""),
            };

            var pinnedRow = new BoolSetting("search.pinned-only", T("Pinned only"))
            {
                Apply = ApplyMode.AtOnce,
                Read = () => _pinnedOnly,
                Write = OnPinnedOnlyChanged,
            };

            var programRow = new ChoiceSetting("search.program", T("Program:"))
            {
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = BuildProgramChoices,
                Read = () => _sourceApp.Length == 0 ? AllProgramsChoiceId : _sourceApp,
                Write = OnSourceAppChanged,
            };

            var hintRow = new InfoSetting("search.hint", "")
            {
                Value = () => _hintText,
                Tone = () => _restoreError ? Tone.Warning : Tone.Neutral,
            };

            bool directPasteDefault = _directPasteEnabled();
            var commands = new List<KitCommand>
            {
                new KitCommand("restore", T("Restore to clipboard"), ctx =>
                {
                    RestoreEntry(SelectedEntry(ctx));
                    return Task.CompletedTask;
                })
                {
                    Glyph = AppGlyphs.Copy,
                    NeedsSelection = true,
                    SingleSelection = true,
                    Rank = directPasteDefault ? CommandRank.Normal : CommandRank.Primary,
                },
                new KitCommand("paste-now", T("Paste now"), ctx =>
                {
                    PasteEntry(SelectedEntry(ctx));
                    return Task.CompletedTask;
                })
                {
                    Glyph = AppGlyphs.Paste,
                    NeedsSelection = true,
                    SingleSelection = true,
                    Shortcut = "Shift+Enter",
                    Rank = directPasteDefault ? CommandRank.Primary : CommandRank.Normal,
                },
                new KitCommand("delete", T("Delete"), ctx =>
                {
                    DeleteEntry(SelectedEntry(ctx));
                    return Task.CompletedTask;
                })
                {
                    Glyph = AppGlyphs.Delete,
                    NeedsSelection = true,
                    SingleSelection = true,
                    Shortcut = "Delete",
                },
            };

            if (_exchange != null)
            {
                commands.Add(new KitCommand("export", T("Export..."), _ =>
                {
                    _exchange(Handle, false);
                    return Task.CompletedTask;
                })
                {
                    Glyph = AppGlyphs.Export,
                    StartsGroup = true,
                });
                commands.Add(new KitCommand("import", T("Import..."), _ =>
                {
                    _exchange(Handle, true);
                    return Task.CompletedTask;
                })
                {
                    Glyph = AppGlyphs.Import,
                });
            }

            commands.Add(new KitCommand("close", T("Close"), _ =>
            {
                Close();
                return Task.CompletedTask;
            })
            {
                Glyph = AppGlyphs.Close,
                StartsGroup = true,
            });

            var list = new ListSpec<ClipboardHistoryEntry>(
                "clipboard-history-search-list",
                entry => entry.Uuid,
                _ => Task.FromResult<IReadOnlyList<ClipboardHistoryEntry>>(_matches))
            {
                MultiSelect = false,
                DefaultCommand = directPasteDefault ? "paste-now" : "restore",
                Empty = BuildEmptyState,
                Columns = new[]
                {
                    new ListColumn<ClipboardHistoryEntry>("text", T("Text"), e => e.Preview)
                    {
                        Weight = 3.0,
                        MinWidth = 200,
                        Required = true,
                        Glyph = e => e.IsPinned ? AppGlyphs.Pin : null,
                    },
                    new ListColumn<ClipboardHistoryEntry>("date", T("Date"), e => e.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))
                    {
                        Weight = 1.0,
                        MinWidth = 125,
                        LtrValue = true,
                    },
                    new ListColumn<ClipboardHistoryEntry>("source", T("Source"), e => e.SourceApp)
                    {
                        Weight = 0.9,
                        MinWidth = 110,
                    },
                },
                Commands = commands.ToArray(),
            };

            return new ListPage
            {
                Above = new[]
                {
                    new SettingGroup("search/query", "")
                    {
                        Collapsible = false,
                        InitiallyOpen = true,
                        Flow = GroupFlow.Auto,
                        Rows = new SettingBase[] { queryRow, pinnedRow, programRow, hintRow },
                    },
                },
                List = list,
            };
        }

        private EmptyState BuildEmptyState()
        {
            if (!CurrentFilter().IsFiltered)
                return new EmptyState(T("History is empty."));
            return new EmptyState(T("No entries match the active filters."))
            {
                Command = new KitCommand("clear-filters", T("Clear filters"), _ =>
                {
                    ClearFilters();
                    return Task.CompletedTask;
                })
                {
                    Glyph = AppGlyphs.ClearInput,
                },
            };
        }

        private ChoiceItem[] BuildProgramChoices()
        {
            var items = new List<ChoiceItem>(_programs.Length + 2)
            {
                new ChoiceItem(AllProgramsChoiceId, T("All programs")),
            };
            bool hasSelected = _sourceApp.Length == 0;
            for (int i = 0; i < _programs.Length; i++)
            {
                string app = _programs[i];
                if (string.Equals(app, _sourceApp, StringComparison.OrdinalIgnoreCase))
                    hasSelected = true;
                items.Add(new ChoiceItem(app, app));
            }
            if (!hasSelected)
                items.Add(new ChoiceItem(_sourceApp, _sourceApp));
            return items.ToArray();
        }

        private ClipboardHistoryFilter CurrentFilter()
            => new ClipboardHistoryFilter(_queryText, _pinnedOnly, _sourceApp);

        private static ClipboardHistoryEntry? SelectedEntry(CommandContext ctx)
            => ctx.SelectedRows.Count > 0 ? ctx.SelectedRows[0] as ClipboardHistoryEntry : null;

        private ClipboardHistoryEntry? FindMatchByKey(string? uuid)
        {
            if (string.IsNullOrEmpty(uuid)) return null;
            for (int i = 0; i < _matches.Length; i++)
                if (string.Equals(_matches[i].Uuid, uuid, StringComparison.Ordinal))
                    return _matches[i];
            return null;
        }

        private void OnQueryChanged(string text)
        {
            if (string.Equals(_queryText, text, StringComparison.Ordinal)) return;
            _queryText = text;
            if (_tool == null) { ApplySnapshotSync(); return; }
            ScheduleRefresh();
        }

        private void OnPinnedOnlyChanged(bool pinnedOnly)
        {
            if (_pinnedOnly == pinnedOnly) return;
            _pinnedOnly = pinnedOnly;
            _debounce?.Stop();
            if (_tool == null) { ApplySnapshotSync(); return; }
            RefreshResults();
        }

        private void OnSourceAppChanged(string? sourceApp)
        {
            string normalized = string.Equals(sourceApp, AllProgramsChoiceId, StringComparison.Ordinal)
                ? ""
                : sourceApp?.Trim() ?? "";
            if (string.Equals(_sourceApp, normalized, StringComparison.Ordinal)) return;
            _sourceApp = normalized;
            _debounce?.Stop();
            if (_tool == null) { ApplySnapshotSync(); return; }
            RefreshResults();
        }

        internal void ClearFilters()
        {
            _queryText = "";
            _pinnedOnly = false;
            _sourceApp = "";
            _restoreError = false;
            _debounce?.Stop();
            if (_tool != null)
            {
                ToolWindowHostBridge.ClearFirstEditableTextBox(_tool.Window);
                RefreshResults();
            }
            else
            {
                ApplySnapshotSync();
            }
        }

        private void OnHistoryChanged(object? sender, EventArgs e)
        {
            if (IsDisposed || _tool == null) return;
            if (_tool.Window.Dispatcher.CheckAccess())
            {
                ScheduleRefresh();
                return;
            }
            try
            {
                _ = _tool.Window.Dispatcher.BeginInvoke(new Action(ScheduleRefresh));
            }
            catch
            {
                // Window dispatcher may already be shutting down.
            }
        }

        private void ScheduleRefresh()
        {
            if (IsDisposed || _debounce == null) return;
            _debounce.Stop();
            _debounce.Start();
        }

        private void ApplySnapshotSync()
        {
            ClipboardHistoryEntry[] snapshot = _service.Entries.ToArray();
            ClipboardHistoryFilter filter = CurrentFilter();
            _programs = ClipboardHistorySearch.DistinctSourceApps(snapshot);
            ClipboardHistoryEntry[] matches = ClipboardHistorySearch.FilterEntries(snapshot, filter);
            ShowMatches(matches, HintFor(matches.Length));
        }

        private void RefreshResults()
        {
            _search?.Cancel();
            _search = null;

            if (_tool == null)
            {
                ApplySnapshotSync();
                return;
            }

            ClipboardHistoryEntry[] snapshot = _service.Entries.ToArray();
            ClipboardHistoryFilter filter = CurrentFilter();
            var search = new CancellationTokenSource();
            _search = search;
            CancellationToken token = search.Token;

            _ = Task.Run(() =>
            {
                string[] programs = ClipboardHistorySearch.DistinctSourceApps(snapshot, token);
                ClipboardHistoryEntry[] matches = ClipboardHistorySearch.FilterEntries(snapshot, filter, token);
                return (programs, matches);
            }, token).ContinueWith(task =>
            {
                if (task.Status != TaskStatus.RanToCompletion || token.IsCancellationRequested || IsDisposed)
                    return;

                (string[] programs, ClipboardHistoryEntry[] matches) = task.Result;
                try
                {
                    _ = _tool.Window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed || !ReferenceEquals(_search, search)) return;
                        _programs = programs;
                        ShowMatches(matches, HintFor(matches.Length));
                    }));
                }
                catch
                {
                    // Window closed before results could be dispatched.
                }
            }, TaskScheduler.Default);
        }

        private string HintFor(int count)
        {
            if (count > 0) return Localization.Format(T, "Found: {0}", count);
            return ""; // the list's empty state says it, once
        }

        private void ShowMatches(ClipboardHistoryEntry[] matches, string hint)
        {
            _matches = matches;
            _hintText = hint;
            _restoreError = false;
            if (!IsDisposed) _tool?.Refresh();
        }

        private void DeleteEntry(ClipboardHistoryEntry? entry)
        {
            if (entry == null) return;
            _service.Delete(entry);
        }

        private void RestoreEntry(ClipboardHistoryEntry? entry)
        {
            if (entry == null) return;
            if (_service.Restore(entry))
            {
                Close();
                return;
            }
            _restoreError = true;
            _hintText = T("Could not copy the text to the clipboard. Try again.");
            if (!IsDisposed) _tool?.Refresh();
        }

        private void PasteEntry(ClipboardHistoryEntry? entry)
        {
            if (entry == null) return;
            if (_pasteCopiedToPreviousWindow == null)
            {
                RestoreEntry(entry);
                return;
            }
            if (!_service.Restore(entry))
            {
                _restoreError = true;
                _hintText = T("Could not copy the text to the clipboard. Try again.");
                if (!IsDisposed) _tool?.Refresh();
                return;
            }
            Close();
            _pasteCopiedToPreviousWindow();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            CleanupSearchAndSubscription();
            Closed?.Invoke(this, EventArgs.Empty);
        }

        private void CleanupSearchAndSubscription()
        {
            if (_historySubscribed)
            {
                _service.Changed -= OnHistoryChanged;
                _historySubscribed = false;
            }
            _debounce?.Stop();
            _search?.Cancel();
            _search = null;
        }

        private string T(string en) => Localization.Translate(_language, en);
    }
}
#endif
