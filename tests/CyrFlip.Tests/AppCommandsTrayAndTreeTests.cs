using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Pure unit tests for <c>window list --all</c>, <c>window wait --dialog</c>, <c>window read --kind/--window-handle</c>,
    /// <c>control * --window-handle</c>, <c>tray list</c>, <c>tray open</c>, and <see cref="WindowKindClassifier"/>
    /// (ticket CYRFLP-0230). Uses scripted hosts only - never touches the real desktop, taskbar, or mouse.
    /// </summary>
    public class AppCommandsTrayAndTreeTests
    {
        private static readonly string Repo = Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", ".."));

        private static string T(string en) => en;

        private static AppCommandInvocation Inv(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);
            Assert.True(parsed.Kind == AppCommandLineKind.Command, "parser refused: " + parsed.Message);
            return parsed.Invocation!;
        }

        private static DesktopWindowInfo Win(long hwnd, uint pid, string title, string program,
            int x = 10, int y = 20, int w = 400, int h = 300, bool minimized = false)
            => new DesktopWindowInfo(new IntPtr(hwnd), pid, title, program, x, y, w, h, minimized, 1, true);

        private sealed class FakeDesktopAndTrayHost : IWindowInspectCommandHost, IWindowAllSource, ITrayInspectHost
        {
            public readonly List<DesktopWindowInfo> Basic = new List<DesktopWindowInfo>();
            public readonly List<DesktopWindowDetail> Detailed = new List<DesktopWindowDetail>();
            public readonly List<TrayIconInfo> Icons = new List<TrayIconInfo>();
            public readonly Dictionary<IntPtr, WindowReadResult> ReadByHandle = new Dictionary<IntPtr, WindowReadResult>();
            public readonly Dictionary<IntPtr, (string Text, string[] Buttons)> DialogTextByHandle =
                new Dictionary<IntPtr, (string, string[])>();
            public Func<int, List<DesktopWindowDetail>>? PollDetailed;
            public long NowMs;
            public int PollCount;

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => Basic.ToList();

            public IReadOnlyList<DesktopWindowDetail> AllVisibleWindows(uint? pidFilter = null, string? programFilter = null)
            {
                PollCount++;
                IReadOnlyList<DesktopWindowDetail> src = PollDetailed != null ? PollDetailed(PollCount) : Detailed;
                return src.Where(d =>
                    (!pidFilter.HasValue || d.Window.Pid == pidFilter.Value)
                    && (string.IsNullOrEmpty(programFilter)
                        || d.Window.Program.IndexOf(programFilter!, StringComparison.OrdinalIgnoreCase) >= 0))
                    .ToList();
            }

            public string ReadDialogText(IntPtr window, CancellationToken token, out string[] buttons)
            {
                if (DialogTextByHandle.TryGetValue(window, out var entry))
                {
                    buttons = entry.Buttons;
                    return entry.Text;
                }
                buttons = Array.Empty<string>();
                return "";
            }

            public IReadOnlyList<TrayIconInfo> TrayIcons() => Icons.ToList();
            public bool IsWindowReady(IntPtr window) => true;
            public bool IsWindowElevated(IntPtr window) => false;
            public WindowReadResult ReadWindow(IntPtr window, CancellationToken token)
                => ReadByHandle.TryGetValue(window, out WindowReadResult? r) ? r : WindowReadResult.Ok(Array.Empty<WindowControlInfo>());
            public long ElapsedMs() => NowMs;
            public Task DelayAsync(int milliseconds, CancellationToken token)
            {
                NowMs += milliseconds;
                return Task.CompletedTask;
            }
        }

        private sealed class FakeControlHostWithAll : IControlCommandHost, IWindowAllSource
        {
            public readonly List<DesktopWindowInfo> Basic = new List<DesktopWindowInfo>();
            public readonly List<DesktopWindowDetail> Detailed = new List<DesktopWindowDetail>();
            public readonly Dictionary<IntPtr, ControlTree> Trees = new Dictionary<IntPtr, ControlTree>();
            public uint OwnProcessId { get; set; } = 9999;
            public IntPtr LastActWindow;
            public string? LastActControl;

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => Basic.ToList();
            public IReadOnlyList<DesktopWindowDetail> AllVisibleWindows(uint? pidFilter = null, string? programFilter = null)
                => Detailed.ToList();
            public string ReadDialogText(IntPtr window, CancellationToken token, out string[] buttons)
            {
                buttons = Array.Empty<string>();
                return "";
            }
            public bool IsWindowElevated(IntPtr window) => false;
            public ControlTree ReadControls(IntPtr window, CancellationToken token)
            {
                LastActWindow = window;
                return Trees.TryGetValue(window, out ControlTree? t) ? t : ControlTree.Fail(WindowReadStatus.ReadFailed);
            }
            public ControlAbilities AbilitiesOf(ControlTree tree, int index) => ControlAbilities.Invoke;
            public ControlActOutcome Act(ControlTree tree, int index, ControlAction action, string? text, CancellationToken token)
            {
                LastActControl = tree.Controls[index].Name;
                return ControlActOutcome.Done("invoked");
            }
            public WindowControlInfo? Describe(ControlTree tree, int index) => tree.Controls[index];
        }

        private sealed class FakeTraySession : IInputSession
        {
            public InputGuard Guard { get; } = new InputGuard();
            public bool Disposed;
            public void Dispose()
            {
                Disposed = true;
                Guard.Dispose();
            }
        }

        private sealed class FakeTrayOpenHost : ITrayOpenHost
        {
            public readonly List<TrayIconInfo> Icons = new List<TrayIconInfo>();
            public readonly List<DesktopWindowDetail> Windows = new List<DesktopWindowDetail>();
            public readonly List<string> Events = new List<string>();
            public readonly FakeTraySession Session = new FakeTraySession();

            public bool SecureDesktop;
            public bool TaskbarElevated;
            public IntPtr Taskbar = new IntPtr(0x100);
            public IntPtr Overflow = IntPtr.Zero;
            public IntPtr Foreground = new IntPtr(0x100);
            public FrontResult BringResult = FrontResult.Brought;
            public TrayChevronInfo? Chevron = new TrayChevronInfo(new IntPtr(0x100), 1700, 1040, 24, 36);
            public Action<string, FakeTrayOpenHost>? OnEvent;
            public long NowMs;

            public IReadOnlyList<TrayIconInfo> TrayIcons() => Icons.ToList();
            public bool IsSecureDesktopActive() => SecureDesktop;
            public bool IsWindowElevated(IntPtr window) => TaskbarElevated && window == Taskbar;
            public IntPtr TaskbarWindow() => Taskbar;
            public IntPtr OverflowWindow() => Overflow;
            public TrayChevronInfo? FindOverflowChevron() => Chevron;
            public FrontResult BringToFront(IntPtr window)
            {
                Events.Add("front:" + DesktopWindowDetail.FormatHandle(window));
                if (BringResult != FrontResult.Refused) Foreground = window;
                return BringResult;
            }
            public IntPtr ForegroundWindow() => Foreground;
            public bool IsTaskbarOrOverflowWindow(IntPtr window) => window != IntPtr.Zero && (window == Taskbar || window == Overflow);
            public IInputSession BeginSession(IntPtr anchorWindow) => Session;
            public bool SendMouseMove(int screenX, int screenY)
            {
                string ev = $"move:{screenX},{screenY}";
                Events.Add(ev);
                OnEvent?.Invoke(ev, this);
                return true;
            }
            public bool SendMouseButton(InputMouseButton button, bool up)
            {
                string ev = $"{button.ToString().ToLowerInvariant()}:{(up ? "up" : "down")}";
                Events.Add(ev);
                OnEvent?.Invoke(ev, this);
                return true;
            }
            public void WaitStep(InputGuard guard, int delayMs, CancellationToken token)
            {
                NowMs += delayMs;
            }
            public IReadOnlyList<DesktopWindowDetail> AllVisibleWindows(uint? pidFilter = null, string? programFilter = null)
                => Windows.ToList();
            public long ElapsedMs() => NowMs;
        }

        // ------------------------------------------------------------------ Manifest

        [Fact]
        public void ManifestDeclaresTrayListAsLookingAndTrayOpenAsRealInputAt115()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            Assert.Equal("1.27", m.CliVersion);
            string rawJson = File.ReadAllText(Path.Combine(Repo, "docs", "cli-commands.json"));
            Assert.Contains("\"cliVersion\": \"1.27\"", rawJson);

            AppCommandSpec? list = m.Find("tray list");
            Assert.NotNull(list);
            Assert.Equal("reads-user-data", list!.Risk);
            Assert.Equal("oneshot", list.ColdStart);
            Assert.Equal("never", list.Forward);
            Assert.Equal("1.15", list.Since);
            Assert.Null(list.RemoteConfirm);
            Assert.True(AppCommandsLooking.IsLookingVerb("tray list"));

            AppCommandSpec? open = m.Find("tray open");
            Assert.NotNull(open);
            Assert.Equal("writes-user-data", open!.Risk);
            Assert.Equal("refuse", open.ColdStart);
            Assert.Equal("always", open.Forward);
            Assert.Equal("1.15", open.Since);
            Assert.Null(open.RemoteConfirm);
            Assert.False(AppCommandsLooking.IsLookingVerb("tray open"));
        }

        // ------------------------------------------------------------------ Classifier & Handle

        [Fact]
        public void ClassifierSeparatesMainDialogMenuTooltipAndPopup()
        {
            Assert.Equal("tooltip", WindowKindClassifier.Classify("tooltips_class32", "", WindowInterop.WS_POPUP, WindowInterop.WS_EX_TOPMOST, false, false, false, null));
            Assert.Equal("menu", WindowKindClassifier.Classify("#32768", "", WindowInterop.WS_POPUP, WindowInterop.WS_EX_TOPMOST, false, false, false, null));
            Assert.Equal("dialog", WindowKindClassifier.Classify("#32770", "Confirm", WindowInterop.WS_CAPTION, WindowInterop.WS_EX_DLGMODALFRAME, true, true, true, null));
            Assert.Equal("menu", WindowKindClassifier.Classify("WindowsForms10.Window.20808.app.0.abc", "", WindowInterop.WS_POPUP, WindowInterop.WS_EX_TOOLWINDOW, false, false, false, DesktopTrayProbe.RoleMenuPopup));
            Assert.Equal("tooltip", WindowKindClassifier.Classify("HwndWrapper[App;;1]", "", WindowInterop.WS_POPUP, WindowInterop.WS_EX_TOOLWINDOW, false, false, false, DesktopTrayProbe.RoleTooltip));
            Assert.Equal("dialog", WindowKindClassifier.Classify("WindowsForms10.Window.8.app.0.abc", "Share Settings", WindowInterop.WS_CAPTION, 0, sameProcessOwner: true, blocksOwner: true, otherSamePidDisabled: true, accRole: null));
            Assert.Equal("popup", WindowKindClassifier.Classify("WindowsForms10.Window.8.app.0.abc", "", WindowInterop.WS_POPUP, WindowInterop.WS_EX_NOACTIVATE, false, false, false, null));
            Assert.Equal("main", WindowKindClassifier.Classify("Notepad", "Untitled - Notepad", WindowInterop.WS_CAPTION, 0, false, false, false, null));
        }

        [Fact]
        public void HandleFormatAndParseRoundTrip()
        {
            IntPtr h = new IntPtr(0x1A04F2);
            string hex = DesktopWindowDetail.FormatHandle(h);
            Assert.Equal("0x1A04F2", hex);
            Assert.True(DesktopWindowDetail.TryParseHandle(hex, out IntPtr parsed));
            Assert.Equal(h, parsed);
            Assert.True(DesktopWindowDetail.TryParseHandle("1705202", out IntPtr dec));
            Assert.Equal(h, dec);
            Assert.False(DesktopWindowDetail.TryParseHandle("0", out _));
            Assert.False(DesktopWindowDetail.TryParseHandle("0xZZ", out _));
            Assert.False(DesktopWindowDetail.TryParseHandle("", out _));
        }

        // ------------------------------------------------------------------ window list --all

        [Fact]
        public void WindowListAllReportsOwnedBlockingDialogMenuTooltipAndTrayIcons()
        {
            var host = new FakeDesktopAndTrayHost();
            DesktopWindowInfo main = Win(0x1010, 4200, "Share Manager", "FastMediaSorterCompanion");
            DesktopWindowInfo dlg = Win(0x2020, 4200, "Settings", "FastMediaSorterCompanion");
            DesktopWindowInfo menu = Win(0x3030, 4200, "", "FastMediaSorterCompanion", 500, 900, 180, 120);
            DesktopWindowInfo tip = Win(0x4040, 4200, "", "FastMediaSorterCompanion", 510, 880, 90, 22);
            host.Detailed.Add(new DesktopWindowDetail(main, "WinForms", "main", false, enabled: false, IntPtr.Zero, null, blocksOwner: false));
            host.Detailed.Add(new DesktopWindowDetail(dlg, "WinForms", "dialog", false, enabled: true, main.Handle, main.Title, blocksOwner: true));
            host.Detailed.Add(new DesktopWindowDetail(menu, "#32768", "menu", true, enabled: true, IntPtr.Zero, null, blocksOwner: false));
            host.Detailed.Add(new DesktopWindowDetail(tip, "tooltips_class32", "tooltip", true, enabled: true, IntPtr.Zero, null, blocksOwner: false));
            host.Icons.Add(new TrayIconInfo("Share Manager - Fast Media Sorter", "FastMediaSorterCompanion", 4200, hidden: false, 1750, 1044, 24, 36));
            host.Icons.Add(new TrayIconInfo("CyrFlip - EN", "CyrFlip", 7777, hidden: false, 1720, 1044, 24, 36));

            AppCommandResponse r = AppCommandsWindowInspect.WindowList(Inv("window", "list", "--program", "FastMediaSorterCompanion", "--all"), host, T);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(4, r.Data!["count"]);
            Assert.Equal(1, r.Data["trayIconCount"]);

            var windows = (object[])r.Data["windows"];
            var dlgMap = (Dictionary<string, object>)windows[1];
            Assert.Equal("dialog", dlgMap["kind"]);
            Assert.Equal("0x2020", dlgMap["handle"]);
            Assert.Equal("0x1010", dlgMap["ownerHandle"]);
            Assert.Equal("Share Manager", dlgMap["ownerTitle"]);
            Assert.Equal(true, dlgMap["blocksOwner"]);

            var trayIcons = (object[])r.Data["trayIcons"];
            Assert.Single(trayIcons);
            var iconMap = (Dictionary<string, object>)trayIcons[0];
            Assert.Equal("FastMediaSorterCompanion", iconMap["program"]);
        }

        [Fact]
        public void WindowListKindFilterReturnsOnlyMatchingKind()
        {
            var host = new FakeDesktopAndTrayHost();
            host.Detailed.Add(new DesktopWindowDetail(Win(0x10, 500, "App", "app"), "Win", "main", false, true, IntPtr.Zero, null, false));
            host.Detailed.Add(new DesktopWindowDetail(Win(0x20, 500, "", "app"), "#32768", "menu", true, true, IntPtr.Zero, null, false));

            AppCommandResponse r = AppCommandsWindowInspect.WindowList(Inv("window", "list", "--program", "app", "--kind", "menu"), host, T);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(1, r.Data!["count"]);
            var w = (Dictionary<string, object>)((object[])r.Data["windows"])[0];
            Assert.Equal("menu", w["kind"]);
            Assert.Equal("0x20", w["handle"]);
        }

        // ------------------------------------------------------------------ window wait --dialog

        [Fact]
        public async Task WindowWaitDialogWaitsForDialogAndReturnsTextAndButtons()
        {
            int savedPoll = AppCommandsWindowInspect.PollIntervalMs;
            AppCommandsWindowInspect.PollIntervalMs = 10;
            try
            {
                var host = new FakeDesktopAndTrayHost();
                DesktopWindowInfo main = Win(0x100, 3100, "Notepad", "notepad");
                DesktopWindowInfo box = Win(0x200, 3100, "Notepad", "notepad", 300, 300, 320, 160);
                host.DialogTextByHandle[box.Handle] = ("Do you want to save changes to Untitled?", new[] { "Save", "Don't Save", "Cancel" });
                host.PollDetailed = poll =>
                {
                    var list = new List<DesktopWindowDetail>
                    {
                        new DesktopWindowDetail(main, "Notepad", "main", false, poll < 3, IntPtr.Zero, null, false),
                    };
                    if (poll >= 3)
                        list.Add(new DesktopWindowDetail(box, "#32770", "dialog", false, true, main.Handle, main.Title, blocksOwner: true));
                    return list;
                };

                AppCommandResponse r = await AppCommandsWindowInspect.WindowWait(
                    Inv("window", "wait", "--program", "notepad", "--dialog", "--timeout-ms", "1000"),
                    host, T, CancellationToken.None);

                Assert.Equal(0, r.ExitCode);
                Assert.Equal("dialog", r.Data!["kind"]);
                Assert.Equal("0x200", r.Data["handle"]);
                Assert.Equal("0x100", r.Data["ownerHandle"]);
                Assert.Equal(true, r.Data["blocksOwner"]);
                Assert.Equal("Do you want to save changes to Untitled?", r.Data["text"]);
                Assert.Equal(new[] { "Save", "Don't Save", "Cancel" }, (string[])r.Data["buttons"]);
            }
            finally
            {
                AppCommandsWindowInspect.PollIntervalMs = savedPoll;
            }
        }

        [Fact]
        public async Task WindowWaitDialogTimesOutWhenNoDialogAppears()
        {
            int savedPoll = AppCommandsWindowInspect.PollIntervalMs;
            AppCommandsWindowInspect.PollIntervalMs = 50;
            try
            {
                var host = new FakeDesktopAndTrayHost();
                host.Detailed.Add(new DesktopWindowDetail(Win(0x100, 3100, "Notepad", "notepad"), "Notepad", "main", false, true, IntPtr.Zero, null, false));

                AppCommandResponse r = await AppCommandsWindowInspect.WindowWait(
                    Inv("window", "wait", "--program", "notepad", "--dialog", "--timeout-ms", "120"),
                    host, T, CancellationToken.None);

                Assert.Equal(11, r.ExitCode);
                Assert.Equal(AppCommandReasons.TargetMissing, r.Reason);
            }
            finally
            {
                AppCommandsWindowInspect.PollIntervalMs = savedPoll;
            }
        }

        // ------------------------------------------------------------------ window read & control --window-handle

        [Fact]
        public void WindowReadCanReadUntitledTrayMenuByKindOrHandle()
        {
            var host = new FakeDesktopAndTrayHost();
            DesktopWindowInfo menu = Win(0xBEEF, 8100, "", "CyrFlip", 1600, 700, 200, 280);
            host.Detailed.Add(new DesktopWindowDetail(menu, "WindowsForms10.Window.20808", "menu", true, true, IntPtr.Zero, null, false));
            host.ReadByHandle[menu.Handle] = WindowReadResult.Ok(new[]
            {
                new WindowControlInfo("menu-item", "Settings...", 0, true, false, null, null, null, 1605, 900, 190, 24, false),
                new WindowControlInfo("menu-item", "Exit", 0, true, false, null, null, null, 1605, 930, 190, 24, false),
            });

            AppCommandResponse byKind = AppCommandsWindowInspect.WindowRead(
                Inv("window", "read", "--program", "CyrFlip", "--kind", "menu"), host, T, CancellationToken.None);
            Assert.Equal(0, byKind.ExitCode);
            Assert.Equal(2, byKind.Data!["count"]);

            AppCommandResponse byHandle = AppCommandsWindowInspect.WindowRead(
                Inv("window", "read", "--window-handle", "0xBEEF"), host, T, CancellationToken.None);
            Assert.Equal(0, byHandle.ExitCode);
            var controls = (object[])byHandle.Data!["controls"];
            Assert.Equal("Settings...", ((Dictionary<string, object>)controls[0])["name"]);
            Assert.Equal("Exit", ((Dictionary<string, object>)controls[1])["name"]);
        }

        [Fact]
        public void ControlPressActsOnUntitledMenuByHandleAndStillRefusesOwnWindow()
        {
            var host = new FakeControlHostWithAll { OwnProcessId = 9999 };
            DesktopWindowInfo otherMenu = Win(0xCAFE, 4200, "", "FastMediaSorterCompanion", 1600, 700, 200, 120);
            DesktopWindowInfo ownMenu = Win(0xF00D, 9999, "", "CyrFlip", 1600, 700, 200, 120);
            host.Detailed.Add(new DesktopWindowDetail(otherMenu, "#32768", "menu", true, true, IntPtr.Zero, null, false));
            host.Detailed.Add(new DesktopWindowDetail(ownMenu, "WinForms", "menu", true, true, IntPtr.Zero, null, false));
            host.Trees[otherMenu.Handle] = new ControlTree(WindowReadResult.Ok(new[]
            {
                new WindowControlInfo("menu-item", "Settings...", 0, true, false, null, null, null, 1605, 710, 180, 24, false),
            }), new object?[] { "item-0" });

            AppCommandResponse ok = AppCommandsControls.Act(
                Inv("control", "press", "--window-handle", "0xCAFE", "--control", "Settings..."),
                ControlAction.Press, host, T, CancellationToken.None);
            Assert.Equal(0, ok.ExitCode);
            Assert.Equal(otherMenu.Handle, host.LastActWindow);
            Assert.Equal("Settings...", host.LastActControl);

            AppCommandResponse own = AppCommandsControls.Act(
                Inv("control", "press", "--window-handle", "0xF00D", "--control", "Settings..."),
                ControlAction.Press, host, T, CancellationToken.None);
            Assert.Equal(12, own.ExitCode);
            Assert.Equal(AppCommandReasons.OwnWindow, own.Reason);
        }

        // ------------------------------------------------------------------ tray list

        [Fact]
        public void TrayListFiltersByProgramTooltipAndHiddenWithoutAskingSetting()
        {
            var host = new FakeDesktopAndTrayHost();
            host.Icons.Add(new TrayIconInfo("CyrFlip - RU", "CyrFlip", 1001, hidden: false, 1700, 1044, 24, 36));
            host.Icons.Add(new TrayIconInfo("Share Manager - Fast Media Sorter", "FastMediaSorterCompanion", 2002, hidden: true, 0, 0, 0, 0));

            AppCommandResponse all = AppCommandsTray.TrayList(Inv("tray", "list"), host, T);
            Assert.Equal(0, all.ExitCode);
            Assert.Equal(2, all.Data!["count"]);

            AppCommandResponse hiddenOnly = AppCommandsTray.TrayList(Inv("tray", "list", "--hidden", "true"), host, T);
            Assert.Equal(0, hiddenOnly.ExitCode);
            Assert.Equal(1, hiddenOnly.Data!["count"]);
            var first = (Dictionary<string, object>)((object[])hiddenOnly.Data["icons"])[0];
            Assert.Equal("FastMediaSorterCompanion", first["program"]);
            Assert.Equal(true, first["hidden"]);

            AppCommandResponse byTooltip = AppCommandsTray.TrayList(Inv("tray", "list", "--tooltip", "CyrFlip"), host, T);
            Assert.Equal(0, byTooltip.ExitCode);
            Assert.Equal(1, byTooltip.Data!["count"]);
        }

        // ------------------------------------------------------------------ tray open

        [Fact]
        public void TrayOpenRightClicksVisibleIconAndReportsOpenedMenu()
        {
            var host = new FakeTrayOpenHost();
            host.Icons.Add(new TrayIconInfo("CyrFlip - EN", "CyrFlip", 5555, hidden: false, 1720, 1040, 24, 36));
            host.OnEvent = (ev, h) =>
            {
                if (ev == "right:up")
                {
                    DesktopWindowInfo menu = Win(0xABCD, 5555, "", "CyrFlip", 1600, 800, 190, 200);
                    h.Windows.Add(new DesktopWindowDetail(menu, "WinForms", "menu", true, true, IntPtr.Zero, null, false));
                }
            };

            AppCommandResponse r = AppCommandsTray.TrayOpen(Inv("tray", "open", "--program", "CyrFlip"), host, T, CancellationToken.None);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(false, r.Data!["overflowOpened"]);
            Assert.Equal("right", r.Data["button"]);
            Assert.Equal(true, r.Data["menuOpen"]);
            Assert.Equal("0xABCD", r.Data["menuHandle"]);
            Assert.Contains("move:1732,1058", host.Events);
            Assert.Contains("right:down", host.Events);
            Assert.Contains("right:up", host.Events);
            Assert.True(host.Session.Disposed);
        }

        [Fact]
        public void TrayOpenAutomaticallyOpensOverflowForHiddenIcon()
        {
            var host = new FakeTrayOpenHost();
            host.Icons.Add(new TrayIconInfo("Share Manager", "FastMediaSorterCompanion", 4200, hidden: true, 0, 0, 0, 0));
            host.OnEvent = (ev, h) =>
            {
                // First click is on the chevron -> opens overflow window and exposes live icon bounds.
                if (ev == "left:up" && h.Overflow == IntPtr.Zero)
                {
                    h.Overflow = new IntPtr(0x200);
                    h.Foreground = h.Overflow;
                    h.Icons[0] = new TrayIconInfo("Share Manager", "FastMediaSorterCompanion", 4200, hidden: true, 1650, 920, 32, 32);
                }
            };

            AppCommandResponse r = AppCommandsTray.TrayOpen(
                Inv("tray", "open", "--program", "FastMediaSorterCompanion", "--button", "right"),
                host, T, CancellationToken.None);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(true, r.Data!["overflowOpened"]);
            Assert.Equal(true, r.Data["hidden"]);
            Assert.Equal(1666, r.Data["x"]);
            Assert.Equal(936, r.Data["y"]);
            Assert.Contains("move:1712,1058", host.Events); // chevron center
            Assert.Contains("move:1666,936", host.Events);  // revealed icon center
            Assert.Contains("right:down", host.Events);
            Assert.Contains("right:up", host.Events);
        }

        [Fact]
        public void TrayOpenEnforcesSafetyGatesAndReleasesHeldButtonOnInterrupt()
        {
            // 1. Secure desktop -> 12 secure-desktop
            var secure = new FakeTrayOpenHost { SecureDesktop = true };
            secure.Icons.Add(new TrayIconInfo("CyrFlip", "CyrFlip", 1, false, 100, 100, 20, 20));
            AppCommandResponse rSec = AppCommandsTray.TrayOpen(Inv("tray", "open", "--program", "CyrFlip"), secure, T, CancellationToken.None);
            Assert.Equal(12, rSec.ExitCode);
            Assert.Equal(AppCommandReasons.SecureDesktop, rSec.Reason);
            Assert.Empty(secure.Events);

            // 2. Elevated taskbar -> 12 elevation
            var elev = new FakeTrayOpenHost { TaskbarElevated = true };
            elev.Icons.Add(new TrayIconInfo("CyrFlip", "CyrFlip", 1, false, 100, 100, 20, 20));
            AppCommandResponse rElev = AppCommandsTray.TrayOpen(Inv("tray", "open", "--program", "CyrFlip"), elev, T, CancellationToken.None);
            Assert.Equal(12, rElev.ExitCode);
            Assert.Equal(AppCommandReasons.Elevation, rElev.Reason);
            Assert.Empty(elev.Events);

            // 3. Taskbar refused foreground -> 11 window-not-foreground
            var noFg = new FakeTrayOpenHost { Foreground = new IntPtr(0x999), BringResult = FrontResult.Refused };
            noFg.Icons.Add(new TrayIconInfo("CyrFlip", "CyrFlip", 1, false, 100, 100, 20, 20));
            AppCommandResponse rFg = AppCommandsTray.TrayOpen(Inv("tray", "open", "--program", "CyrFlip"), noFg, T, CancellationToken.None);
            Assert.Equal(11, rFg.ExitCode);
            Assert.Equal(AppCommandReasons.WindowNotForeground, rFg.Reason);

            // 4. Esc pressed right after mouse down -> 16 cancelled AND right:up released in finally!
            var esc = new FakeTrayOpenHost();
            esc.Icons.Add(new TrayIconInfo("CyrFlip", "CyrFlip", 1, false, 100, 100, 20, 20));
            esc.OnEvent = (ev, h) =>
            {
                if (ev == "right:down") h.Session.Guard.OnPhysicalKey(0x1B, down: true);
            };
            AppCommandResponse rEsc = AppCommandsTray.TrayOpen(Inv("tray", "open", "--program", "CyrFlip"), esc, T, CancellationToken.None);
            Assert.Equal(16, rEsc.ExitCode);
            Assert.Equal(AppCommandReasons.Cancelled, rEsc.Reason);
            Assert.Contains("right:up", esc.Events);

            // 5. Physical mouse move during click -> 16 interrupted-by-person AND right:up released in finally!
            var person = new FakeTrayOpenHost();
            person.Icons.Add(new TrayIconInfo("CyrFlip", "CyrFlip", 1, false, 100, 100, 20, 20));
            person.Session.Guard.SeedMouseOrigin(10, 10);
            person.OnEvent = (ev, h) =>
            {
                if (ev == "right:down") h.Session.Guard.OnPhysicalMouse(WindowInterop.WM_MOUSEMOVE, 40, 40);
            };
            AppCommandResponse rPerson = AppCommandsTray.TrayOpen(Inv("tray", "open", "--program", "CyrFlip"), person, T, CancellationToken.None);
            Assert.Equal(16, rPerson.ExitCode);
            Assert.Equal(AppCommandReasons.InterruptedByPerson, rPerson.Reason);
            Assert.Contains("right:up", person.Events);
        }

        [Fact]
        public void TrayOpenRefusesMissingAmbiguousAndRightDoubleClick()
        {
            var host = new FakeTrayOpenHost();
            host.Icons.Add(new TrayIconInfo("App One", "app", 1, false, 10, 10, 20, 20));
            host.Icons.Add(new TrayIconInfo("App Two", "app", 2, false, 40, 10, 20, 20));

            AppCommandResponse missing = AppCommandsTray.TrayOpen(Inv("tray", "open", "--program", "nope"), host, T, CancellationToken.None);
            Assert.Equal(11, missing.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, missing.Reason);

            AppCommandResponse ambiguous = AppCommandsTray.TrayOpen(Inv("tray", "open", "--program", "app"), host, T, CancellationToken.None);
            Assert.Equal(10, ambiguous.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, ambiguous.Reason);
            Assert.Contains("\"App One\" (app, pid 1, visible)", ambiguous.Message);
            Assert.Contains("\"App Two\" (app, pid 2, visible)", ambiguous.Message);

            AppCommandResponse badDouble = AppCommandsTray.TrayOpen(
                Inv("tray", "open", "--tooltip", "App One", "--button", "right", "--double"), host, T, CancellationToken.None);
            Assert.Equal(10, badDouble.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, badDouble.Reason);
        }

        [Fact]
        public void TrayOpenAmbiguousMessageCapsCandidateListAtFive()
        {
            var host = new FakeTrayOpenHost();
            for (int i = 1; i <= 7; i++)
                host.Icons.Add(new TrayIconInfo("App " + i, "app", (uint)i, hidden: i % 2 == 0, 10 * i, 10, 20, 20));

            AppCommandResponse ambiguous = AppCommandsTray.TrayOpen(Inv("tray", "open", "--program", "app"), host, T, CancellationToken.None);

            Assert.Equal(10, ambiguous.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, ambiguous.Reason);
            Assert.Contains("\"App 1\" (app, pid 1, visible)", ambiguous.Message);
            Assert.Contains("\"App 2\" (app, pid 2, hidden)", ambiguous.Message);
            Assert.Contains("\"App 5\" (app, pid 5, visible)", ambiguous.Message);
            Assert.DoesNotContain("\"App 6\"", ambiguous.Message);
            Assert.Contains("; +2.", ambiguous.Message);
        }
    }
}
