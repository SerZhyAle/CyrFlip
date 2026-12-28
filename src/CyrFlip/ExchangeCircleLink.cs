using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;

namespace CyrFlip
{
    /// <summary>Parsed <c>FMSLINK1:</c> payload (<c>PERSONAL-ACCESS-CIRCLE-2026-12-26.md</c> section 4.1).</summary>
    internal sealed class ExchangeCircleLinkData
    {
        public string Transport { get; set; } = ExchangeCircleLink.TransportServer;
        public string Host { get; set; } = "";
        public int Port { get; set; }
        public string Endpoint { get; set; } = "";
        public string Fingerprint { get; set; } = "";
        public string Login { get; set; } = "";
        public string PairingCode { get; set; } = "";
        public string LinkId { get; set; } = "";
        public string LinkSecret { get; set; } = "";
        public string InviterDeviceId { get; set; } = "";
        public string InviterKemSha256 { get; set; } = "";
        public long ExpiresAtUnix { get; set; }

        /// <summary>Redacted representation for logs and debug views: never contains secrets.</summary>
        public override string ToString()
            => "FMSLINK1(lid#" + ExchangeCircle.HashPrefix8(LinkId) + ")";
    }

    internal sealed class ExchangeCircleLinkParse
    {
        public bool Ok { get; set; }
        public string Reason { get; set; } = "";
        public ExchangeCircleLinkData? Link { get; set; }
    }

    /// <summary>Clear payload inside a <c>circle-join:&lt;linkId&gt;</c> HPKE Auth box (sections 4.2, 5.1, 8.2, 8.3).</summary>
    internal sealed class ExchangeCircleJoinPayload
    {
        public int Version { get; set; } = ExchangeCircle.CircleVersion;
        public string LinkId { get; set; } = "";
        public string Method { get; set; } = ExchangeCircleLink.JoinMethodLink;
        public string CircleId { get; set; } = "";
        public uint Epoch { get; set; }
        public string CircleSecret { get; set; } = "";
        public string? Proof { get; set; }
        public string IssuedAt { get; set; } = "";

        /// <summary>Redacted representation: never contains <see cref="CircleSecret"/> or <see cref="Proof"/>.</summary>
        public override string ToString()
            => "CircleJoin(lid#" + ExchangeCircle.HashPrefix8(LinkId) + ",method=" + Method + ",epoch=" + Epoch.ToString(CultureInfo.InvariantCulture) + ")";

        public string ToJson()
        {
            if (Version != ExchangeCircle.CircleVersion)
                throw new ArgumentOutOfRangeException(nameof(Version));
            if (!ExchangeCircleLink.IsValidMethod(Method))
                throw new ArgumentException("Unknown join method.", nameof(Method));
            bool needsProof = ExchangeCircleLink.MethodRequiresProof(Method);
            if (needsProof && (string.IsNullOrEmpty(Proof) || Proof!.Length != ExchangeCircle.TagChars))
                throw new ArgumentException("Join method requires a 43-char base64url proof.", nameof(Proof));
            if (!needsProof && !string.IsNullOrEmpty(Proof))
                throw new ArgumentException("Join method forbids a proof field.", nameof(Proof));

            var sb = new StringBuilder(256);
            sb.Append("{\"v\":").Append(Version.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"linkId\":");
            ExchangeJson.WriteString(sb, LinkId);
            sb.Append(",\"method\":");
            ExchangeJson.WriteString(sb, Method);
            sb.Append(",\"circleId\":");
            ExchangeJson.WriteString(sb, CircleId);
            sb.Append(",\"epoch\":").Append(Epoch.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"circleSecret\":");
            ExchangeJson.WriteString(sb, CircleSecret);
            if (needsProof)
            {
                sb.Append(",\"proof\":");
                ExchangeJson.WriteString(sb, Proof!);
            }
            sb.Append(",\"issuedAt\":");
            ExchangeJson.WriteString(sb, IssuedAt);
            sb.Append('}');
            return sb.ToString();
        }
    }

    /// <summary>
    /// <c>FMSLINK1:</c> text and <c>.fmslink</c> file strict parser/writer, <c>joinProof</c>/<c>inviterProof</c>,
    /// single-use pending link tracker, and <c>circle-join:&lt;linkId&gt;</c> HPKE Auth box helpers
    /// (<c>DEVICE-EXCHANGE</c> 1.43 section 67, <c>PERSONAL-ACCESS-CIRCLE-2026-12-26.md</c> section 4).
    /// </summary>
    internal static class ExchangeCircleLink
    {
        public const string Prefix = "FMSLINK1:";
        public const string TransportServer = "server";
        public const string TransportDrive = "drive";
        public const int MaxTextLength = 512;
        public const int MaxFileBytes = 4096;
        public const int LinkTtlSeconds = 600;
        public const int MaxInvalidAttempts = 5;
        public const int MaxPendingLinks = 5;
        public const int PairingCodeLength = 8;

        public const string JoinMethodLink = "link";
        public const string JoinMethodSas = "sas";
        public const string JoinMethodLocal = "local";
        public const string JoinMethodWatch = "watch";

        private const string CrockfordBase32 = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        private static readonly byte[] JoinProofDomain = Encoding.ASCII.GetBytes("fmsx-circle-v1 join-proof");
        private static readonly byte[] JoinAckDomain = Encoding.ASCII.GetBytes("fmsx-circle-v1 join-ack");
        private static readonly string[] JoinPayloadMembers = { "v", "linkId", "method", "circleId", "epoch", "circleSecret", "proof", "issuedAt" };

        public static string JoinContext(string linkId)
        {
            if (string.IsNullOrEmpty(linkId)) throw new ArgumentException("linkId is required.", nameof(linkId));
            return "circle-join:" + linkId;
        }

