using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace CyrFlip.Tests
{
    public class DefenderExclusionTests
    {
        [Fact]
        public void CollectPaths_IncludesResolvedExeSiblingCliAndCarriedFileDo()
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                @"C:\Apps\CyrFlip\CyrFlip.exe",
                @"C:\Users\me\AppData\Local\Microsoft\WinGet\Links\CyrFlip.exe",
                @"C:\Apps\CyrFlip\cyrflip.com",
                @"C:\Apps\CyrFlip\filedo\filedo.carried",
                @"C:\Apps\CyrFlip\filedo\filedo.exe",
            };

            IReadOnlyList<string> paths = DefenderExclusion.CollectPaths(
                executablePath: @"C:\Users\me\AppData\Local\Microsoft\WinGet\Links\CyrFlip.exe",
                fileExists: p => existing.Contains(p),
                resolveFinalPath: _ => @"C:\Apps\CyrFlip\CyrFlip.exe");

            Assert.Equal(new[]
            {
                @"C:\Apps\CyrFlip\CyrFlip.exe",
                @"C:\Users\me\AppData\Local\Microsoft\WinGet\Links\CyrFlip.exe",
                @"C:\Apps\CyrFlip\cyrflip.com",
                @"C:\Apps\CyrFlip\filedo\filedo.exe",
            }, paths);
        }

        [Fact]
        public void CollectPaths_SkipsFileDoWithoutCarriedMarkerAndDeduplicates()
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                @"C:\Tools\CyrFlip.exe",
                @"C:\Tools\filedo\filedo.exe",
            };

            IReadOnlyList<string> paths = DefenderExclusion.CollectPaths(
                executablePath: @"C:\Tools\CyrFlip.exe",
                fileExists: p => existing.Contains(p),
                resolveFinalPath: p => p);

            Assert.Single(paths);
            Assert.Equal(@"C:\Tools\CyrFlip.exe", paths[0]);
        }

        [Fact]
        public void CollectPaths_ReturnsEmptyWhenExecutableMissing()
        {
            IReadOnlyList<string> paths = DefenderExclusion.CollectPaths(
                executablePath: @"C:\Missing\CyrFlip.exe",
                fileExists: _ => false,
                resolveFinalPath: p => p);

            Assert.Empty(paths);
        }

        [Fact]
        public void BuildPowerShellScript_EscapesSingleQuotesAndUsesAddMpPreference()
        {
            string script = DefenderExclusion.BuildPowerShellScript(
                new[] { @"C:\O'Brien & Co\CyrFlip.exe", @"C:\Apps\cyrflip.com" },
                @"C:\Temp\err'1.txt");

            Assert.Contains("Add-MpPreference -ExclusionPath @('C:\\O''Brien & Co\\CyrFlip.exe', 'C:\\Apps\\cyrflip.com')", script);
            Assert.Contains("'C:\\Temp\\err''1.txt'", script);
            Assert.Contains("$ErrorActionPreference = 'Stop'", script);
            Assert.Contains("exit 1", script);
        }

        [Fact]
        public void BuildPowerShellScript_RejectsControlCharsAndRelativePaths()
        {
            Assert.Throws<ArgumentException>(() => DefenderExclusion.BuildPowerShellScript(Array.Empty<string>()));
            Assert.Throws<ArgumentException>(() => DefenderExclusion.BuildPowerShellScript(new[] { "CyrFlip.exe" }));
            Assert.Throws<ArgumentException>(() => DefenderExclusion.BuildPowerShellScript(new[] { "C:\\Apps\\CyrFlip.exe\nStart-Process calc" }));
            Assert.Throws<ArgumentException>(() => DefenderExclusion.BuildPowerShellScript(new[] { @"C:\Apps\CyrFlip.exe" }, "C:\\Temp\\bad\r.txt"));
        }

        [Fact]
        public void BuildStartInfo_ConfiguresElevatedHiddenEncodedPowerShell()
        {
            ProcessStartInfo psi = DefenderExclusion.BuildStartInfo(
                new[] { @"C:\Apps\CyrFlip.exe" },
                errorFilePath: null,
                fileExists: _ => true);

            Assert.Equal("runas", psi.Verb);
            Assert.True(psi.UseShellExecute);
            Assert.Equal(ProcessWindowStyle.Hidden, psi.WindowStyle);
            Assert.True(psi.CreateNoWindow);
            Assert.EndsWith(@"WindowsPowerShell\v1.0\powershell.exe", psi.FileName, StringComparison.OrdinalIgnoreCase);

            const string prefix = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand ";
            Assert.StartsWith(prefix, psi.Arguments);
            string encoded = psi.Arguments.Substring(prefix.Length);
            string decoded = Encoding.Unicode.GetString(Convert.FromBase64String(encoded));
            Assert.Contains("Add-MpPreference -ExclusionPath @('C:\\Apps\\CyrFlip.exe')", decoded);
        }

        [Fact]
        public void Add_MapsRunnerOutcomesAndLogsSafeTokens()
        {
            var logs = new List<string>();
            var paths = new[] { @"C:\Users\SecretName\CyrFlip.exe" };

            DefenderExclusionResult added = DefenderExclusion.Add(
                paths,
                runner: _ => new DefenderProcessResult(0, cancelled: false),
                log: logs.Add);
            Assert.Equal(DefenderExclusionStatus.Added, added.Status);

            DefenderExclusionResult cancelled = DefenderExclusion.Add(
                paths,
                runner: _ => new DefenderProcessResult(1223, cancelled: true),
                log: logs.Add);
            Assert.Equal(DefenderExclusionStatus.Cancelled, cancelled.Status);

            DefenderExclusionResult failed = DefenderExclusion.Add(
                paths,
                runner: _ => new DefenderProcessResult(1, cancelled: false, errorDetail: "Defender disabled"),
                log: logs.Add);
            Assert.Equal(DefenderExclusionStatus.Failed, failed.Status);
            Assert.Equal("Defender disabled", failed.ErrorDetail);

            DefenderExclusionResult empty = DefenderExclusion.Add(
                Array.Empty<string>(),
                runner: _ => throw new InvalidOperationException("Should not run"),
                log: logs.Add);
            Assert.Equal(DefenderExclusionStatus.NoPaths, empty.Status);

            Assert.Equal(4, logs.Count);
            Assert.All(logs, line => Assert.DoesNotContain("SecretName", line));
        }
    }
}
