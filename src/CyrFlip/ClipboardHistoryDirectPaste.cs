using System;
using System.Collections.Generic;
using System.Threading;
using Sza.ClipboardGuard;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>Outcome of pasting an already-copied history entry into the previous window (CYRFLP-0200).</summary>
    internal enum DirectPasteOutcome
    {
        Pasted,
        TargetUnavailable,
        TargetElevated,
        FocusRefused,
        PasteBlocked,
        Busy,
    }

    /// <summary>Platform seam for <see cref="ClipboardHistoryDirectPaste"/> so every branch is unit-tested without Win32.</summary>
    internal interface IDirectPastePlatform
    {
        bool IsWindowAvailable(IntPtr window);
        bool IsWindowElevated(IntPtr window);
        void ActivateWindow(IntPtr window);
        IntPtr GetForegroundWindow();
        bool SendPasteChord();
        void Sleep(int milliseconds);
    }

    /// <summary>
    /// Returns focus to the window the user came from and sends a clean Ctrl+V after the chosen history text
    /// has already been placed safely on the clipboard. Any failure leaves the text on the clipboard and
    /// returns a specific outcome so the caller can show a brief, plain-language hint (CYRFLP-0200).
    /// </summary>
    internal static class ClipboardHistoryDirectPaste
    {
        private const int VK_V = 0x56;
        internal const int FocusSettleTimeoutMs = 500;
        internal const int FocusPollIntervalMs = 20;
        internal const int PrePasteSettleMs = 30;

        internal static DirectPasteOutcome PasteToWindow(IntPtr target, IDirectPastePlatform platform)
        {
            if (target == IntPtr.Zero || !platform.IsWindowAvailable(target))
                return DirectPasteOutcome.TargetUnavailable;

            if (platform.IsWindowElevated(target))
                return DirectPasteOutcome.TargetElevated;

            if (platform.GetForegroundWindow() != target)
            {
                platform.ActivateWindow(target);
                int waited = 0;
                while (platform.GetForegroundWindow() != target && waited < FocusSettleTimeoutMs)
                {
                    if (!platform.IsWindowAvailable(target))
                        return DirectPasteOutcome.TargetUnavailable;
                    platform.Sleep(FocusPollIntervalMs);
                    waited += FocusPollIntervalMs;
                }
                if (platform.GetForegroundWindow() != target)
                    return DirectPasteOutcome.FocusRefused;
            }

            platform.Sleep(PrePasteSettleMs);
            if (!platform.IsWindowAvailable(target))
                return DirectPasteOutcome.TargetUnavailable;
            if (platform.GetForegroundWindow() != target)
                return DirectPasteOutcome.FocusRefused;

            return platform.SendPasteChord() ? DirectPasteOutcome.Pasted : DirectPasteOutcome.PasteBlocked;
        }

        /// <summary>English localization key for a fallback hint, or null when direct paste succeeded.</summary>
        internal static string? FallbackNoticeKey(DirectPasteOutcome outcome)
            => outcome switch
            {
                DirectPasteOutcome.Pasted => null,
                DirectPasteOutcome.TargetUnavailable => "Text copied to the clipboard. The previous window is no longer available - press Ctrl+V to paste.",
                DirectPasteOutcome.TargetElevated => "Text copied to the clipboard. The previous window runs as administrator, so press Ctrl+V to paste.",
                DirectPasteOutcome.FocusRefused => "Text copied to the clipboard, but CyrFlip could not return focus to the previous window - press Ctrl+V to paste.",
                DirectPasteOutcome.PasteBlocked => "Text copied to the clipboard, but the previous window blocked direct paste - press Ctrl+V to paste.",
                DirectPasteOutcome.Busy => "Text copied to the clipboard. Another clipboard action is still running - press Ctrl+V to paste.",
                _ => "Text copied to the clipboard, but CyrFlip could not return focus to the previous window - press Ctrl+V to paste.",
            };

        internal sealed class Win32Platform : IDirectPastePlatform
        {
            internal static readonly Win32Platform Instance = new Win32Platform();

            public bool IsWindowAvailable(IntPtr window)
                => window != IntPtr.Zero
                   && IsWindow(window)
                   && IsWindowVisible(window)
                   && !IsIconic(window)
                   && !IsHungAppWindow(window);

            public bool IsWindowElevated(IntPtr window)
                => CyrFlipContext.IsWindowElevated(window);

            public void ActivateWindow(IntPtr window)
                => ForegroundActivator.Activate(window);

            public IntPtr GetForegroundWindow()
                => WindowInterop.GetForegroundWindow();

            public bool SendPasteChord()
            {
                List<KeyStroke> plan = KeyInjection.CtrlChord(PhysicalModifiers.Shared.Snapshot(), VK_V, out SideModifiers released);
                uint sent = 0;
                try
                {
                    sent = KeyInjection.SendChecked(plan);
                    if (sent > 0) Thread.Sleep(PasteTiming.KeystrokeSettleMs);
                }
                finally
                {
                    if (released != SideModifiers.None)
                        KeyInjection.Send(KeyInjection.Restore(released, PhysicalModifiers.Shared.Snapshot()));
                }
                return sent >= (uint)plan.Count;
            }

            public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);
        }
    }
}
