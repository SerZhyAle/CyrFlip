using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Sza.ClipboardGuard;
using Xunit;

namespace Sza.ClipboardGuard.Tests
{
    /// <summary>
    /// Catalog conformance runner for CLIPBOARD-GUARD vectors (slice 2 of CYRFLP-0587).
    /// Loads every vector file from the contracts catalog over <see cref="FakeClipboard"/>;
    /// never touches the Win32 clipboard. Writes the pack-gate report when
    /// <c>CLIPBOARDGUARD_VECTOR_RESULTS</c> points at a path.
    /// </summary>
    [CollectionDefinition("ClipboardGuardVectors")]
    public sealed class ClipboardGuardVectorsCollection : ICollectionFixture<VectorReportFixture>
    {
    }

    public sealed class VectorReportFixture : IDisposable
    {
        private readonly object _gate = new object();
        private readonly List<string> _ids = new List<string>();
        private readonly List<string> _versions = new List<string>();
        private int _ran;
        private int _failed;

        public void Record(string id, string version, int ran, int failed, int skipped)
        {
            if (skipped != 0) throw new InvalidOperationException("Vector run must not skip cases.");
            lock (_gate)
            {
                _ids.Add(id);
                _versions.Add(version);
                _ran += ran;
                _failed += failed;
            }
        }

        public void Dispose()
        {
            string? path = Environment.GetEnvironmentVariable("CLIPBOARDGUARD_VECTOR_RESULTS");
            if (string.IsNullOrEmpty(path)) return;
            string json = "{\"schemaVersion\":1,\"results\":[{\"id\":\"CLIPBOARD-GUARD\",\"version\":\"0.12\",\"ran\":" + _ran + ",\"failed\":" + _failed + ",\"skipped\":0}]}";
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }
    }

    [Collection("ClipboardGuardVectors")]
    public sealed class ClipboardGuardVectorsTests
    {
        private static readonly ClipboardFormatIds Ids = FakeClipboard.TestFormats;
        private const uint UnknownFormat = 0xC100;

        private readonly VectorReportFixture _report;

        public ClipboardGuardVectorsTests(VectorReportFixture report)
        {
            _report = report;
        }

        private static string VectorsDir()
        {
            string? root = Environment.GetEnvironmentVariable("SZA_CONTRACTS_ROOT");
            if (string.IsNullOrEmpty(root)) root = "P:\\Contracts";
            return Path.Combine(root, "clipboard-guard", "vectors");
        }

        private static JsonElement LoadCases(string file, string expectedContract, int expectedCount)
        {
            string text = File.ReadAllText(Path.Combine(VectorsDir(), file), Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            string contract = root.GetProperty("contract").GetString() ?? string.Empty;
            Assert.Equal(expectedContract, contract);
            JsonElement cases = root.GetProperty("cases");
            Assert.Equal(expectedCount, cases.GetArrayLength());
            return cases.Clone();
        }

        private static string Name(JsonElement c) => c.GetProperty("name").GetString() ?? "?";

        private static uint FormatId(string name)
        {
            switch (name)
            {
                case "CF_UNICODETEXT": return ClipboardFormats.CfUnicodeText;
                case "CF_DIB": return ClipboardFormats.CfDib;
                case "CF_DIBV5": return ClipboardFormats.CfDibV5;
                case "CF_HDROP": return ClipboardFormats.CfHDrop;
                case "CF_LOCALE": return ClipboardFormats.CfLocale;
                case "ExcludeClipboardContentFromMonitorProcessing": return Ids.ExcludeFromMonitor;
                case "Clipboard Viewer Ignore": return Ids.ViewerIgnore;
                case "CanIncludeInClipboardHistory": return Ids.CanIncludeInHistory;
                case "CanUploadToCloudClipboard": return Ids.CanUploadToCloud;
                case "Preferred DropEffect": return Ids.PreferredDropEffect;
                case "Shell IDList Array": return Ids.ShellIdListArray;
                case "PNG": return Ids.Png;
                default: return UnknownFormat;
            }
        }

        private static byte[] Pattern(int size, byte seed)
        {
            byte[] data = new byte[size];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)(seed + i * 31);
            return data;
        }