        internal static bool IsValidMethod(string? method)
            => string.Equals(method, JoinMethodLink, StringComparison.Ordinal)
               || string.Equals(method, JoinMethodSas, StringComparison.Ordinal)
               || string.Equals(method, JoinMethodLocal, StringComparison.Ordinal)
               || string.Equals(method, JoinMethodWatch, StringComparison.Ordinal);

        internal static bool MethodRequiresProof(string method)
            => string.Equals(method, JoinMethodLink, StringComparison.Ordinal)
               || string.Equals(method, JoinMethodSas, StringComparison.Ordinal);

        public static bool IsValidPairingCode(string? code)
        {
            if (string.IsNullOrEmpty(code) || code!.Length != PairingCodeLength) return false;
            foreach (char c in code)
                if (CrockfordBase32.IndexOf(c) < 0) return false;
            return true;
        }

        // ---- FMSLINK1: parsing and formatting ----

        public static ExchangeCircleLinkParse Parse(string? text, long? nowUnix = null)
        {
            var result = new ExchangeCircleLinkParse();
            string t = text ?? "";
            if (t.Length > 0 && t[0] == '\uFEFF') t = t.Substring(1);
            t = t.Trim();
            if (t.Length == 0) return Fail(result, "not-a-link");

            if (!t.StartsWith("FMSLINK", StringComparison.Ordinal)) return Fail(result, "not-a-link");
            int colon = t.IndexOf(':');
            if (colon <= 7) return Fail(result, "not-a-link");
            string versionText = t.Substring(7, colon - 7);
            foreach (char c in versionText)
                if (c < '0' || c > '9') return Fail(result, "not-a-link");
            if (!int.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out int major) || major == 0)
                return Fail(result, "not-a-link");
            if (major >= 2) return Fail(result, "format-unsupported");
            if (versionText != "1") return Fail(result, "not-a-link");

            if (t.Length > MaxTextLength) return Fail(result, "too-long");
            foreach (char c in t)
                if (char.IsWhiteSpace(c)) return Fail(result, "whitespace");
            foreach (char c in t)
                if (c < 0x21 || c > 0x7E) return Fail(result, "not-ascii");

            string body = t.Substring(Prefix.Length);
            if (body.Length == 0) return Fail(result, "malformed-field");

            string? tVal = null, xVal = null, fpVal = null, uVal = null, cVal = null;
            string? lidVal = null, lsVal = null, invVal = null, ikVal = null, expVal = null;

            foreach (string field in body.Split('&'))
            {
                if (field.Length == 0) return Fail(result, "malformed-field");
                int eq = field.IndexOf('=');
                if (eq <= 0) return Fail(result, "malformed-field");
                string key = field.Substring(0, eq);
                if (!IsKnownKey(key)) continue;

                if (!FormUrlText.TryDecode(field.Substring(eq + 1), out string? value, out string decodeReason))
                    return Fail(result, decodeReason);
                if (string.IsNullOrEmpty(value)) return Fail(result, "empty-value");

                switch (key)
                {
                    case "t": if (tVal != null) return Fail(result, "repeated-key"); tVal = value; break;
                    case "x": if (xVal != null) return Fail(result, "repeated-key"); xVal = value; break;
                    case "fp": if (fpVal != null) return Fail(result, "repeated-key"); fpVal = value; break;
                    case "u": if (uVal != null) return Fail(result, "repeated-key"); uVal = value; break;
                    case "c": if (cVal != null) return Fail(result, "repeated-key"); cVal = value; break;
                    case "lid": if (lidVal != null) return Fail(result, "repeated-key"); lidVal = value; break;
                    case "ls": if (lsVal != null) return Fail(result, "repeated-key"); lsVal = value; break;
                    case "inv": if (invVal != null) return Fail(result, "repeated-key"); invVal = value; break;
                    case "ik": if (ikVal != null) return Fail(result, "repeated-key"); ikVal = value; break;
                    case "exp": if (expVal != null) return Fail(result, "repeated-key"); expVal = value; break;
                }
            }

            string transport = tVal ?? TransportServer;
            if (!string.Equals(transport, TransportServer, StringComparison.Ordinal)
                && !string.Equals(transport, TransportDrive, StringComparison.Ordinal))
                return Fail(result, "bad-t");

            string host = "";
            int port = 0;
            string endpoint = "";
            string login = "";
            string pairingCode = "";
            if (string.Equals(transport, TransportServer, StringComparison.Ordinal))
            {
                if (xVal == null) return Fail(result, "missing-x");
                if (!ContractEndpoint.TryParse(xVal, out host, out port)) return Fail(result, "bad-x");
                endpoint = TrafficLightAddress.JoinHostPort(host, port);

                if (uVal == null) return Fail(result, "missing-u");
                if (!IsStrictLowerLogin(uVal)) return Fail(result, "bad-u");
                login = uVal;

                if (cVal == null) return Fail(result, "missing-c");
                if (!IsValidPairingCode(cVal)) return Fail(result, "bad-c");
                pairingCode = cVal;
            }
            else
            {
                if (xVal != null)
                {
                    if (!ContractEndpoint.TryParse(xVal, out host, out port)) return Fail(result, "bad-x");
                    endpoint = TrafficLightAddress.JoinHostPort(host, port);
                }
                if (uVal != null)
                {
                    if (!IsStrictLowerLogin(uVal)) return Fail(result, "bad-u");
                    login = uVal;
                }
                if (cVal != null)
                {
                    if (!IsValidPairingCode(cVal)) return Fail(result, "bad-c");
                    pairingCode = cVal;
                }
            }

