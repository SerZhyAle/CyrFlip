using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Unit tests for CyrFlip-applicable <c>PERSONAL-ACCESS-WORDS.md</c> / <c>WINDOW.md</c> 0.29 section 6 entries,
    /// house text style, placeholder parity, banned informal term absence, omitted storage-only keys, and the shared
    /// pure <see cref="RemoteControlMyDevices"/> helper (CYRFLP-0603).
    /// </summary>
    public class PersonalAccessWordsAndMyDevicesTests
    {
        private static string Language(string code) => Localization.Names[Array.IndexOf(Localization.Codes, code)];

        public static IEnumerable<object[]> ContractWords() => new[]
        {
            new object[] { "My devices", "Мои устройства", "Мої пристрої" },
            new object[] { "Add device", "Добавить устройство", "Додати пристрій" },
            new object[] { "Control", "Управлять", "Керувати" },
            new object[] { "Remove", "Удалить", "Вилучити" },
            new object[] { "No linked devices yet. Add a device to open its files and control it.", "Связанных устройств пока нет. Добавьте устройство, чтобы открывать его файлы и управлять им.", "Пов'язаних пристроїв поки немає. Додайте пристрій, щоб відкривати його файли й керувати ним." },
            new object[] { "Make your devices work together without questions", "Сделать так, чтобы ваши устройства работали вместе без вопросов", "Зробити так, щоб ваші пристрої працювали разом без запитань" },
            new object[] { "Update the program on this device to link it", "Обновите программу на этом устройстве, чтобы связать его", "Оновіть програму на цьому пристрої, щоб пов'язати його" },
            new object[] { "This server needs an update for personal mode. The program keeps working as before.", "Серверу нужно обновление для личного режима. Программа продолжает работать как раньше.", "Серверу потрібне оновлення для особистого режиму. Програма продовжує працювати як раніше." },
            new object[] { "Recent requests", "Последние запросы", "Останні запити" },
            new object[] { "Access mode", "Режим доступа", "Режим доступу" },
            new object[] { "Personal", "Личный", "Особистий" },
            new object[] { "Strict", "Строгий", "Суворий" },
            new object[] { "Personal mode lets your linked devices open files and run commands without questions. Strict mode asks and checks each permission.", "В личном режиме связанные устройства открывают файлы и выполняют команды без вопросов. В строгом режиме каждое разрешение проверяется и запрашивается отдельно.", "В особистому режимі пов'язані пристрої відкривають файли й виконують команди без запитань. У суворому режимі кожен дозвіл перевіряється і запитується окремо." },
            new object[] { "Link a device", "Связать устройство", "Пов'язати пристрій" },
            new object[] { "Your linked devices will be able to open the files on this one and control it.", "Ваши связанные устройства смогут открывать файлы на этом устройстве и управлять им.", "Ваші пов'язані пристрої зможуть відкривати файли на цьому пристрої та керувати ним." },
            new object[] { "Scan this QR code on the new device.", "Отсканируйте этот QR-код на новом устройстве.", "Відскануйте цей QR-код на новому пристрої." },
            new object[] { "Save link file", "Сохранить файл связки", "Зберегти файл зв'язки" },
            new object[] { "Open link file", "Открыть файл связки", "Відкрити файл зв'язки" },
            new object[] { "Add {0} to your devices?", "Добавить {0} в ваши устройства?", "Додати {0} до ваших пристроїв?" },
            new object[] { "Check that both devices show the same 6-digit code: {0}", "Проверьте, что на обоих устройствах один и тот же 6-значный код: {0}", "Перевірте, що на обох пристроях однаковий 6-значний код: {0}" },
            new object[] { "Link this device", "Связать это устройство", "Пов'язати цей пристрій" },
            new object[] { "{0} was added to your devices.", "Устройство {0} добавлено в ваши устройства.", "Пристрій {0} додано до ваших пристроїв." },
            new object[] { "Added to your devices: {0}.", "Добавлено в ваши устройства: {0}.", "Додано до ваших пристроїв: {0}." },
            new object[] { "{0} on this device joined your devices.", "Программа {0} на этом устройстве присоединилась к вашим устройствам.", "Програма {0} на цьому пристрої приєдналася до ваших пристроїв." },
            new object[] { "Undo", "Отменить", "Скасувати" },
        };

        [Theory]
        [MemberData(nameof(ContractWords))]
        public void ContractWordsMatchVerbatimAndCoverAll13Languages(string english, string russian, string ukrainian)
        {
            KeyValuePair<string, string[]> row = Assert.Single(Localization.All, kv => kv.Key == english);
            Assert.Equal(english, Localization.Translate(Language("en"), english));
            Assert.Equal(russian, Localization.Translate(Language("ru"), english));
            Assert.Equal(ukrainian, Localization.Translate(Language("uk"), english));

            string expectedPlaceholders = Placeholders(english);
            string[] bannedTerms =
            {
                "paranoid", "paranoi", "параноид", "параноїд", "параноя",
            };

            Assert.Equal(Localization.Names.Length, row.Value.Length);
            for (int i = 0; i < row.Value.Length; i++)
            {
                string value = row.Value[i];
                string lang = Localization.Names[i];
                Assert.False(string.IsNullOrWhiteSpace(value), $"{lang}: {english}");
                Assert.Equal(expectedPlaceholders, Placeholders(value));
                Assert.DoesNotContain("...", value);
                Assert.DoesNotContain("…", value);
                Assert.DoesNotContain(" — ", value);
                Assert.DoesNotContain("——", value);
                Assert.DoesNotContain("–", value);
                Assert.DoesNotContain("—", value);
                string lower = value.ToLowerInvariant();
                foreach (string term in bannedTerms)
                    Assert.DoesNotContain(term, lower);
            }
        }

        [Fact]
        public void StorageOnlyKeysAreOmitted()
        {
            var registered = Localization.All.Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
            string[] omitted =
            {
                "Open files",
                "What is open to my devices",
                "Offered drives and folders",
                "Add drive",
                "Add folder",
                "Rename",
                "Read only",
                "Add all drives",
                "Show all drives again",
                "Show all storages again",
                "New drive connected: {0}. Add it?",
                "Nothing is open to your linked devices.",
            };
            foreach (string key in omitted)
                Assert.DoesNotContain(key, registered);
        }

        [Fact]
        public void MyDevicesHelperOrdersVerifiesAndAssignsStableIds()
        {
            long seenTicks = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc).Ticks;
            var view = new RemoteCommandsView
            {
                PersonalMode = true,
                HasLinkedCircle = true,
                Entries =
                {
                    new RemoteCommandsEntryView
                    {
                        EntryId = "e1",
                        Label = "alice @ nas.example.org",
                        ServerCircleKnown = true,
                        ServerCircle = false,
                        Devices =
                        {
                            new RemoteCommandsDeviceView
                            {
                                DeviceId = "rogue-1", Name = "Rogue", Product = "fms-windows",
                                Online = true, CommandCapable = true, CircleCapable = true, CircleVerified = false,
                            },
                            new RemoteCommandsDeviceView
                            {
                                DeviceId = "old-1", Name = "OldApp", Product = "fms-android",
                                Online = true, CommandCapable = true, CircleCapable = false, CircleVerified = false,
                            },
                            new RemoteCommandsDeviceView
                            {
                                DeviceId = "off-1", Name = "Laptop", Product = "fms-windows",
                                Online = false, LastSeenUtcTicks = seenTicks, CommandCapable = true, CircleCapable = true, CircleVerified = true,
                            },
                            new RemoteCommandsDeviceView
                            {
                                DeviceId = "on-1", Name = "Phone", Product = "fms-android",
                                Online = true, CommandCapable = true, CircleCapable = true, CircleVerified = true,
                            },
                        },
                    },
                },
            };
            view.Pending.Add(new RemoteConsentPending { Id = 1, Verb = "status", DeviceName = "Phone" });

            Assert.False(RemoteControlMyDevices.ShowT2(view));
            Assert.False(RemoteControlMyDevices.ShowT3(view));
            Assert.False(RemoteControlMyDevices.ShowUpgradeOffer(view));
            Assert.True(RemoteControlMyDevices.ShowServerUpdate(view));
            Assert.True(RemoteControlMyDevices.ShowMyDevicesSection(view));

            List<MyDeviceRow> rows = RemoteControlMyDevices.BuildRows(view);
            Assert.Equal(3, rows.Count); // Rogue excluded.

            Assert.Equal("on-1", rows[0].DeviceId);
            Assert.Equal("my-device.1", rows[0].ElementId);
            Assert.Equal("my-device.1.control", rows[0].ControlElementId);
            Assert.Equal("my-device.1.remove", rows[0].RemoveElementId);
            Assert.True(rows[0].CanControl);
            Assert.False(rows[0].NeedsUpdateDevice);
            Assert.Equal("Phone - FastMediaSorter - Online", RemoteControlMyDevices.FormatRowLabel(rows[0], s => s));

            Assert.Equal("off-1", rows[1].DeviceId);
            Assert.Equal("my-device.2", rows[1].ElementId);
            Assert.False(rows[1].CanControl);
            Assert.False(rows[1].NeedsUpdateDevice);

            Assert.Equal("old-1", rows[2].DeviceId);
            Assert.Equal("my-device.3", rows[2].ElementId);
            Assert.True(rows[2].NeedsUpdateDevice);
            Assert.False(rows[2].CanControl);

            // Switching to strict unlinked restores T2/T3 and shows the quiet upgrade offer.
            view.PersonalMode = false;
            view.HasLinkedCircle = false;
            Assert.True(RemoteControlMyDevices.ShowT2(view));
            Assert.True(RemoteControlMyDevices.ShowT3(view));
            Assert.True(RemoteControlMyDevices.ShowUpgradeOffer(view));
            Assert.True(RemoteControlMyDevices.ShowMyDevicesSection(view));

            // Linked strict install hides upgrade offer.
            view.HasLinkedCircle = true;
            Assert.False(RemoteControlMyDevices.ShowUpgradeOffer(view));
            Assert.False(RemoteControlMyDevices.ShowMyDevicesSection(view));
        }

        [Fact]
        public void SwitchingPersonalToStrictPreservesStoredGrantsAndTemplates()
        {
            const string grants = "[{\"entry\":\"e1\",\"deviceId\":\"d1\",\"name\":\"Phone\",\"verbs\":{\"status\":\"always\"}}]";
            const string defaults = "[{\"entry\":\"e1\",\"deviceId\":\"new-devices\",\"name\":\"New devices (default)\",\"verbs\":{\"status\":\"ask\"}}]";
            var config = new AppConfig
            {
                RemoteAccessMode = AppConfig.RemoteAccessModePersonal,
                RemoteCommandGrants = grants,
                RemoteNewDeviceDefaults = defaults,
            };
            Assert.True(config.IsPersonalMode);

            config.RemoteAccessMode = AppConfig.NormalizeRemoteAccessMode(AppConfig.RemoteAccessModeStrict);
            Assert.False(config.IsPersonalMode);
            Assert.Equal(grants, config.RemoteCommandGrants);
            Assert.Equal(defaults, config.RemoteNewDeviceDefaults);
        }

        private static string Placeholders(string text)
            => string.Join(",", Regex.Matches(text, @"\{(\d+)(?:[,:][^}]*)?\}").Cast<Match>()
                .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
                .Distinct()
                .OrderBy(n => n));
    }
}
