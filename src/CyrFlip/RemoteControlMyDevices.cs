using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CyrFlip
{
    /// <summary>
    /// One row in the <c>my-devices</c> section (<c>WINDOW.md</c> 0.29 section 4a, CYRFLP-0603).
    /// Storage-only <c>Open files</c> is intentionally omitted because CyrFlip is not a storage viewer/producer.
    /// </summary>
    internal sealed class MyDeviceRow
    {
        public int Index { get; set; }
        public string EntryId { get; set; } = "";
        public string EntryLabel { get; set; } = "";
        public bool SeveralEntries { get; set; }
        public string DeviceId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Product { get; set; } = "";
        public bool Online { get; set; }
        public long LastSeenUtcTicks { get; set; }
        public bool CommandCapable { get; set; }
        public bool CircleCapable { get; set; }
        public bool CircleVerified { get; set; }

        public string ElementId => RemoteControlMyDevices.RowId(Index);
        public string ControlElementId => RemoteControlMyDevices.ControlId(Index);
        public string RemoveElementId => RemoteControlMyDevices.RemoveId(Index);
        public bool NeedsUpdateDevice => !CircleCapable;
        public bool CanControl => CircleVerified && Online && CommandCapable;
    }

    /// <summary>
    /// Shared pure view-model and element-id helper for personal access mode, "My devices", and strict/personal
    /// section visibility (<c>REMOTE-CONTROL</c> 0.29, <c>WINDOW.md</c> 0.29 sections 3, 4, and 4a, CYRFLP-0603).
    /// </summary>
    internal static class RemoteControlMyDevices
    {
        public const string MyDevicesId = "my-devices";
        public const string AddId = "my-devices-add";
        public const string EmptyId = "my-devices-empty";
        public const string UpgradeOfferId = "my-devices-upgrade-offer";
        public const string UpdateDeviceId = "my-devices-update-device";
        public const string ServerUpdateId = "my-devices-server-update";
        public const string LogId = "my-devices-log";
        public const string AccessModeId = "access-mode";
        public const string AccessModePersonalId = "access-mode.personal";
        public const string AccessModeStrictId = "access-mode.strict";
        public const string AccessModeNoteId = "access-mode-note";

        public static string RowId(int index) => "my-device." + (index + 1).ToString(CultureInfo.InvariantCulture);
        public static string ControlId(int index) => RowId(index) + ".control";
        public static string RemoveId(int index) => RowId(index) + ".remove";

        /// <summary>T2 ("Waiting for your answer") is hidden in <c>personal</c> mode.</summary>
        public static bool ShowT2(RemoteCommandsView view) => !view.PersonalMode && view.Pending.Count > 0;

        /// <summary>T3 ("Who can control this device") is hidden in <c>personal</c> mode.</summary>
        public static bool ShowT3(RemoteCommandsView view) => !view.PersonalMode;

        /// <summary>Quiet upgrade offer is shown in <c>strict</c> mode only on unlinked installs.</summary>
        public static bool ShowUpgradeOffer(RemoteCommandsView view) => !view.PersonalMode && !view.HasLinkedCircle;

        /// <summary>Shown when any known account server lacks the <c>circle</c> feature (P22).</summary>
        public static bool ShowServerUpdate(RemoteCommandsView view)
            => view.Entries.Any(e => e.ServerCircleKnown && !e.ServerCircle);

        /// <summary>Whether the <c>my-devices</c> section is shown on <c>view-this</c>.</summary>
        public static bool ShowMyDevicesSection(RemoteCommandsView view)
            => view.PersonalMode || ShowUpgradeOffer(view);

        /// <summary>
        /// Deterministic 1-based rows for <c>my-devices</c>: verified circle members first (online first, then name),
        /// followed by non-<c>circle-v1</c> peers needing an update. Rogue <c>circle-v1</c> peers that fail verification
        /// are omitted.
        /// </summary>
        public static List<MyDeviceRow> BuildRows(RemoteCommandsView view)
        {
            var rows = new List<MyDeviceRow>();
            if (view == null) return rows;

            bool several = view.Entries.Count > 1;
            var candidates = new List<MyDeviceRow>();
            foreach (RemoteCommandsEntryView entry in view.Entries)
            {
                foreach (RemoteCommandsDeviceView device in entry.Devices)
                {
                    if (string.IsNullOrEmpty(device.DeviceId)) continue;
                    // Exclude unverified circle-v1 records (rogue or wrong epoch/tag).
                    if (device.CircleCapable && !device.CircleVerified) continue;
                    candidates.Add(new MyDeviceRow
                    {
                        EntryId = entry.EntryId,
                        EntryLabel = entry.Label,
                        SeveralEntries = several,
                        DeviceId = device.DeviceId,
                        Name = device.Name,
                        Product = device.Product,
                        Online = device.Online,
                        LastSeenUtcTicks = device.LastSeenUtcTicks,
                        CommandCapable = device.CommandCapable,
                        CircleCapable = device.CircleCapable,
                        CircleVerified = device.CircleVerified,
                    });
                }
            }

            List<MyDeviceRow> ordered = candidates
                .OrderByDescending(r => r.CircleVerified)
                .ThenByDescending(r => r.Online)
                .ThenBy(r => RemoteControlWords.CleanName(r.Name), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(r => r.EntryId, StringComparer.Ordinal)
                .ThenBy(r => r.DeviceId, StringComparer.Ordinal)
                .ToList();

            for (int i = 0; i < ordered.Count; i++)
                ordered[i].Index = i;
            return ordered;
        }

        /// <summary>Human-readable row label: device name, program name, presence, and entry label when multi-account.</summary>
        public static string FormatRowLabel(MyDeviceRow row, Func<string, string> translate)
        {
            string name = RemoteControlWords.CleanName(row.Name);
            string program = RemoteControlWords.ProgramName(row.Product);
            string presence = RemoteControlWords.Presence(row.Online, row.LastSeenUtcTicks, row.CommandCapable, translate);
            var parts = new List<string>(4);
            if (name.Length > 0) parts.Add(name);
            if (program.Length > 0) parts.Add(program);
            if (presence.Length > 0) parts.Add(presence);
            if (row.SeveralEntries && row.EntryLabel.Length > 0) parts.Add(row.EntryLabel);
            return string.Join(" - ", parts);
        }
    }
}
