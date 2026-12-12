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
        private static CyrFlipKitHost? _host;
        private static KitCatalog? _catalog;

        internal static CyrFlipKitHost Host => _host ?? Ensure();

        internal static CyrFlipKitHost Ensure(AppConfig? config = null, string? language = null)
        {
            string? resolved = !string.IsNullOrWhiteSpace(language) ? language : config?.UiLanguage;
            if (_host == null)
            {
                _host = new CyrFlipKitHost(resolved);
                _catalog = new KitCatalog("cyrflip", Array.Empty<WindowSpec>(), Array.Empty<DialogScene>());
                KitApp.Ensure(_host, _catalog);
            }
            else
            {
                KitApp.Ensure(_host, _catalog!);
                if (!string.IsNullOrWhiteSpace(resolved))
                    _host.SetLanguage(resolved!);
            }
            return _host;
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
