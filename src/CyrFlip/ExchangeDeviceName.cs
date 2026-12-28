using System;
using System.Collections.Generic;
using System.Text;

namespace CyrFlip
{
    /// <summary>
    /// Default and user-entered exchange device names (<c>DEVICE-EXCHANGE</c> 1.44 section 68 item JA,
    /// rules DN-1, DN-2, DN-4, and DN-5 for <c>product</c> <c>cyrflip-windows</c>).
    /// Pure helper shared by both editions: never appends a second suffix, never splits a UTF-16
    /// surrogate pair, and always emits valid UTF-8 within the 64-character ceiling of item AM.
    /// </summary>
    internal static class ExchangeDeviceName
    {
        public const string ShortProgramName = "CyrFlip";
        public const string Suffix = " (" + ShortProgramName + ")";
        public const string FallbackHost = "Windows PC";
        public const int MaxChars = ExchangeClient.MaxDeviceNameChars;
        public const int MaxHostChars = MaxChars - (3 + 7); // " (" + "CyrFlip" + ")" = 10

        /// <summary>
        /// Builds the default device name <c>&lt;host&gt; (CyrFlip)</c> (DN-1, DN-2).
        /// Strips control characters and unpaired surrogates, collapses internal whitespace to single spaces,
        /// falls back to <c>"Windows PC"</c> when empty, strips an existing trailing <c>" (CyrFlip)"</c>
        /// (case-insensitive) for idempotency, and truncates the host to at most 54 UTF-16 characters
        /// without splitting a surrogate pair before appending the suffix.
        /// </summary>
        public static string DefaultName(string? machineName)
        {
            string host = SanitizeHost(machineName);
            if (host.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
                host = host.Substring(0, host.Length - Suffix.Length).TrimEnd();
            if (host.Length == 0)
                host = FallbackHost;
            host = ClipSafe(host, MaxHostChars).TrimEnd();
            if (host.Length == 0)
                host = FallbackHost;
            return host + Suffix;
        }

        /// <summary>
        /// Normalizes an explicitly entered device name verbatim (DN-4): strips control characters and
        /// unpaired surrogates, trims outer whitespace, preserves internal whitespace, clips safely to
        /// 64 UTF-16 characters without splitting a surrogate pair, trims trailing whitespace at the clip
        /// boundary, and never appends <c>" (CyrFlip)"</c>.
        /// </summary>
        public static string NormalizeUserName(string? raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var sb = new StringBuilder(raw!.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsControl(c)) continue;
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= raw.Length || !char.IsLowSurrogate(raw[i + 1])) continue;
                    sb.Append(c);
                    sb.Append(raw[++i]);
                    continue;
                }
                if (char.IsLowSurrogate(c)) continue;
                sb.Append(c);
            }
            string trimmed = sb.ToString().Trim();
            if (trimmed.Length == 0) return "";
            return ClipSafe(trimmed, MaxChars).TrimEnd();
        }

        /// <summary>
        /// Resolves the <c>deviceName</c> to send on <c>enroll</c> and store on the entry (DN-1, DN-4, DN-5):
        /// explicit user input wins verbatim; otherwise an existing entry preserves its stored
        /// <see cref="ExchangeAccountEntry.DeviceName"/> or falls back to the legacy sanitized machine name
        /// (never appending <c>" (CyrFlip)"</c>); a new entry uses <see cref="DefaultName"/>.
        /// </summary>
        public static string ResolveForEnroll(string? requestedName, ExchangeAccountEntry? existing, string? machineName = null)
        {
            string explicitName = NormalizeUserName(requestedName);
            if (explicitName.Length > 0) return explicitName;
            if (existing != null)
            {
                string stored = NormalizeUserName(existing.DeviceName);
                if (stored.Length > 0) return stored;
                string legacy = NormalizeUserName(machineName ?? Environment.MachineName);
                return legacy.Length > 0 ? legacy : FallbackHost;
            }
            return DefaultName(machineName ?? Environment.MachineName);
        }

        /// <summary>
        /// Caches the server-reported self device name from a directory listing when
        /// <see cref="ExchangeAccountEntry.DeviceName"/> is still empty (DN-5). Never overwrites a stored
        /// name and never triggers re-enrollment. Caller must hold <c>lock (entry)</c> when concurrent
        /// directory readers share the entry.
        /// </summary>
        public static bool CacheSelfName(ExchangeAccountEntry entry, IEnumerable<ExchangePeer> peers)
        {
            if (entry == null || peers == null) return false;
            if (entry.DeviceName.Length > 0 || entry.DeviceId.Length == 0) return false;
            foreach (ExchangePeer p in peers)
            {
                if (!string.Equals(p.DeviceId, entry.DeviceId, StringComparison.Ordinal)) continue;
                string normalized = NormalizeUserName(p.Name);
                if (normalized.Length == 0) return false;
                entry.DeviceName = normalized;
                return true;
            }
            return false;
        }

        private static string SanitizeHost(string? raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var sb = new StringBuilder(raw!.Length);
            bool pendingSpace = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsControl(c)) continue;
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= raw.Length || !char.IsLowSurrogate(raw[i + 1])) continue;
                    if (pendingSpace && sb.Length > 0) sb.Append(' ');
                    pendingSpace = false;
                    sb.Append(c);
                    sb.Append(raw[++i]);
                    continue;
                }
                if (char.IsLowSurrogate(c)) continue;
                if (char.IsWhiteSpace(c))
                {
                    if (sb.Length > 0) pendingSpace = true;
                    continue;
                }
                if (pendingSpace && sb.Length > 0) sb.Append(' ');
                pendingSpace = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string ClipSafe(string text, int maxChars)
        {
            if (maxChars <= 0 || text.Length == 0) return "";
            if (text.Length <= maxChars) return text;
            int end = maxChars;
            if (char.IsHighSurrogate(text[end - 1]))
                end--;
            return text.Substring(0, end);
        }
    }
}
