using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace CyrFlip
{
    /// <summary>Clear payload inside a <c>circle-secret:&lt;epoch&gt;</c> HPKE Auth box (section 6.1).</summary>
    internal sealed class ExchangeCircleSecretPayload
    {
        public int Version { get; set; } = ExchangeCircle.CircleVersion;
        public string CircleId { get; set; } = "";
        public uint Epoch { get; set; }
        public uint PrevEpoch { get; set; }
        public string CircleSecret { get; set; } = "";
        public List<string> RemovedDeviceIds { get; set; } = new List<string>();
        public string IssuedAt { get; set; } = "";

        /// <summary>Redacted representation: never contains <see cref="CircleSecret"/>.</summary>
        public override string ToString()
            => "CircleSecret(epoch=" + Epoch.ToString(CultureInfo.InvariantCulture)
               + ",prev=" + PrevEpoch.ToString(CultureInfo.InvariantCulture)
               + ",removed=" + RemovedDeviceIds.Count.ToString(CultureInfo.InvariantCulture) + ")";

        public string ToJson()
        {
            if (Version != ExchangeCircle.CircleVersion)
                throw new ArgumentOutOfRangeException(nameof(Version));
            if (Epoch < ExchangeCircle.MinEpoch || PrevEpoch >= Epoch)
                throw new ArgumentOutOfRangeException(nameof(Epoch), "Require epoch >= 1 and prevEpoch < epoch.");
            if (RemovedDeviceIds == null || RemovedDeviceIds.Count > ExchangeCircleRotation.MaxRemovedDeviceIds)
                throw new ArgumentException("removedDeviceIds must have 0..40 entries.", nameof(RemovedDeviceIds));

            var sb = new StringBuilder(256);
            sb.Append("{\"v\":").Append(Version.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"circleId\":");
            ExchangeJson.WriteString(sb, CircleId);
            sb.Append(",\"epoch\":").Append(Epoch.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"prevEpoch\":").Append(PrevEpoch.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"circleSecret\":");
            ExchangeJson.WriteString(sb, CircleSecret);
            sb.Append(",\"removedDeviceIds\":[");
            for (int i = 0; i < RemovedDeviceIds.Count; i++)
            {
                if (i > 0) sb.Append(',');
                ExchangeJson.WriteString(sb, RemovedDeviceIds[i]);
            }
            sb.Append("],\"issuedAt\":");
            ExchangeJson.WriteString(sb, IssuedAt);
            sb.Append('}');
            return sb.ToString();
        }
    }

    internal enum ExchangeCircleRotationDecision
    {
        Adopt,
        KeepCurrent,
        Reject,
    }

    internal sealed class ExchangeCircleRotationResult
    {
        public ExchangeCircleRotationDecision Decision { get; set; } = ExchangeCircleRotationDecision.Reject;
        public string Reason { get; set; } = "";
        public ExchangeCircleSecretPayload? Payload { get; set; }
        public byte[]? BoxHash { get; set; }
        public HashSet<string> MergedRemovedDeviceIds { get; set; } = new HashSet<string>(StringComparer.Ordinal);
        public bool ShouldAck { get; set; }
        public bool Superseded { get; set; }
        public bool NeedsFollowUpRotation { get; set; }
    }

    /// <summary>
    /// Secret rotation (<c>circle-secret:&lt;epoch&gt;</c>), canonical <c>boxHash</c> computation,
    /// deterministic concurrent tie-breaking, and recipient verification (<c>DEVICE-EXCHANGE</c> 1.43 section 67,
    /// <c>PERSONAL-ACCESS-CIRCLE-2026-12-26.md</c> section 6).
    /// </summary>
    internal static class ExchangeCircleRotation
    {
        public const int MaxRemovedDeviceIds = 40;

        private static readonly byte[] BoxHashDomain = Encoding.ASCII.GetBytes("fmsx-circle-v1 box-hash");
        private static readonly string[] BoxMembers = { "v", "from", "fromKey", "n", "ct", "keys" };
        private static readonly string[] EntryMembers = { "to", "enc", "wk" };
        private static readonly string[] SecretPayloadMembers = { "v", "circleId", "epoch", "prevEpoch", "circleSecret", "removedDeviceIds", "issuedAt" };

        public static string SecretContext(uint epoch)
        {
            if (epoch < ExchangeCircle.MinEpoch) throw new ArgumentOutOfRangeException(nameof(epoch));
            return "circle-secret:" + epoch.ToString(CultureInfo.InvariantCulture);
        }

        // ---- section 6.2: canonical boxHash ----

        public static bool TryComputeBoxHash(string boxJson, out byte[]? hash32, out string failure)
        {
            hash32 = null;
            failure = "malformed";
            if (string.IsNullOrEmpty(boxJson) || Encoding.UTF8.GetByteCount(boxJson) > ExchangeCircle.MaxWireBoxJsonBytes)
            {
                failure = "box-too-large";
                return false;
            }

            Dictionary<string, object>? root;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = ExchangeCircle.MaxWireBoxJsonBytes, RecursionLimit = 8 };
                root = serializer.DeserializeObject(boxJson) as Dictionary<string, object>;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is FormatException || ex is OverflowException)
            {
                return false;
            }
            if (root == null || ExchangeCircle.HasLookalikeName(root, BoxMembers)) return false;
            if (!root.TryGetValue("v", out object? vObj) || !ExchangeCircle.TryReadUInt32(vObj, out uint version) || version != 1U)
            {
                failure = "unknown-version";
                return false;
            }

            string? from = root.TryGetValue("from", out object? fromObj) ? fromObj as string : null;
            if (string.IsNullOrEmpty(from)) return false;
            byte[]? fromKey = ExchangeE2e.Base64UrlDecode(root.TryGetValue("fromKey", out object? fkObj) ? fkObj as string : null);
            byte[]? nonce = ExchangeE2e.Base64UrlDecode(root.TryGetValue("n", out object? nObj) ? nObj as string : null);
            byte[]? ct = ExchangeE2e.Base64UrlDecode(root.TryGetValue("ct", out object? ctObj) ? ctObj as string : null);
            if (fromKey == null || !ExchangeDeviceKey.IsValidPublicPoint(fromKey)
                || nonce == null || nonce.Length != ExchangeE2e.BoxNonceSize
                || ct == null || ct.Length < ExchangeE2e.SegmentTagSize)
                return false;

            if (!(root.TryGetValue("keys", out object? keysObj) && keysObj is IList keyList)) return false;
            var entries = new List<KeyEntry>(keyList.Count);
            foreach (object item in keyList)
            {
                if (!(item is Dictionary<string, object> entryMap) || ExchangeCircle.HasLookalikeName(entryMap, EntryMembers))
                    return false;
                string? to = entryMap.TryGetValue("to", out object? toObj) ? toObj as string : null;
                if (string.IsNullOrEmpty(to)) return false;
                byte[]? enc = ExchangeE2e.Base64UrlDecode(entryMap.TryGetValue("enc", out object? encObj) ? encObj as string : null);
                byte[]? wk = ExchangeE2e.Base64UrlDecode(entryMap.TryGetValue("wk", out object? wkObj) ? wkObj as string : null);
                if (enc == null || enc.Length != ExchangeHpke.Nenc
                    || wk == null || wk.Length != ExchangeE2e.WrappedKeySize)
                    return false;
                entries.Add(new KeyEntry(Encoding.UTF8.GetBytes(to!), enc, wk));
            }
            if (entries.Count > 65535) return false;

            entries.Sort((a, b) => CompareUnsignedBytes(a.ToUtf8, b.ToUtf8));
            for (int i = 1; i < entries.Count; i++)
            {
                if (CompareUnsignedBytes(entries[i - 1].ToUtf8, entries[i].ToUtf8) == 0)
                {
                    failure = "duplicate-recipient";
                    return false;
                }
            }

            using (var ms = new MemoryStream(256 + ct.Length + entries.Count * 160))
            {
                ms.Write(BoxHashDomain, 0, BoxHashDomain.Length);
                ExchangeCircle.WriteU8(ms, (byte)version);
                ExchangeCircle.WriteLpUtf8(ms, from!);
                ExchangeCircle.WriteLp(ms, fromKey);
                ExchangeCircle.WriteLp(ms, nonce);
                ExchangeCircle.WriteU32Be(ms, (uint)ct.Length);
                ms.Write(ct, 0, ct.Length);
                ExchangeCircle.WriteU16Be(ms, entries.Count);
                foreach (KeyEntry entry in entries)
                {
                    ExchangeCircle.WriteLp(ms, entry.ToUtf8);
                    ExchangeCircle.WriteLp(ms, entry.Enc);
                    ExchangeCircle.WriteLp(ms, entry.Wk);
                }
                hash32 = ExchangeCircle.Sha256(ms.ToArray());
            }
            failure = "";
            return true;
        }

        /// <summary>Unsigned big-endian byte-by-byte comparison (equivalent to lower-case hex lexicographic order).</summary>
        public static int CompareBoxHash(byte[] a32, byte[] b32)
        {
            if (a32 == null || a32.Length != ExchangeCircle.TagSize)
                throw new ArgumentException("boxHash must be 32 bytes.", nameof(a32));
            if (b32 == null || b32.Length != ExchangeCircle.TagSize)
                throw new ArgumentException("boxHash must be 32 bytes.", nameof(b32));
            return CompareUnsignedBytes(a32, b32);
        }

        /// <summary>Returns &gt; 0 when candidate A beats candidate B (higher epoch wins; at equal epoch smaller boxHash wins).</summary>
        public static int CompareRotationCandidates(uint epochA, byte[] boxHashA32, uint epochB, byte[] boxHashB32)
        {
            if (epochA != epochB) return epochA.CompareTo(epochB);
            int cmp = CompareBoxHash(boxHashA32, boxHashB32);
            if (cmp < 0) return 1;
            if (cmp > 0) return -1;
            return 0;
        }

        // ---- section 6.1 & 6.3: sealing and evaluating rotation boxes ----

        public static string SealSecretBox(ExchangeCircleSecretPayload payload, string senderDeviceId,
            ExchangeDeviceKey senderKey, IReadOnlyList<ExchangeE2eRecipient> recipients,
            out byte[] boxHash32, IExchangeE2eSource? source = null)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (senderKey == null) throw new ArgumentNullException(nameof(senderKey));
            if (recipients == null) throw new ArgumentNullException(nameof(recipients));
            byte[] clear = Encoding.UTF8.GetBytes(payload.ToJson());
            if (clear.Length > ExchangeCircle.MaxClearBoxPayloadBytes)
            {
                ExchangeE2e.Wipe(clear);
                throw new InvalidDataException("Secret box clear payload exceeds 65536 bytes.");
            }
            byte[]? contentKey = null;
            try
            {
                string box = ExchangeE2e.SealBox(
                    SecretContext(payload.Epoch),
                    clear,
                    senderDeviceId,
                    senderKey,
                    recipients,
                    source ?? ExchangeE2eSystemSource.Instance,
                    out contentKey);
                if (Encoding.UTF8.GetByteCount(box) > ExchangeCircle.MaxWireBoxJsonBytes)
                    throw new InvalidDataException("Secret box wire JSON exceeds 98304 bytes.");
                if (!TryComputeBoxHash(box, out byte[]? hash, out string failure) || hash == null)
                    throw new InvalidOperationException("Failed to compute canonical boxHash: " + failure);
                boxHash32 = hash;
                return box;
            }
            finally
            {
                ExchangeE2e.Wipe(clear);
                ExchangeE2e.Wipe(contentKey);
            }
        }

        public static ExchangeCircleRotationResult EvaluateSecretBox(string boxJson, uint wireEpoch,
            string contextRef, string ownDeviceId, ExchangeDeviceKey ownKey,
            string localCircleId, uint localEpoch, byte[]? localEpochBoxHash32,
            IReadOnlyDictionary<string, byte[]> trustedMemberKems, ISet<string> localRemovedDeviceIds)
        {
            var merged = new HashSet<string>(localRemovedDeviceIds ?? new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
            if (string.IsNullOrEmpty(boxJson) || Encoding.UTF8.GetByteCount(boxJson) > ExchangeCircle.MaxWireBoxJsonBytes)
                return Reject("box-too-large", merged);
            if (wireEpoch < ExchangeCircle.MinEpoch
                || !string.Equals(contextRef, wireEpoch.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                return Reject("invalid-epoch", merged);
            if (trustedMemberKems == null || ownKey == null || string.IsNullOrEmpty(ownDeviceId))
                return Reject("malformed", merged);

            if (!ExchangeE2e.TryReadSender(boxJson, out string? from, out byte[]? fromKey) || from == null || fromKey == null)
                return Reject("malformed", merged);

            if (merged.Contains(from))
                return Reject("sender-removed", merged);
            if (!trustedMemberKems.TryGetValue(from, out byte[]? pinnedKem) || pinnedKem == null)
                return Reject("sender-not-member", merged);
            if (!ExchangeE2e.FixedTimeEquals(fromKey, pinnedKem))
                return Reject("untrusted-key", merged);

            if (!TryComputeBoxHash(boxJson, out byte[]? candidateHash, out string hashFailure) || candidateHash == null)
                return Reject(hashFailure, merged);

            byte[]? clear = null;
            byte[]? ck = null;
            try
            {
                if (!ExchangeE2e.TryOpenBox(
                    SecretContext(wireEpoch),
                    boxJson,
                    ownDeviceId,
                    ownKey,
                    id => string.Equals(id, from, StringComparison.Ordinal) ? pinnedKem : null,
                    out clear,
                    out ck,
                    out string openFailure) || clear == null)
                {
                    return Reject(openFailure, merged);
                }

                if (!TryParseSecretPayload(clear, localCircleId, wireEpoch, out ExchangeCircleSecretPayload? payload, out string parseFailure)
                    || payload == null)
                {
                    return Reject(parseFailure, merged);
                }

                if (payload.Epoch < localEpoch)
                {
                    return new ExchangeCircleRotationResult
                    {
                        Decision = ExchangeCircleRotationDecision.Reject,
                        Reason = "anti-rollback",
                        BoxHash = candidateHash,
                        MergedRemovedDeviceIds = merged,
                        Superseded = true,
                    };
                }

                if (payload.Epoch > localEpoch)
                {
                    foreach (string id in payload.RemovedDeviceIds)
                        merged.Add(id);
                    return new ExchangeCircleRotationResult
                    {
                        Decision = ExchangeCircleRotationDecision.Adopt,
                        Reason = "higher-epoch",
                        Payload = payload,
                        BoxHash = candidateHash,
                        MergedRemovedDeviceIds = merged,
                        ShouldAck = true,
                        NeedsFollowUpRotation = false,
                    };
                }

                // Concurrent rotation at equal epoch: smaller canonical boxHash wins.
                if (localEpochBoxHash32 == null || CompareBoxHash(candidateHash, localEpochBoxHash32) < 0)
                {
                    var winnerRemoved = new HashSet<string>(payload.RemovedDeviceIds, StringComparer.Ordinal);
                    bool needsFollowUp = false;
                    foreach (string localRemoved in merged)
                    {
                        if (!winnerRemoved.Contains(localRemoved))
                        {
                            needsFollowUp = true;
                            break;
                        }
                    }
                    foreach (string id in payload.RemovedDeviceIds)
                        merged.Add(id);

                    return new ExchangeCircleRotationResult
                    {
                        Decision = ExchangeCircleRotationDecision.Adopt,
                        Reason = localEpochBoxHash32 == null ? "adopted-missing-hash" : "smaller-box-hash",
                        Payload = payload,
                        BoxHash = candidateHash,
                        MergedRemovedDeviceIds = merged,
                        ShouldAck = true,
                        NeedsFollowUpRotation = needsFollowUp,
                    };
                }

                return new ExchangeCircleRotationResult
                {
                    Decision = ExchangeCircleRotationDecision.KeepCurrent,
                    Reason = "lost-tie-breaker",
                    BoxHash = candidateHash,
                    MergedRemovedDeviceIds = merged,
                    ShouldAck = true,
                    NeedsFollowUpRotation = false,
                };
            }
            finally
            {
                ExchangeE2e.Wipe(clear);
                ExchangeE2e.Wipe(ck);
            }
        }

        private static bool TryParseSecretPayload(byte[] clearUtf8, string localCircleId, uint wireEpoch,
            out ExchangeCircleSecretPayload? payload, out string failure)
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
            if (map == null || ExchangeCircle.HasLookalikeName(map, SecretPayloadMembers)) return false;
            if (!map.TryGetValue("v", out object? vObj) || !ExchangeCircle.TryReadUInt32(vObj, out uint version) || version != ExchangeCircle.CircleVersion)
            {
                failure = "unknown-version";
                return false;
            }
            string? circleId = ExchangeCircle.DecodeFixedBase64Url(map, "circleId", ExchangeCircle.CircleIdChars, ExchangeCircle.CircleIdRawSize, out _);
            if (circleId == null || !string.Equals(circleId, localCircleId, StringComparison.Ordinal))
            {
                failure = "circle-id-mismatch";
                return false;
            }
            if (!map.TryGetValue("epoch", out object? epochObj) || !ExchangeCircle.TryReadUInt32(epochObj, out uint epoch)
                || epoch < ExchangeCircle.MinEpoch || epoch != wireEpoch)
            {
                failure = "epoch-mismatch";
                return false;
            }
            if (!map.TryGetValue("prevEpoch", out object? prevObj) || !ExchangeCircle.TryReadUInt32(prevObj, out uint prevEpoch)
                || prevEpoch >= epoch)
            {
                failure = "invalid-prev-epoch";
                return false;
            }
            string? circleSecret = ExchangeCircle.DecodeFixedBase64Url(map, "circleSecret", ExchangeCircle.CircleSecretChars, ExchangeCircle.CircleSecretSize, out _);
            if (circleSecret == null) return false;
            string? issuedAt = map.TryGetValue("issuedAt", out object? issuedObj) ? issuedObj as string : null;
            if (string.IsNullOrEmpty(issuedAt)) return false;
            if (!(map.TryGetValue("removedDeviceIds", out object? removedObj) && removedObj is IList removedList)
                || removedList.Count > MaxRemovedDeviceIds)
                return false;
            var removed = new List<string>(removedList.Count);
            foreach (object item in removedList)
            {
                if (!(item is string id) || string.IsNullOrEmpty(id)) return false;
                removed.Add(id);
            }

            payload = new ExchangeCircleSecretPayload
            {
                Version = (int)version,
                CircleId = circleId,
                Epoch = epoch,
                PrevEpoch = prevEpoch,
                CircleSecret = circleSecret,
                RemovedDeviceIds = removed,
                IssuedAt = issuedAt!,
            };
            failure = "";
            return true;
        }

        private static ExchangeCircleRotationResult Reject(string reason, HashSet<string> merged)
            => new ExchangeCircleRotationResult
            {
                Decision = ExchangeCircleRotationDecision.Reject,
                Reason = reason,
                MergedRemovedDeviceIds = merged,
            };

        private static int CompareUnsignedBytes(byte[] a, byte[] b)
        {
            int len = Math.Min(a.Length, b.Length);
            for (int i = 0; i < len; i++)
            {
                int cmp = a[i].CompareTo(b[i]);
                if (cmp != 0) return cmp;
            }
            return a.Length.CompareTo(b.Length);
        }

        private readonly struct KeyEntry
        {
            public readonly byte[] ToUtf8;
            public readonly byte[] Enc;
            public readonly byte[] Wk;

            public KeyEntry(byte[] toUtf8, byte[] enc, byte[] wk)
            {
                ToUtf8 = toUtf8;
                Enc = enc;
                Wk = wk;
            }
        }
    }
}