        [Fact]
        public void Backup_vectors_match_the_catalog()
        {
            JsonElement cases = LoadCases("backup.json", "CLIPBOARD-GUARD 0.12", 24);
            var failures = new List<string>();
            int ran = 0;
            foreach (JsonElement c in cases.EnumerateArray())
            {
                ran++;
                try
                {
                    RunBackupCase(c);
                }
                catch (Exception ex)
                {
                    failures.Add(Name(c) + ": " + ex.Message);
                }
            }
            _report.Record("CLIPBOARD-GUARD", "0.12", ran, failures.Count, 0);
            Assert.True(failures.Count == 0, "backup.json failures:\n" + string.Join("\n", failures));
        }

        private static void RunBackupCase(JsonElement c)
        {
            bool locked = c.GetProperty("locked").GetBoolean();
            var clip = new FakeClipboard { Locked = locked };
            var staged = new Dictionary<uint, byte[]>();
            foreach (JsonElement f in c.GetProperty("formats").EnumerateArray())
            {
                string format = f.GetProperty("format").GetString() ?? string.Empty;
                string state = f.GetProperty("state").GetString() ?? string.Empty;
                uint id = FormatId(format);
                if (state == "fails")
                {
                    clip.Failing(id);
                    continue;
                }
                int size = f.GetProperty("size").GetInt32();
                byte[] data = Pattern(size, (byte)(id & 0xFF));
                if ((format == "CF_UNICODETEXT" && size > ClipboardBackupEngine.MaxBackupTextBytes)
                    || (format != "CF_UNICODETEXT" && format != "CF_DIB" && format != "CF_HDROP" && size > ClipboardBackupEngine.MaxCompanionBytes))
                {
                    clip.WithVirtualSize(id, size);
                }
                else
                {
                    clip.With(id, data);
                    staged[id] = data;
                }
            }

            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);
            JsonElement expect = c.GetProperty("expect");
            if (!expect.TryGetProperty("unreadable", out JsonElement unreadableProp))
                throw new InvalidOperationException("Vector case has no expect.unreadable.");
            Assert.Equal(expect.GetProperty("unreadable").GetBoolean(), backup.Unreadable);
            if (backup.Unreadable) return;
            Assert.Equal(expect.GetProperty("wasEmpty").GetBoolean(), backup.WasEmpty);
            Assert.Equal(expect.GetProperty("hasContent").GetBoolean(), backup.HasContent);
            IReadOnlyList<KeyValuePair<uint, byte[]>> payloads = backup.BuildRestorePayloads();
            JsonElement restored = expect.GetProperty("restored");
            Assert.Equal(restored.GetArrayLength(), payloads.Count);
            int i = 0;
            foreach (JsonElement r in restored.EnumerateArray())
            {
                string format = r.GetProperty("format").GetString() ?? string.Empty;
                string bytes = r.GetProperty("bytes").GetString() ?? string.Empty;
                Assert.Equal(FormatId(format), payloads[i].Key);
                if (bytes == "same")
                    Assert.True(EqualBytes(staged[payloads[i].Key], payloads[i].Value), "Payload " + format + " differs from staged bytes.");
                else if (bytes == "dword0")
                    Assert.True(EqualBytes(BitConverter.GetBytes(0u), payloads[i].Value), "Payload " + format + " is not DWORD 0.");
                else
                    throw new InvalidOperationException("Unknown bytes expectation '" + bytes + "'.");
                i++;
            }
        }

