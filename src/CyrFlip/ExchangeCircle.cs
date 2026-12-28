using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace CyrFlip
{
    /// <summary>
    /// The <c>circle</c> member carried by a device record (<c>DEVICE-EXCHANGE</c> 1.43 section 67,
    /// <c>PERSONAL-ACCESS-CIRCLE-2026-12-26.md</c> section 3.2): <c>{"v":1,"id":"...","epoch":1,"tag":"..."}</c>.
    /// </summary>
    internal sealed class ExchangeCircleRecord
    {
        public int Version { get; set; } = ExchangeCircle.CircleVersion;
        public string Id { get; set; } = "";
        public uint Epoch { get; set; }
        public string Tag { get; set; } = "";

        private static readonly string[] CanonicalMembers = { "v", "id", "epoch", "tag" };

        /// <summary>Deterministic compact JSON (at most 256 UTF-8 bytes).</summary>
        public string ToJson()
        {
            if (Version != ExchangeCircle.CircleVersion)
                throw new ArgumentOutOfRangeException(nameof(Version), "Unsupported circle version.");
            if (string.IsNullOrEmpty(Id) || Id.Length != ExchangeCircle.CircleIdChars)
                throw new ArgumentException("Circle id must be 22-char base64url.", nameof(Id));
            if (Epoch < ExchangeCircle.MinEpoch)
                throw new ArgumentOutOfRangeException(nameof(Epoch), "Circle epoch must be >= 1.");
            if (string.IsNullOrEmpty(Tag) || Tag.Length != ExchangeCircle.TagChars)
                throw new ArgumentException("Circle tag must be 43-char base64url.", nameof(Tag));

            var sb = new StringBuilder(128);
            sb.Append("{\"v\":").Append(Version.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"id\":");
            ExchangeJson.WriteString(sb, Id);
            sb.Append(",\"epoch\":").Append(Epoch.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"tag\":");
            ExchangeJson.WriteString(sb, Tag);
            sb.Append('}');
            string json = sb.ToString();
            if (Encoding.UTF8.GetByteCount(json) > ExchangeCircle.MaxCircleRecordJsonBytes)
                throw new InvalidDataException("Serialized circle record exceeds 256 bytes.");
            return json;
        }

        public static bool TryParse(string? json, out ExchangeCircleRecord? record)
        {
            record = null;
            if (string.IsNullOrEmpty(json)) return false;
            if (Encoding.UTF8.GetByteCount(json!) > ExchangeCircle.MaxCircleRecordJsonBytes) return false;
            try
            {
                var serializer = new JavaScriptSerializer
                {
                    MaxJsonLength = ExchangeCircle.MaxCircleRecordJsonBytes * 4,
                    RecursionLimit = 4,
                };
                if (!(serializer.DeserializeObject(json!) is Dictionary<string, object> map)) return false;
                return TryFromMap(map, out record);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is FormatException || ex is OverflowException)
            {
                return false;
            }
        }

        public static bool TryFromMap(Dictionary<string, object>? map, out ExchangeCircleRecord? record)
        {
            record = null;
            if (map == null) return false;
            if (ExchangeCircle.HasLookalikeName(map, CanonicalMembers)) return false;
            if (!map.TryGetValue("v", out object? vObj) || !ExchangeCircle.TryReadUInt32(vObj, out uint version) || version != ExchangeCircle.CircleVersion)
                return false;
            if (!map.TryGetValue("id", out object? idObj) || !(idObj is string id) || id.Length != ExchangeCircle.CircleIdChars)
                return false;
            byte[]? idRaw = ExchangeE2e.Base64UrlDecode(id);
            if (idRaw == null || idRaw.Length != ExchangeCircle.CircleIdRawSize) return false;
            if (!map.TryGetValue("epoch", out object? epochObj) || !ExchangeCircle.TryReadUInt32(epochObj, out uint epoch) || epoch < ExchangeCircle.MinEpoch)
                return false;
            if (!map.TryGetValue("tag", out object? tagObj) || !(tagObj is string tag) || tag.Length != ExchangeCircle.TagChars)
                return false;
            byte[]? tagRaw = ExchangeE2e.Base64UrlDecode(tag);
            if (tagRaw == null || tagRaw.Length != ExchangeCircle.TagSize) return false;

            record = new ExchangeCircleRecord
            {
                Version = (int)version,
                Id = id,
                Epoch = epoch,
                Tag = tag,
            };
            return true;
        }
    }

    /// <summary>
    /// Personal access circle (<c>circle-v1</c>) constants, canonical <c>scopeBytes</c>, binary/hash helpers,
    /// constant-time <c>circle.tag</c> derivation and verification (<c>DEVICE-EXCHANGE</c> 1.43 section 67,
    /// <c>PERSONAL-ACCESS-CIRCLE-2026-12-26.md</c> sections 2, 3, and 7.4).
    /// </summary>
    internal static class ExchangeCircle
    {
        public const string CapabilityCircle = "circle-v1";
        public const string FeatureCircle = "circle";
        public const int CircleVersion = 1;
        public const int CircleIdRawSize = 16;
        public const int CircleIdChars = 22;
        public const int CircleSecretSize = 32;
        public const int CircleSecretChars = 43;
        public const int TagSize = 32;
        public const int TagChars = 43;
        public const int MaxCircleRecordJsonBytes = 256;
        public const uint MinEpoch = 1U;
        public const uint MaxEpoch = uint.MaxValue;
        public const int MaxRecipients = ExchangeE2e.MaxRecipients;
        public const int MaxClearBoxPayloadBytes = 65536;
        public const int MaxWireBoxJsonBytes = 98304;

        private static readonly byte[] TagDomain = Encoding.ASCII.GetBytes("fmsx-circle-v1 tag");
        private static readonly byte[] DriveScope = Encoding.ASCII.GetBytes("drive");

        /// <summary>Exact 5 ASCII bytes <c>"drive"</c> for the Google Drive carrier (section 2).</summary>
        public static byte[] DriveScopeBytes => (byte[])DriveScope.Clone();

        /// <summary>Normalizes <c>publicEndpoint</c> per <c>DEVICE-EXCHANGE</c> section 5.5.</summary>
        public static bool TryNormalizePublicEndpoint(string? endpoint, out string canonical)
        {
            canonical = "";
            if (string.IsNullOrWhiteSpace(endpoint)) return false;
            string trimmed = endpoint!.Trim();
            if (!ContractEndpoint.TryParse(trimmed, out string host, out int port)) return false;
            canonical = TrafficLightAddress.JoinHostPort(host, port);
            return true;
        }

        /// <summary>Normalizes an account login to lower-case ASCII (3..64 chars of <c>[a-z0-9._-]</c>).</summary>
        public static bool TryNormalizeLogin(string? login, out string normalized)
        {
            normalized = "";
            if (string.IsNullOrEmpty(login)) return false;
            if (login!.Length < 3 || login.Length > 64) return false;
            var chars = new char[login.Length];
            for (int i = 0; i < login.Length; i++)
            {
                char c = login[i];
                if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
                if (!ok) return false;
                chars[i] = c;
            }
            normalized = new string(chars);
            return true;
        }

        /// <summary>Canonical exchange-server scope: <c>UTF8("server/" + canonicalPublicEndpoint + "/" + lowercase(login))</c>.</summary>
        public static byte[] ServerScopeBytes(string publicEndpoint, string login)
        {
            if (!TryNormalizePublicEndpoint(publicEndpoint, out string canonical))
                throw new ArgumentException("Invalid public endpoint.", nameof(publicEndpoint));
            if (!TryNormalizeLogin(login, out string lowerLogin))
                throw new ArgumentException("Invalid account login.", nameof(login));
            return Encoding.UTF8.GetBytes("server/" + canonical + "/" + lowerLogin);
        }

        /// <summary>Canonical exchange-server scope from normalized host, port, and login.</summary>
        public static byte[] ServerScopeBytes(string host, int port, string login)
        {
            if (string.IsNullOrEmpty(host)) throw new ArgumentException("Host is required.", nameof(host));
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            return ServerScopeBytes(TrafficLightAddress.JoinHostPort(host, port), login);
        }

        // ---- section 3.3 & 3.4: circle.tag ----

        /// <summary>
        /// Derives the 32-byte <c>circle.tag</c> using <c>HMAC-SHA256(circleSecret, M)</c>.
        /// Requires a 65-byte <paramref name="kemRaw65"/>; curve membership is validated by
        /// <see cref="BuildRecord"/> and step 9 of <see cref="VerifyMember"/> so a 1-bit flipped
        /// <c>kem</c> still reports <c>tag-mismatch</c>.
        /// </summary>
        public static byte[] ComputeTag(byte[] circleSecret32, byte[] circleId16, uint epoch,
            byte[] scopeBytes, string deviceId, byte[] kemRaw65)
        {
            if (circleSecret32 == null || circleSecret32.Length != CircleSecretSize)
                throw new ArgumentException("circleSecret must be 32 bytes.", nameof(circleSecret32));
            if (circleId16 == null || circleId16.Length != CircleIdRawSize)
                throw new ArgumentException("circleId must be 16 bytes.", nameof(circleId16));
            if (epoch < MinEpoch)
                throw new ArgumentOutOfRangeException(nameof(epoch), "epoch must be >= 1.");
            if (scopeBytes == null) throw new ArgumentNullException(nameof(scopeBytes));
            if (string.IsNullOrEmpty(deviceId)) throw new ArgumentException("deviceId is required.", nameof(deviceId));
            if (kemRaw65 == null || kemRaw65.Length != ExchangeDeviceKey.PublicSize)
                throw new ArgumentException("kemRaw must be 65 bytes.", nameof(kemRaw65));

            using (var ms = new MemoryStream(160 + scopeBytes.Length + deviceId.Length))
            {
                ms.Write(TagDomain, 0, TagDomain.Length);
                WriteU8(ms, CircleVersion);
                WriteLp(ms, circleId16);
                WriteU32Be(ms, epoch);
                WriteLp(ms, scopeBytes);
                WriteLpUtf8(ms, deviceId);
                WriteLp(ms, kemRaw65);
                return HmacSha256(circleSecret32, ms.ToArray());
            }
        }

        public static ExchangeCircleRecord BuildRecord(byte[] circleSecret32, byte[] circleId16, uint epoch,
            byte[] scopeBytes, string deviceId, byte[] kemRaw65)
        {
            if (!ExchangeDeviceKey.IsValidPublicPoint(kemRaw65))
                throw new ArgumentException("kemRaw must be a valid 65-byte uncompressed P-256 point.", nameof(kemRaw65));
            byte[] tagRaw = ComputeTag(circleSecret32, circleId16, epoch, scopeBytes, deviceId, kemRaw65);
            return new ExchangeCircleRecord
            {
                Version = CircleVersion,
                Id = ExchangeE2e.Base64UrlEncode(circleId16),
                Epoch = epoch,
                Tag = ExchangeE2e.Base64UrlEncode(tagRaw),
            };
        }

        /// <summary>Verifies a peer device record against local circle state (section 3.4).</summary>
        public static bool VerifyMember(byte[] localCircleSecret32, string localCircleId, uint localEpoch,
            byte[] scopeBytes, string deviceId, string? kemBase64Url, IEnumerable<string>? capabilities,
            ExchangeCircleRecord? record, bool isKeyChanged, out string reason)
        {
            // 1. capabilities contains both e2e-v1 and circle-v1
            bool hasE2e = false;
            bool hasCircle = false;
            if (capabilities != null)
            {
                foreach (string cap in capabilities)
                {
                    if (string.Equals(cap, ExchangeWire.CapabilityE2e, StringComparison.Ordinal)) hasE2e = true;
                    else if (string.Equals(cap, CapabilityCircle, StringComparison.Ordinal)) hasCircle = true;
                }
            }
            if (!hasE2e || !hasCircle)
            {
                reason = "missing-capability";
                return false;
            }

            // 2. peer is not in key-changed state
            if (isKeyChanged)
            {
                reason = "key-changed";
                return false;
            }

            // 3. circle is present with v == 1
            if (record == null || record.Version != CircleVersion)
            {
                reason = "invalid-circle";
                return false;
            }

            // 4. id == localCircleId and decodes to 16 bytes
            if (string.IsNullOrEmpty(localCircleId) || localCircleId.Length != CircleIdChars
                || !string.Equals(record.Id, localCircleId, StringComparison.Ordinal))
            {
                reason = "circle-id-mismatch";
                return false;
            }
            byte[]? circleIdRaw = ExchangeE2e.Base64UrlDecode(record.Id);
            if (circleIdRaw == null || circleIdRaw.Length != CircleIdRawSize)
            {
                reason = "circle-id-mismatch";
                return false;
            }

            // 5. epoch == localEpoch
            if (localEpoch < MinEpoch || record.Epoch != localEpoch)
            {
                reason = "epoch-mismatch";
                return false;
            }

            // 6. kemRaw decodes to 65 bytes
            if (string.IsNullOrEmpty(deviceId) || localCircleSecret32 == null || localCircleSecret32.Length != CircleSecretSize
                || scopeBytes == null)
            {
                reason = "invalid-circle";
                return false;
            }
            byte[]? kemRaw = ExchangeE2e.Base64UrlDecode(kemBase64Url);
            if (kemRaw == null || kemRaw.Length != ExchangeDeviceKey.PublicSize)
            {
                reason = "invalid-kem";
                return false;
            }

            // 7. tag decodes to 32 bytes
            byte[]? tagRaw = ExchangeE2e.Base64UrlDecode(record.Tag);
            if (tagRaw == null || tagRaw.Length != TagSize)
            {
                reason = "invalid-tag";
                return false;
            }

            // 8. constant-time HMAC-SHA256 tag check before curve check so a 1-bit flipped kem returns tag-mismatch
            byte[] expectedTag = ComputeTag(localCircleSecret32, circleIdRaw, localEpoch, scopeBytes, deviceId, kemRaw);
            if (!ExchangeE2e.FixedTimeEquals(expectedTag, tagRaw))
            {
                reason = "tag-mismatch";
                return false;
            }

            // 9. validate P-256 curve membership
            if (!ExchangeDeviceKey.IsValidPublicPoint(kemRaw))
            {
                reason = "invalid-kem";
                return false;
            }

            reason = "";
            return true;
        }

        // ---- section 7.4: password-change keepDevices (item AT) ----

        /// <summary>True iff <c>keepDevices</c> is present and boolean <c>true</c>; absent or <c>false</c> returns <c>false</c>.</summary>
        public static bool ParseKeepDevices(Dictionary<string, object>? request)
            => request != null && request.TryGetValue("keepDevices", out object? value) && value is bool flag && flag;

        // ---- binary, hash, and JSON helpers ----

        internal static void WriteU8(Stream stream, byte value) => stream.WriteByte(value);

        internal static void WriteU16Be(Stream stream, int value)
        {
            if (value < 0 || value > 65535) throw new ArgumentOutOfRangeException(nameof(value));
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)value);
        }

        internal static void WriteU32Be(Stream stream, uint value)
        {
            stream.WriteByte((byte)(value >> 24));
            stream.WriteByte((byte)(value >> 16));
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)value);
        }

        internal static void WriteLp(Stream stream, byte[] bytes)
        {
            if (bytes.Length > 65535) throw new ArgumentOutOfRangeException(nameof(bytes), "LP length exceeds 65535.");
            WriteU16Be(stream, bytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        internal static void WriteLpUtf8(Stream stream, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            WriteLp(stream, bytes);
        }

        internal static ulong ReadU64Be(byte[] bytes, int offset)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            if (offset < 0 || offset + 8 > bytes.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            ulong value = 0;
            for (int i = 0; i < 8; i++)
                value = (value << 8) | bytes[offset + i];
            return value;
        }

        internal static byte[] Sha256(byte[] data)
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(data);
        }

        internal static byte[] HmacSha256(byte[] key, byte[] message)
        {
            using (var hmac = new HMACSHA256(key))
                return hmac.ComputeHash(message);
        }

        internal static string ToLowerHex(byte[] bytes)
        {
            const string hex = "0123456789abcdef";
            var chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[i * 2] = hex[bytes[i] >> 4];
                chars[i * 2 + 1] = hex[bytes[i] & 0x0F];
            }
            return new string(chars);
        }

        internal static bool TryFromHex(string? hex, out byte[]? bytes)
        {
            bytes = null;
            if (hex == null || hex.Length % 2 != 0) return false;
            var result = new byte[hex.Length / 2];
            for (int i = 0; i < result.Length; i++)
            {
                int hi = HexValue(hex[i * 2]);
                int lo = HexValue(hex[i * 2 + 1]);
                if (hi < 0 || lo < 0) return false;
                result[i] = (byte)((hi << 4) | lo);
            }
            bytes = result;
            return true;
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        /// <summary>First 8 lower-case hex characters of <c>SHA-256(UTF8(id))</c> for safe log redaction.</summary>
        public static string HashPrefix8(string? id)
        {
            if (string.IsNullOrEmpty(id)) return "00000000";
            byte[] hash = Sha256(Encoding.UTF8.GetBytes(id!));
            return ToLowerHex(hash).Substring(0, 8);
        }

        internal static bool TryReadUInt32(object? value, out uint result)
        {
            result = 0;
            switch (value)
            {
                case int i when i >= 0:
                    result = (uint)i;
                    return true;
                case long l when l >= 0 && l <= uint.MaxValue:
                    result = (uint)l;
                    return true;
                case decimal d when d >= 0 && d <= uint.MaxValue && d == decimal.Truncate(d):
                    result = (uint)d;
                    return true;
                default:
                    return false;
            }
        }

        internal static bool HasLookalikeName(Dictionary<string, object> values, string[] names)
        {
            foreach (string key in values.Keys)
                foreach (string name in names)
                    if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase) && !string.Equals(key, name, StringComparison.Ordinal))
                        return true;
            return false;
        }

        internal static string? DecodeFixedBase64Url(Dictionary<string, object> map, string name, int expectedChars, int expectedBytes, out byte[]? raw)
        {
            raw = null;
            if (!map.TryGetValue(name, out object? val) || !(val is string text) || text.Length != expectedChars)
                return null;
            byte[]? decoded = ExchangeE2e.Base64UrlDecode(text);
            if (decoded == null || decoded.Length != expectedBytes) return null;
            raw = decoded;
            return text;
        }
    }
}
