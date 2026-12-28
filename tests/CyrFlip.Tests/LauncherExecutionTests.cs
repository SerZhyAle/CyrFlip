using System;
using System.Diagnostics;
using System.IO;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The pure halves of the launch pipeline: target validation, PATH resolution, interpreter
    /// choice with its load-bearing quoting, yt-dlp link validation and the yt-dlp command shape
    /// (the untrusted link must reach cmd only through the environment). Nothing here starts a
    /// process.
    /// </summary>
    public class LauncherExecutionTests
    {
        private static string Identity(string ru) => ru; // the translator seam, untranslated for tests

        // ---- Target validation ----

        [Fact]
        public void EmptyPathIsRejected()
        {
            Assert.False(LauncherExecution.TryResolveTarget("", null, Identity, out string? error));
            Assert.Equal("The scenario has no path set.", error);
        }

        [Fact]
        public void ExistingFilePasses()
        {
            string self = typeof(LauncherExecutionTests).Assembly.Location;
            Assert.True(LauncherExecution.TryResolveTarget(self, null, Identity, out _));
        }

        [Theory]
        [InlineData("https://example.com/watch?v=1")]
        [InlineData("http://example.com")]
        public void HttpUrlsPass(string url)
            => Assert.True(LauncherExecution.TryResolveTarget(url, null, Identity, out _));

        [Fact]
        public void PathRelativeToTheWorkingDirectoryPasses()
        {
            string self = typeof(LauncherExecutionTests).Assembly.Location;
            Assert.True(LauncherExecution.TryResolveTarget(
                Path.GetFileName(self), Path.GetDirectoryName(self), Identity, out _));
        }

        [Fact]
        public void RootedMissingPathFailsWithTheFileMessage()
        {
            Assert.False(LauncherExecution.TryResolveTarget(
                @"C:\definitely\not\here.exe", null, Identity, out string? error));
            Assert.Contains(@"C:\definitely\not\here.exe", error);
        }

        [Fact]
        public void BareCommandResolvableOnPathPasses()
            => Assert.True(LauncherExecution.TryResolveTarget("cmd.exe", null, Identity, out _));

        [Fact]
        public void BareCommandWithoutExtensionResolvesThroughPathext()
            => Assert.NotNull(LauncherExecution.ResolveOnPath("cmd"));

        [Fact]
        public void UnresolvableCommandFails()
        {
            Assert.False(LauncherExecution.TryResolveTarget(
                "cyrflip-no-such-command-xyz", null, Identity, out string? error));
            Assert.Contains("cyrflip-no-such-command-xyz", error);
        }

        // ---- yt-dlp link validation and command shape ----

        [Theory]
        [InlineData("https://a/b\"c")]
        [InlineData("https://a/b\r\nwhoami")]
        [InlineData("https://a/\tb")]
        public void LinksWithQuotesOrControlCharactersAreRejected(string link)
            => Assert.NotNull(LauncherExecution.ValidateYtDlpLink(link, Identity));

        [Fact]
        public void OrdinaryLinkWithShellMetacharactersIsAccepted()
            => Assert.Null(LauncherExecution.ValidateYtDlpLink("https://x.test/watch?v=1&list=2|3<4>5", Identity));

        [Fact]
        public void YtDlpCommandCarriesTheLinkOnlyInTheEnvironment()
        {
            var scenario = new LauncherScenario { Type = LauncherScenarioType.YtDlp };
            string hostileLink = "https://x.test/a?b=1&c=2|whoami<x>y";
            ProcessStartInfo info = LauncherExecution.BuildYtDlpStartInfo(scenario, hostileLink, @"C:\Downloads", YtDlpPath);

            Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), info.FileName);
            // The command line references the variable, never the raw link - so &, |, <, > can
            // never become shell operators.
            Assert.DoesNotContain(hostileLink, info.Arguments);
            Assert.Contains("\"%" + LauncherExecution.YtDlpLinkVariable + "%\"", info.Arguments);
            Assert.Equal(hostileLink, info.EnvironmentVariables[LauncherExecution.YtDlpLinkVariable]);
            Assert.False(info.UseShellExecute); // required for the environment to transfer
        }

        private const string YtDlpPath = @"C:\Tools\yt-dlp.exe";

        private static string YtDlpHead => "/s /k \"\"" + YtDlpPath + "\" --ignore-config ";
        private static string FolderArg => "-P \"%" + LauncherExecution.YtDlpFolderVariable + "%\" ";
        private static string LinkTail => "-- \"%" + LauncherExecution.YtDlpLinkVariable + "%\"\"";

        /// <summary>
        /// S0008 LS-4: the full path that was resolved on PATH (cmd would search the download folder
        /// first), "--" before the link so it can never be an option, and no current-directory search
        /// for anything cmd starts itself.
        /// </summary>
        [Fact]
        public void YtDlpIsStartedByItsFullPathWithTheLinkAfterDoubleDash()
        {
            var scenario = new LauncherScenario { Type = LauncherScenarioType.YtDlp };
            ProcessStartInfo info = LauncherExecution.BuildYtDlpStartInfo(scenario, "https://x.test/v", @"C:\D", YtDlpPath);
            Assert.Equal(YtDlpHead + FolderArg + LinkTail, info.Arguments);
            Assert.Equal("1", info.EnvironmentVariables["NoDefaultCurrentDirectoryInExePath"]);
        }

        [Fact]
        public void YtDlpFormatTokensAreQuotedBeforeTheDoubleDash()
        {
            var scenario = new LauncherScenario { Type = LauncherScenarioType.YtDlp, YtDlpFormat = "-f bestvideo[height<=1080]+bestaudio" };
            ProcessStartInfo info = LauncherExecution.BuildYtDlpStartInfo(scenario, "https://x.test/v", @"C:\D", YtDlpPath);
            Assert.Equal(YtDlpHead + FolderArg + "\"-f\" \"bestvideo[height<=1080]+bestaudio\" " + LinkTail, info.Arguments);
        }

        /// <summary>
        /// S0034 LS2-2: yt-dlp reads a "home" yt-dlp.conf from the -P folder, or without -P from its
        /// current directory - the download folder, where a web page can drop one. So no config is
        /// read but the user's own, named explicitly; the folder goes to -P through the environment
        /// (a UNC folder cannot be cmd's current directory), and cmd starts in the user profile.
        /// </summary>
        [Fact]
        public void YtDlpReadsNoConfigButTheUsersOwnAndGetsTheFolderAsAnOption()
        {
            var scenario = new LauncherScenario { Type = LauncherScenarioType.YtDlp };
            var configs = new[] { @"C:\Users\u\AppData\Roaming\yt-dlp\config" };
            ProcessStartInfo info = LauncherExecution.BuildYtDlpStartInfo(scenario, "https://x.test/v", @"\\nas\video", YtDlpPath, configs);

            Assert.Equal(YtDlpHead + "--config-locations \"%" + LauncherExecution.YtDlpConfigVariable + "1%\" "
                + FolderArg + LinkTail, info.Arguments);
            Assert.Equal(configs[0], info.EnvironmentVariables[LauncherExecution.YtDlpConfigVariable + "1"]);
            Assert.Equal(@"\\nas\video", info.EnvironmentVariables[LauncherExecution.YtDlpFolderVariable]);
            Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), info.WorkingDirectory);
            Assert.DoesNotContain("nas", info.Arguments);
        }

        /// <summary>A trailing separator would make yt-dlp read <c>"D:\"</c> as an escaped quote.</summary>
        [Theory]
        [InlineData(@"D:\", @"D:\.")]
        [InlineData(@"D:\Media\", @"D:\Media\.")]
        [InlineData(@"D:\Media", @"D:\Media")]
        public void TheFolderNeverEndsInABackslashInsideItsQuotes(string folder, string expected)
            => Assert.Equal(expected, LauncherExecution.QuotableFolder(folder));

        private static readonly Func<string, string?> NoEnvironment = _ => null;

        [Fact]
        public void TheUsersOwnConfigsAreFoundInYtDlpsOrder()
        {
            var disk = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                @"C:\Tools\yt-dlp.conf",                      // portable, beside the exe
                @"C:\AppData\yt-dlp\config",                  // the first user config
                @"C:\Users\u\yt-dlp.conf",                    // a later one - yt-dlp stops at the first
            };
            var found = LauncherExecution.YtDlpConfigLocations(YtDlpPath, @"C:\Users\u\Downloads", disk.Contains,
                name => name == "APPDATA" ? @"C:\AppData" : null, @"C:\Users\u");
            Assert.Equal(new[] { @"C:\Tools\yt-dlp.conf", @"C:\AppData\yt-dlp\config" }, found);
        }

        [Fact]
        public void NoConfigIsTakenFromTheDownloadFolder()
        {
            // yt-dlp.exe downloaded into Downloads, and a planted yt-dlp.conf beside it.
            var disk = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                @"C:\Users\u\Downloads\yt-dlp.conf",
            };
            var found = LauncherExecution.YtDlpConfigLocations(@"C:\Users\u\Downloads\yt-dlp.exe",
                @"C:\Users\u\Downloads\", disk.Contains, NoEnvironment, @"C:\Users\u");
            Assert.Empty(found);
        }

        /// <summary>A stored format outside the allowed set is kept in the scenario but never reaches cmd.</summary>
        [Theory]
        [InlineData("-f best & calc")]
        [InlineData("-o %USERPROFILE%/x")]
        [InlineData("-f \"best\"")]
        [InlineData("-f best|more")]
        [InlineData("-f best^x")]
        public void AFormatWithShellMetacharactersIsNotPassed(string format)
        {
            Assert.False(LauncherExecution.IsValidYtDlpFormat(format));
            var scenario = new LauncherScenario { Type = LauncherScenarioType.YtDlp, YtDlpFormat = format };
            ProcessStartInfo info = LauncherExecution.BuildYtDlpStartInfo(scenario, "https://x.test/v", @"C:\D", YtDlpPath);
            Assert.DoesNotContain("best", info.Arguments);
            Assert.DoesNotContain("USERPROFILE", info.Arguments);
        }

        [Fact]
        public void AnOverlongFormatIsNotPassed()
            => Assert.False(LauncherExecution.IsValidYtDlpFormat("-f " + new string('a', LauncherExecution.MaxYtDlpFormatLength)));

        [Theory]
        [InlineData("")]
        [InlineData("-f bestvideo+bestaudio")]
        [InlineData("-x --audio-format mp3")]
        // The set is the one open decision 2 of S0008 fixed: no quote, %, ^, &, | - nothing cmd reads.
        public void AnOrdinaryFormatIsValid(string format)
            => Assert.True(LauncherExecution.IsValidYtDlpFormat(format));

        [Theory]
        [InlineData("-x")]
        [InlineData("--exec calc")]
        [InlineData("ftp://x.test/v")]
        [InlineData("x.test/v")]
        [InlineData("file:///C:/x")]
        public void ALinkMustBeAnAbsoluteHttpAddress(string link)
            => Assert.NotNull(LauncherExecution.ValidateYtDlpLink(link, Identity));

        // ---- What is validated is what is started (S0008 LS-6) ----

        [Fact]
        public void AScriptFoundOnlyOnPathIsStartedByItsAbsolutePath()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cyrflip-path-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string script = Path.Combine(dir, "tool.ps1");
                File.WriteAllText(script, "");
                Assert.True(LauncherExecution.TryResolveTarget("tool.ps1", null, Identity,
                    out string? resolved, out _, pathVariable: dir));
                Assert.Equal(script, resolved);

                var scenario = new LauncherScenario { Path = "tool.ps1", RunAsAdmin = true };
                ProcessStartInfo info = LauncherExecution.BuildStartInfo(scenario, resolved!);
                Assert.Contains("-File \"" + script + "\"", info.Arguments);
                Assert.Equal("runas", info.Verb);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void ABareExecutableOnPathIsElevatedByItsAbsolutePath()
        {
            Assert.True(LauncherExecution.TryResolveTarget("cmd.exe", null, Identity, out string? resolved, out _));
            Assert.True(Path.IsPathRooted(resolved));
            ProcessStartInfo info = LauncherExecution.BuildStartInfo(new LauncherScenario { Path = "cmd.exe", RunAsAdmin = true }, resolved!);
            Assert.Equal(resolved, info.FileName);
        }

        /// <summary>A relative PATH entry is the current directory - exactly the search being avoided.</summary>
        [Fact]
        public void ARelativePathEntryIsNotSearched()
            => Assert.Null(LauncherExecution.ResolveOnPath("cmd.exe", "." + Path.PathSeparator + @"relative\dir"));

        [Fact]
        public void EmptyOutputFolderDefaultsToDownloads()
        {
            var scenario = new LauncherScenario { Type = LauncherScenarioType.YtDlp };
            string folder = LauncherExecution.ResolveYtDlpOutputFolder(scenario);
            Assert.EndsWith("Downloads", folder);
            scenario.YtDlpOutputFolder = @"D:\Media";
            Assert.Equal(@"D:\Media", LauncherExecution.ResolveYtDlpOutputFolder(scenario));
        }

        // ---- Script interpreter (the quoting is the OneClickRunner-proven shape) ----

        [Fact]
        public void Ps1GoesToPowerShellWithBypassAndTrailingFile()
        {
            Assert.True(LauncherScriptInterpreter.TryResolve(
                @"C:\my scripts\do it.ps1", "-x \"1 2\"", out string interpreter, out string args));
            Assert.Contains("powershell", interpreter, StringComparison.OrdinalIgnoreCase);
            // -File must stay last so every following token belongs to the script.
            Assert.Equal("-NoProfile -ExecutionPolicy Bypass -File \"C:\\my scripts\\do it.ps1\" -x \"1 2\"", args);
        }

        [Theory]
        [InlineData(@"C:\tools\build all.bat")]
        [InlineData(@"C:\tools\build all.cmd")]
        public void BatAndCmdUseTheDoubleQuotedSlashSForm(string script)
        {
            Assert.True(LauncherScriptInterpreter.TryResolve(script, "-y \"a b\"", out string interpreter, out string args));
            // By its System32 path, never a bare name ShellExecute would search for (S0034 LS2-7).
            Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), interpreter);
            // /s /c "" script "..." - the one form that survives a spaced path AND quoted arguments.
            Assert.Equal("/s /c \"\"" + script + "\" -y \"a b\"\"", args);
        }

        /// <summary>CYRFLP-0460: an argument is data - cmd must neither run nor expand any of it.</summary>
        [Theory]
        [InlineData("-y \"a & b\"  c", "-y \"a & b\"  c")]
        [InlineData("hello & echo INJECTED > \"C:\\x.txt\"", "hello \"&\" echo INJECTED \">\" \"C:\\x.txt\"")]
        [InlineData("a=1&b=2 x|y ^ <z", "\"a=1&b=2\" \"x|y\" \"^\" \"<z\"")]
        [InlineData("--n=\"a b\"&calc", "--n=\"a b\"\"&\"calc")]
        [InlineData("dir&\\", "dir\"&\"\\")]
        [InlineData("%TEMP% 100%", "%%cd:~,%TEMP%%cd:~,% 100%%cd:~,%")]
        [InlineData("one\r\ntwo", "one  two")]
        [InlineData("say \"x & y", "say \"x & y\"")]
        [InlineData("say \"x", "say \"x")]
        public void CmdArgumentsCannotRunOrExpandAnything(string typed, string onTheLine)
        {
            Assert.True(LauncherScriptInterpreter.TryResolve(@"C:\t\a.cmd", typed, out _, out string args));
            Assert.Equal("/s /c \"\"C:\\t\\a.cmd\" " + onTheLine + "\"", args);
        }

        [Fact]
        public void APercentInTheScriptPathIsNotExpanded()
        {
            Assert.True(LauncherScriptInterpreter.TryResolve(@"C:\%TEMP%\a.cmd", null, out _, out string args));
            Assert.Equal("/s /c \"\"C:\\%%cd:~,%TEMP%%cd:~,%\\a.cmd\"\"", args);
        }

        [Theory]
        [InlineData(@"C:\Windows\System32\calc.exe")]
        [InlineData("https://example.com/run.ps1")] // an http .ps1 belongs to the browser
        [InlineData(@"C:\docs\readme.txt")]
        public void NonScriptsAreLeftToTheShell(string path)
            => Assert.False(LauncherScriptInterpreter.TryResolve(path, null, out _, out _));

        [Fact]
        public void PowerShellHostAlwaysResolvesToAFullPath()
            => Assert.True(Path.IsPathRooted(LauncherScriptInterpreter.PowerShellHost()));

        [Fact]
        public void WindowsPowerShellIsTakenFromSystem32()
            => Assert.Equal(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                LauncherScriptInterpreter.WindowsPowerShellPath);

        // ---- What launcher.log may say (S0010 TD-1) ----

        /// <summary>
        /// launcher.log goes into the log bundle, and a scenario's arguments are where tokens and
        /// connection strings live: no line the launch writes may carry the path or the arguments.
        /// </summary>
        [Fact]
        public void NoLaunchLineCarriesThePathOrTheArguments()
        {
            var scenario = new LauncherScenario
            {
                Id = new Guid("0b6c3f0e-1111-2222-3333-444455556666"),
                Name = "Deploy",
                Path = @"C:\secret-dir\deploy.exe",
                Arguments = "--token=SECRET-TOKEN",
            };
            string[] lines =
            {
                LauncherExecution.LaunchedLine(scenario, LauncherExecution.KindOf(scenario.Path), 42),
                LauncherExecution.BlockedLine(scenario),
                LauncherExecution.FailedLine(scenario, "exe",
                    new System.ComponentModel.Win32Exception(2, @"C:\secret-dir\deploy.exe --token=SECRET-TOKEN")),
                LauncherExecution.FailedLine(scenario, "exe", new InvalidOperationException("SECRET-TOKEN")),
            };

            foreach (string line in lines)
            {
                Assert.DoesNotContain("secret-dir", line);
                Assert.DoesNotContain("SECRET", line);
                Assert.Contains("'Deploy' [0b6c3f0e-1111-2222-3333-444455556666]", line);
            }
            Assert.Equal("Launched 'Deploy' [0b6c3f0e-1111-2222-3333-444455556666] (exe, pid=42, admin=False)", lines[0]);
            Assert.EndsWith("Win32Exception (Win32 error 2)", lines[2]);
        }

        [Theory]
        [InlineData(@"C:\x\tool.exe", "exe")]
        [InlineData(@"C:\x\tool.ps1", "script")]
        [InlineData(@"C:\x\tool.CMD", "script")]
        [InlineData("https://example.com/x.ps1", "url")]
        public void TheKindNamesTheTargetWithoutNamingIt(string resolved, string kind)
            => Assert.Equal(kind, LauncherExecution.KindOf(resolved));

        // ---- Extended-length and >259-char batch script paths (CYRFLP-0461) ----

        [Theory]
        [InlineData(@"\\?\C:\dir\run.cmd", @"C:\dir\run.cmd")]
        [InlineData(@"\\?\UNC\server\share\run.cmd", @"\\server\share\run.cmd")]
        [InlineData(@"\\?\Volume{00000000-0000-0000-0000-000000000000}\run.cmd", @"\\?\Volume{00000000-0000-0000-0000-000000000000}\run.cmd")]
        [InlineData(@"C:\dir\run.cmd", @"C:\dir\run.cmd")]
        public void ExtendedPathPrefixIsStrippedOnlyForDriveAndUncPaths(string input, string expected)
            => Assert.Equal(expected, LauncherExecution.StripExtendedPrefix(input));

        [Fact]
        public void ShortExtendedPrefixCmdPathIsStrippedForCmd()
        {
            bool ok = LauncherExecution.TryPrepareCmdTarget(
                @"\\?\C:\dir\run.cmd", () => false, _ => throw new InvalidOperationException("unexpected"),
                out string? target, out string? errorKey);
            Assert.True(ok);
            Assert.Equal(@"C:\dir\run.cmd", target);
            Assert.Null(errorKey);
        }

        [Fact]
        public void LongCmdPathStripsPrefixWhenLongPathsAreEnabled()
        {
            string plain = @"C:\" + new string('a', 340) + @"\run.cmd";
            bool ok = LauncherExecution.TryPrepareCmdTarget(
                @"\\?\" + plain, () => true, _ => throw new InvalidOperationException("unexpected"),
                out string? target, out string? errorKey);
            Assert.True(ok);
            Assert.Equal(plain, target);
            Assert.Null(errorKey);
        }

        [Fact]
        public void LongCmdPathUsesShortNameWhenLongPathsAreDisabled()
        {
            string longPath = @"\\?\C:\" + new string('a', 340) + @"\run.cmd";
            bool ok = LauncherExecution.TryPrepareCmdTarget(
                longPath, () => false, _ => @"\\?\C:\AAAAAA~1\run.cmd",
                out string? target, out string? errorKey);
            Assert.True(ok);
            Assert.Equal(@"C:\AAAAAA~1\run.cmd", target);
            Assert.Null(errorKey);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("overlong")]
        public void LongCmdPathWithoutShortNameOrLongPathsFailsClearly(string? shortMode)
        {
            string longPath = @"\\?\C:\" + new string('a', 340) + @"\run.cmd";
            string? shortened = shortMode == null ? null : longPath;
            bool ok = LauncherExecution.TryPrepareCmdTarget(
                longPath, () => false, _ => shortened,
                out string? target, out string? errorKey);
            Assert.False(ok);
            Assert.Null(target);
            Assert.Equal("The path to the file is too long.", errorKey);
        }

        [Fact]
        public void DevicePrefixCmdPathIsRejected()
        {
            bool ok = LauncherExecution.TryPrepareCmdTarget(
                @"\\?\Volume{00000000-0000-0000-0000-000000000000}\run.cmd", () => true, _ => null,
                out string? target, out string? errorKey);
            Assert.False(ok);
            Assert.Null(target);
            Assert.Equal("Could not start process.", errorKey);
        }
    }
}
