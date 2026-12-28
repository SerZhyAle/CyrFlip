using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace CyrFlip
{
    /// <summary>
    /// 3-message commit-before-reveal 6-digit SAS helpers (<c>DEVICE-EXCHANGE</c> 1.43 section 67,
    /// <c>PERSONAL-ACCESS-CIRCLE-2026-12-26.md</c> section 5).
    /// </summary>
    internal static class ExchangeCircleSas
    {
        public const int SessionIdRawSize = 16;
        public const int NonceSize = 32;
        public const int CommitSize = 32;
        public const int DigestSize = 32;
        public const int SessionTtlSeconds = 180;
        public const int MaxSessionsPerWindow = 3;
        public const int RateWindowSeconds = 600;
        public const int CooldownSeconds = 60;

        private static readonly byte[] SasCommitDomain = Encoding.ASCII.GetBytes("fmsx-circle-v1 sas-commit");
        private static readonly byte[] SasCodeDomain = Encoding.ASCII.GetBytes("fmsx-circle-v1 sas-code");

        public static byte[] ComputeCommitB(byte[] sessionId16, byte[] scopeBytes,
            string joinerDeviceId, byte[] joinerKem65, byte[] nonceB32)
        {
            if (sessionId16 == null || sessionId16.Length != SessionIdRawSize)
                throw new ArgumentException("sessionId must be 16 bytes.", nameof(sessionId16));
            if (scopeBytes == null) throw new ArgumentNullException(nameof(scopeBytes));
            if (string.IsNullOrEmpty(joinerDeviceId))
                throw new ArgumentException("joinerDeviceId is required.", nameof(joinerDeviceId));
            if (joinerKem65 == null || joinerKem65.Length != ExchangeDeviceKey.PublicSize)
                throw new ArgumentException("joinerKem must be 65 bytes.", nameof(joinerKem65));
            if (nonceB32 == null || nonceB32.Length != NonceSize)
                throw new ArgumentException("nonceB must be 32 bytes.", nameof(nonceB32));

            using (var ms = new MemoryStream(192 + scopeBytes.Length + joinerDeviceId.Length))
            {
                ms.Write(SasCommitDomain, 0, SasCommitDomain.Length);
                ExchangeCircle.WriteU8(ms, ExchangeCircle.CircleVersion);
                ExchangeCircle.WriteLp(ms, sessionId16);
                ExchangeCircle.WriteLp(ms, scopeBytes);
                ExchangeCircle.WriteLpUtf8(ms, joinerDeviceId);
                ExchangeCircle.WriteLp(ms, joinerKem65);
                ExchangeCircle.WriteLp(ms, nonceB32);
                return ExchangeCircle.Sha256(ms.ToArray());
            }
        }

        public static bool VerifyCommitB(byte[] sessionId16, byte[] scopeBytes,
            string joinerDeviceId, byte[] joinerKem65, byte[] nonceB32, byte[] expectedCommitB32)
        {
            if (expectedCommitB32 == null || expectedCommitB32.Length != CommitSize) return false;
            byte[] computed = ComputeCommitB(sessionId16, scopeBytes, joinerDeviceId, joinerKem65, nonceB32);
            return ExchangeE2e.FixedTimeEquals(computed, expectedCommitB32);
        }

        public static byte[] ComputeSasDigest(byte[] sessionId16, byte[] scopeBytes,
            string approverDeviceId, byte[] approverKem65,
            string joinerDeviceId, byte[] joinerKem65,
            byte[] nonceA32, byte[] nonceB32)
        {
            if (sessionId16 == null || sessionId16.Length != SessionIdRawSize)
                throw new ArgumentException("sessionId must be 16 bytes.", nameof(sessionId16));
            if (scopeBytes == null) throw new ArgumentNullException(nameof(scopeBytes));
            if (string.IsNullOrEmpty(approverDeviceId))
                throw new ArgumentException("approverDeviceId is required.", nameof(approverDeviceId));
            if (approverKem65 == null || approverKem65.Length != ExchangeDeviceKey.PublicSize)
                throw new ArgumentException("approverKem must be 65 bytes.", nameof(approverKem65));
            if (string.IsNullOrEmpty(joinerDeviceId))
                throw new ArgumentException("joinerDeviceId is required.", nameof(joinerDeviceId));
            if (joinerKem65 == null || joinerKem65.Length != ExchangeDeviceKey.PublicSize)
                throw new ArgumentException("joinerKem must be 65 bytes.", nameof(joinerKem65));
            if (nonceA32 == null || nonceA32.Length != NonceSize)
                throw new ArgumentException("nonceA must be 32 bytes.", nameof(nonceA32));
            if (nonceB32 == null || nonceB32.Length != NonceSize)
                throw new ArgumentException("nonceB must be 32 bytes.", nameof(nonceB32));

            using (var ms = new MemoryStream(320 + scopeBytes.Length + approverDeviceId.Length + joinerDeviceId.Length))
            {
                ms.Write(SasCodeDomain, 0, SasCodeDomain.Length);
                ExchangeCircle.WriteU8(ms, ExchangeCircle.CircleVersion);
                ExchangeCircle.WriteLp(ms, sessionId16);
                ExchangeCircle.WriteLp(ms, scopeBytes);
                ExchangeCircle.WriteLpUtf8(ms, approverDeviceId);
                ExchangeCircle.WriteLp(ms, approverKem65);
                ExchangeCircle.WriteLpUtf8(ms, joinerDeviceId);
                ExchangeCircle.WriteLp(ms, joinerKem65);
                ExchangeCircle.WriteLp(ms, nonceA32);
                ExchangeCircle.WriteLp(ms, nonceB32);
                return ExchangeCircle.Sha256(ms.ToArray());
            }
        }

        /// <summary>Formats <c>u64be(sasDigest[0..7]) mod 1000000</c> as <c>DDD DDD</c>.</summary>
        public static string FormatSasCode(byte[] sasDigest32)
        {
            if (sasDigest32 == null || sasDigest32.Length < 8)
                throw new ArgumentException("sasDigest must be at least 8 bytes.", nameof(sasDigest32));
            ulong value = ExchangeCircle.ReadU64Be(sasDigest32, 0) % 1000000UL;
            string digits = value.ToString("D6", CultureInfo.InvariantCulture);
            return digits.Substring(0, 3) + " " + digits.Substring(3, 3);
        }

        public static byte[] ComputeSas(byte[] sessionId16, byte[] scopeBytes,
            string approverDeviceId, byte[] approverKem65,
            string joinerDeviceId, byte[] joinerKem65,
            byte[] nonceA32, byte[] nonceB32, out string sasCode)
        {
            byte[] digest = ComputeSasDigest(sessionId16, scopeBytes, approverDeviceId, approverKem65,
                joinerDeviceId, joinerKem65, nonceA32, nonceB32);
            sasCode = FormatSasCode(digest);
            return digest;
        }
    }
}
