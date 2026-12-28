using System;
using System.Windows.Forms;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// Bring one of CyrFlip's own windows genuinely to the front when it is opened from a surface
    /// that never held the focus - the text context menu (<see cref="TextContextMenu"/>), which is
    /// deliberately a no-activate drop-down so the user's selection survives.
    ///
    /// <b>The failure this fixes.</b> Windows grants <c>SetForegroundWindow</c> only to a process that
    /// is already in the foreground or received the last input event, and it refuses <b>silently</b>:
    /// <see cref="Form.Activate"/> returns, the window really is visible - and it sits behind whatever
    /// the user was working in. From the user's side the menu item simply did nothing.
    ///
    /// The way around it is to share the foreground thread's input queue for the duration of the call
    /// (<c>AttachThreadInput</c>), which makes the two threads count as one for that rule. The attach
    /// is skipped when the foreground window is unknown or already ours, and is always undone.
    ///
    /// <para><b>Which foreground thread is attached to</b> is the part that is easy to get wrong in
    /// both directions (S0036 UI-1). With the queues shared, the activation change sends messages to
    /// the other thread and waits for them - so attaching to a thread that is not pumping blocks
    /// CyrFlip's UI thread, which is the thread of both low-level hooks, for as long as that thread is
    /// busy (the "hang rate" commit <c>eb9a156</c> guarded against). But its 50 ms <c>WM_NULL</c> gate
    /// then skipped the whole fix whenever the foreground app was merely busy - a build, a
    /// recalculation - and Settings opened behind the editor again. Now: a <b>hung</b> window
    /// (<c>IsHungAppWindow</c>, asked without waiting) is never attached to; one that answers
    /// <c>WM_NULL</c> within 50 ms is pumping and is attached to; and when activation is still refused
    /// - the busy case - our window is at least raised above the others without taking the focus, so
    /// it is in front where the user looks, and a click activates it.</para>
    /// </summary>
    internal static class ForegroundActivator
    {
        /// <summary>How long a foreground thread gets to prove it is pumping before it is not attached to.</summary>
        internal const uint ResponsiveProbeMs = 50;
        public static void Activate(Form? form)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            Activate(form.Handle, form);
        }

        /// <summary>
        /// The same, for a raw window that is not ours: putting the user's own window back in the
        /// foreground before synthesizing input into it. Keyboard input always follows the foreground
        /// window, so a chord sent while something else holds it lands in the wrong application.
        /// </summary>
        public static void Activate(IntPtr window) => Activate(window, null);

        private static void Activate(IntPtr target, Form? form)
        {
            if (target == IntPtr.Zero) return;

            IntPtr foreground = GetForegroundWindow();
            uint ours = GetCurrentThreadId();
            uint theirs = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);

            bool attached = ShouldAttach(foreground, theirs, ours) && AttachThreadInput(theirs, ours, true);
            try
            {
                BringWindowToTop(target);
                SetForegroundWindow(target);
                form?.Activate();
            }
            finally
            {
                if (attached) AttachThreadInput(theirs, ours, false);
            }

            // Refused all the same (a busy foreground app we did not attach to): in front, not focused.
            if (form != null && GetForegroundWindow() != target)
            {
                const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
                SetWindowPos(target, HWND_TOPMOST, 0, 0, 0, 0, flags);
                SetWindowPos(target, HWND_NOTOPMOST, 0, 0, 0, 0, flags);
            }
        }

        /// <summary>
        /// Ensures a no-activate popup window actually carries <c>WS_EX_TOPMOST</c> and sits at the
        /// top of the topmost Z-order band without taking focus or foreground from the target app
        /// (CYRFLP-0392). Retries once while briefly attached to a responsive foreground thread only
        /// when Windows refused the style on the plain <c>SetWindowPos</c>.
        /// </summary>
        public static bool EnsureTopMostNoActivate(IntPtr target)
        {
            if (target == IntPtr.Zero || !IsWindow(target)) return false;

            const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
            SetWindowPos(target, HWND_TOPMOST, 0, 0, 0, 0, flags);
            if (HasTopMostStyle(target)) return true;

            IntPtr foreground = GetForegroundWindow();
            uint ours = GetCurrentThreadId();
            uint theirs = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);

            bool attached = ShouldAttach(foreground, theirs, ours) && AttachThreadInput(theirs, ours, true);
            try
            {
                SetWindowPos(target, HWND_TOPMOST, 0, 0, 0, 0, flags);
            }
            finally
            {
                if (attached) AttachThreadInput(theirs, ours, false);
            }

            return HasTopMostStyle(target);
        }

        private static bool HasTopMostStyle(IntPtr hwnd)
            => (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;

        /// <summary>
        /// Attach only to a foreground thread that is pumping right now: never to a hung one (no wait
        /// at all), and to anything else only once it has answered <c>WM_NULL</c> - the activation would
        /// otherwise wait on it with the hooks' thread.
        /// </summary>
        private static bool ShouldAttach(IntPtr foreground, uint theirs, uint ours)
        {
            if (theirs == 0 || theirs == ours) return false;
            if (IsHungAppWindow(foreground)) return false;
            return SendMessageTimeout(foreground, 0, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG,
                ResponsiveProbeMs, out _) != IntPtr.Zero;
        }
    }
}
