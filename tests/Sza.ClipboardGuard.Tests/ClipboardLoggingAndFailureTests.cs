using System;
using System.IO;
using System.Text.Json;
using Sza.ClipboardGuard;
using Xunit;

namespace Sza.ClipboardGuard.Tests
{
    public sealed class ClipboardLoggingAndFailureTests
    {
        [Theory]
        [InlineData(0L, "xs")]
        [InlineData(4096L, "xs")]
        [InlineData(4097L, "s")]
        [InlineData(1048576L, "s")]
        [InlineData(1048577L, "m")]
        [InlineData(67108864L, "m")]
        [InlineData(67108865L, "l")]
        [InlineData(1073741824L, "l")]
        [InlineData(1073741825L, "xl")]
        public void SizeClass_matches_exact_thresholds(long bytes, string expected)
        {
            Assert.Equal(expected, ClipboardLogHelper.SizeClass(bytes));
        }

        [Fact]
        public void FormatEvent_never_logs_exact_length_or_content()
        {
            string line = ClipboardLogHelper.FormatEvent("backup", "text", 123456, ClipboardFailureReason.OverCap);
            Assert.Equal("op=backup kind=text size=s outcome=OverCap", line);
            Assert.DoesNotContain("123456", line);
        }

        [Fact]
        public void OperationResult_maps_success_and_clipboard_failed_outcomes()
        {
            ClipboardOperationResult ok = ClipboardOperationResult.Ok();
            Assert.True(ok.Succeeded);
            Assert.False(ok.ClipboardFailed);
            Assert.Equal(ClipboardHandoffOutcome.Succeeded, ok.Outcome);
            Assert.Equal(ClipboardFailureReason.None, ok.FailureReason);

            ClipboardOperationResult fail = ClipboardOperationResult.Fail(ClipboardFailureReason.ClipboardBusy, "locked");
            Assert.False(fail.Succeeded);
            Assert.True(fail.ClipboardFailed);
            Assert.Equal(ClipboardHandoffOutcome.ClipboardFailed, fail.Outcome);
            Assert.Equal(ClipboardFailureReason.ClipboardBusy, fail.FailureReason);
            Assert.Equal("locked", fail.Detail);

            ClipboardOperationResult<string> failGeneric = ClipboardOperationResult<string>.Fail(ClipboardFailureReason.None);
            Assert.True(failGeneric.ClipboardFailed);
            Assert.Equal(ClipboardFailureReason.WriteFailed, failGeneric.FailureReason);
            Assert.Equal(ClipboardHandoffOutcome.ClipboardFailed, failGeneric.Outcome);
        }

        [Fact]
        public void Sza_library_json_metadata_matches_library_package_0_1_template()
        {
            string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Sza.ClipboardGuard", "sza-library.json"));
            Assert.True(File.Exists(path), "Missing sza-library.json at " + path);

            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("Sza.ClipboardGuard", root.GetProperty("libraryId").GetString());
            Assert.Matches(@"^\d{2}\.\d{4}\.\d{4}$", root.GetProperty("version").GetString()!);
            Assert.Matches(@"^[0-9a-f]{40}$", root.GetProperty("sourceCommit").GetString()!);
            JsonElement contracts = root.GetProperty("contracts");
            Assert.Equal(1, contracts.GetArrayLength());
            Assert.Equal("CLIPBOARD-GUARD", contracts[0].GetProperty("id").GetString());
            Assert.Equal("0.12", contracts[0].GetProperty("version").GetString());
        }
    }
}