        private static bool EqualBytes(byte[]? a, byte[]? b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        [Fact]
        public void Privacy_writers_match_the_catalog()
        {
            string text = File.ReadAllText(Path.Combine(VectorsDir(), "privacy.json"), Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            Assert.Equal("CLIPBOARD-GUARD 0.12", root.GetProperty("contract").GetString());
            JsonElement writers = root.GetProperty("writers");
            Assert.Equal(4, writers.GetArrayLength());
            var failures = new List<string>();
            int ran = 0;
            foreach (JsonElement c in writers.EnumerateArray())
            {
                ran++;
                try
                {
                    RunPrivacyWriter(c);
                }
                catch (Exception ex)
                {
                    failures.Add(Name(c) + ": " + ex.Message);
                }
            }
            _report.Record("CLIPBOARD-GUARD", "0.12", ran, failures.Count, 0);
            Assert.True(failures.Count == 0, "privacy.json writer failures:\n" + string.Join("\n", failures));
        }

        private static void RunPrivacyWriter(JsonElement c)
        {
            string kase = c.GetProperty("case").GetString() ?? string.Empty;
            string target = c.GetProperty("target").GetString() ?? string.Empty;
            TransientMarks marks;
            switch (kase)
            {
                case "secret": marks = TransientMarks.Secret; break;
                case "transient": marks = ClipboardPrivacy.MarksForTransient(target == "remote"); break;
                case "received": marks = TransientMarks.None; break;
                default: throw new InvalidOperationException("Unknown writer case '" + kase + "'.");
            }
            IReadOnlyList<KeyValuePair<uint, byte[]>> built = ClipboardPrivacy.BuildMarkers(marks, Ids);
            JsonElement expect = c.GetProperty("expect");
            var required = new HashSet<uint>();
            foreach (string prop in new[] { "dword0", "present" })
                foreach (JsonElement n in expect.GetProperty(prop).EnumerateArray())
                    required.Add(FormatId(n.GetString() ?? string.Empty));
            var tolerated = new HashSet<uint>(required);
            foreach (JsonElement n in expect.GetProperty("optional").EnumerateArray())
                tolerated.Add(FormatId(n.GetString() ?? string.Empty));
            var actual = new Dictionary<uint, byte[]>();
            foreach (KeyValuePair<uint, byte[]> item in built)
                actual[item.Key] = item.Value;
            foreach (uint id in required)
                Assert.True(actual.ContainsKey(id), "Expected marker id " + id + " is missing.");
            foreach (uint id in actual.Keys)
                Assert.True(tolerated.Contains(id), "Marker id " + id + " is neither required nor optional.");
            foreach (JsonElement n in expect.GetProperty("absent").EnumerateArray())
                Assert.True(!actual.ContainsKey(FormatId(n.GetString() ?? string.Empty)), "Marker " + n.GetString() + " must be absent.");
            foreach (JsonElement n in expect.GetProperty("dword0").EnumerateArray())
                Assert.True(EqualBytes(BitConverter.GetBytes(0u), actual[FormatId(n.GetString() ?? string.Empty)]), "Marker " + n.GetString() + " is not DWORD 0.");
        }

        [Fact]
        public void Privacy_readers_match_the_catalog()
        {
            string text = File.ReadAllText(Path.Combine(VectorsDir(), "privacy.json"), Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement readers = doc.RootElement.GetProperty("readers");
            Assert.Equal(11, readers.GetArrayLength());
            var failures = new List<string>();
            int ran = 0;
            foreach (JsonElement c in readers.EnumerateArray())
            {
                ran++;
                try
                {
                    RunPrivacyReader(c);
                }
                catch (Exception ex)
                {
                    failures.Add(Name(c) + ": " + ex.Message);
                }
            }
            _report.Record("CLIPBOARD-GUARD", "0.12", ran, failures.Count, 0);
            Assert.True(failures.Count == 0, "privacy.json reader failures:\n" + string.Join("\n", failures));
        }

        private static void RunPrivacyReader(JsonElement c)
        {
            var clip = new FakeClipboard();
            foreach (JsonProperty m in c.GetProperty("markers").EnumerateObject())
            {
                uint id = FormatId(m.Name);
                if (m.Value.ValueKind == JsonValueKind.String)
                {
                    string kind = m.Value.GetString() ?? string.Empty;
                    if (kind == "present") clip.With(id, new byte[] { 0xAA, 0xBB, 0xCC, 0xDD });
                    else if (kind == "unreadable") clip.Failing(id);
                    else throw new InvalidOperationException("Unknown marker state '" + kind + "'.");
                }
                else if (m.Value.ValueKind == JsonValueKind.Number)
                {
                    clip.With(id, BitConverter.GetBytes(m.Value.GetUInt32()));
                }
                else throw new InvalidOperationException("Unknown marker value kind.");
            }
            clip.With(ClipboardFormats.CfUnicodeText, Encoding.Unicode.GetBytes("vector text\0"));
            bool ok = ClipboardPrivacy.TryReadForHistory(clip, 65536, out string readText, out ClipboardPrivacyMarkers markers, out uint _, out bool _, Ids);
            Assert.True(ok, "History read must succeed on an unlocked fake.");
            JsonElement expect = c.GetProperty("expect");
            bool record = !ClipboardPrivacy.ShouldSkip(markers);
            Assert.Equal(expect.GetProperty("record").GetBoolean(), record);
            Assert.Equal(expect.GetProperty("readText").GetBoolean(), readText.Length > 0);
            if (!expect.GetProperty("readText").GetBoolean())
                Assert.True(!clip.ReadFormats.Contains(ClipboardFormats.CfUnicodeText), "Skipped content must never read CF_UNICODETEXT.");
        }

        [Fact]
        public void Restore_vectors_match_the_catalog()
        {
            JsonElement cases = LoadCases("restore.json", "CLIPBOARD-GUARD 0.12", 12);
            var failures = new List<string>();
            int ran = 0;
            foreach (JsonElement c in cases.EnumerateArray())
            {
                ran++;
                try
                {
                    uint backupSequence = c.GetProperty("backupSequence").GetUInt32();
                    uint currentSequence = c.GetProperty("currentSequence").GetUInt32();
                    string stillOurs = c.GetProperty("stillOurs").GetString() ?? string.Empty;
                    bool restorable = c.GetProperty("backupRestorable").GetBoolean();
                    bool? ours = stillOurs == "nothingPasted" ? (bool?)null : stillOurs == "yes";
                    string expect = c.GetProperty("expect").GetString() ?? string.Empty;
                    RestoreAction want = (RestoreAction)Enum.Parse(typeof(RestoreAction), expect, true);
                    Assert.Equal(want, ClipboardRestore.Plan(backupSequence, restorable, currentSequence, ours));
                }
                catch (Exception ex)
                {
                    failures.Add(Name(c) + ": " + ex.Message);
                }
            }
            _report.Record("CLIPBOARD-GUARD", "0.12", ran, failures.Count, 0);
            Assert.True(failures.Count == 0, "restore.json failures:\n" + string.Join("\n", failures));
        }

        [Fact]
        public void Read_order_vectors_match_the_catalog()
        {
            JsonElement cases = LoadCases("read-order.json", "CLIPBOARD-GUARD 0.12", 15);
            var failures = new List<string>();
            int ran = 0;
            foreach (JsonElement c in cases.EnumerateArray())
            {
                ran++;
                try
                {
                    RunReadOrderCase(c, ran);
                }
                catch (Exception ex)
                {
                    failures.Add(Name(c) + ": " + ex.Message);
                }
            }
            _report.Record("CLIPBOARD-GUARD", "0.12", ran, failures.Count, 0);
            Assert.True(failures.Count == 0, "read-order.json failures:\n" + string.Join("\n", failures));
        }

        private sealed class VectorImageCodec : IClipboardImageCodec
        {
            public bool IsValidPng(byte[]? png) => StartsWith(png, "VALIDPNG");

            public byte[]? DibToPng(byte[] dib)
            {
                if (StartsWith(dib, "VALIDDIB")) return Encoding.ASCII.GetBytes("VALIDPNG:converted");
                return null;
            }

            private static bool StartsWith(byte[]? data, string prefix)
            {
                if (data == null) return false;
                byte[] mark = Encoding.ASCII.GetBytes(prefix);
                if (data.Length < mark.Length) return false;
                for (int i = 0; i < mark.Length; i++)
                    if (data[i] != mark[i]) return false;
                return true;
            }
        }

        private sealed class VectorFileProbe : IFileSystemProbe
        {
            private readonly Dictionary<string, long> _files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> _dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public void AddFile(string path, long length) => _files[path] = length;
            public void AddDir(string path) => _dirs.Add(path);
            public bool DirectoryExists(string path) => _dirs.Contains(path);
            public bool FileExists(string path) => _files.ContainsKey(path);
            public long GetFileLength(string path) => _files[path];
            public long GetFileLastWriteUtcTicks(string path) => 0;
        }

        private static void RunReadOrderCase(JsonElement c, int caseIndex)
        {
            bool locked = c.GetProperty("locked").GetBoolean();
            long capBytes = c.GetProperty("capBytes").GetInt64();
            var clip = new FakeClipboard { Locked = locked };
            var probe = new VectorFileProbe();
            foreach (JsonElement f in c.GetProperty("formats").EnumerateArray())
            {
                string format = f.GetProperty("format").GetString() ?? string.Empty;
                string state = f.GetProperty("state").GetString() ?? string.Empty;
                uint id = FormatId(format);
                if (state == "fails")
                {
                    clip.Failing(id);
                    continue;
                }
                int size = f.GetProperty("size").GetInt32();
                if (format == "CF_HDROP")
                {
                    var paths = new List<string>();
                    int entryIndex = 0;
                    foreach (JsonElement e in f.GetProperty("entries").EnumerateArray())
                    {
                        string entryKind = e.GetProperty("kind").GetString() ?? string.Empty;
                        long bytes = e.GetProperty("bytes").GetInt64();
                        string path = "C:\\cgv\\" + caseIndex + "\\" + (entryKind == "folder" ? "dir" : "file" + entryIndex + ".bin");
                        if (entryKind == "folder") probe.AddDir(path);
                        else probe.AddFile(path, bytes);
                        paths.Add(path);
                        entryIndex++;
                    }
                    clip.With(id, ClipboardExchangeReader.BuildDropFiles(paths.ToArray()));
                    continue;
                }
                if (size > capBytes)
                {
                    clip.WithVirtualSize(id, size);
                    continue;
                }
                string prefix = "VALID";
                if (f.TryGetProperty("content", out JsonElement content) && content.GetString() == "invalid")
                    prefix = "INVALID";
                if (format == "CF_UNICODETEXT")
                {
                    clip.With(id, Encoding.Unicode.GetBytes("hello\0"));
                    continue;
                }
                byte[] data = Pattern(size, 0x5A);
                byte[] mark = Encoding.ASCII.GetBytes(prefix + (format == "PNG" ? "PNG" : "DIB"));
                Array.Copy(mark, data, Math.Min(mark.Length, data.Length));
                clip.With(id, data);
            }

            ClipboardOperationResult<ClipboardExchangePayload> result =
                ClipboardExchangeReader.Read(clip, capBytes, new VectorImageCodec(), Ids, probe);
            JsonElement expect = c.GetProperty("expect");
            string kind = expect.GetProperty("kind").GetString() ?? string.Empty;
            if (kind == "refused")
            {
                string reason = expect.GetProperty("reason").GetString() ?? string.Empty;
                Assert.True(!result.Succeeded, "Expected refusal, got " + (result.Value == null ? "empty success" : result.Value.KindToken) + ".");
                Assert.Equal(MapReason(reason), result.FailureReason);
                return;
            }
            Assert.True(result.Succeeded, "Expected " + kind + " but read failed: " + result.FailureReason + ".");
            ClipboardExchangePayload payload = result.Value!;
            string wantSource = expect.GetProperty("source").GetString() ?? string.Empty;
            if (kind == "file") { Assert.Equal(ClipboardExchangeKind.File, payload.Kind); Assert.Equal(ClipboardSourceFormat.DropFiles, payload.SourceFormat); }
            else if (kind == "image") { Assert.Equal(ClipboardExchangeKind.Image, payload.Kind); }
            else if (kind == "text") { Assert.Equal(ClipboardExchangeKind.Text, payload.Kind); Assert.Equal(ClipboardSourceFormat.UnicodeText, payload.SourceFormat); }
            else throw new InvalidOperationException("Unknown kind '" + kind + "'.");
            if (kind == "image") Assert.Equal(wantSource, SourceName(payload.SourceFormat));
        }

        private static string SourceName(ClipboardSourceFormat source)
        {
            switch (source)
            {
                case ClipboardSourceFormat.DropFiles: return "CF_HDROP";
                case ClipboardSourceFormat.Png: return "PNG";
                case ClipboardSourceFormat.DibV5: return "CF_DIBV5";
                case ClipboardSourceFormat.Dib: return "CF_DIB";
                case ClipboardSourceFormat.UnicodeText: return "CF_UNICODETEXT";
                default: return "none";
            }
        }

        private static ClipboardFailureReason MapReason(string reason)
        {
            switch (reason)
            {
                case "busy": return ClipboardFailureReason.ClipboardBusy;
                case "severalObjects": return ClipboardFailureReason.SeveralObjects;
                case "ownerDidNotRender": return ClipboardFailureReason.OwnerDidNotRender;
                case "unconvertible": return ClipboardFailureReason.Unconvertible;
                case "overCap": return ClipboardFailureReason.OverCap;
                case "nothingToSend": return ClipboardFailureReason.NothingToSend;
                default: throw new InvalidOperationException("Unknown reason '" + reason + "'.");
            }
        }
    }
}
