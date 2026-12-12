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
    /// 150 ms debounced background full-text search over a snapshot, <see cref="ListPage"/> results
    /// rendering only <see cref="ClipboardHistoryEntry.Preview"/>, keyboard parity (Enter/Delete/Esc/Up/Down),
    /// optional exchange export/import commands, and 13-language live refresh.
    /// </summary>
    internal sealed class ClipboardHistorySearchWindowView : IDisposable
    {
        private const int DebounceMs = 150;
        private const int DefaultWidthPx = 760;
        private const int DefaultHeightPx = 500;
        private const int MinWidthPx = 500;
        private const int MinHeightPx = 320;

        private readonly ClipboardHistoryService _service;
        private readonly Action<IntPtr, bool>? _exchange;
        private readonly CompanionToolWindow _tool;
        private readonly DispatcherTimer _debounce;

        private string _language;
        private string _queryText = "";
        private string _hintText = "";
        private bool _restoreError;
        private ClipboardHistoryEntry[] _matches = Array.Empty<ClipboardHistoryEntry>();
        private CancellationTokenSource? _search;
        private bool _historySubscribed;

        internal ClipboardHistorySearchWindowView(
            ClipboardHistoryService service,
            string language,
            Action<IntPtr, bool>? exchange = null)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _language = string.IsNullOrWhiteSpace(language) ? Localization.DefaultLanguage() : language;
            _exchange = exchange;
            _hintText = T("Enter at least 3 characters to search by text fragment.");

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
            ToolWindowHostBridge.AttachSearchDownUpNavigation(_tool.Window, () => _matches.Length > 0);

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

        internal bool IsDisposed => _tool.IsDisposed;

        internal IntPtr Handle => _tool.Handle;

        internal WindowState WindowState
        {
            get => _tool.WindowState;
            set => _tool.WindowState = value;
        }

        internal event EventHandler? Closed;

        internal void Show() => _tool.Show();

        internal void Close() => _tool.Close();

        internal void Activate() => ToolWindowHostBridge.ActivateWindow(_tool.Window);

        internal void ApplyLanguage(string language)
        {
            if (string.IsNullOrWhiteSpace(language) || string.Equals(_language, language, StringComparison.Ordinal))
                return;
            _language = language;
            _tool.ApplyLanguage(language);
            ScheduleRefresh();
        }

        public void Dispose()
        {
            CleanupSearchAndSubscription();
            _tool.Dispose();
        }

        private PageNode CreatePageNode()
            => new PageNode("clipboard-history-search", T("Search history"), AppGlyphs.Search)
            {
                HelpId = "clipboard-history-search-window",
                Content = BuildPage,
            };

        private ListPage BuildPage()
        {
            var queryRow = new TextSetting("search.query", T("Enter at least 3 characters:"))
            {
                Apply = ApplyMode.AtOnce,
                Read = () => _queryText,
                Write = value => OnQueryChanged(value ?? ""),
            };

            var hintRow = new InfoSetting("search.hint", "")
            {
                Value = () => _hintText,
                Tone = () => _restoreError ? Tone.Warning : Tone.Neutral,
            };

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
                    Rank = CommandRank.Primary,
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
                    _exchange(_tool.Handle, false);
                    return Task.CompletedTask;
                })
                {
                    Glyph = AppGlyphs.Export,
                    StartsGroup = true,
                });
                commands.Add(new KitCommand("import", T("Import..."), _ =>
                {
                    _exchange(_tool.Handle, true);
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
                DefaultCommand = "restore",
                Empty = () => new EmptyState(_hintText),
                Columns = new[]
                {
                    new ListColumn<ClipboardHistoryEntry>("text", T("Text"), e => e.Preview)
                    {
                        Weight = 3.0,
                        MinWidth = 200,
                        Required = true,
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
                        Rows = new SettingBase[] { queryRow, hintRow },
                    },
                },
                List = list,
            };
        }

        private static ClipboardHistoryEntry? SelectedEntry(CommandContext ctx)
            => ctx.SelectedRows.Count > 0 ? ctx.SelectedRows[0] as ClipboardHistoryEntry : null;

        private void OnQueryChanged(string text)
        {
            if (string.Equals(_queryText, text, StringComparison.Ordinal)) return;
            _queryText = text;
            ScheduleRefresh();
        }

        private void OnHistoryChanged(object? sender, EventArgs e)
        {
            if (IsDisposed) return;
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
            if (IsDisposed) return;
            _debounce.Stop();
            _debounce.Start();
        }

        private void RefreshResults()
        {
            _search?.Cancel();
            _search = null;

            string query = _queryText;
            if (!ClipboardHistorySearch.IsReady(query))
            {
                ShowMatches(Array.Empty<ClipboardHistoryEntry>(), T("Enter at least 3 characters to search by text fragment."));
                return;
            }

            ClipboardHistoryEntry[] snapshot = _service.Entries.ToArray();
            var search = new CancellationTokenSource();
            _search = search;
            CancellationToken token = search.Token;

            _ = Task.Run(() => ClipboardHistorySearchWindow.Filter(snapshot, query, token), token).ContinueWith(task =>
            {
                if (task.Status != TaskStatus.RanToCompletion || token.IsCancellationRequested || IsDisposed)
                    return;

                ClipboardHistoryEntry[] matches = task.Result;
                try
                {
                    _ = _tool.Window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed || !ReferenceEquals(_search, search)) return;
                        string hint = matches.Length == 0
                            ? T("No matches found.")
                            : Localization.Format(T, "Found: {0}", matches.Length);
                        ShowMatches(matches, hint);
                    }));
                }
                catch
                {
                    // Window closed before results could be dispatched.
                }
            }, TaskScheduler.Default);
        }

        private void ShowMatches(ClipboardHistoryEntry[] matches, string hint)
        {
            _matches = matches;
            _hintText = hint;
            _restoreError = false;
            if (!IsDisposed) _tool.Refresh();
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
            if (!IsDisposed) _tool.Refresh();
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
            _debounce.Stop();
            _search?.Cancel();
            _search = null;
        }

        private string T(string en) => Localization.Translate(_language, en);
    }
}
#endif
