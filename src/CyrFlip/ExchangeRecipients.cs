using System;
using System.Collections.Generic;
using System.Linq;

namespace CyrFlip
{
    /// <summary>How a listed device stands for sealing (<c>DEVICE-EXCHANGE</c> item DR).</summary>
    internal enum ExchangePeerState
    {
        /// <summary>Capable, keyed, and its key is the one this device trusts.</summary>
        Trusted,
        /// <summary>No capability or no key: never a recipient (<c>e2e-missing</c>).</summary>
        Missing,
        /// <summary>Its key differs from the trusted one: sealed nothing until removed (<c>key-changed</c>).</summary>
        KeyChanged,
    }

    /// <summary>
    /// The trust and recipient rules of item DG, pure: the entry keeps the trusted keys and persists what
    /// <see cref="Learn"/> added. The same rules the phone and the watch apply to the same directory, so both
    /// ends pick the same recipients (the Android reference: <c>E2eRecipients</c>).
    /// </summary>
    internal static class ExchangeRecipients
    {
        public static ExchangePeerState StateOf(ExchangePeer peer, string? trustedKem)
        {
            if (!peer.Capable || peer.Kem.Length == 0) return ExchangePeerState.Missing;
            if (!string.IsNullOrEmpty(trustedKem) && !string.Equals(trustedKem, peer.Kem, StringComparison.Ordinal))
                return ExchangePeerState.KeyChanged;
            return ExchangePeerState.Trusted;
        }

        /// <summary>
        /// Trust on first use: the key of every other capable, keyed device not yet in <paramref name="trusted"/>
        /// is added. Never a replacement. Returns whether anything was added (the caller then saves the entry).
        /// </summary>
        public static bool Learn(string selfDeviceId, IEnumerable<ExchangePeer> peers, IDictionary<string, string> trusted)
        {
            bool added = false;
            foreach (ExchangePeer peer in peers)
            {
                if (peer.DeviceId.Length == 0 || peer.DeviceId == selfDeviceId) continue;
                if (!peer.Capable || peer.Kem.Length == 0) continue;
                if (trusted.ContainsKey(peer.DeviceId) || trusted.Count >= ExchangeAccountEntry.MaxTrustedKeys) continue;
                trusted[peer.DeviceId] = peer.Kem;
                added = true;
            }
            return added;
        }

        /// <summary>
        /// The recipients of a box: listed devices other than this one whose state is <see cref="ExchangePeerState.Trusted"/>,
        /// the 40 seen most recently when there are more (item DH). <paramref name="trusted"/> must already hold
        /// what <see cref="Learn"/> added.
        /// </summary>
        public static List<ExchangePeer> Select(string selfDeviceId, IEnumerable<ExchangePeer> peers, IDictionary<string, string> trusted, int max)
        {
            return peers
                .Where(p => p.DeviceId.Length > 0 && p.DeviceId != selfDeviceId
                            && StateOf(p, trusted.TryGetValue(p.DeviceId, out string? k) ? k : null) == ExchangePeerState.Trusted)
                .OrderByDescending(p => p.UpdatedAtUtcTicks)
                .Take(max)
                .ToList();
        }

        /// <summary>
        /// The names of the other devices that cannot be sealed to, for the result a person reads. A name is the
        /// directory's label of the device, cut to a line and stripped of control characters; a device with no
        /// name is shown by its short id.
        /// </summary>
        public static void Classify(string selfDeviceId, IEnumerable<ExchangePeer> peers, IDictionary<string, string> trusted,
            ICollection<string> missing, ICollection<string> keyChanged)
        {
            foreach (ExchangePeer p in peers)
            {
                if (p.DeviceId.Length == 0 || p.DeviceId == selfDeviceId) continue;
                switch (StateOf(p, trusted.TryGetValue(p.DeviceId, out string? k) ? k : null))
                {
                    case ExchangePeerState.Missing: missing.Add(NameOf(p)); break;
                    case ExchangePeerState.KeyChanged: keyChanged.Add(NameOf(p)); break;
                }
            }
        }

