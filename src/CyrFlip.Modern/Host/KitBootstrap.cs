#if !NETFRAMEWORK
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Forms;
using System.Windows.Threading;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Singleton bootstrap and interop helpers between CyrFlip's tray/hook shell and <see cref="KitApp"/>.
    /// </summary>
    internal static class KitBootstrap
    {
        internal const string ScheduledHistoryWindowId = "scheduled-history";

        private static readonly object Gate = new object();
        private static CyrFlipKitHost? _host;
        private static KitCatalog? _catalog;
        private static Func<WindowSpec?>? _scheduledJournalSpec;

        internal static CyrFlipKitHost Host => _host ?? Ensure();

        internal static CyrFlipKitHost? CurrentHost => _host;

        internal static void SetScheduledJournalProvider(Func<WindowSpec?>? provider)
        {
            lock (Gate) _scheduledJournalSpec = provider;
        }

        internal static CyrFlipKitHost Ensure(AppConfig? config = null, string? language = null)
        {
            string? resolved = !string.IsNullOrWhiteSpace(language) ? language : config?.UiLanguage;
            CyrFlipKitHost host;
            bool created = false;
            // KitApp takes one host/catalog pair per process and refuses every other one for good, so two
            // threads making their first call together must not each build a pair (CYRFLP-0414).
            lock (Gate)
            {
                if (_host == null)
                {
                    _catalog = new KitCatalog("cyrflip", new[] { CreateScheduledHistoryCatalogSpec() }, Array.Empty<DialogScene>());
                    _host = new CyrFlipKitHost(resolved);
                    Sza.UiKit.Dialogs.KitDialogs.QrProvider = QrCodeWpfRenderer.RenderText;
                    created = true;
                }
                host = _host;
                KitApp.Ensure(host, _catalog!);
            }
            if (!created && !string.IsNullOrWhiteSpace(resolved))
                host.SetLanguage(resolved!);
            return host;
        }

        private static WindowSpec CreateScheduledHistoryCatalogSpec()
        {
            // Sza.ScheduledKit's Manager header History button calls IPageSession.OpenWindow("scheduled-history", "scheduled-history"),
            // which resolves through KitApp.Catalog (CYRFLP-0440). Title and Tree delegate lazily to the live session so
            // KitBootstrap holds no session while the worker is off and stays valid across off/on worker restarts.
            return new WindowSpec(
                id: ScheduledHistoryWindowId,
                title: () => LiveScheduledJournalSpec()?.Title?.Invoke() ?? "",
                tree: () => LiveScheduledJournalSpec()?.Tree?.Invoke() ?? new NavTree { Sections = Array.Empty<NavSection>() })
            {
                Kind = WindowKind.SinglePage,
                Modal = false,
                DefaultWidth = 1000,
                DefaultHeight = 640,
                MinWidth = 860,
                MinHeight = 420,
                PlacementKey = "ScheduledJournalBounds",
                ContextKey = "ScheduledJournalContext",
                HelpSurface = "scheduled-manager",
                Searchable = false,
                FirstPage = ScheduledHistoryWindowId,
            };
        }

        private static WindowSpec? LiveScheduledJournalSpec()
        {
            Func<WindowSpec?>? provider;
            lock (Gate) provider = _scheduledJournalSpec;
            return provider?.Invoke();
        }

        internal static void NotifyThemeChanged() => _host?.NotifyThemeChanged();

        internal static void NotifyScaleChanged() => _host?.NotifyScaleChanged();

        internal static void NotifyLanguageChanged(string language) => _host?.SetLanguage(language);

        internal static IntPtr OwnerHandle(IWin32Window? owner)
        {
            if (owner == null) return IntPtr.Zero;
            try { return owner.Handle; }
            catch (ObjectDisposedException) { return IntPtr.Zero; }
            catch (InvalidOperationException) { return IntPtr.Zero; }
        }

        internal static Stream IconToStream(Icon icon)
        {
            var ms = new MemoryStream();
            icon.Save(ms);
            ms.Position = 0;
            return ms;
        }

        internal static Tone MapBalloonTone(ToolTipIcon icon) => icon switch
        {
            ToolTipIcon.Error => Tone.Danger,
            ToolTipIcon.Warning => Tone.Warning,
            ToolTipIcon.Info => Tone.Info,
            _ => Tone.Neutral,
        };

        internal static void FlushRender()
        {
            try
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);
            }
            catch
            {
                // Ignore if no dispatcher loop is pumping in unit-test context.
            }
        }

        internal static string UnprotectSecret(SecureString? secret)
        {
            if (secret == null || secret.Length == 0) return "";
            IntPtr ptr = IntPtr.Zero;
            try
            {
                ptr = Marshal.SecureStringToGlobalAllocUnicode(secret);
                return Marshal.PtrToStringUni(ptr) ?? "";
            }
            finally
            {
                if (ptr != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(ptr);
                secret.Dispose();
            }
        }
    }
}
#endif
