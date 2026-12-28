using System;
using System.Collections.Generic;
using System.Linq;

namespace CyrFlip
{
    internal enum RemoteBulkOp
    {
        None,
        Safe,
        Ask,
        Always,
        CopyToAll,
        /// <summary><c>bulk-all-to-all</c>: every listed device and every new-devices template to <c>always</c>.</summary>
        AllToAll,
    }

    internal sealed class RemoteGrantDeviceUpdate
    {
        public string EntryId { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public string Name { get; set; } = "";
        public Dictionary<string, string> Verbs { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    internal sealed class RemoteAccessDeviceEntry
    {
        public string Key => EntryId + "|" + DeviceId;
        /// <summary>The <c>new-devices</c> default template of one carrier, not a device.</summary>
        public bool IsTemplate => DeviceId == RemoteControlAccessTable.NewDevicesId;
        public string EntryId { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public string EntryLabel { get; set; } = "";
        public bool SeveralEntries { get; set; }
        public RemoteCommandsDeviceView Device { get; set; } = null!;
    }

    internal sealed class RemoteAccessRowSpec
    {
        public RemoteAccessRowSpec(string id, string riskClass, IReadOnlyList<AppCommandSpec> specs, bool isBasics)
        {
            Id = id;
            RiskClass = riskClass;
            Specs = specs;
            IsBasics = isBasics;
            IsDeviceConfirm = specs.All(s => s.RemoteConfirm == RemoteControl.ConfirmDevice);
        }

        public string Id { get; }
        public string RiskClass { get; }
        public IReadOnlyList<AppCommandSpec> Specs { get; }
        public bool IsBasics { get; }
        public bool IsDeviceConfirm { get; }
    }

    internal sealed class RemoteAccessGroupSpec
    {
        public RemoteAccessGroupSpec(string riskClass, IReadOnlyList<RemoteAccessRowSpec> rows)
        {
            RiskClass = riskClass;
            Rows = rows;
            AllDeviceConfirm = rows.Count > 0 && rows.All(r => r.IsDeviceConfirm);
        }

        public string RiskClass { get; }
        public IReadOnlyList<RemoteAccessRowSpec> Rows { get; }
        public bool AllDeviceConfirm { get; }
    }

    internal sealed class RemoteAccessPlannedChange
    {
        public List<RemoteGrantDeviceUpdate> Updates { get; } = new List<RemoteGrantDeviceUpdate>();
        public List<RemoteGrantDeviceUpdate> UndoSnapshot { get; } = new List<RemoteGrantDeviceUpdate>();
        public int ChangedCount { get; set; }
        public List<string> RaisedNonSafeClasses { get; } = new List<string>();
        public List<string> RaisedDeviceNames { get; } = new List<string>();
        public int RaisedCommandRowCount { get; set; }
        public bool RecordsUndo { get; set; }
        /// <summary>Set by <c>bulk-all-to-all</c>: its warning names every non-safe class, raised or not.</summary>
        public List<string>? AllToAllClasses { get; set; }
    }

    internal sealed class RemoteAlwaysConfirmation
    {
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public List<string> ConfirmKeys { get; } = new List<string>();
    }

    /// <summary>
    /// Pure state, planning, summary, and confirmation builder for External control section T3
    /// (<c>REMOTE-CONTROL</c> 0.19 rule 9/10, <c>WINDOW.md</c> 0.22 section 4 T3). Shared by both editions.
    /// </summary>
    internal static class RemoteControlAccessTable
    {
        public const string AllDevicesKey = "__all__";
        /// <summary>The device id the <c>new-devices</c> template is stored and planned under.</summary>
        public const string NewDevicesId = "new-devices";
        public const string NewDevicesName = "New devices (default)";
        public const string ColumnNone = "none";
        public const string ColumnAsk = RemoteControl.ConsentAsk;
        public const string ColumnAlways = RemoteControl.ConsentAlways;

        public static List<RemoteAccessGroupSpec> BuildGroups(AppCommandManifest manifest)
        {
            var result = new List<RemoteAccessGroupSpec>();
            List<AppCommandSpec> remote = RemoteControlWords.RemoteVerbs(manifest);
            foreach (string riskClass in RemoteControlWords.ShownClasses(manifest))
            {
                var rows = new List<RemoteAccessRowSpec>();
                List<AppCommandSpec> inClass = remote.Where(c => string.Equals(c.Risk, riskClass, StringComparison.Ordinal)).ToList();
                if (riskClass == "safe")
                {
                    List<AppCommandSpec> baseSpecs = RemoteControl.BaseVerbs
                        .Select(b => inClass.FirstOrDefault(c => string.Equals(c.Name, b, StringComparison.Ordinal)))
                        .Where(c => c != null)
                        .Select(c => c!)
                        .ToList();
                    if (baseSpecs.Count > 0)
                        rows.Add(new RemoteAccessRowSpec(RemoteControl.RowBasicsId, riskClass, baseSpecs, isBasics: true));
                    foreach (AppCommandSpec spec in inClass)
                    {
                        if (RemoteControl.IsBaseVerb(spec.Name)) continue;
                        rows.Add(new RemoteAccessRowSpec(spec.Name, riskClass, new[] { spec }, isBasics: false));
                    }
                }
                else
                {
                    foreach (AppCommandSpec spec in inClass)
                        rows.Add(new RemoteAccessRowSpec(spec.Name, riskClass, new[] { spec }, isBasics: false));
                }
                if (rows.Count > 0)
                    result.Add(new RemoteAccessGroupSpec(riskClass, rows));
            }
            return result;
        }

        public static List<RemoteAccessDeviceEntry> FlattenDevices(RemoteCommandsView view)
        {
            var list = new List<RemoteAccessDeviceEntry>();
            bool several = view.Entries.Count(e => e.Devices.Count > 0) > 1;
            foreach (RemoteCommandsEntryView entry in view.Entries)
            {
                foreach (RemoteCommandsDeviceView device in entry.Devices)
                {
                    list.Add(new RemoteAccessDeviceEntry
                    {
                        EntryId = entry.EntryId,
                        DeviceId = device.DeviceId,
                        EntryLabel = entry.Label,
                        SeveralEntries = several,
                        Device = device,
                    });
                }
            }
            return list;
        }

        /// <summary>
        /// The listed devices preceded by the <c>new-devices</c> template of each carrier that lists one; empty while
        /// no device is listed, as T3 then shows no table.
        /// </summary>
        public static List<RemoteAccessDeviceEntry> FlattenTargets(RemoteCommandsView view)
        {
            List<RemoteAccessDeviceEntry> devices = FlattenDevices(view);
            if (devices.Count == 0) return devices;
            bool several = devices[0].SeveralEntries;
            List<RemoteAccessDeviceEntry> targets = view.Entries
                .Where(e => e.Devices.Count > 0 && e.NewDevices != null)
                .Select(e => new RemoteAccessDeviceEntry
                {
                    EntryId = e.EntryId,
                    DeviceId = NewDevicesId,
                    EntryLabel = e.Label,
                    SeveralEntries = several,
                    Device = e.NewDevices!,
                })
                .ToList();
            targets.AddRange(devices);
            return targets;
        }

        /// <summary>
        /// Opening rule (<c>WINDOW.md</c> T3 item 1): keep the user's current pick while open; on open (or when the
        /// picked device vanished), select <c>all-devices</c> if no device has any grant above <c>no-access</c>, else
        /// select the first allowed device.
        /// </summary>
        public static string ResolveSelection(string? currentKey, IReadOnlyList<RemoteAccessDeviceEntry> devices)
        {
            if (devices.Count == 0) return AllDevicesKey;
            if (string.Equals(currentKey, AllDevicesKey, StringComparison.Ordinal)) return AllDevicesKey;
            if (!string.IsNullOrEmpty(currentKey) && devices.Any(d => string.Equals(d.Key, currentKey, StringComparison.Ordinal)))
                return currentKey!;
            RemoteAccessDeviceEntry? firstAllowed = devices.FirstOrDefault(d => !d.IsTemplate && d.Device.Allowed);
            return firstAllowed != null ? firstAllowed.Key : AllDevicesKey;
        }

        public static string RowLevel(RemoteCommandsDeviceView device, RemoteAccessRowSpec row)
        {
            if (device.Verbs.Count > 0)
            {
                foreach (AppCommandSpec spec in row.Specs)
                {
                    if (device.Verbs.TryGetValue(spec.Name, out string? v))
                        return RemoteControl.ClampConsent(v, spec.RemoteConfirm) ?? ColumnNone;
                }
                return ColumnNone;
            }
            if (device.Classes.TryGetValue(row.RiskClass, out string? cls))
            {
                string? clamped = RemoteControl.ClampConsent(cls, row.IsDeviceConfirm ? RemoteControl.ConfirmDevice : RemoteControl.ConfirmGrant);
                if (clamped != null) return clamped;
            }
            return ColumnNone;
        }

        public static string SummaryKey(RemoteCommandsDeviceView device, IReadOnlyList<RemoteAccessGroupSpec> groups)
        {
            bool allNone = true;
            bool allMax = true;
            bool allSafe = true;
            foreach (RemoteAccessGroupSpec group in groups)
            {
                foreach (RemoteAccessRowSpec row in group.Rows)
                {
                    string level = RowLevel(device, row);
                    string maxLevel = row.IsDeviceConfirm ? ColumnAsk : ColumnAlways;
                    if (level != ColumnNone) allNone = false;
                    if (level != maxLevel) allMax = false;
                    string expectedSafe = row.RiskClass == "safe" ? maxLevel : ColumnNone;
                    if (level != expectedSafe) allSafe = false;
                }
            }
            if (allNone) return "no access";
            if (allMax) return "everything allowed";
            if (allSafe) return "safe only";
            return "set by hand";
        }

        public static string FormatDevicePickerLabel(RemoteAccessDeviceEntry entry, IReadOnlyList<RemoteAccessGroupSpec> groups, Func<string, string> translate)
        {
            RemoteCommandsDeviceView d = entry.Device;
            if (entry.IsTemplate)
            {
                var head = new List<string> { translate(NewDevicesName) };
                if (entry.SeveralEntries && !string.IsNullOrWhiteSpace(entry.EntryLabel)) head.Add(entry.EntryLabel);
                head.Add(translate(SummaryKey(d, groups)));
                return string.Join(" - ", head);
            }
            string name = RemoteControlWords.CleanName(d.Name);
            string program = RemoteControlWords.ProgramName(d.Product);
            string presence = RemoteControlWords.Presence(d.Online, d.LastSeenUtcTicks, d.CommandCapable, translate);
            string summary = translate(SummaryKey(d, groups));
            var parts = new List<string> { name };
            if (entry.SeveralEntries && !string.IsNullOrWhiteSpace(entry.EntryLabel)) parts.Add(entry.EntryLabel);
            if (program.Length > 0) parts.Add(program);
            if (presence.Length > 0) parts.Add(presence);
            parts.Add(summary);
            return string.Join(" - ", parts);
        }

        public static string? CommonRowLevel(IReadOnlyList<RemoteAccessDeviceEntry> targets, RemoteAccessRowSpec row, out bool mixed)
        {
            mixed = false;
            if (targets.Count == 0) return ColumnNone;
            string first = RowLevel(targets[0].Device, row);
            for (int i = 1; i < targets.Count; i++)
            {
                if (!string.Equals(RowLevel(targets[i].Device, row), first, StringComparison.Ordinal))
                {
                    mixed = true;
                    return null;
                }
            }
            return first;
        }

        public static string? GroupSelectedColumn(IReadOnlyList<RemoteAccessDeviceEntry> targets, RemoteAccessGroupSpec group)
        {
            if (targets.Count == 0 || group.Rows.Count == 0) return null;
            foreach (string col in new[] { ColumnNone, ColumnAsk, ColumnAlways })
            {
                if (col == ColumnAlways && group.AllDeviceConfirm) continue;
                bool match = true;
                foreach (RemoteAccessRowSpec row in group.Rows)
                {
                    string? common = CommonRowLevel(targets, row, out bool mixed);
                    if (mixed) { match = false; break; }
                    string target = col == ColumnAlways && row.IsDeviceConfirm ? ColumnAsk : col;
                    if (!string.Equals(common, target, StringComparison.Ordinal)) { match = false; break; }
                }
                if (match) return col;
            }
            return null;
        }

        public static RemoteAccessPlannedChange PlanCell(
            IReadOnlyList<RemoteAccessDeviceEntry> allDevices,
            string selectedKey,
            IReadOnlyList<RemoteAccessGroupSpec> groups,
            bool isGroup,
            string groupId,
            string? rowId,
            string columnId,
            AppCommandManifest manifest)
        {
            bool allSelected = string.Equals(selectedKey, AllDevicesKey, StringComparison.Ordinal);
            List<RemoteAccessDeviceEntry> targets = ResolveTargets(allDevices, selectedKey);
            var targetRows = new List<RemoteAccessRowSpec>();
            if (isGroup)
            {
                RemoteAccessGroupSpec? g = groups.FirstOrDefault(x => string.Equals(x.RiskClass, groupId, StringComparison.Ordinal));
                if (g != null) targetRows.AddRange(g.Rows);
            }
            else
            {
                RemoteAccessRowSpec? r = groups.SelectMany(g => g.Rows).FirstOrDefault(x => string.Equals(x.Id, rowId, StringComparison.Ordinal));
                if (r != null) targetRows.Add(r);
            }

            return BuildPlan(targets, groups, targetRows, (row, _) => columnId, recordsUndo: isGroup || allSelected || targets.Any(t => t.IsTemplate), manifest);
        }

        public static RemoteAccessPlannedChange PlanBulk(
            IReadOnlyList<RemoteAccessDeviceEntry> allDevices,
            string selectedKey,
            IReadOnlyList<RemoteAccessGroupSpec> groups,
            RemoteBulkOp op,
            AppCommandManifest manifest)
        {
            if (op == RemoteBulkOp.CopyToAll)
            {
                RemoteAccessDeviceEntry? source = allDevices.FirstOrDefault(d => string.Equals(d.Key, selectedKey, StringComparison.Ordinal));
                if (source == null || source.IsTemplate) return new RemoteAccessPlannedChange();
                List<RemoteAccessDeviceEntry> others = allDevices.Where(d => !d.IsTemplate && !string.Equals(d.Key, selectedKey, StringComparison.Ordinal)).ToList();
                List<RemoteAccessRowSpec> allRows = groups.SelectMany(g => g.Rows).ToList();
                return BuildPlan(others, groups, allRows, (row, _) => RowLevel(source.Device, row), recordsUndo: true, manifest);
            }

            List<RemoteAccessRowSpec> rows = groups.SelectMany(g => g.Rows).ToList();
            if (op == RemoteBulkOp.AllToAll)
            {
                RemoteAccessPlannedChange all = BuildPlan(allDevices, groups, rows, (_, _) => ColumnAlways, recordsUndo: true, manifest);
                all.AllToAllClasses = groups.Select(g => g.RiskClass).Where(c => c != "safe").ToList();
                return all;
            }
            List<RemoteAccessDeviceEntry> targets = ResolveTargets(allDevices, selectedKey);
            Func<RemoteAccessRowSpec, RemoteAccessDeviceEntry, string> selector = op switch
            {
                RemoteBulkOp.None => (_, _) => ColumnNone,
                RemoteBulkOp.Safe => (row, _) => row.RiskClass == "safe" ? ColumnAlways : ColumnNone,
                RemoteBulkOp.Ask => (_, _) => ColumnAsk,
                RemoteBulkOp.Always => (_, _) => ColumnAlways,
                _ => (row, dev) => RowLevel(dev.Device, row),
            };
            return BuildPlan(targets, groups, rows, selector, recordsUndo: true, manifest);
        }

        public static RemoteAlwaysConfirmation? BuildAlwaysConfirmation(
            RemoteAccessPlannedChange plan,
            string selectedKey,
            int totalDeviceCount,
            bool isSingleRowSingleDevice,
            ISet<string>? confirmedSingleRowKeys,
            Func<string, string> translate)
        {
            if (plan.AllToAllClasses != null)
            {
                return new RemoteAlwaysConfirmation
                {
                    Title = translate("Always allow this kind?"),
                    Body = Localization.Format(translate,
                        "All listed devices and new devices joining this account will run these commands on this device without asking you: {0}.",
                        string.Join(", ", plan.AllToAllClasses.Select(c => translate(RemoteControlWords.ClassCaption(c))))),
                };
            }
            if (plan.RaisedNonSafeClasses.Count == 0) return null;
            // Raising on new-devices always takes the body over several devices (WINDOW.md T3).
            bool template = selectedKey.EndsWith("|" + NewDevicesId, StringComparison.Ordinal);
            if (template) isSingleRowSingleDevice = false;
            if (isSingleRowSingleDevice && plan.RaisedNonSafeClasses.Count == 1
                && confirmedSingleRowKeys != null
                && confirmedSingleRowKeys.Contains(selectedKey + "|" + plan.RaisedNonSafeClasses[0]))
            {
                return null;
            }

            var confirmation = new RemoteAlwaysConfirmation
            {
                Title = translate("Always allow this kind?"),
            };

            if (isSingleRowSingleDevice && plan.RaisedNonSafeClasses.Count == 1 && plan.RaisedDeviceNames.Count == 1)
            {
                confirmation.Body = Localization.Format(translate,
                    "{0} will run commands of this kind on this device without asking you.",
                    plan.RaisedDeviceNames[0]);
                confirmation.ConfirmKeys.Add(selectedKey + "|" + plan.RaisedNonSafeClasses[0]);
                return confirmation;
            }

            string who = plan.RaisedDeviceNames.Count == 1 && !string.Equals(selectedKey, AllDevicesKey, StringComparison.Ordinal)
                ? (template ? translate(NewDevicesName) : plan.RaisedDeviceNames[0])
                : Localization.Format(translate, "All devices ({0})", totalDeviceCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string classes = string.Join(", ", plan.RaisedNonSafeClasses.Select(c => translate(RemoteControlWords.ClassCaption(c))));
            confirmation.Body = Localization.Format(translate,
                "{0}: these commands will run on this device without asking you: {1}.",
                who, classes);
            if (isSingleRowSingleDevice && plan.RaisedNonSafeClasses.Count == 1)
                confirmation.ConfirmKeys.Add(selectedKey + "|" + plan.RaisedNonSafeClasses[0]);
            return confirmation;
        }

        private static List<RemoteAccessDeviceEntry> ResolveTargets(IReadOnlyList<RemoteAccessDeviceEntry> allDevices, string selectedKey)
        {
            if (string.Equals(selectedKey, AllDevicesKey, StringComparison.Ordinal))
                return allDevices.Where(d => !d.IsTemplate).ToList();
            RemoteAccessDeviceEntry? single = allDevices.FirstOrDefault(d => string.Equals(d.Key, selectedKey, StringComparison.Ordinal));
            return single != null ? new List<RemoteAccessDeviceEntry> { single } : new List<RemoteAccessDeviceEntry>();
        }

        private static RemoteAccessPlannedChange BuildPlan(
            IReadOnlyList<RemoteAccessDeviceEntry> targets,
            IReadOnlyList<RemoteAccessGroupSpec> groups,
            IReadOnlyList<RemoteAccessRowSpec> rowsToApply,
            Func<RemoteAccessRowSpec, RemoteAccessDeviceEntry, string> desiredColumn,
            bool recordsUndo,
            AppCommandManifest manifest)
        {
            var plan = new RemoteAccessPlannedChange { RecordsUndo = recordsUndo };
            var raisedClasses = new HashSet<string>(StringComparer.Ordinal);
            var raisedDevices = new List<string>();
            var seenRaisedDevices = new HashSet<string>(StringComparer.Ordinal);

            foreach (RemoteAccessDeviceEntry dev in targets)
            {
                Dictionary<string, string> beforeVerbs = CurrentVerbs(dev.Device, groups, manifest);
                var afterVerbs = new Dictionary<string, string>(beforeVerbs, StringComparer.Ordinal);
                bool deviceChanged = false;

                foreach (RemoteAccessRowSpec row in rowsToApply)
                {
                    string beforeLevel = RowLevel(dev.Device, row);
                    string rawTarget = desiredColumn(row, dev);
                    string targetLevel = rawTarget == ColumnAlways && row.IsDeviceConfirm ? ColumnAsk : rawTarget;
                    if (targetLevel != ColumnNone && targetLevel != ColumnAsk && targetLevel != ColumnAlways)
                        targetLevel = ColumnNone;
                    if (string.Equals(beforeLevel, targetLevel, StringComparison.Ordinal)) continue;

                    deviceChanged = true;
                    plan.ChangedCount++;

                    foreach (AppCommandSpec spec in row.Specs)
                    {
                        string? clamped = RemoteControl.ClampConsent(targetLevel == ColumnNone ? null : targetLevel, spec.RemoteConfirm);
                        if (clamped == null) afterVerbs.Remove(spec.Name);
                        else afterVerbs[spec.Name] = clamped;
                    }

                    if (targetLevel == ColumnAlways && row.RiskClass != "safe")
                    {
                        raisedClasses.Add(row.RiskClass);
                        plan.RaisedCommandRowCount++;
                        if (seenRaisedDevices.Add(dev.Key))
                            raisedDevices.Add(RemoteControlWords.CleanName(dev.Device.Name));
                    }
                }

                if (!deviceChanged) continue;
                plan.UndoSnapshot.Add(new RemoteGrantDeviceUpdate
                {
                    EntryId = dev.EntryId,
                    DeviceId = dev.DeviceId,
                    Name = dev.Device.Name,
                    Verbs = beforeVerbs,
                });
                plan.Updates.Add(new RemoteGrantDeviceUpdate
                {
                    EntryId = dev.EntryId,
                    DeviceId = dev.DeviceId,
                    Name = dev.Device.Name,
                    Verbs = afterVerbs,
                });
            }

            foreach (string riskClass in RemoteControl.Classes)
                if (raisedClasses.Contains(riskClass))
                    plan.RaisedNonSafeClasses.Add(riskClass);
            plan.RaisedDeviceNames.AddRange(raisedDevices);
            return plan;
        }

        private static Dictionary<string, string> CurrentVerbs(
            RemoteCommandsDeviceView device,
            IReadOnlyList<RemoteAccessGroupSpec> groups,
            AppCommandManifest manifest)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (device.Verbs.Count > 0)
            {
                foreach (KeyValuePair<string, string> pair in device.Verbs)
                {
                    AppCommandSpec? spec = manifest.Find(pair.Key);
                    if (spec == null || spec.RemoteConfirm == null) continue;
                    string? clamped = RemoteControl.ClampConsent(pair.Value, spec.RemoteConfirm);
                    if (clamped != null) map[spec.Name] = clamped;
                }
                return map;
            }

            foreach (RemoteAccessGroupSpec group in groups)
            {
                foreach (RemoteAccessRowSpec row in group.Rows)
                {
                    string level = RowLevel(device, row);
                    if (level == ColumnNone) continue;
                    foreach (AppCommandSpec spec in row.Specs)
                    {
                        string? clamped = RemoteControl.ClampConsent(level, spec.RemoteConfirm);
                        if (clamped != null) map[spec.Name] = clamped;
                    }
                }
            }
            return map;
        }
    }
}