            if (fpVal != null && !TrafficLightAddress.IsValidFingerprint(fpVal))
                return Fail(result, "bad-fp");

            if (!IsFixedBase64Url(lidVal, ExchangeCircle.CircleIdChars, ExchangeCircle.CircleIdRawSize))
                return Fail(result, "bad-lid");
            if (!IsFixedBase64Url(lsVal, ExchangeCircle.CircleSecretChars, ExchangeCircle.CircleSecretSize))
                return Fail(result, "bad-ls");
            if (!IsFixedBase64Url(invVal, ExchangeCircle.CircleIdChars, ExchangeCircle.CircleIdRawSize))
                return Fail(result, "bad-inv");
            if (!IsFixedBase64Url(ikVal, ExchangeCircle.TagChars, ExchangeCircle.TagSize))
                return Fail(result, "bad-ik");

            if (expVal == null || expVal.Length == 0) return Fail(result, "missing-exp");
            foreach (char c in expVal)
                if (c < '0' || c > '9') return Fail(result, "bad-exp");
            if (!long.TryParse(expVal, NumberStyles.None, CultureInfo.InvariantCulture, out long exp) || exp <= 0)
                return Fail(result, "bad-exp");

            if (nowUnix.HasValue && nowUnix.Value > exp)
                return Fail(result, "link-expired");

            result.Ok = true;
            result.Link = new ExchangeCircleLinkData
            {
                Transport = transport,
                Host = host,
                Port = port,
                Endpoint = endpoint,
                Fingerprint = fpVal ?? "",
                Login = login,
                PairingCode = pairingCode,
                LinkId = lidVal!,
                LinkSecret = lsVal!,
                InviterDeviceId = invVal!,
                InviterKemSha256 = ikVal!,
                ExpiresAtUnix = exp,
            };
            return result;
        }

        /// <summary>Formats in canonical writer key order: <c>t, x, fp, u, c, lid, ls, inv, ik, exp</c>.</summary>
        public static string Format(ExchangeCircleLinkData link)
        {
            if (link == null) throw new ArgumentNullException(nameof(link));
            var sb = new StringBuilder(320);
            sb.Append(Prefix);
            bool first = true;

            if (!string.IsNullOrEmpty(link.Transport) && !string.Equals(link.Transport, TransportServer, StringComparison.Ordinal))
                AppendField(sb, ref first, "t", link.Transport);

            string endpoint = link.Endpoint;
            if (string.IsNullOrEmpty(endpoint) && !string.IsNullOrEmpty(link.Host) && link.Port >= 1 && link.Port <= 65535)
                endpoint = TrafficLightAddress.JoinHostPort(link.Host, link.Port);
            if (!string.IsNullOrEmpty(endpoint))
                AppendField(sb, ref first, "x", endpoint);
            if (!string.IsNullOrEmpty(link.Fingerprint))
                AppendField(sb, ref first, "fp", link.Fingerprint);
            if (!string.IsNullOrEmpty(link.Login))
                AppendField(sb, ref first, "u", link.Login);
            if (!string.IsNullOrEmpty(link.PairingCode))
                AppendField(sb, ref first, "c", link.PairingCode);

            AppendField(sb, ref first, "lid", link.LinkId);
            AppendField(sb, ref first, "ls", link.LinkSecret);
            AppendField(sb, ref first, "inv", link.InviterDeviceId);
            AppendField(sb, ref first, "ik", link.InviterKemSha256);
            AppendField(sb, ref first, "exp", link.ExpiresAtUnix.ToString(CultureInfo.InvariantCulture));

            string formatted = sb.ToString();
            if (formatted.Length > MaxTextLength)
                throw new ArgumentException("Formatted FMSLINK1 exceeds 512 characters.", nameof(link));
            ExchangeCircleLinkParse check = Parse(formatted);
            if (!check.Ok)
                throw new ArgumentException("Formatted FMSLINK1 is invalid: " + check.Reason, nameof(link));
            return formatted;
        }

        // ---- .fmslink file I/O (max 4096 bytes, current-user-only ACL) ----

