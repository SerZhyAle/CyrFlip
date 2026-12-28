using System;
using System.Collections.Generic;
using System.Linq;

namespace CyrFlip
{
    /// <summary>
    /// Pure onboarding state and decisions for REMOTE-CONTROL 0.15 rule 8 (ticket CYRFLP-0179):
    /// the plain-language first-sign-in question ("Yes" / "Not now", nothing preselected), the single re-offer
    /// after a <c>not-permitted</c> refusal (never looping), and the one-time offer when a new <c>e2e-v1</c> device
    /// joins the account while listening is already on.
    /// </summary>
    internal sealed class RemoteControlOnboardingState
    {
        public const int MaxTrackedItems = 512;

        public bool FirstAsked { get; set; }
        public bool RefusalOffered { get; set; }
        public HashSet<string> InitialGrantEntries { get; } = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> SeenEntries { get; } = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> SeenDevices { get; } = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> OfferedDevices { get; } = new HashSet<string>(StringComparer.Ordinal);

        public static string KeyOf(string entryId, string deviceId) => entryId + "|" + deviceId;

        public static RemoteControlOnboardingState Parse(string? json)
        {
            var state = new RemoteControlOnboardingState();
            if (string.IsNullOrWhiteSpace(json)) return state;
            try
            {
                if (!(RemoteControl.Json().DeserializeObject(json) is Dictionary<string, object> root))
                    return state;
                state.FirstAsked = ReadBool(root, "firstAsked");
                state.RefusalOffered = ReadBool(root, "refusalOffered");
                ReadSet(root, "initialEntries", state.InitialGrantEntries);
                ReadSet(root, "seenEntries", state.SeenEntries);
                ReadSet(root, "seenDevices", state.SeenDevices);
                ReadSet(root, "offeredDevices", state.OfferedDevices);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                // An unreadable value reads as "nothing asked yet": a question may come once more, nothing is granted by it.
                // Not logged: every redraw of the External control window parses this, and a log line redraws the window.
            }
            return state;
        }

        public string Serialize()
        {
            return RemoteControl.Json().Serialize(new Dictionary<string, object>
            {
                ["v"] = 1,
                ["firstAsked"] = FirstAsked,
                ["refusalOffered"] = RefusalOffered,
                ["initialEntries"] = InitialGrantEntries.Take(MaxTrackedItems).ToArray(),
                ["seenEntries"] = SeenEntries.Take(MaxTrackedItems).ToArray(),
                ["seenDevices"] = SeenDevices.Take(MaxTrackedItems).ToArray(),
                ["offeredDevices"] = OfferedDevices.Take(MaxTrackedItems).ToArray(),
            });
        }

        public static bool ShouldAskFirstSignIn(RemoteControlOnboardingState state, bool listening, ExchangeAccountEntry entry)
        {
            if (state == null || entry == null) return false;
            if (state.FirstAsked || listening || entry.IsGuest || !entry.CommandCapable) return false;
            return entry.Features.Count == 0
                || (entry.ServerHas(ExchangeWire.FeatureCommand) && entry.ServerHas(ExchangeWire.FeatureSealed));
        }

        /// <summary>
        /// Applies the person's answer to the first-sign-in question: <c>Yes</c> records initial <c>safe</c>/<c>always</c>
        /// grants for any currently known <c>e2e-v1</c> devices (or queues the entry for its first directory if none
        /// are cached yet). <c>Not now</c> leaves listening off and grants nothing.
        /// </summary>
        public static bool ApplyFirstSignInAnswer(
            RemoteControlOnboardingState state,
            string entryId,
            bool accepted,
            IReadOnlyList<ExchangePeer> currentControllers,
            List<RemoteControlGrant> grants)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (currentControllers == null) throw new ArgumentNullException(nameof(currentControllers));
            if (grants == null) throw new ArgumentNullException(nameof(grants));

            state.FirstAsked = true;
            if (!accepted) return false;

            if (entryId.Length > 0)
            {
                if (currentControllers.Count > 0)
                {
                    AddCap(state.SeenEntries, entryId);
                    GrantSafeDefaults(state, entryId, currentControllers, grants);
                }
                else if (!state.SeenEntries.Contains(entryId))
                {
                    AddCap(state.InitialGrantEntries, entryId);
                }
            }
            return true;
        }

        /// <summary>
        /// REMOTE-CONTROL 0.26 rule 9: copies the carrier's <c>new-devices</c> template onto each device first seen in a
        /// directory already known, and returns the grants added. <paramref name="controllers"/> holds trusted keys only,
        /// and a device once seen never inherits again, so a revoked or key-changed one stays without access. Call before
        /// <see cref="ReconcileDirectory"/>, so an inheriting device is not also offered.
        /// </summary>
        public static List<RemoteControlGrant> InheritNewDevices(
            RemoteControlOnboardingState state,
            string entryId,
            IReadOnlyList<ExchangePeer> controllers,
            List<RemoteControlGrant> grants,
            IReadOnlyList<RemoteControlGrant> templates)
        {
            var added = new List<RemoteControlGrant>();
            RemoteControlGrant? template = RemoteControlGrants.Find(templates, entryId, RemoteControlAccessTable.NewDevicesId);
            if (template == null || !template.HasAnyGrant) return added;
            if (!state.SeenEntries.Contains(entryId) || state.InitialGrantEntries.Contains(entryId)) return added;
            foreach (ExchangePeer peer in controllers)
            {
                // A full memory of seen devices cannot prove that one is new.
                if (string.IsNullOrEmpty(peer.DeviceId) || state.SeenDevices.Count >= MaxTrackedItems) continue;
                string key = KeyOf(entryId, peer.DeviceId);
                if (!state.SeenDevices.Add(key)) continue;
                state.OfferedDevices.Add(key);
                if (RemoteControlGrants.Find(grants, entryId, peer.DeviceId) != null) continue;
                RemoteControlGrant grant = template.Clone();
                grant.DeviceId = peer.DeviceId;
                grant.Name = ExchangeRecipients.NameOf(peer);
                grants.Add(grant);
                added.Add(grant);
            }
            return added;
        }

