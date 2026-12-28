using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CyrFlip
{
    /// <summary>
    /// Thin CyrFlip adapter over <see cref="Sza.DiagnosticsKit.DiagnosticRedactor"/> (<c>DIAGNOSTIC-REPORT</c>
    /// rule 3 and sections 7 and 8 C): all secret-shape, URL, header, Bearer, JSON, PEM and generic profile rules
    /// live in the pinned <c>Sza.DiagnosticsKit</c> package; this wrapper keeps whole-segment root boundaries,
    /// shared-profile exemptions (<c>Public</c>, <c>Default</c>, <c>All Users</c>, <c>Default User</c>), CRLF/LF
    /// preservation and the byte-array / <see cref="RedactLines"/> seams existing callers and tests rely on.
    /// </summary>
    internal sealed class DiagnosticRedactor
    {
        public const string AppDataToken = Sza.DiagnosticsKit.DiagnosticRedactor.AppDataPlaceholder;
        public const string UserToken = Sza.DiagnosticsKit.DiagnosticRedactor.UserPlaceholder;
        public const string SecretToken = Sza.DiagnosticsKit.DiagnosticRedactor.RedactedToken;

        /// <summary>The time one regular expression may spend on one line before the line is dropped.</summary>
        private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// Shared Windows profiles name nobody and stay unredacted (whole segment only, so <c>Publicist</c>
        /// is still redacted by <c>Sza.DiagnosticsKit</c>).
        /// </summary>
        private static readonly Regex SharedProfile = new Regex(
            @"(?<![A-Za-z0-9])[A-Za-z]:(?:\\{1,2}|/)Users(?:\\{1,2}|/)(?:Public|Default|All Users|Default User)(?![^\\/\r\n""'<>|*?:])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            Budget);

        /// <summary>
        /// Windows 8.3 short profile names (e.g. <c>SERZH~1</c>) carry a tilde that the upstream kit's generic
        /// user-profile regex stops before; redact the whole short segment first so <c>~1</c> never survives.
        /// </summary>
        private static readonly Regex ShortUserProfile = new Regex(
            @"(?<![A-Za-z0-9])[A-Za-z]:(?:\\{1,2}|/)Users(?:\\{1,2}|/)[^\\/\r\n""'<>|*?:~]+~[0-9A-Za-z]+(?![^\\/\r\n""'<>|*?:])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            Budget);

        /// <summary>The generic half only - no machine roots. What a test (or a caller with no roots) gets.</summary>
        public static readonly DiagnosticRedactor Generic = new DiagnosticRedactor(new KeyValuePair<string, string>[0]);

        internal Sza.DiagnosticsKit.DiagnosticRedactor Inner { get; }

        /// <param name="roots">Directory → placeholder. Order does not matter: the longest is applied first.</param>
        public DiagnosticRedactor(IEnumerable<KeyValuePair<string, string>> roots)
        {
            var options = new Sza.DiagnosticsKit.RedactionOptions
            {
                LineTimeout = Budget,
            };

            // Install caller roots as whole-segment rules before the library's built-in unsegmented
            // path replacements so C:\Users\ann never eats the front of C:\Users\anna.
            List<KeyValuePair<Regex, string>> rootRules = roots
                .Where(r => !string.IsNullOrWhiteSpace(r.Key))
                .Select(r => new KeyValuePair<string, string>(r.Key.TrimEnd('\\', '/'), r.Value))
                .Where(r => r.Key.Length >= 3) // never a bare drive root
                .OrderByDescending(r => r.Key.Length)
                .Select(r => new KeyValuePair<Regex, string>(RootPattern(r.Key), r.Value))
                .ToList();

            options.AddLineRule(line =>
            {
                string result = line;
                for (int i = 0; i < rootRules.Count; i++)
                    result = rootRules[i].Key.Replace(result, rootRules[i].Value);
                if (result.IndexOf('~') >= 0)
                    result = ShortUserProfile.Replace(result, UserToken);
                return result;
            });

            Inner = new Sza.DiagnosticsKit.DiagnosticRedactor(options);
        }

        /// <summary>
        /// This machine's roots: the per-user data folder (logs, notes), the scenario store's
        /// <c>%APPDATA%\CyrFlip</c>, the package's own folder when packaged, and the profile.
        /// </summary>
        public static DiagnosticRedactor ForThisMachine()
        {
            var roots = new List<KeyValuePair<string, string>>();
            void Add(Func<string> read, string token)
            {
                try
                {
                    string path = read();
                    if (!string.IsNullOrWhiteSpace(path)) roots.Add(new KeyValuePair<string, string>(path, token));
                }
                catch { /* a root we cannot read is a root the generic pattern still covers */ }
            }
            Add(() => DataFolder.Current, AppDataToken);
            Add(() => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CyrFlip"), AppDataToken);
            Add(() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), UserToken);
            return new DiagnosticRedactor(roots);
        }

        public string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            // Multi-line PEM private key blocks go straight through Sza.DiagnosticsKit.RedactText (zero duplicate regex).
            if (text.IndexOf("-----BEGIN ", StringComparison.OrdinalIgnoreCase) >= 0)
                return Inner.RedactText(text);
            return RedactLines(text, RedactSingleLine);
        }

        /// <summary>UTF-8 in, UTF-8 out; the very same array when nothing changed.</summary>
        public byte[] Redact(byte[] utf8)
        {
            string text = Encoding.UTF8.GetString(utf8);
            string redacted = Redact(text);
            return ReferenceEquals(redacted, text) || redacted == text ? utf8 : Encoding.UTF8.GetBytes(redacted);
        }

        /// <summary>The marker a line that ran out of time is replaced by (<c>DIAGNOSTIC-REPORT</c> section 7).</summary>
        internal static string TimeoutMarker(int droppedBytes)
            => Sza.DiagnosticsKit.DiagnosticMarkers.FormatRedactionTimeout(droppedBytes);

        /// <summary>
        /// Applies <paramref name="redactLine"/> to every line on its own. A line whose redaction throws
        /// <see cref="RegexMatchTimeoutException"/> is replaced by <see cref="TimeoutMarker"/> and only that
        /// line: it is never passed through unredacted, and it does not cost the lines around it. Line
        /// endings (LF, CRLF, or none after the last line) are kept as they were.
        /// </summary>
        internal static string RedactLines(string text, Func<string, string> redactLine)
        {
            var result = new StringBuilder(text.Length);
            int start = 0;
            while (start < text.Length)
            {
                int newline = text.IndexOf('\n', start);
                int end = newline < 0 ? text.Length : newline;
                bool carriageReturn = end > start && text[end - 1] == '\r';
                string body = text.Substring(start, end - start - (carriageReturn ? 1 : 0));
                string redacted;
                try { redacted = redactLine(body); }
                catch (RegexMatchTimeoutException) { redacted = TimeoutMarker(Encoding.UTF8.GetByteCount(body)); }
                result.Append(redacted);
                if (carriageReturn) result.Append('\r');
                if (newline >= 0) result.Append('\n');
                start = end + 1;
            }
            return result.ToString();
        }

        private string RedactSingleLine(string line)
        {
            if (line.Length == 0) return line;
            if (line.IndexOf("Users", StringComparison.OrdinalIgnoreCase) < 0)
                return Inner.RedactLine(line);

            List<KeyValuePair<string, string>>? preserved = null;
            string sentinelPrefix = "__SZA_SHARED_PROFILE_" + Guid.NewGuid().ToString("N") + "_";
            string masked = SharedProfile.Replace(line, m =>
            {
                preserved ??= new List<KeyValuePair<string, string>>();
                string token = sentinelPrefix + preserved.Count + "__";
                preserved.Add(new KeyValuePair<string, string>(token, m.Value));
                return token;
            });

            string redacted = Inner.RedactLine(masked);
            if (preserved == null) return redacted;
            for (int i = 0; i < preserved.Count; i++)
                redacted = redacted.Replace(preserved[i].Key, preserved[i].Value);
            return redacted;
        }

        /// <summary>
        /// A root as a pattern: every separator matches <c>\</c>, <c>\\</c> or <c>/</c>, and the match
        /// must end a path segment - the next character is a separator, a quote, whitespace or the end.
        /// </summary>
        private static Regex RootPattern(string root)
        {
            var sb = new StringBuilder("(?<![A-Za-z0-9])");
            foreach (char c in root)
                sb.Append(c == '\\' || c == '/' ? @"(?:\\{1,2}|/)" : Regex.Escape(c.ToString()));
            sb.Append(@"(?![^\\/\s""'<>|*?:])");
            return new Regex(sb.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Budget);
        }
    }
}
