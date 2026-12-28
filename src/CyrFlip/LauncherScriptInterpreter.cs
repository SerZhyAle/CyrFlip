using System;
using System.IO;
using System.Text;

namespace CyrFlip
{
    /// <summary>
    /// Maps a script scenario to the interpreter that runs it, so the launcher never depends on the
    /// machine's file associations. Windows deliberately gives .ps1 no "open" verb, which makes a
    /// .ps1 impossible to shell-execute by path; .bat/.cmd do have one, but it is machine state that
    /// other software can hijack or remove. Handing both to an explicit interpreter makes a scenario
    /// behave identically everywhere. Port of OneClickRunner's <c>ScriptInterpreter</c> - the quoting
    /// is load-bearing and must not be "simplified" (tech plan §2.1).
    /// </summary>
    internal static class LauncherScriptInterpreter
    {
        /// <summary>
        /// True when <paramref name="scriptPath"/> names a script the launcher runs itself, in which
        /// case <paramref name="interpreter"/>/<paramref name="arguments"/> describe how to start it.
        /// False for anything the shell should open as before (an .exe, a document, a URL).
        /// </summary>
        public static bool TryResolve(string? scriptPath, string? scenarioArguments,
            out string interpreter, out string arguments)
        {
            interpreter = string.Empty;
            arguments = string.Empty;

            string script = scriptPath?.Trim() ?? string.Empty;
            string extra = string.IsNullOrWhiteSpace(scenarioArguments) ? string.Empty : " " + scenarioArguments!.Trim();

            switch (ScriptExtension(script))
            {
                case ".ps1":
                    interpreter = PowerShellHost();
                    // -File must stay last: PowerShell treats every following token as a script
                    // argument. Bypass applies to this launch only and is what lets a scenario run
                    // under the default machine policy, which blocks unsigned scripts.
                    arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"{extra}";
                    return true;

                case ".bat":
                case ".cmd":
                    // By its System32 path (S0034 LS2-7): a bare "cmd.exe" is found by ShellExecute's
                    // own search, which starts in the current directory - and with RunAsAdmin that
                    // search, not a validated path, would pick what is elevated.
                    interpreter = LauncherExecution.CmdPath;
                    // The one cmd quoting form that survives BOTH a path with spaces and quoted
                    // arguments: /s makes cmd strip the outer pair and run the remainder verbatim.
                    // Without /s, arguments containing quotes push the line over cmd's two-quote rule
                    // and it strips the wrong ones, mangling the command.
                    // cmd reads this line itself, so both halves are escaped (CYRFLP-0460).
                    arguments = $"/s /c \"\"{EscapePercent(script)}\"{EscapePercent(QuoteForCmd(extra))}\"";
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Puts every <c>&amp; | &lt; &gt; ^</c> that stands outside the user's own quotes inside a quote
        /// pair, so neither cmd nor the script's <c>%*</c> reads it as an operator (CYRFLP-0460). A word
        /// with no quotes of its own is quoted whole (<c>%~1</c> then gives the text exactly); inside a
        /// word that has quotes, or ends in a backslash, only the run of operators is wrapped. Anything
        /// else is returned as typed, except that an unpaired quote is closed when operators are
        /// present. A line break becomes a space: cmd would drop what follows it.
        /// </summary>
        private static string QuoteForCmd(string text)
        {
            text = text.Replace('\r', ' ').Replace('\n', ' ');
            var result = new StringBuilder(text.Length);
            int start = 0;
            bool quoted = false;
            for (int i = 0; i <= text.Length; i++)
            {
                if (i < text.Length)
                {
                    if (text[i] == '"') quoted = !quoted;
                    if (quoted || (text[i] != ' ' && text[i] != '\t')) continue;
                }
                AppendWord(result, text.Substring(start, i - start));
                if (i < text.Length) result.Append(text[i]);
                start = i + 1;
            }
            // An unpaired quote would swallow the rest of the script's own line that holds %*.
            if (quoted && text.IndexOfAny(CmdOperators) >= 0)
                result.Append('"');
            return result.ToString();
        }

        private static void AppendWord(StringBuilder result, string word)
        {
            bool quoted = false, unsafeFound = false;
            var wrapped = new StringBuilder(word.Length + 2);
            for (int i = 0; i < word.Length; i++)
            {
                char c = word[i];
                if (c == '"') quoted = !quoted;
                if (quoted || !IsCmdOperator(c))
                {
                    wrapped.Append(c);
                    continue;
                }
                unsafeFound = true;
                wrapped.Append('"');
                while (i < word.Length && IsCmdOperator(word[i])) wrapped.Append(word[i++]);
                wrapped.Append('"');
                i--;
            }

            if (!unsafeFound)
                result.Append(word);
            else if (word.IndexOf('"') < 0 && word[word.Length - 1] != '\\')
                result.Append('"').Append(word).Append('"');
            else
                result.Append(wrapped);
        }

        private static readonly char[] CmdOperators = { '&', '|', '<', '>', '^' };

        private static bool IsCmdOperator(char c) => Array.IndexOf(CmdOperators, c) >= 0;

        /// <summary>
        /// cmd expands <c>%NAME%</c> even inside quotes and has no escape for <c>%</c> on a command line.
        /// <c>%cd:~,%</c> expands to nothing, so <c>%%cd:~,%</c> arrives as one literal <c>%</c>.
        /// </summary>
        private static string EscapePercent(string text) => text.Replace("%", "%%cd:~,%");

        /// <summary>
        /// Whether <see cref="TryResolve"/> would run <paramref name="path"/> through an interpreter -
        /// without probing for the PowerShell host, so a caller that only wants to name the kind of
        /// target pays nothing for it.
        /// </summary>
        public static bool IsScript(string path)
        {
            switch (ScriptExtension(path?.Trim() ?? string.Empty))
            {
                case ".ps1":
                case ".bat":
                case ".cmd":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>The extension to dispatch on; empty for anything that is not run as a local script.</summary>
        private static string ScriptExtension(string path)
        {
            // An http(s) target belongs to the browser even when its URL happens to end in .ps1.
            if (Uri.TryCreate(path, UriKind.Absolute, out Uri? uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                return string.Empty;

            try
            {
                return Path.GetExtension(path).ToLowerInvariant();
            }
            catch (ArgumentException)
            {
                return string.Empty; // invalid path characters: let the shell path report it
            }
        }

        /// <summary>
        /// PowerShell 7 when it is installed, Windows PowerShell otherwise. 7 is preferred because a
        /// script written for it can fail under 5.1, and its installer does not always put it on PATH,
        /// so its default location is probed too. Every answer is a full path; Windows PowerShell is
        /// taken from System32, where every supported Windows has it (S0034 LS2-7).
        /// </summary>
        internal static string PowerShellHost()
        {
            string? onPath = LauncherExecution.ResolveOnPath("pwsh.exe");
            if (onPath != null)
                return onPath;

            string installed = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
            if (File.Exists(installed))
                return installed;

            return WindowsPowerShellPath;
        }

        /// <summary>Windows PowerShell 5.1, by its System32 path.</summary>
        internal static string WindowsPowerShellPath
            => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    }
}