        internal static string NameOf(ExchangePeer p)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in p.Name)
                if (c >= 0x20 && c != 0x7F && sb.Length < ExchangeClient.MaxDeviceNameChars) sb.Append(c);
            string name = sb.ToString().Trim();
            return name.Length > 0 ? name : p.DeviceId.Substring(0, Math.Min(6, p.DeviceId.Length));
        }

        /// <summary>The opening check of item DH: <paramref name="fromKey"/> is the key trusted for <paramref name="from"/>.</summary>
        public static byte[]? TrustedKemOf(IDictionary<string, string> trusted, string from, Func<string, byte[]?> decode)
            => trusted.TryGetValue(from, out string? kem) ? decode(kem) : null;
    }

    /// <summary>
    /// Mixed-account recipient, sender, and retained-peer rules for <c>personal</c> access mode
    /// (<c>REMOTE-CONTROL</c> 0.29/0.32 rules 32 and 35; <c>DEVICE-EXCHANGE</c> 1.43 item <c>IT</c> and 1.46/1.47
    /// items <c>JG</c>/<c>JH</c>; CYRFLP-0602).
    /// </summary>
    internal static class ExchangePersonalMode
    {
        /// <summary>
        /// Transitions <paramref name="config"/> to <c>personal</c> mode on linking, enables
        /// <c>EnableExchangeClipboard</c> so clipboard works immediately, and captures the entry's item <c>JG</c>/<c>JH</c>
        /// retained-peer snapshot (pinned non-<c>circle-v1</c> peers without key mismatch or eviction).
        /// </summary>
        public static void ActivateOnLink(AppConfig config, ExchangeAccountEntry entry,
            IEnumerable<ExchangePeer>? currentPeers = null, ICollection<string>? evictedIds = null)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            CaptureRetainedPeers(entry, currentPeers, evictedIds);
            config.RemoteAccessMode = AppConfig.RemoteAccessModePersonal;
            config.EnableExchangeClipboard = true;
        }

        /// <summary>
        /// Snapshots <c>(deviceId, pinned e2eKey)</c> for devices already in <see cref="ExchangeAccountEntry.TrustedKeys"/>
        /// that do not declare <c>circle-v1</c>, are not evicted, and are not <c>key-changed</c>. Nothing is added later.
        /// </summary>
        public static void CaptureRetainedPeers(ExchangeAccountEntry entry,
            IEnumerable<ExchangePeer>? currentPeers, ICollection<string>? evictedIds = null)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            Dictionary<string, ExchangePeer> peerMap = BuildPeerMap(currentPeers);
            lock (entry)
            {
                entry.RetainedPeers.Clear();
                foreach (KeyValuePair<string, string> pin in entry.TrustedKeys)
                {
                    if (string.IsNullOrEmpty(pin.Key) || string.IsNullOrEmpty(pin.Value)) continue;
                    if (string.Equals(pin.Key, entry.DeviceId, StringComparison.Ordinal)) continue;
                    if (evictedIds != null && evictedIds.Contains(pin.Key)) continue;
                    if (peerMap.TryGetValue(pin.Key, out ExchangePeer? peer))
                    {
                        if (peer.CircleCapable) continue;
                        if (peer.Kem.Length > 0 && !string.Equals(peer.Kem, pin.Value, StringComparison.Ordinal)) continue;
                    }
                    entry.RetainedPeers[pin.Key] = pin.Value;
                }
            }
        }

        /// <summary>
        /// Deletes retained-peer pairs that stopped counting under item <c>JG</c>: evicted, revoked (absent from a
        /// complete directory), key changed, or upgraded to declare <c>circle-v1</c>. Returns true if any pair was removed.
        /// </summary>
        public static bool PruneRetainedPeers(ExchangeAccountEntry entry, IReadOnlyCollection<ExchangePeer> peers,
            ICollection<string>? evictedIds = null)
        {
            if (entry == null || peers == null) return false;
            Dictionary<string, ExchangePeer> peerMap = BuildPeerMap(peers);
            bool changed = false;
            lock (entry)
            {
                foreach (KeyValuePair<string, string> pair in entry.RetainedPeers.ToList())
                {
                    bool remove = (evictedIds != null && evictedIds.Contains(pair.Key))
                                  || !peerMap.TryGetValue(pair.Key, out ExchangePeer? peer)
                                  || peer.CircleCapable
                                  || (peer.Kem.Length > 0 && !string.Equals(peer.Kem, pair.Value, StringComparison.Ordinal));
                    if (remove)
                    {
                        entry.RetainedPeers.Remove(pair.Key);
                        changed = true;
                    }
                }
            }
            return changed;
        }

        /// <summary>True when <paramref name="deviceId"/> is an active retained non-<c>circle-v1</c> peer.</summary>
        public static bool IsRetainedPeer(ExchangeAccountEntry entry, string deviceId,
            string? observedKem = null, bool declaresCircle = false, ICollection<string>? evictedIds = null)
        {
            if (entry == null || string.IsNullOrEmpty(deviceId) || declaresCircle) return false;
            if (string.Equals(deviceId, entry.DeviceId, StringComparison.Ordinal)) return false;
            if (evictedIds != null && evictedIds.Contains(deviceId)) return false;
            lock (entry)
            {
                if (!entry.RetainedPeers.TryGetValue(deviceId, out string? retainedKem) || string.IsNullOrEmpty(retainedKem))
                    return false;
                if (!string.IsNullOrEmpty(observedKem) && !string.Equals(retainedKem, observedKem, StringComparison.Ordinal))
                    return false;
                if (entry.TrustedKeys.TryGetValue(deviceId, out string? trustedKem)
                    && !string.Equals(trustedKem, retainedKem, StringComparison.Ordinal))
                    return false;
                return true;
            }
        }

        /// <summary>
        /// Verifies every peer in <paramref name="peers"/> against <paramref name="state"/> under item <c>IT</c>
        /// (<c>e2e-v1</c> + <c>circle-v1</c>, non-<c>key-changed</c>, matching <c>circleId</c>/<c>localEpoch</c>, valid
        /// constant-time <c>circle.tag</c>, not evicted, not self).
        /// </summary>
        public static HashSet<string> VerifyCirclePeerIds(ExchangeAccountEntry entry, IEnumerable<ExchangePeer> peers,
            ExchangeCircleSecret? state, byte[] scopeBytes, out List<ExchangePeer> verifiedPeers)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            verifiedPeers = new List<ExchangePeer>();
            if (entry == null || peers == null || state == null || scopeBytes == null) return ids;

            byte[]? secretRaw = ExchangeE2e.Base64UrlDecode(state.CircleSecret);
            if (secretRaw == null || secretRaw.Length != ExchangeCircle.CircleSecretSize) return ids;
            try
            {
                var evicted = new HashSet<string>(state.EvictedDeviceIds, StringComparer.Ordinal);
                lock (entry)
                {
                    foreach (ExchangePeer p in peers)
                    {
                        if (string.IsNullOrEmpty(p.DeviceId) || string.Equals(p.DeviceId, entry.DeviceId, StringComparison.Ordinal))
                            continue;
                        if (evicted.Contains(p.DeviceId)) continue;
                        string? trusted = entry.TrustedKeys.TryGetValue(p.DeviceId, out string? tk) ? tk : null;
                        bool keyChanged = !string.IsNullOrEmpty(trusted) && !string.Equals(trusted, p.Kem, StringComparison.Ordinal);
                        var caps = new List<string>();
                        if (p.Capable) caps.Add(ExchangeWire.CapabilityE2e);
                        if (p.CircleCapable) caps.Add(ExchangeWire.CapabilityCircle);
                        if (!ExchangeCircle.VerifyMember(secretRaw, state.CircleId, state.Epoch, scopeBytes, p.DeviceId, p.Kem, caps, p.Circle, keyChanged, out _))
                            continue;
                        ids.Add(p.DeviceId);
                        verifiedPeers.Add(p);
                    }
                }
            }
            finally
            {
                ExchangeE2e.Wipe(secretRaw);
            }
            return ids;
        }

        /// <summary>
        /// Updates <paramref name="state"/>'s <c>VerifiedMemberIds</c> after live verification and persists when changed.
        /// Never leaves evicted or unverified devices in the verified set when <paramref name="verifiedIds"/> is computed from a full directory.
        /// </summary>
        public static bool SyncVerifiedMemberIds(string entryId, ExchangeCircleSecret? state,
            ICollection<string> verifiedIds, IExchangeCircleSecretStore circleStore)
        {
            if (state == null || circleStore == null) return false;
            var next = verifiedIds.OrderBy(id => id, StringComparer.Ordinal).ToList();
            bool same = state.VerifiedMemberIds.Count == next.Count
                        && state.VerifiedMemberIds.OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(next, StringComparer.Ordinal);
            if (same) return false;
            state.VerifiedMemberIds = next;
            circleStore.Save(entryId, state);
            return true;
        }

        /// <summary>
        /// In <c>personal</c> mode, learns public keys only for verified circle members (never unlinked or rogue server-added devices).
        /// Caller must hold <c>lock (entry)</c> when calling with <paramref name="entry"/>.<c>TrustedKeys</c>.
        /// </summary>
        public static bool LearnVerified(string selfDeviceId, IEnumerable<ExchangePeer> peers,
            IDictionary<string, string> trusted, ICollection<string> verifiedCircleIds)
        {
            bool added = false;
            foreach (ExchangePeer peer in peers)
            {
                if (peer.DeviceId.Length == 0 || string.Equals(peer.DeviceId, selfDeviceId, StringComparison.Ordinal)) continue;
                if (!verifiedCircleIds.Contains(peer.DeviceId)) continue;
                if (!peer.Capable || !peer.CircleCapable || peer.Kem.Length == 0) continue;
                if (trusted.ContainsKey(peer.DeviceId) || trusted.Count >= ExchangeAccountEntry.MaxTrustedKeys) continue;
                trusted[peer.DeviceId] = peer.Kem;
                added = true;
            }
            return added;
        }

        /// <summary>
        /// Recipients for sealed clipboard in <c>personal</c> mode (P12, item <c>JH</c>): verified circle members plus
        /// retained non-<c>circle-v1</c> peers whose pinned key matches; never rogue unlinked records.
        /// </summary>
        public static List<ExchangePeer> SelectClipboardRecipients(ExchangeAccountEntry entry, IEnumerable<ExchangePeer> peers,
            ICollection<string> verifiedCircleIds, ICollection<string>? evictedIds, int max)
        {
            lock (entry)
            {
                return peers
                    .Where(p => p.DeviceId.Length > 0 && !string.Equals(p.DeviceId, entry.DeviceId, StringComparison.Ordinal)
                                && (evictedIds == null || !evictedIds.Contains(p.DeviceId))
                                && ExchangeRecipients.StateOf(p, entry.TrustedKeys.TryGetValue(p.DeviceId, out string? k) ? k : null) == ExchangePeerState.Trusted
                                && ((p.CircleCapable && verifiedCircleIds.Contains(p.DeviceId))
                                    || IsRetainedPeer(entry, p.DeviceId, p.Kem, p.CircleCapable, evictedIds)))
                    .OrderByDescending(p => p.UpdatedAtUtcTicks)
                    .Take(max)
                    .ToList();
            }
        }

        /// <summary>
        /// Recipients for sealed quick notes in <c>personal</c> mode (P12): self first, then verified circle members
        /// holding the <c>notes</c> role (never rogue unlinked records).
        /// </summary>
        public static List<ExchangeE2eRecipient> SelectNoteRecipients(ExchangeAccountEntry entry, IEnumerable<ExchangePeer> peers,
            ICollection<string> verifiedCircleIds, int max)
        {
            var list = new List<ExchangeE2eRecipient>();
            byte[]? own = ExchangeClipboardService.DecodeKem(entry.DeviceKem);
            if (own != null) list.Add(new ExchangeE2eRecipient(entry.DeviceId, own));
            Dictionary<string, string> trustedSnapshot;
            lock (entry) trustedSnapshot = new Dictionary<string, string>(entry.TrustedKeys, StringComparer.Ordinal);
            List<ExchangePeer> others = peers
                .Where(p => p.DeviceId.Length > 0 && !string.Equals(p.DeviceId, entry.DeviceId, StringComparison.Ordinal)
                            && p.CircleCapable && verifiedCircleIds.Contains(p.DeviceId)
                            && p.HasRole(ExchangeWire.RoleNotes)
                            && ExchangeRecipients.StateOf(p, trustedSnapshot.TryGetValue(p.DeviceId, out string? k) ? k : null) == ExchangePeerState.Trusted)
                .OrderByDescending(p => p.UpdatedAtUtcTicks)
                .Take(Math.Max(0, max - list.Count))
                .ToList();
            foreach (ExchangePeer p in others)
            {
                byte[]? kem = ExchangeClipboardService.DecodeKem(p.Kem);
                if (kem != null) list.Add(new ExchangeE2eRecipient(p.DeviceId, kem));
            }
            return list;
        }

        /// <summary>
        /// Resolves the opening key for an inbound clipboard box in <c>personal</c> mode: only verified circle members
        /// and active retained non-<c>circle-v1</c> peers are accepted.
        /// </summary>
        public static byte[]? ResolveAllowedClipboardSenderKey(ExchangeAccountEntry entry, string from,
            ICollection<string>? verifiedCircleIds, ICollection<string>? evictedIds, Func<string, byte[]?> decode)
        {
            if (string.IsNullOrEmpty(from) || string.Equals(from, entry.DeviceId, StringComparison.Ordinal)) return null;
            if (evictedIds != null && evictedIds.Contains(from)) return null;
            bool isVerified = verifiedCircleIds != null && verifiedCircleIds.Contains(from);
            bool isRetained = !isVerified && IsRetainedPeer(entry, from, evictedIds: evictedIds);
            if (!isVerified && !isRetained) return null;
            lock (entry)
                return ExchangeRecipients.TrustedKemOf(entry.TrustedKeys, from, decode);
        }

        private static Dictionary<string, ExchangePeer> BuildPeerMap(IEnumerable<ExchangePeer>? peers)
        {
            var map = new Dictionary<string, ExchangePeer>(StringComparer.Ordinal);
            if (peers == null) return map;
            foreach (ExchangePeer p in peers)
                if (!string.IsNullOrEmpty(p.DeviceId)) map[p.DeviceId] = p;
            return map;
        }
    }
}