        /// <summary>
        /// Updates baseline/initial grants when an entry's directory arrives and returns newly joined <c>e2e-v1</c>
        /// devices to offer once while listening is on.
        /// </summary>
        public static List<ExchangePeer> ReconcileDirectory(
            RemoteControlOnboardingState state,
            string entryId,
            bool listening,
            IReadOnlyList<ExchangePeer> controllers,
            List<RemoteControlGrant> grants,
            out bool grantsChanged,
            out bool stateChanged)
        {
            grantsChanged = false;
            stateChanged = false;
            var newlyJoinedToOffer = new List<ExchangePeer>();
            if (state == null || string.IsNullOrEmpty(entryId) || controllers == null || grants == null)
                return newlyJoinedToOffer;

            if (state.InitialGrantEntries.Remove(entryId))
            {
                stateChanged = true;
                if (AddCap(state.SeenEntries, entryId)) stateChanged = true;
                foreach (ExchangePeer peer in controllers)
                {
                    if (string.IsNullOrEmpty(peer.DeviceId)) continue;
                    string key = KeyOf(entryId, peer.DeviceId);
                    if (AddCap(state.SeenDevices, key)) stateChanged = true;
                    if (AddCap(state.OfferedDevices, key)) stateChanged = true;
                    if (listening && RemoteControlGrants.Find(grants, entryId, peer.DeviceId) == null)
                    {
                        grants.Add(RemoteControlGrant.Ticked(entryId, peer.DeviceId, ExchangeRecipients.NameOf(peer)));
                        grantsChanged = true;
                    }
                }
                return newlyJoinedToOffer;
            }

            if (state.SeenEntries.Add(entryId))
            {
                stateChanged = true;
                foreach (ExchangePeer peer in controllers)
                {
                    if (string.IsNullOrEmpty(peer.DeviceId)) continue;
                    if (AddCap(state.SeenDevices, KeyOf(entryId, peer.DeviceId))) stateChanged = true;
                }
                return newlyJoinedToOffer;
            }

            foreach (ExchangePeer peer in controllers)
            {
                if (string.IsNullOrEmpty(peer.DeviceId)) continue;
                string key = KeyOf(entryId, peer.DeviceId);
                if (!state.SeenDevices.Add(key)) continue;
                stateChanged = true;
                if (listening && RemoteControlGrants.Find(grants, entryId, peer.DeviceId) == null && state.OfferedDevices.Add(key))
                    newlyJoinedToOffer.Add(peer);
            }

            return newlyJoinedToOffer;
        }

        public static bool CanOfferAfterRefusal(RemoteControlOnboardingState state, bool listening, bool hasRefusal)
            => state != null && !listening && state.FirstAsked && !state.RefusalOffered && hasRefusal;

        public void MarkDeviceHandled(string entryId, string deviceId)
        {
            if (string.IsNullOrEmpty(entryId) || string.IsNullOrEmpty(deviceId)) return;
            string key = KeyOf(entryId, deviceId);
            AddCap(SeenDevices, key);
            AddCap(OfferedDevices, key);
        }

        public static string FirstSignInQuestionText(Func<string, string> T)
            => T("Let your other devices on this account look after this one?")
                + "\n\n"
                + T("They will be able to see how it is and do simple things like pause the music.")
                + " "
                + T("Anything more, you will be asked first.");

        public static string NewDeviceQuestionText(string deviceName, Func<string, string> T)
            => Localization.Format(T, "A new device joined your account: {0}. Let it look after this one too?",
                RemoteControlWords.CleanName(deviceName));

        private static void GrantSafeDefaults(
            RemoteControlOnboardingState state,
            string entryId,
            IReadOnlyList<ExchangePeer> controllers,
            List<RemoteControlGrant> grants)
        {
            foreach (ExchangePeer peer in controllers)
            {
                if (string.IsNullOrEmpty(peer.DeviceId)) continue;
                string key = KeyOf(entryId, peer.DeviceId);
                AddCap(state.SeenDevices, key);
                AddCap(state.OfferedDevices, key);
                if (RemoteControlGrants.Find(grants, entryId, peer.DeviceId) == null)
                    grants.Add(RemoteControlGrant.Ticked(entryId, peer.DeviceId, ExchangeRecipients.NameOf(peer)));
            }
        }

        private static bool AddCap(HashSet<string> set, string value)
            => value.Length > 0 && set.Count < MaxTrackedItems && set.Add(value);

        private static bool ReadBool(Dictionary<string, object> map, string key)
            => map.TryGetValue(key, out object? v) && v is bool b && b;

        private static void ReadSet(Dictionary<string, object> map, string key, HashSet<string> target)
        {
            if (!(map.TryGetValue(key, out object? raw) && raw is object[] items)) return;
            foreach (object item in items)
                if (item is string s && s.Length > 0 && target.Count < MaxTrackedItems)
                    target.Add(s);
        }
    }
}