        public static ExchangeCircleLinkParse ReadFile(string path, long? nowUnix = null)
        {
            var result = new ExchangeCircleLinkParse();
            if (string.IsNullOrEmpty(path)) return Fail(result, "invalid-path");
            var info = new FileInfo(path);
            if (!info.Exists) return Fail(result, "file-not-found");
            if (info.Length > MaxFileBytes) return Fail(result, "file-too-large");

            byte[] buffer = new byte[MaxFileBytes + 1];
            int total = 0;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                while (total < buffer.Length)
                {
                    int read = fs.Read(buffer, total, buffer.Length - total);
                    if (read <= 0) break;
                    total += read;
                }
            }
            if (total > MaxFileBytes) return Fail(result, "file-too-large");

            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(buffer, 0, total);
            }
            catch (ArgumentException)
            {
                return Fail(result, "bad-utf8");
            }
            return Parse(text, nowUnix);
        }

        public static void WriteFile(string path, ExchangeCircleLinkData link)
            => WriteFileText(path, Format(link));

        public static void WriteFileText(string path, string text)
            => WriteFileText(path, text, overwrite: true, createParent: true);

        /// <summary>
        /// Writes a <c>FMSLINK1:</c> file atomically with a current-user-only ACL.
        /// When <paramref name="createParent"/> is false, a missing parent folder throws
        /// <see cref="DirectoryNotFoundException"/>; when <paramref name="overwrite"/> is false,
        /// an existing destination throws <see cref="IOException"/> without modifying it.
        /// </summary>
        internal static void WriteFileText(string path, string text, bool overwrite, bool createParent)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("Path is required.", nameof(path));
            if (text == null) throw new ArgumentNullException(nameof(text));
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(text);
            if (bytes.Length > MaxFileBytes)
                throw new ArgumentException("Link file exceeds 4096 bytes.", nameof(text));

            string fullPath = Path.GetFullPath(path);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                if (createParent) Directory.CreateDirectory(dir);
                else if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("Target parent folder does not exist.");
            }
            if (!overwrite && File.Exists(fullPath))
                throw new IOException("Target file already exists.");

            string tempPath = Path.Combine(dir ?? ".", Path.GetFileName(fullPath) + ".tmp." + Guid.NewGuid().ToString("N"));
            try
            {
                // Create empty temp file, apply current-user-only ACL BEFORE writing secret bytes, then swap atomically.
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    fs.Flush();

                ApplyCurrentUserOnlyAcl(tempPath);

                using (var fs = new FileStream(tempPath, FileMode.Truncate, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (overwrite && File.Exists(fullPath))
                {
                    File.Replace(tempPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                    // File.Replace may retain the prior destination's ACL; enforce current-user-only ACL on destination too.
                    ApplyCurrentUserOnlyAcl(fullPath);
                }
                else
                {
                    // File.Move fails without replacing when destination exists (race-safe when overwrite is false).
                    File.Move(tempPath, fullPath);
                }
            }
            catch
            {
                SecureDeleteFile(tempPath);
                throw;
            }
        }

        private static void ApplyCurrentUserOnlyAcl(string path)
        {
            using (WindowsIdentity me = WindowsIdentity.GetCurrent())
            {
                SecurityIdentifier? user = me.User;
                if (user == null)
                    throw new InvalidOperationException("Current Windows user SID is unavailable.");

#if NETFRAMEWORK
                FileSecurity security = File.GetAccessControl(path, AccessControlSections.Access);
#else
                var info = new FileInfo(path);
                FileSecurity security = info.GetAccessControl(AccessControlSections.Access);
#endif
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                AuthorizationRuleCollection existing = security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier));
                foreach (AuthorizationRule rule in existing)
                {
                    if (rule is FileSystemAccessRule fsRule)
                        security.RemoveAccessRuleSpecific(fsRule);
                }
                security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
#if NETFRAMEWORK
                File.SetAccessControl(path, security);
#else
                info.SetAccessControl(security);
#endif
            }
        }

        public static void SecureDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                long length = new FileInfo(path).Length;
                if (length > 0)
                {
                    byte[] zeros = new byte[(int)Math.Min(4096L, length)];
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
                    {
                        long remaining = length;
                        while (remaining > 0)
                        {
                            int count = (int)Math.Min(zeros.Length, remaining);
                            fs.Write(zeros, 0, count);
                            remaining -= count;
                        }
                        fs.Flush(true);
                    }
                }
            }
            // Best-effort zero-fill before delete: a locked, read-only, or vanished file must not mask the caller's error.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            // Best-effort removal: never throw out of cleanup or hide the original failure in WriteFileText.
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ---- section 4.2: joinProof and inviterProof ----

        public static byte[] ComputeJoinProof(byte[] linkSecret32, byte[] linkId16, byte[] scopeBytes,
            string inviterDeviceId, byte[] ikRaw32, string joinerDeviceId, byte[] joinerKem65)
        {
            if (linkSecret32 == null || linkSecret32.Length != ExchangeCircle.CircleSecretSize)
                throw new ArgumentException("linkSecret must be 32 bytes.", nameof(linkSecret32));
            if (linkId16 == null || linkId16.Length != ExchangeCircle.CircleIdRawSize)
                throw new ArgumentException("linkId must be 16 bytes.", nameof(linkId16));
            if (scopeBytes == null) throw new ArgumentNullException(nameof(scopeBytes));
            if (string.IsNullOrEmpty(inviterDeviceId)) throw new ArgumentException("inviterDeviceId is required.", nameof(inviterDeviceId));
            if (ikRaw32 == null || ikRaw32.Length != ExchangeCircle.TagSize)
                throw new ArgumentException("ikRaw must be 32 bytes.", nameof(ikRaw32));
            if (string.IsNullOrEmpty(joinerDeviceId)) throw new ArgumentException("joinerDeviceId is required.", nameof(joinerDeviceId));
            if (joinerKem65 == null || joinerKem65.Length != ExchangeDeviceKey.PublicSize)
                throw new ArgumentException("joinerKem must be 65 bytes.", nameof(joinerKem65));

            using (var ms = new MemoryStream(200 + scopeBytes.Length + inviterDeviceId.Length + joinerDeviceId.Length))
            {
                ms.Write(JoinProofDomain, 0, JoinProofDomain.Length);
                ExchangeCircle.WriteU8(ms, ExchangeCircle.CircleVersion);
                ExchangeCircle.WriteLp(ms, linkId16);
                ExchangeCircle.WriteLp(ms, scopeBytes);
                ExchangeCircle.WriteLpUtf8(ms, inviterDeviceId);
                ExchangeCircle.WriteLp(ms, ikRaw32);
                ExchangeCircle.WriteLpUtf8(ms, joinerDeviceId);
                ExchangeCircle.WriteLp(ms, joinerKem65);
                return ExchangeCircle.HmacSha256(linkSecret32, ms.ToArray());
            }
        }

        public static bool VerifyJoinProof(byte[] linkSecret32, byte[] linkId16, byte[] scopeBytes,
            string inviterDeviceId, byte[] ikRaw32, string joinerDeviceId, byte[] joinerKem65, byte[] presentedProof32)
        {
            if (presentedProof32 == null || presentedProof32.Length != ExchangeCircle.TagSize) return false;
            byte[] expected = ComputeJoinProof(linkSecret32, linkId16, scopeBytes, inviterDeviceId, ikRaw32, joinerDeviceId, joinerKem65);
            return ExchangeE2e.FixedTimeEquals(expected, presentedProof32);
        }

        public static byte[] ComputeInviterProof(byte[] linkSecret32, byte[] linkId16, byte[] scopeBytes,
            byte[] circleId16, uint epoch, string inviterDeviceId, byte[] inviterKem65,
            string joinerDeviceId, byte[] joinerKem65)
        {
            if (linkSecret32 == null || linkSecret32.Length != ExchangeCircle.CircleSecretSize)
                throw new ArgumentException("linkSecret must be 32 bytes.", nameof(linkSecret32));
            if (linkId16 == null || linkId16.Length != ExchangeCircle.CircleIdRawSize)
                throw new ArgumentException("linkId must be 16 bytes.", nameof(linkId16));
            if (scopeBytes == null) throw new ArgumentNullException(nameof(scopeBytes));
            if (circleId16 == null || circleId16.Length != ExchangeCircle.CircleIdRawSize)
                throw new ArgumentException("circleId must be 16 bytes.", nameof(circleId16));
            if (epoch < ExchangeCircle.MinEpoch) throw new ArgumentOutOfRangeException(nameof(epoch));
            if (string.IsNullOrEmpty(inviterDeviceId)) throw new ArgumentException("inviterDeviceId is required.", nameof(inviterDeviceId));
            if (inviterKem65 == null || inviterKem65.Length != ExchangeDeviceKey.PublicSize)
                throw new ArgumentException("inviterKem must be 65 bytes.", nameof(inviterKem65));
            if (string.IsNullOrEmpty(joinerDeviceId)) throw new ArgumentException("joinerDeviceId is required.", nameof(joinerDeviceId));
            if (joinerKem65 == null || joinerKem65.Length != ExchangeDeviceKey.PublicSize)
                throw new ArgumentException("joinerKem must be 65 bytes.", nameof(joinerKem65));

            using (var ms = new MemoryStream(256 + scopeBytes.Length + inviterDeviceId.Length + joinerDeviceId.Length))
            {
                ms.Write(JoinAckDomain, 0, JoinAckDomain.Length);
                ExchangeCircle.WriteU8(ms, ExchangeCircle.CircleVersion);
                ExchangeCircle.WriteLp(ms, linkId16);
                ExchangeCircle.WriteLp(ms, scopeBytes);
                ExchangeCircle.WriteLp(ms, circleId16);
                ExchangeCircle.WriteU32Be(ms, epoch);
                ExchangeCircle.WriteLpUtf8(ms, inviterDeviceId);
                ExchangeCircle.WriteLp(ms, inviterKem65);
                ExchangeCircle.WriteLpUtf8(ms, joinerDeviceId);
                ExchangeCircle.WriteLp(ms, joinerKem65);
                return ExchangeCircle.HmacSha256(linkSecret32, ms.ToArray());
            }
        }

        public static bool VerifyInviterProof(byte[] linkSecret32, byte[] linkId16, byte[] scopeBytes,
            byte[] circleId16, uint epoch, string inviterDeviceId, byte[] inviterKem65,
            string joinerDeviceId, byte[] joinerKem65, byte[] presentedProof32)
        {
            if (presentedProof32 == null || presentedProof32.Length != ExchangeCircle.TagSize) return false;
            byte[] expected = ComputeInviterProof(linkSecret32, linkId16, scopeBytes, circleId16, epoch,
                inviterDeviceId, inviterKem65, joinerDeviceId, joinerKem65);
            return ExchangeE2e.FixedTimeEquals(expected, presentedProof32);
        }

        // ---- HPKE Auth join box (circle-join:<linkId>) ----

        public static string SealJoinBox(ExchangeCircleJoinPayload payload, string senderDeviceId,
            ExchangeDeviceKey senderKey, ExchangeE2eRecipient joiner, IExchangeE2eSource? source = null)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (senderKey == null) throw new ArgumentNullException(nameof(senderKey));
            if (joiner == null) throw new ArgumentNullException(nameof(joiner));
            byte[] clear = Encoding.UTF8.GetBytes(payload.ToJson());
            if (clear.Length > ExchangeCircle.MaxClearBoxPayloadBytes)
            {
                ExchangeE2e.Wipe(clear);
                throw new InvalidDataException("Join box clear payload exceeds 65536 bytes.");
            }
            byte[]? contentKey = null;
            try
            {
                string box = ExchangeE2e.SealBox(
                    JoinContext(payload.LinkId),
                    clear,
                    senderDeviceId,
                    senderKey,
                    new[] { joiner },
                    source ?? ExchangeE2eSystemSource.Instance,
                    out contentKey);
                if (Encoding.UTF8.GetByteCount(box) > ExchangeCircle.MaxWireBoxJsonBytes)
                    throw new InvalidDataException("Join box wire JSON exceeds 98304 bytes.");
                return box;
            }
            finally
            {
                ExchangeE2e.Wipe(clear);
                ExchangeE2e.Wipe(contentKey);
            }
        }

        public static bool TryOpenJoinBoxWithIkPin(string boxJson, string expectedLinkId,
            string expectedInviterDeviceId, byte[] expectedIkRaw32, string ownDeviceId, ExchangeDeviceKey ownKey,
            out ExchangeCircleJoinPayload? payload, out byte[]? inviterKem65, out string failure)
        {
            payload = null;
            inviterKem65 = null;
            failure = "malformed";
            if (string.IsNullOrEmpty(boxJson) || Encoding.UTF8.GetByteCount(boxJson) > ExchangeCircle.MaxWireBoxJsonBytes)
            {
                failure = "box-too-large";
                return false;
            }
            if (string.IsNullOrEmpty(expectedLinkId) || string.IsNullOrEmpty(expectedInviterDeviceId)
                || expectedIkRaw32 == null || expectedIkRaw32.Length != ExchangeCircle.TagSize)
                return false;

            if (!ExchangeE2e.TryReadSender(boxJson, out string? from, out byte[]? fromKey) || from == null || fromKey == null)
                return false;
            if (!string.Equals(from, expectedInviterDeviceId, StringComparison.Ordinal))
            {
                failure = "untrusted-sender";
                return false;
            }
            byte[] fromKeySha = ExchangeCircle.Sha256(fromKey);
            if (!ExchangeE2e.FixedTimeEquals(fromKeySha, expectedIkRaw32))
            {
                failure = "ik-pin-mismatch";
                return false;
            }

            byte[]? clear = null;
            byte[]? ck = null;
            try
            {
                if (!ExchangeE2e.TryOpenBox(
                    JoinContext(expectedLinkId),
                    boxJson,
                    ownDeviceId,
                    ownKey,
                    id => string.Equals(id, expectedInviterDeviceId, StringComparison.Ordinal) ? fromKey : null,
                    out clear,
                    out ck,
                    out failure) || clear == null)
                {
                    return false;
                }

                if (!TryParseJoinPayload(clear, expectedLinkId, out payload, out failure))
                    return false;

                inviterKem65 = fromKey;
                failure = "";
                return true;
            }
            finally
            {
                ExchangeE2e.Wipe(clear);
                ExchangeE2e.Wipe(ck);
            }
        }

        public static bool TryOpenLinkJoinBox(string boxJson, string expectedLinkId, byte[] linkSecret32,
            byte[] scopeBytes, string expectedInviterDeviceId, byte[] expectedIkRaw32,
            string ownDeviceId, ExchangeDeviceKey ownKey,
            out ExchangeCircleJoinPayload? payload, out byte[]? inviterKem65, out string failure)
        {
            payload = null;
            inviterKem65 = null;
            if (!TryOpenJoinBoxWithIkPin(boxJson, expectedLinkId, expectedInviterDeviceId, expectedIkRaw32,
                ownDeviceId, ownKey, out ExchangeCircleJoinPayload? parsed, out byte[]? kem, out failure)
                || parsed == null || kem == null)
                return false;

            if (!string.Equals(parsed.Method, JoinMethodLink, StringComparison.Ordinal))
            {
                failure = "method-mismatch";
                return false;
            }
            byte[]? linkIdRaw = ExchangeE2e.Base64UrlDecode(expectedLinkId);
            byte[]? circleIdRaw = ExchangeE2e.Base64UrlDecode(parsed.CircleId);
            byte[]? proofRaw = ExchangeE2e.Base64UrlDecode(parsed.Proof);
            if (linkIdRaw == null || circleIdRaw == null || proofRaw == null)
            {
                failure = "malformed";
                return false;
            }
            if (!VerifyInviterProof(linkSecret32, linkIdRaw, scopeBytes, circleIdRaw, parsed.Epoch,
                expectedInviterDeviceId, kem, ownDeviceId, ownKey.PublicKem, proofRaw))
            {
                failure = "inviter-proof-mismatch";
                return false;
            }

            payload = parsed;
            inviterKem65 = kem;
            failure = "";
            return true;
        }

        /// <summary>Opens a <c>sas</c>, <c>local</c>, or <c>watch</c> join box against a pinned sender key.</summary>
        public static bool TryOpenJoinBoxWithPinnedKey(string boxJson, string expectedLinkId, string expectedMethod,
            string expectedSenderDeviceId, byte[] pinnedSenderKem65, byte[]? expectedProof32,
            string ownDeviceId, ExchangeDeviceKey ownKey,
            out ExchangeCircleJoinPayload? payload, out string failure)
        {
            payload = null;
            failure = "malformed";
            if (!IsValidMethod(expectedMethod)) return false;
            if (string.IsNullOrEmpty(boxJson) || Encoding.UTF8.GetByteCount(boxJson) > ExchangeCircle.MaxWireBoxJsonBytes)
            {
                failure = "box-too-large";
                return false;
            }
            if (string.IsNullOrEmpty(expectedLinkId) || string.IsNullOrEmpty(expectedSenderDeviceId)
                || !ExchangeDeviceKey.IsValidPublicPoint(pinnedSenderKem65))
                return false;

            if (!ExchangeE2e.TryReadSender(boxJson, out string? from, out byte[]? fromKey) || from == null || fromKey == null)
                return false;
            if (!string.Equals(from, expectedSenderDeviceId, StringComparison.Ordinal))
            {
                failure = "untrusted-sender";
                return false;
            }
            if (!ExchangeE2e.FixedTimeEquals(fromKey, pinnedSenderKem65))
            {
                failure = "untrusted-key";
                return false;
            }

            byte[]? clear = null;
            byte[]? ck = null;
            try
            {
                if (!ExchangeE2e.TryOpenBox(
                    JoinContext(expectedLinkId),
                    boxJson,
                    ownDeviceId,
                    ownKey,
                    id => string.Equals(id, expectedSenderDeviceId, StringComparison.Ordinal) ? pinnedSenderKem65 : null,
                    out clear,
                    out ck,
                    out failure) || clear == null)
                {
                    return false;
                }

                if (!TryParseJoinPayload(clear, expectedLinkId, out ExchangeCircleJoinPayload? parsed, out failure) || parsed == null)
                    return false;

                if (!string.Equals(parsed.Method, expectedMethod, StringComparison.Ordinal))
                {
                    failure = "method-mismatch";
                    return false;
                }

                if (MethodRequiresProof(expectedMethod))
                {
                    byte[]? proofRaw = ExchangeE2e.Base64UrlDecode(parsed.Proof);
                    if (expectedProof32 == null || expectedProof32.Length != ExchangeCircle.TagSize
                        || proofRaw == null || proofRaw.Length != ExchangeCircle.TagSize
                        || !ExchangeE2e.FixedTimeEquals(proofRaw, expectedProof32))
                    {
                        failure = string.Equals(expectedMethod, JoinMethodSas, StringComparison.Ordinal)
                            ? "sas-proof-mismatch"
                            : "inviter-proof-mismatch";
                        return false;
                    }
                }
                else if (!string.IsNullOrEmpty(parsed.Proof))
                {
                    failure = "unexpected-proof";
                    return false;
                }

                payload = parsed;
                failure = "";
                return true;
            }
            finally
            {
                ExchangeE2e.Wipe(clear);
                ExchangeE2e.Wipe(ck);
            }
        }

        private static bool TryParseJoinPayload(byte[] clearUtf8, string expectedLinkId,
            out ExchangeCircleJoinPayload? payload, out string failure)
        {
            payload = null;
            failure = "malformed";
            if (clearUtf8.Length > ExchangeCircle.MaxClearBoxPayloadBytes) return false;
            Dictionary<string, object>? map;
            try
            {
                string json = new UTF8Encoding(false, true).GetString(clearUtf8);
                var serializer = new JavaScriptSerializer { MaxJsonLength = ExchangeCircle.MaxClearBoxPayloadBytes * 2, RecursionLimit = 8 };
                map = serializer.DeserializeObject(json) as Dictionary<string, object>;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is FormatException || ex is OverflowException)
            {
                return false;
            }
            if (map == null || ExchangeCircle.HasLookalikeName(map, JoinPayloadMembers)) return false;
            if (!map.TryGetValue("v", out object? vObj) || !ExchangeCircle.TryReadUInt32(vObj, out uint version) || version != ExchangeCircle.CircleVersion)
            {
                failure = "unknown-version";
                return false;
            }
            string? linkId = map.TryGetValue("linkId", out object? lidObj) ? lidObj as string : null;
            if (!string.Equals(linkId, expectedLinkId, StringComparison.Ordinal)) return false;
            string? method = map.TryGetValue("method", out object? methodObj) ? methodObj as string : null;
            if (!IsValidMethod(method)) return false;
            string? circleId = ExchangeCircle.DecodeFixedBase64Url(map, "circleId", ExchangeCircle.CircleIdChars, ExchangeCircle.CircleIdRawSize, out _);
            if (circleId == null) return false;
            if (!map.TryGetValue("epoch", out object? epochObj) || !ExchangeCircle.TryReadUInt32(epochObj, out uint epoch) || epoch < ExchangeCircle.MinEpoch)
                return false;
            string? circleSecret = ExchangeCircle.DecodeFixedBase64Url(map, "circleSecret", ExchangeCircle.CircleSecretChars, ExchangeCircle.CircleSecretSize, out _);
            if (circleSecret == null) return false;
            string? issuedAt = map.TryGetValue("issuedAt", out object? issuedObj) ? issuedObj as string : null;
            if (string.IsNullOrEmpty(issuedAt)) return false;

            string? proof = null;
            if (map.TryGetValue("proof", out object? proofObj) && proofObj != null)
            {
                if (!(proofObj is string proofText)) return false;
                proof = proofText;
            }
            if (MethodRequiresProof(method!) && !IsFixedBase64Url(proof, ExchangeCircle.TagChars, ExchangeCircle.TagSize))
                return false;
            if (!MethodRequiresProof(method!) && proof != null)
                return false;

            payload = new ExchangeCircleJoinPayload
            {
                Version = (int)version,
                LinkId = linkId!,
                Method = method!,
                CircleId = circleId,
                Epoch = epoch,
                CircleSecret = circleSecret,
                Proof = proof,
                IssuedAt = issuedAt!,
            };
            failure = "";
            return true;
        }

        // ---- helpers ----

        private static bool IsKnownKey(string key)
        {
            switch (key)
            {
                case "t":
                case "x":
                case "fp":
                case "u":
                case "c":
                case "lid":
                case "ls":
                case "inv":
                case "ik":
                case "exp":
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsStrictLowerLogin(string login)
        {
            if (login.Length < 3 || login.Length > 64) return false;
            foreach (char c in login)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }

        private static bool IsFixedBase64Url(string? text, int expectedChars, int expectedBytes)
        {
            if (text == null || text.Length != expectedChars) return false;
            byte[]? raw = ExchangeE2e.Base64UrlDecode(text);
            return raw != null && raw.Length == expectedBytes;
        }

        private static void AppendField(StringBuilder sb, ref bool first, string key, string value)
        {
            if (!first) sb.Append('&');
            first = false;
            sb.Append(key).Append('=');
            AppendFormUrlEncoded(sb, value);
        }

        /// <summary>WHATWG <c>application/x-www-form-urlencoded</c> UTF-8 byte serializer (section 4.1).</summary>
        private static void AppendFormUrlEncoded(StringBuilder sb, string value)
        {
            const string hex = "0123456789ABCDEF";
            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            foreach (byte b in utf8)
            {
                bool raw = (b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9')
                           || b == '*' || b == '-' || b == '.' || b == '_';
                if (raw) sb.Append((char)b);
                else if (b == ' ') sb.Append('+');
                else sb.Append('%').Append(hex[b >> 4]).Append(hex[b & 0x0F]);
            }
        }

        private static ExchangeCircleLinkParse Fail(ExchangeCircleLinkParse result, string reason)
        {
            result.Ok = false;
            result.Reason = reason;
            return result;
        }
    }

    /// <summary>
    /// Pure pending-link tracker enforcing single use, 600 s TTL, max 5 concurrent pending links,
    /// and max 5 invalid proof attempts before burning <c>linkId</c> and wiping <c>linkSecret</c>.
    /// </summary>
    internal sealed class ExchangeCircleLinkTracker
    {
        private sealed class PendingLink
        {
            public byte[] LinkIdRaw = new byte[0];
            public byte[] LinkSecret = new byte[0];
            public long ExpiresAtUnix;
            public int InvalidAttempts;
            public bool Consumed;
            public bool Burned;

            public void WipeSecret()
            {
                ExchangeE2e.Wipe(LinkSecret);
                LinkSecret = new byte[0];
            }
        }

        private const int MaxRetainedClosed = 256;
        private readonly object _gate = new object();
        private readonly Dictionary<string, PendingLink> _entries = new Dictionary<string, PendingLink>(StringComparer.Ordinal);
        private readonly Queue<string> _closedOrder = new Queue<string>();

        public bool TryRegister(string linkId, byte[] linkSecret32, long nowUnix, long? expiresAtUnix, out string reason)
        {
            if (string.IsNullOrEmpty(linkId) || linkId.Length != ExchangeCircle.CircleIdChars)
            {
                reason = "bad-lid";
                return false;
            }
            byte[]? linkIdRaw = ExchangeE2e.Base64UrlDecode(linkId);
            if (linkIdRaw == null || linkIdRaw.Length != ExchangeCircle.CircleIdRawSize)
            {
                reason = "bad-lid";
                return false;
            }
            if (linkSecret32 == null || linkSecret32.Length != ExchangeCircle.CircleSecretSize)
            {
                reason = "bad-ls";
                return false;
            }
            long maxExp = nowUnix + ExchangeCircleLink.LinkTtlSeconds;
            long exp = expiresAtUnix ?? maxExp;
            if (exp > maxExp || exp < nowUnix)
            {
                reason = "bad-exp";
                return false;
            }

            lock (_gate)
            {
                PruneExpiredActive(nowUnix);
                if (_entries.ContainsKey(linkId))
                {
                    reason = "duplicate-link";
                    return false;
                }
                if (CountActive() >= ExchangeCircleLink.MaxPendingLinks)
                {
                    reason = "too-many-pending";
                    return false;
                }
                _entries[linkId] = new PendingLink
                {
                    LinkIdRaw = linkIdRaw,
                    LinkSecret = (byte[])linkSecret32.Clone(),
                    ExpiresAtUnix = exp,
                };
                reason = "";
                return true;
            }
        }

        public bool TryConsume(string linkId, byte[] scopeBytes, string inviterDeviceId, byte[] ikRaw32,
            string joinerDeviceId, byte[] joinerKem65, byte[] presentedProof32, long nowUnix,
            out byte[]? linkSecretCopy, out string reason)
        {
            linkSecretCopy = null;
            if (string.IsNullOrEmpty(linkId))
            {
                reason = "link-not-found";
                return false;
            }

            lock (_gate)
            {
                if (!_entries.TryGetValue(linkId, out PendingLink? entry))
                {
                    reason = "link-not-found";
                    return false;
                }
                if (entry.Consumed)
                {
                    reason = "link-consumed";
                    return false;
                }
                if (entry.Burned)
                {
                    reason = "link-burned";
                    return false;
                }
                if (nowUnix > entry.ExpiresAtUnix)
                {
                    entry.WipeSecret();
                    _entries.Remove(linkId);
                    reason = "link-expired";
                    return false;
                }

                bool valid = ExchangeCircleLink.VerifyJoinProof(
                    entry.LinkSecret,
                    entry.LinkIdRaw,
                    scopeBytes,
                    inviterDeviceId,
                    ikRaw32,
                    joinerDeviceId,
                    joinerKem65,
                    presentedProof32);
                if (!valid)
                {
                    entry.InvalidAttempts++;
                    if (entry.InvalidAttempts >= ExchangeCircleLink.MaxInvalidAttempts)
                    {
                        entry.Burned = true;
                        entry.WipeSecret();
                        RecordClosed(linkId);
                        reason = "link-burned";
                        return false;
                    }
                    reason = "join-proof-mismatch";
                    return false;
                }

                linkSecretCopy = (byte[])entry.LinkSecret.Clone();
                entry.Consumed = true;
                entry.WipeSecret();
                RecordClosed(linkId);
                reason = "";
                return true;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                foreach (PendingLink entry in _entries.Values)
                    entry.WipeSecret();
                _entries.Clear();
                _closedOrder.Clear();
            }
        }

        private int CountActive()
        {
            int count = 0;
            foreach (PendingLink entry in _entries.Values)
                if (!entry.Consumed && !entry.Burned) count++;
            return count;
        }

        private void PruneExpiredActive(long nowUnix)
        {
            var expired = new List<string>();
            foreach (KeyValuePair<string, PendingLink> pair in _entries)
            {
                if (!pair.Value.Consumed && !pair.Value.Burned && nowUnix > pair.Value.ExpiresAtUnix)
                {
                    pair.Value.WipeSecret();
                    expired.Add(pair.Key);
                }
            }
            foreach (string id in expired)
                _entries.Remove(id);
        }

        private void RecordClosed(string linkId)
        {
            _closedOrder.Enqueue(linkId);
            while (_closedOrder.Count > MaxRetainedClosed)
            {
                string old = _closedOrder.Dequeue();
                if (_entries.TryGetValue(old, out PendingLink? entry) && (entry.Consumed || entry.Burned))
                    _entries.Remove(old);
            }
        }
    }
}
