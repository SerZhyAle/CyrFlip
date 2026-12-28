using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The pure half of the External control window (REMOTE-CONTROL rule 18, `WINDOW.md`, ticket CYRFLP-0142): the T5 line
    /// made from a log line, the outcome words, the classes shown, the T1 state line, and the contract's Russian and
    /// Ukrainian words held character for character (case W4).
    /// </summary>
    public class ExternalControlWordsTests
    {
        private static string Language(string code) => Localization.Names[Array.IndexOf(Localization.Codes, code)];

        [Fact]
        public void ALogLineBecomesTheT5Shape()
        {
            string line = "2026-11-23 10:15:02 | Phone (a1b2c3d4) | status | safe | done | exit 0";
            Assert.Equal("2026-11-23 10:15 Phone - Tell whether CyrFlip is ready: done", RemoteControlWords.Display(line, s => s));
        }

        [Fact]
        public void ARefusalShowsItsReasonWordAndAnUnknownReasonItsStatus()
        {
            Assert.Equal("not allowed", RemoteControlWords.OutcomeKey("refused:not-permitted", out bool known));
            Assert.True(known);
            Assert.Equal("too late", RemoteControlWords.OutcomeKey("refused:expired", out _));
            Assert.Equal("refused", RemoteControlWords.OutcomeKey("refused:io-error", out known));
            Assert.False(known);
        }

        [Fact]
        public void ABoxThatDidNotOpenIsMarkedUnverified()
        {
            string line = "2026-11-23 10:15:02 | sealed-failed (no-device-key) | from 9f8e7d6c (unverified)";
            Assert.Equal("2026-11-23 10:15 9f8e7d6c (unverified) - ?: could not be opened", RemoteControlWords.Display(line, s => s));
        }

        [Fact]
        public void T5IsNewestFirst()
        {
            var lines = new[] { "2026-11-23 10:00:00 | A (1) | quit | safe | done | exit 0", "2026-11-23 11:00:00 | B (2) | quit | safe | done | exit 0" };
            List<string> shown = RemoteControlWords.Recent(lines, s => s);
            Assert.StartsWith("2026-11-23 11:00 B", shown[0]);
            Assert.Equal(20, RemoteCommandsLog.RecentLines);
        }

        [Fact]
        public void OnlyClassesWithARemoteVerbAreShown()
            => Assert.Equal(new[] { "safe", "reads-user-data", "writes-user-data", "device-power" },
                RemoteControlWords.ShownClasses(AppCommandManifest.Shipped));

        [Fact]
        public void ANameLosesItsBidiControls()
            => Assert.Equal("Phone", RemoteControlWords.CleanName("Ph‮one‏"));

        [Fact]
        public void T1SaysTheFirstStateThatHolds()
        {
            Assert.Equal(RemoteThisDeviceState.Off, RemoteCommandsView.StateOf(new RemoteCommandsView()));
            var view = new RemoteCommandsView { Listening = true };
            Assert.Equal(RemoteThisDeviceState.NoServer, RemoteCommandsView.StateOf(view));
            view.Entries.Add(new RemoteCommandsEntryView { ServerCommand = true, NeedsSignIn = true });
            Assert.Equal(RemoteThisDeviceState.SignIn, RemoteCommandsView.StateOf(view));
            view.Entries[0].NeedsSignIn = false;
            view.Entries[0].State = RemoteStreamState.Retrying;
            Assert.Equal(RemoteThisDeviceState.Offline, RemoteCommandsView.StateOf(view));
            view.Entries[0].State = RemoteStreamState.Online;
            Assert.Equal(RemoteThisDeviceState.Ready, RemoteCommandsView.StateOf(view));
        }

        [Fact]
        public void T1SignsInTheEntryItsLineSpeaksOf()
        {
            var view = new RemoteCommandsView { Listening = true };
            Assert.Equal("", RemoteCommandsView.SignInEntryId(view));
            view.Entries.Add(new RemoteCommandsEntryView { EntryId = "no-commands", NeedsSignIn = true });
            view.Entries.Add(new RemoteCommandsEntryView { EntryId = "ready", ServerCommand = true, State = RemoteStreamState.Online });
            Assert.Equal("", RemoteCommandsView.SignInEntryId(view));
            view.Entries.Add(new RemoteCommandsEntryView { EntryId = "refused", ServerCommand = true, State = RemoteStreamState.NeedsSignIn });
            view.Entries.Add(new RemoteCommandsEntryView { EntryId = "older-build", ServerCommand = true, NeedsSignIn = true });
            Assert.Equal(RemoteThisDeviceState.SignIn, RemoteCommandsView.StateOf(view));
            Assert.Equal("refused", RemoteCommandsView.SignInEntryId(view));
            view.Entries[2].State = RemoteStreamState.Online;
            Assert.Equal("older-build", RemoteCommandsView.SignInEntryId(view));
        }

        /// <summary>`WINDOW.md` section 6 rows a target shows: English key, Russian, Ukrainian.</summary>
        public static IEnumerable<object[]> ContractWords() => new[]
        {
            new object[] { "External control", "Внешнее управление", "Зовнішнє керування" },
            new object[] { "Listen to commands from my other devices", "Принимать команды с моих других устройств", "Приймати команди з моїх інших пристроїв" },
            new object[] { "Off until you turn it on. Only the devices you allow, and only what you allow.", "Выключено, пока вы не включите. Только устройства, которые вы разрешили, и только то, что вы разрешили.", "Вимкнено, доки ви не ввімкнете. Лише пристрої, які ви дозволили, і лише те, що ви дозволили." },
            new object[] { "Open External control", "Открыть внешнее управление", "Відкрити зовнішнє керування" },
            new object[] { "Close", "Закрыть", "Закрити" },
            new object[] { "This device", "Это устройство", "Цей пристрій" },
            new object[] { "Off. Commands from other devices are not accepted.", "Выключено. Команды с других устройств не принимаются.", "Вимкнено. Команди з інших пристроїв не приймаються." },
            new object[] { "No connected exchange server carries commands.", "Ни один подключённый сервер обмена не передаёт команды.", "Жоден під'єднаний сервер обміну не передає команди." },
            new object[] { "Open exchange settings", "Открыть настройки обмена", "Відкрити налаштування обміну" },
            new object[] { "Sign in to this account again to accept commands.", "Войдите в этот аккаунт ещё раз, чтобы принимать команды.", "Увійдіть у цей акаунт ще раз, щоб приймати команди." },
            new object[] { "Sign in again", "Войти снова", "Увійти знову" },
            new object[] { "On. The exchange server cannot be reached right now.", "Включено. Сервер обмена сейчас недоступен.", "Увімкнено. Сервер обміну зараз недоступний." },
            new object[] { "On. The devices you allow can send commands now.", "Включено. Разрешённые устройства могут отправлять команды.", "Увімкнено. Дозволені пристрої можуть надсилати команди." },
            new object[] { "Waiting for your answer", "Ждёт вашего ответа", "Чекає на вашу відповідь" },
            new object[] { "Who can control this device", "Кто может управлять этим устройством", "Хто може керувати цим пристроєм" },
            new object[] { "Turn on listening to choose devices.", "Включите приём команд, чтобы выбрать устройства.", "Увімкніть приймання команд, щоб вибрати пристрої." },
            new object[] { "No other device of your account can send commands yet. Sign in on it with the same account.", "Пока ни одно другое устройство вашего аккаунта не может отправлять команды. Войдите на нём в тот же аккаунт.", "Поки жоден інший пристрій вашого акаунта не може надсилати команди. Увійдіть на ньому в той самий акаунт." },
            new object[] { "Online", "В сети", "У мережі" },
            new object[] { "Offline since {0}", "Не в сети с {0}", "Не в мережі з {0}" },
            new object[] { "Last seen {0}", "Последний раз в сети: {0}", "Востаннє в мережі: {0}" },
            new object[] { "Allow this device", "Разрешить это устройство", "Дозволити цей пристрій" },
            new object[] { "Safe commands", "Безопасные команды", "Безпечні команди" },
            new object[] { "Commands that read your data", "Команды, которые читают ваши данные", "Команди, що читають ваші дані" },
            new object[] { "Commands that change your data", "Команды, которые изменяют ваши данные", "Команди, що змінюють ваші дані" },
            new object[] { "Commands that send your data off this device", "Команды, которые отправляют ваши данные с этого устройства", "Команди, що надсилають ваші дані з цього пристрою" },
            new object[] { "Commands that run your terminal text on this device", "Команды, которые выполняют ваш текст терминала на этом устройстве", "Команди, що виконують ваш текст терміналу на цьому пристрої" },
            new object[] { "No access", "Нет доступа", "Немає доступу" },
            new object[] { "Ask each time", "Спрашивать каждый раз", "Питати щоразу" },
            new object[] { "Always allow", "Разрешать всегда", "Дозволяти завжди" },
            new object[] { "Always allow this kind?", "Разрешать такие команды всегда?", "Дозволяти такі команди завжди?" },
            new object[] { "{0} will run commands of this kind on this device without asking you.", "{0} будет выполнять такие команды на этом устройстве, не спрашивая вас.", "{0} виконуватиме такі команди на цьому пристрої, не питаючи вас." },
            new object[] { "Cancel", "Отмена", "Скасувати" },
            new object[] { "This change was not saved. Try again.", "Изменение не сохранено. Попробуйте ещё раз.", "Зміну не збережено. Спробуйте ще раз." },
            new object[] { "Commands this program accepts", "Команды, которые принимает эта программа", "Команди, які приймає ця програма" },
            new object[] { "Asks on this device every time", "Каждый раз спрашивает на этом устройстве", "Щоразу питає на цьому пристрої" },
            new object[] { "Recent requests", "Последние запросы", "Останні запити" },
            new object[] { "No requests yet.", "Запросов пока не было.", "Запитів поки не було." },
            new object[] { "Open the full log", "Открыть весь журнал", "Відкрити весь журнал" },
            new object[] { "{0} asks {1}", "{0} просит {1}", "{0} просить {1}" },
            new object[] { "Kind: {0}", "Вид: {0}", "Вид: {0}" },
            new object[] { "Answer within {0} s. Without an answer the command is not run.", "Ответьте в течение {0} с. Без ответа команда не выполняется.", "Дайте відповідь протягом {0} с. Без відповіді команда не виконується." },
            new object[] { "Allow", "Разрешить", "Дозволити" },
            new object[] { "Decline", "Отклонить", "Відхилити" },
            new object[] { "done", "выполнено", "виконано" },
            new object[] { "accepted", "принято", "прийнято" },
            new object[] { "busy", "занято", "зайнято" },
            new object[] { "failed", "не удалось", "не вдалося" },
            new object[] { "not allowed", "не разрешено", "не дозволено" },
            new object[] { "declined", "отклонено", "відхилено" },
            new object[] { "too late", "слишком поздно", "надто пізно" },
            new object[] { "no such command", "нет такой команды", "немає такої команди" },
            new object[] { "wrong arguments", "неверные аргументы", "хибні аргументи" },
            new object[] { "could not be opened", "не удалось открыть", "не вдалося відкрити" },
            // WINDOW.md 0.20 controller panel, views, groups, standardized verbs, and fields (CYRFLP-0186)
            new object[] { "{0}: {1}?", "{0}: {1}?", "{0}: {1}?" },
            new object[] { "Commands that send your data off the device", "Команды, которые отправляют ваши данные с устройства", "Команди, що надсилають ваші дані з пристрою" },
            new object[] { "Commands that control the device's power and screen", "Команды, которые управляют питанием и экраном устройства", "Команди, що керують живленням і екраном пристрою" },
            new object[] { "Commands that run your terminal text on the device", "Команды, которые выполняют ваш текст терминала на устройстве", "Команди, що виконують ваш текст терміналу на пристрої" },
            new object[] { "After the restart it is out of reach until somebody signs in on it.", "После перезагрузки устройство будет недоступно, пока на нём кто-нибудь не войдёт в систему.", "Після перезавантаження пристрій буде недоступний, доки на ньому хтось не ввійде в систему." },
            new object[] { "Control others", "Управлять другими", "Керувати іншими" },
            new object[] { "Who controls this one", "Кто управляет этим", "Хто керує цим" },
            new object[] { "Sound", "Звук", "Звук" },
            new object[] { "Screen", "Экран", "Екран" },
            new object[] { "Power", "Питание", "Живлення" },
            new object[] { "Find and notify", "Найти и сообщить", "Знайти й сповістити" },
            new object[] { "Broadcasts", "Трансляции", "Трансляції" },
            new object[] { "Shared folders", "Общие папки", "Спільні теки" },
            new object[] { "Schedule", "Расписание", "Розклад" },
            new object[] { "Terminal", "Терминал", "Термінал" },
            new object[] { "More", "Ещё", "Ще" },
            new object[] { "Not allowed on that device: {0}", "Не разрешено на том устройстве: {0}", "Не дозволено на тому пристрої: {0}" },
            new object[] { "Previous", "Назад", "Назад" },
            new object[] { "Pause", "Пауза", "Пауза" },
            new object[] { "Volume", "Громкость", "Гучність" },
            new object[] { "Mute", "Без звука", "Без звуку" },
            new object[] { "Brightness", "Яркость", "Яскравість" },
            new object[] { "Turn the screen off", "Выключить экран", "Вимкнути екран" },
            new object[] { "Keep awake", "Не давать уснуть", "Не давати заснути" },
            new object[] { "Flashlight", "Фонарик", "Ліхтарик" },
            new object[] { "Cancel it", "Отменить", "Скасувати" },
            new object[] { "Lock", "Заблокировать", "Заблокувати" },
            new object[] { "Sleep", "Сон", "Сон" },
            new object[] { "Hibernate", "Гибернация", "Гібернація" },
            new object[] { "Restart", "Перезагрузить", "Перезавантажити" },
            new object[] { "Shut down", "Выключить", "Вимкнути" },
            new object[] { "Ring", "Подать звонок", "Подзвонити" },
            new object[] { "Show a message", "Показать сообщение", "Показати повідомлення" },
            new object[] { "Screenshot", "Снимок экрана", "Знімок екрана" },
            new object[] { "Do not disturb", "Не беспокоить", "Не турбувати" },
            new object[] { "Show the window", "Показать окно", "Показати вікно" },
            new object[] { "Close the program", "Закрыть программу", "Закрити програму" },
            new object[] { "Show", "Показать", "Показати" },
            new object[] { "Share a folder", "Открыть доступ", "Відкрити доступ" },
            new object[] { "Stop sharing", "Закрыть доступ", "Закрити доступ" },
            new object[] { "History", "История", "Історія" },
            new object[] { "Add", "Добавить", "Додати" },
            new object[] { "Run now", "Запустить", "Запустити" },
            new object[] { "Remove", "Удалить", "Вилучити" },
            new object[] { "Connected sources", "Подключённые источники", "Під'єднані джерела" },
            new object[] { "Run a command", "Выполнить команду", "Виконати команду" },
            new object[] { "Title", "Заголовок", "Заголовок" },
            new object[] { "Text", "Текст", "Текст" },
            new object[] { "Minutes", "Минут", "Хвилин" },
            new object[] { "Seconds", "Секунд", "Секунд" },
            new object[] { "In, seconds", "Через, секунд", "Через, секунд" },
            new object[] { "Folder on that device", "Папка на том устройстве", "Тека на тому пристрої" },
            new object[] { "For whom", "Для кого", "Для кого" },
            new object[] { "Command", "Команда", "Команда" },
            // WINDOW.md 0.19/0.22 section 6 T3 command access table (CYRFLP-0184)
            new object[] { "Set up for", "Настроить для", "Налаштувати для" },
            new object[] { "All devices ({0})", "Все устройства ({0})", "Усі пристрої ({0})" },
            new object[] { "no access", "нет доступа", "немає доступу" },
            new object[] { "safe only", "только безопасные", "лише безпечні" },
            new object[] { "everything allowed", "разрешено всё", "дозволено все" },
            new object[] { "set by hand", "настроено вручную", "налаштовано вручну" },
            new object[] { "Never", "Нельзя", "Не можна" },
            new object[] { "Ask", "Спросить", "Спитати" },
            new object[] { "Always", "Всегда", "Завжди" },
            new object[] { "differs", "по-разному", "по-різному" },
            new object[] { "See that this program is on and what it can do", "Видеть, что программа включена и что она умеет", "Бачити, що програма ввімкнена і що вона вміє" },
            new object[] { "Deny everything", "Запретить всё", "Заборонити все" },
            new object[] { "Safe only", "Только безопасные", "Лише безпечні" },
            new object[] { "Ask about everything", "Спрашивать обо всём", "Питати про все" },
            new object[] { "Allow everything", "Разрешить всё", "Дозволити все" },
            new object[] { "Same for all devices", "Так же для всех устройств", "Так само для всіх пристроїв" },
            new object[] { "Changed: {0}", "Изменено: {0}", "Змінено: {0}" },
            new object[] { "Put it back", "Вернуть как было", "Повернути як було" },
            new object[] { "{0}: these commands will run on this device without asking you: {1}.", "{0}: такие команды будут выполняться на этом устройстве без вопроса к вам: {1}.", "{0}: такі команди виконуватимуться на цьому пристрої без запитання до вас: {1}." },
        };

        [Theory]
        [MemberData(nameof(ContractWords))]
        public void EveryWordIsTheContracts(string english, string russian, string ukrainian)
        {
            Assert.Equal(english, Localization.Translate(Language("en"), english));
            Assert.Equal(russian, Localization.Translate(Language("ru"), english));
            Assert.Equal(ukrainian, Localization.Translate(Language("uk"), english));
        }

        [Fact]
        public void DisambiguatedPanelVerbWordsMatchContract()
        {
            Assert.Equal("Next", Localization.Translate(Language("en"), "Next (media)"));
            Assert.Equal("Дальше", Localization.Translate(Language("ru"), "Next (media)"));
            Assert.Equal("Далі", Localization.Translate(Language("uk"), "Next (media)"));
            Assert.Equal("Stop", Localization.Translate(Language("en"), "Stop (media)"));
            Assert.Equal("Стоп", Localization.Translate(Language("ru"), "Stop (media)"));
            Assert.Equal("Стоп", Localization.Translate(Language("uk"), "Stop (media)"));
            Assert.Equal("Stop", Localization.Translate(Language("en"), "Stop (broadcast)"));
            Assert.Equal("Остановить", Localization.Translate(Language("ru"), "Stop (broadcast)"));
            Assert.Equal("Зупинити", Localization.Translate(Language("uk"), "Stop (broadcast)"));
        }

        [Fact]
        public void OfflinePresenceUsesLastSeenWithoutCommandCapabilityAndOfflineSinceWithIt()
        {
            long ticks = new DateTime(2026, 12, 11, 17, 7, 0, DateTimeKind.Utc).Ticks;
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            string expectedTime = new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("g", culture);

            Assert.Equal("Last seen " + expectedTime,
                RemoteControlWords.Presence(false, ticks, commandCapable: false, s => Localization.Translate("English", s), culture));
            Assert.Equal("Последний раз в сети: " + expectedTime,
                RemoteControlWords.Presence(false, ticks, commandCapable: false, s => Localization.Translate("Русский", s), culture));
            Assert.Equal("Востаннє в мережі: " + expectedTime,
                RemoteControlWords.Presence(false, ticks, commandCapable: false, s => Localization.Translate("Українська", s), culture));

            Assert.Equal("Offline since " + expectedTime,
                RemoteControlWords.Presence(false, ticks, commandCapable: true, s => Localization.Translate("English", s), culture));
            Assert.Equal("Не в сети с " + expectedTime,
                RemoteControlWords.Presence(false, ticks, commandCapable: true, s => Localization.Translate("Русский", s), culture));
            Assert.Equal("Не в мережі з " + expectedTime,
                RemoteControlWords.Presence(false, ticks, commandCapable: true, s => Localization.Translate("Українська", s), culture));

            Assert.Equal("Online", RemoteControlWords.Presence(true, ticks, commandCapable: false, s => Localization.Translate("English", s), culture));
            Assert.Equal("", RemoteControlWords.Presence(false, 0, commandCapable: false, s => Localization.Translate("English", s), culture));
        }
    }
}
