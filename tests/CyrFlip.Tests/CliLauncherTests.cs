using System;
using System.Collections.Generic;
using CyrFlip.Cli;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Pure unit tests for the <c>cyrflip.com</c> console-subsystem companion launcher (CYRFLP-0235):
    /// Win32 argument quoting, detached-launch detection, extended path prefix stripping, and sibling
    /// executable resolution across direct folders, symlinks, hardlinks, and self-recursion guards.
    /// </summary>
    public class CliLauncherTests
    {
        [Fact]
        public void BuildArgumentsReturnsEmptyForEmptyInput()
        {
            Assert.Equal("", CliLauncher.BuildArguments(Array.Empty<string>()));
            Assert.Equal("", CliLauncher.BuildArguments(null));
        }

        [Theory]
        [InlineData("status", "status")]
        [InlineData("commands|--json", "commands --json")]
        [InlineData("note|add|--text|hello world", "note add --text \"hello world\"")]
        [InlineData("text|flip-case|--text|", "text flip-case --text \"\"")]
        [InlineData("note|add|--text|say \"hi\"", "note add --text \"say \\\"hi\\\"\"")]
        [InlineData("note|export|--out|C:\\my folder\\", "note export --out \"C:\\my folder\\\\\"")]
        [InlineData("note|add|--text|a\\\"b", "note add --text \"a\\\\\\\"b\"")]
        [InlineData("note|add|--text|a\\b c", "note add --text \"a\\b c\"")]
        [InlineData("note|add|--text|plain\\path", "note add --text plain\\path")]
        [InlineData("note|add|--text|привет мир", "note add --text \"привет мир\"")]
        public void BuildArgumentsQuotesWin32CommandLinesExact(string joined, string expected)
        {
            string[] args = joined.Split('|');
            Assert.Equal(expected, CliLauncher.BuildArguments(args));
        }

        [Fact]
        public void ShouldLaunchDetachedForBareStartAndTrayLegacyTokensOnly()
        {
            Assert.True(CliLauncher.ShouldLaunchDetached(Array.Empty<string>()));
            Assert.True(CliLauncher.ShouldLaunchDetached(null));
            Assert.True(CliLauncher.ShouldLaunchDetached(new[] { "/launcher-settings" }));
            Assert.True(CliLauncher.ShouldLaunchDetached(new[] { "/LAUNCHER-SETTINGS" }));
            Assert.True(CliLauncher.ShouldLaunchDetached(new[] { "/clipboard-send" }));
            Assert.True(CliLauncher.ShouldLaunchDetached(new[] { "/clipboard-get" }));

            Assert.False(CliLauncher.ShouldLaunchDetached(new[] { "status" }));
            Assert.False(CliLauncher.ShouldLaunchDetached(new[] { "version", "--json" }));
            Assert.False(CliLauncher.ShouldLaunchDetached(new[] { "show" }));
            Assert.False(CliLauncher.ShouldLaunchDetached(new[] { "quit" }));
            Assert.False(CliLauncher.ShouldLaunchDetached(new[] { "/exit" }));
            Assert.False(CliLauncher.ShouldLaunchDetached(new[] { "/launcher-run:00000000-0000-0000-0000-000000000001" }));
            Assert.False(CliLauncher.ShouldLaunchDetached(new[] { "unknown-verb" }));
        }

        [Theory]
        [InlineData(@"\\?\C:\Apps\CyrFlip\cyrflip.com", @"C:\Apps\CyrFlip\cyrflip.com")]
        [InlineData(@"\\?\UNC\server\share\CyrFlip\cyrflip.com", @"\\server\share\CyrFlip\cyrflip.com")]
        [InlineData(@"C:\Apps\CyrFlip\cyrflip.com", @"C:\Apps\CyrFlip\cyrflip.com")]
        public void StripExtendedPrefixNormalizesWin32Paths(string input, string expected)
        {
            Assert.Equal(expected, CliLauncher.StripExtendedPrefix(input));
        }

        [Fact]
        public void ResolveTargetExePrefersMainlineThenLegacyInSameFolder()
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                @"C:\Apps\CyrFlip\CyrFlip.exe",
                @"C:\Apps\CyrFlip\CyrFlip_x86.exe",
            };

            string? target = CliLauncher.ResolveTargetExe(
                @"C:\Apps\CyrFlip\cyrflip.com",
                existing.Contains,
                _ => null,
                _ => Array.Empty<string>(),
                (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase));

            Assert.Equal(@"C:\Apps\CyrFlip\CyrFlip.exe", target);

            existing.Remove(@"C:\Apps\CyrFlip\CyrFlip.exe");
            string? legacy = CliLauncher.ResolveTargetExe(
                @"C:\Apps\CyrFlip\cyrflip.com",
                existing.Contains,
                _ => null,
                _ => Array.Empty<string>(),
                (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase));

            Assert.Equal(@"C:\Apps\CyrFlip\CyrFlip_x86.exe", legacy);
        }

        [Fact]
        public void ResolveTargetExeFollowsSymlinkFromWinGetLinks()
        {
            const string linkPath = @"C:\Users\u\AppData\Local\Microsoft\WinGet\Links\cyrflip.com";
            const string realLauncher = @"C:\Users\u\AppData\Local\Microsoft\WinGet\Packages\SerZhyAle.CyrFlip\cyrflip.com";
            const string realExe = @"C:\Users\u\AppData\Local\Microsoft\WinGet\Packages\SerZhyAle.CyrFlip\CyrFlip.exe";

            string? target = CliLauncher.ResolveTargetExe(
                linkPath,
                p => string.Equals(p, realExe, StringComparison.OrdinalIgnoreCase),
                _ => realLauncher,
                _ => Array.Empty<string>(),
                (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase));

            Assert.Equal(realExe, target);
        }

        [Fact]
        public void ResolveTargetExeFollowsHardlinkAndNeverRecursesIntoSelfAlias()
        {
            // Simulate a WinGet link named cyrflip.exe hardlinked to Packages\...\cyrflip.com:
            // candidate Links\CyrFlip.exe is the same file as selfPath and must be skipped.
            const string linkPath = @"C:\Users\u\AppData\Local\Microsoft\WinGet\Links\cyrflip.exe";
            const string realLauncher = @"C:\Users\u\AppData\Local\Microsoft\WinGet\Packages\SerZhyAle.CyrFlip\cyrflip.com";
            const string realExe = @"C:\Users\u\AppData\Local\Microsoft\WinGet\Packages\SerZhyAle.CyrFlip\CyrFlip.exe";

            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { linkPath, realLauncher, realExe };
            string? target = CliLauncher.ResolveTargetExe(
                linkPath,
                existing.Contains,
                _ => null,
                _ => new[] { linkPath, realLauncher },
                (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(a, linkPath, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(b, realLauncher, StringComparison.OrdinalIgnoreCase)));

            Assert.Equal(realExe, target);
        }

        [Fact]
        public void ResolveTargetExeReturnsNullWhenSiblingMissing()
        {
            string? target = CliLauncher.ResolveTargetExe(
                @"C:\Temp\cyrflip.com",
                _ => false,
                _ => null,
                _ => Array.Empty<string>(),
                (a, b) => false);

            Assert.Null(target);
        }
    }
}
