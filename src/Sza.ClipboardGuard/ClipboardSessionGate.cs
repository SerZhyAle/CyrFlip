using System;
using System.Threading;

namespace Sza.ClipboardGuard
{
    /// <summary>
    /// Serializes the clipboard sessions of one process. Waiting for another session and for
    /// <c>OpenClipboard</c> share one bounded budget (CLIPBOARD-GUARD item B), and a session stuck inside a
    /// render for longer than the contract's bound (item N) gives the clipboard up to the next caller.
    ///
    /// <para>Windows lets a second thread of the process open the clipboard over a stuck reader. Without this
    /// gate it would do so over a healthy session too, so a session that is not inside a render is never taken.</para>
    /// </summary>
    internal sealed class ClipboardSessionGate
    {
        private sealed class Session
        {
            public int Depth = 1;
            public long OpenedAtMs;
            public bool Rendering;
            public bool Lost;
        }

        // Guards the two fields below and the native open/close, never a render: it is only held for a moment.
        private readonly object _sync = new object();
        private readonly ThreadLocal<Session?> _mine = new ThreadLocal<Session?>();
        private Session? _holder;

        private readonly Func<bool> _open;
        private readonly Action _close;
        private readonly Func<long> _nowMs;
        private readonly Action<int> _sleep;
        private readonly int _attempts;
        private readonly int _delayMs;
        private readonly int _stuckAfterMs;

        public ClipboardSessionGate(
            Func<bool> open,
            Action close,
            Func<long> nowMs,
            Action<int> sleep,
            int attempts,
            int delayMs,
            int stuckAfterMs)
        {
            _open = open;
            _close = close;
            _nowMs = nowMs;
            _sleep = sleep;
            _attempts = attempts;
            _delayMs = delayMs;
            _stuckAfterMs = stuckAfterMs;
        }

        /// <summary>
        /// True when the calling thread's session was taken over. A thread without a session answers false: it
        /// may be a caller that opened the clipboard itself (see <see cref="Win32Clipboard.SetCompanionsOpen"/>).
        /// </summary>
        public bool IsLost
        {
            get
            {
                Session? mine = _mine.Value;
                if (mine == null) return false;
                lock (_sync) return mine.Lost;
            }
        }

        /// <summary>Opens a session for the calling thread; a nested open joins the thread's own session.</summary>
        public bool Open()
        {
            Session? mine = _mine.Value;
            if (mine != null)
            {
                lock (_sync)
                {
                    if (mine.Lost) return false;
                    mine.Depth++;
                    return true;
                }
            }

            // Paced from the start: a 15 ms sleep lasts up to 31 ms on the default Windows timer, and eleven of
            // them would turn the budget of about 180 ms into more than 300.
            long startedAt = _nowMs();
            for (int i = 0; i < _attempts; i++)
            {
                if (TryOpenOnce()) return true;
                if (i + 1 < _attempts)
                    _sleep((int)Math.Max(1L, startedAt + (i + 1L) * _delayMs - _nowMs()));
            }
            return false;
        }

        /// <summary>
        /// Ends the calling thread's session. A session that was taken over closes nothing: the clipboard is
        /// open on behalf of the one that took it.
        /// </summary>
        public void Close()
        {
            Session? mine = _mine.Value;
            if (mine == null) return;
            lock (_sync)
            {
                if (--mine.Depth > 0) return;
                _mine.Value = null;
                if (mine.Lost) return;
                _holder = null;
                _close();
            }
        }

        /// <summary>Marks the start of a call that may wait for the clipboard's owner; false when the session is lost.</summary>
        public bool BeginRender()
        {
            Session? mine = _mine.Value;
            if (mine == null) return true;
            lock (_sync)
            {
                if (mine.Lost) return false;
                mine.Rendering = true;
                return true;
            }
        }

        /// <summary>
        /// Marks the end of that call. False means the session was taken over meanwhile, and a handle the call
        /// returned must not be touched - the new session may already have freed it. After true the session
        /// cannot be taken until the next <see cref="BeginRender"/>.
        /// </summary>
        public bool EndRender()
        {
            Session? mine = _mine.Value;
            if (mine == null) return true;
            lock (_sync)
            {
                mine.Rendering = false;
                return !mine.Lost;
            }
        }

        private bool TryOpenOnce()
        {
            // TryEnter without a wait: a contended moment costs one attempt, never the budget.
            if (!Monitor.TryEnter(_sync)) return false;
            try
            {
                Session? holder = _holder;
                if (holder != null && !IsStuck(holder)) return false;
                if (!_open()) return false;

                if (holder != null) holder.Lost = true;
                _holder = _mine.Value = new Session { OpenedAtMs = _nowMs() };
                return true;
            }
            finally { Monitor.Exit(_sync); }
        }

        private bool IsStuck(Session session)
            => session.Rendering && _nowMs() - session.OpenedAtMs >= _stuckAfterMs;
    }
}
