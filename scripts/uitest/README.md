# tools/uitest - manual/interop checks

xUnit covers the pure logic. The tray mouse, the live settings window and the layout switch are
interop-bound, so they were tested by hand-writing a throwaway PowerShell script every time - and
re-hitting the same traps every time. This folder is that script, kept.

| File | What it is |
| --- | --- |
| `CyrFlip.UiTest.psm1` | The module: DPI, tray icon lookup (MSAA), synthesized clicks, window/layout queries, window screenshots |
| `TargetWindow.ps1` | A plain WinForms text box standing in for "the app the user was typing in" |
| `Test-TrayMouse.ps1` | End-to-end: single tray click switches the last active window's layout; double click opens Settings |
| `Test-KeepAwake.ps1` | End-to-end: the saved keep-awake state becomes a real Windows power request (`powercfg /requests`) and stops being one when saved off |
| `Test-SupportBundle.ps1` | The "Send logs to the author" archive: contents, truncation markers, retention. `-NoUi` builds the bundle itself (reflection into the built exe, real log folder and registry) so the disk half runs unattended; without it, you press the button and it checks what appeared. Either way the compose window is yours to look at |
| `Test-PerUserFolder.ps1` | The Store build's per-user data folder (ticket S0016, the spec's section 7.3 gate): with the package installed, runs commands **inside** it (`Invoke-CommandInDesktopPackage`) to prove that the explicit `LocalCache\Local\CyrFlip` path is not redirected again, that the package's own `%LOCALAPPDATA%` writes land there too, and that a file an unpackaged process writes there is visible to the package; with the Store CyrFlip running, also the layout files, the `%ProgramData%` mirror and that none of the user's old files stayed behind. Prints the two-account checklist |
| `Test-InputLayoutApi.ps1` | The "Windows languages" edits through the documented `input.dll` API (ticket S0007 WL-1 phase B). Default: read-only - the built exe's `Win32InputLayoutApi` enumerates the enabled list, one default, every Preload KLID accounted for. `-Apply` adds `-Klid` (Ukrainian by default, must not be enabled) through the phase-B path alone - a fallback to the registry shows as a FAIL - checks both stores, removes it through the settings tab's own call and checks the list, Preload, `Languages` and `InputMethodOverride` are exactly what they were. Prints the sign-out/in checklist |
| `Test-SessionEnd.ps1` | Sign-out with CyrFlip running: `-Before` (app running) records the state, you edit a note and sign out, `-After` (signed back in, app not started) checks that `layout.txt`/`layout-klid.txt` were retracted and the quick-notes journal was written by the session end. Whether Windows stopped on "CyrFlip is preventing you from signing out" is yours to watch. Run with autostart off |
| `Test-CapsSync.ps1` | "Synchronize CapsLock after case correction": the key must end up matching the corrected text, not merely change. `-InteropOnly` runs the unattended half - that `GetKeyState` is honest on a queue-less thread, which is where CyrFlip reads it; the rest stages three scenes and asks you to press the chord (one of them is the case a blind toggle got backwards), plus a fourth when "Press SHIFT to turn off Caps Lock" is set |
| `Test-ClipboardFlip.ps1` | The flip pipeline's clipboard hand-back (ticket S0009). `-InteropOnly` runs unattended: reflection into the built exe drives the real `ClipboardHandler` against a text box in its own process - the delay-rendered paste (the target's read arriving as `WM_RENDERFORMAT`, `CF_LOCALE` beside it), a whole case flip handing back the user's clipboard with a password manager's markers, the chord with nothing selected leaving the clipboard unwritten, a Cut's move effect surviving. **It borrows your clipboard** for a few seconds: backed up first with CyrFlip's own backup (it refuses to start when that fails) and handed back at the end; everything it stages is marked "do not record". A NOTE names any clipboard monitor that fetches every change at once (a VM's clipboard sharing) - there flips fall back to the fixed wait, by design. Without the switch it adds the checklist for RDP, Word, Excel, VS Code, KeePass, Explorer and an ANSI app |
| `Test-HooksAndChords.ps1` | The keyboard hook and chord fixes (ticket S0004): what a real application does with the keys CyrFlip injects - no DevTools on LCtrl+RShift+F12, no "Save As" on a double tap, no stuck modifier, no layout switch on Ctrl+Shift+F11, AltGr still typing. `-InteropOnly` runs the unattended half (every side-specific modifier resolves to its own scan code); the rest walks you through twelve scenes, since CyrFlip never fires on injected keys and only physical ones prove anything |
| `Test-HookThreadBlocking.ps1` | The hooks' thread never waits on a share (ticket S0030). `-Unattended` stages a launcher scenario on `\\10.255.255.1\x\a.exe` (never answers), starts CyrFlip and opens Settings while pinging its UI thread with `SendMessageTimeout(WM_NULL)` every 50 ms, against a baseline run with a local path; fails when the share adds more than 1 s to the worst ping. `-ExePath` runs it against an older build (before S0030: a 22 s stall at startup). Without the switch it adds the scenes by hand - settings clicks, tray and context-menu launches while typing, and a physical chord afterwards. Scenario file and registry values are put back |
| `Measure-TranslateCancel.ps1` | What cancelling a streaming translation costs the cancelling thread (S0010 TD-3, measured under S0037 TR-7). Against the local Ollama: a raw half-read chunked response disposed inline (the netfx drain TD-3 feared - 504 ms on 2026-09-26, over the 300 ms hook timeout), and the production path through the built exe, whose `Cancel()` must stay near 0 ms. Windows PowerShell 5.1 only - the behaviour measured is .NET Framework's. Unattended, changes nothing |
| `Walk-ExchangeMark.ps1` | The exchange server's mark on screen (`EXCHANGE-MARK` rung 3, ticket S0079): renders the settings page (header band, account entries), the sign-in dialog and the About credit off-screen in the light, dark and high-contrast themes, in English, Arabic and Urdu, one PNG per place into `dist/exchange-mark-walk/`. Drives `ExchangeMarkWalk` in the test assembly the way `Generate-Help.ps1` drives the help renderer. A 100 to 200 per cent scale change is not simulated: that needs a live session |
| `Test-LongRun.ps1` | Hours-long watch of a live instance: GDI/USER handle counts (a leak there is invisible in the memory column), private bytes and threads, sampled to CSV while a throwaway window's layout is switched to drive the icon/cursor/overlay rendering. Fails on handle growth; private bytes are reported but never judged, since the clipboard history is unbounded by design |
| `CyrFlip.AuditRig.psm1` | The measurement kit of the runtime quality audit (ticket S0061): a UI-thread ping probe, a key-injection probe (what ANOTHER process feels of the hooks), a resource sampler with a slope-and-band growth verdict, a CPU-load generator (the weak-machine stand-in), and **profile staging with rollback** - a throwaway `LOCALAPPDATA` and `HKCU\Software\CyrFlip`, the user's key / autostart value / running instance saved first and put back in `finally`, `Restore-AuditProfile` as the rescue for a run that died. Measures from outside; nothing in the product is instrumented |
| `AuditVictim.ps1` / `Test-AuditRig.ps1` | The rig's self-test: a stand-in process with its own `WH_KEYBOARD_LL` hook is given a 400 ms stall and a per-iteration leak; the rig must find both and call the control run flat. A rig that cannot fail is not a rig |
| `Measure-AuditScenes.ps1` | The audit's scene runner (SC01 start-up, SC02 exit / restart, SC13 layout storm, SC17 CapsLock storm, SC21 copy storm, SC38 settings open / close, SC44 / SC45 ten minutes idle): one staged instance per scene, UI ping + key probe throughout, JSON per scene under `dist\audit\S0061`. `-Set Name=Value` bisects with a registry override, `-LoadPercent` adds CPU load, `-NoProbes` separates the probes' own wake-ups from the app's. Budgets are reported as advisories, never failures, until the owner approves them |
| `CyrFlip.FaultStager.psm1` / `Test-FaultStager.ps1` | The audit's fault stager (ticket S0061, the ER-3 and NB tables): another process holding the clipboard open (with a message-only window - measured on Windows 11 26200, `OpenClipboard(NULL)` keeps nobody else out), `NtSuspendProcess` / resume, a hard kill on a signal, a loopback HTTP server answering one byte per interval, a server that accepts and never speaks, the 10.255.255.1 blackhole, deny-write ACEs on `HKCU\Software\CyrFlip` (refused unless an audit profile is staged) or on a `%TEMP%` folder, a 32 MB VHD filled to the last byte (elevated only), and the exchange-file corpus - valid, one hostile file per reader problem kind, exactly 25 MB + 1 - each with the outcome the reader should report. The self-test proves every fault bites and is undone; `-WithReader` reads the corpus through the built exe's own reader. About 5 s |
| `Compare-HandDrawnWindows.ps1` | The hand-drawn windows (the clipboard strip, the traffic light in its four tile sizes, symbols, quick notes, translation, the annotation toolbar, the tray popup) drawn off screen in both editions from one set of data and compared pixel by pixel (CYRFLP-0181). Nothing appears on the desktop. `-Monitors` repeats it, fully transparent, on every monitor of the computer and across a move between them: pictures to look at, not a verdict |
| `Render-SettingsPages.ps1` (with `SettingsPageHarness.cs`) | The settings pages of the 64-bit edition drawn off screen from the sources as they are, in about 5 seconds and **without a build**: the page and row sources are compiled over the last built `CyrFlip.dll`. `-Pages Hotkeys,TrafficLight -Language <name> -Dark -ShowList -Width -Height`; no pages = all 15. Made-up settings, nothing on the desktop, nothing saved. Pictures go to `dist/settings-pages`; looking at them is the check (ticket CYRFLP-0182) |
| `Save-SettingsShots.ps1` | PNG of every settings tab - for layout/localization eyeballing. `-Scroll` adds one PNG per further screenful |
| `Save-SettingsMatrix.ps1` | The above over `-Language`, `-Theme` (with `highcontrast`), `-InterfaceScale`, `-TextScale`, `-InputProfile`, one folder per combination, `-ContactSheet` for one image per page, `-CollapseAll` to fold every group first. Stage only; puts the settings key and High Contrast back (CYRFLP-0335) |
| `Audit-SettingsWindow.ps1` | The settings window built **in its own process** (reflection into the built exe, off-screen, no mouse, no focus) per UI language: a PNG of every page and every screenful of it, plus a report of clipped captions, combo boxes and column headers, ellipsized or undrawn page names (checked in pixels), glyph buttons without an accessible name, text contrast and how much of each page is used. Runs while you work. `-Theme dark|light|system` starts the app theme in that process first (ticket S0020), so every page is rendered in it - into `dist\uitest\settings-<theme>` |
| `Test-DarkTheme.ps1` | The app theme on the **live** app (ticket S0020): starts CyrFlip in dark and then light mode with `/launcher-settings` (no mouse), captures the settings window - `-Pages 0,7,8` picks pages through the saved `SettingsTab` - and judges each shot and its title bar by mean luminance. `-FollowWindows` flips Windows' own `AppsUseLightTheme` with the window open and broadcasts `ImmersiveColorSet` (the whole desktop switches for a few seconds; restored in `finally`); `-TrayMenu` right-clicks the tray icon for the menu. Also `Send-SettingChange` and `Get-ImageLuminance` in the module |
| `Test-SettingsDpiMove.ps1` | Moves the **live** settings window onto each monitor, captures it there, puts it back to the pixel - the "dragged to my other screen" check, which a window built in another process cannot reproduce |
| `Test-MixedDpiMove.ps1` | Moves every visible window of the running CyrFlip onto each monitor (`-Drag`: by mouse) and records DPI, size, work-area overflow and a picture; needs monitors with different scale factors |
| `Get-SettingsUiaReport.ps1` | What UI Automation (Narrator, and any scripted check) sees in the live settings window: control types, names, unnamed interactive elements, whether the pages are exposed. Read-only; `-Open` opens the window over the launcher pipe and closes it again |

Nothing here is wired into `dotnet test`, `build.ps1` or CI: these drive a real desktop (they
move the mouse, steal focus, or flip Windows theme/layouts), so run them on the **stage machine**
(`windows-stage.ps1 run`, `sza:windows-stage` skill), never on the owner's desktop. Pure offscreen
renderers (`Render-SettingsPages.ps1` without `-Audit`, `Compare-HandDrawnWindows.ps1` without `-Monitors`,
`scripts/help/Generate-Help.ps1`) and unit tests stay on the development PC. Multi-monitor DPI checks
(`Test-SettingsDpiMove.ps1`, `Compare-HandDrawnWindows.ps1 -Monitors`) require multiple monitors and stay
owner-named on a multi-monitor PC.

## Stage machine (`windows-stage.ps1`)

Build on the development PC first (`.\build.ps1` or compile-check output), then push the built binary
and `scripts` with their repository layout using the sza plugin's `tools/harness/devices/windows-stage.ps1`:

- **Extra stage runtimes (`setup -Package`):** `Microsoft.DotNet.DesktopRuntime.10` (needed for
  framework-dependent x64 builds and `Render-SettingsPages.ps1 -DrawWith`; already installed on the
  Windows 11 stage). The self-contained x64 binary (`bin\SingleFile\CyrFlip.exe`) and the legacy `net48`
  binary (`bin\SingleFile-x86\CyrFlip_x86.exe`, used by Windows PowerShell 5.1 reflection scripts
  `Audit-SettingsWindow.ps1` and `Capture-ListingShots.ps1`) need no extra winget packages beyond built-in
  .NET Framework 4.8 and Windows PowerShell 5.1.
- **Busy or unreachable stage:** exit 3 (leased by another session) or exit 2 (unreachable) defers the
  check; never move it onto the owner's desktop.

```powershell
# Stage preflight and one-time runtime setup (substitute <plugin-root>):
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" check
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" setup -Package Microsoft.DotNet.DesktopRuntime.10

# Settings screenshots (live x64 app; add -Tab 0 for a single page):
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" run -Base . `
    -Push "bin\SingleFile\CyrFlip.exe,scripts" `
    -Command "& .\scripts\uitest\Save-SettingsShots.ps1 -StartApp -ExePath bin\SingleFile\CyrFlip.exe -OutDir dist\uitest" `
    -Pull "dist\uitest" -Out .

# Settings audit (net48 reflection; self-relaunches in 32-bit Windows PowerShell 5.1 STA; add -Theme dark / -OnScreen as needed):
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" run -Base . `
    -Push "bin\SingleFile-x86\CyrFlip_x86.exe,scripts" `
    -Command "& .\scripts\uitest\Audit-SettingsWindow.ps1 -ExePath bin\SingleFile-x86\CyrFlip_x86.exe -Language en,ru -OutDir dist\uitest\settings" `
    -Pull "dist\uitest\settings" -Out .

# Dark / light theme live check (add -FollowWindows to flip Windows AppsUseLightTheme on the stage):
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" run -Base . `
    -Push "bin\SingleFile\CyrFlip.exe,scripts" `
    -Command "& .\scripts\uitest\Test-DarkTheme.ps1 -ExePath bin\SingleFile\CyrFlip.exe -Pages 0,7,8 -FollowWindows -OutDir dist\uitest\theme" `
    -Pull "dist\uitest\theme" -Out .

# First-run welcome tour (Windows PowerShell 5.1 UIA):
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" run -Base . -Shell powershell `
    -Push "bin\SingleFile\CyrFlip.exe,scripts" `
    -Command "& .\scripts\uitest\Test-FirstRun.ps1 -ExePath bin\SingleFile\CyrFlip.exe -Language ru -OutputDirectory dist\first-run" `
    -Pull "dist\first-run" -Out .

# Live settings UI Automation report:
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" run -Base . `
    -Push "bin\SingleFile\CyrFlip.exe,scripts" `
    -Command "& .\scripts\uitest\Get-SettingsUiaReport.ps1 -Open -ExePath bin\SingleFile\CyrFlip.exe -All"

# Microsoft Store settings screenshots (13 languages; pass -Language en-us,ru to narrow):
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" run -Base . `
    -Push "bin\SingleFile\CyrFlip.exe,scripts" `
    -Command "& .\scripts\uitest\Save-StoreScreenshots.ps1 -ExePath bin\SingleFile\CyrFlip.exe -OutDir publishing\msix\screenshots" `
    -Pull "publishing\msix\screenshots" -Out .

# Microsoft Store per-pillar listing shots (net48 reflection in 32-bit Windows PowerShell 5.1 STA + live 01-indicator with Russian layout):
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" run -Base . `
    -Push "bin\SingleFile-x86\CyrFlip_x86.exe,scripts" `
    -Command "& .\scripts\store\Capture-ListingShots.ps1 -ExePath bin\SingleFile-x86\CyrFlip_x86.exe -OutDir publishing\msix\screenshots\listing" `
    -Pull "publishing\msix\screenshots\listing" -Out .

# Site guide screenshots (single Russian pass or EN/RU/UK locales):
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" run -Base . `
    -Push "bin\SingleFile\CyrFlip.exe,scripts" `
    -Command "& .\scripts\site\capture-guide-shots.ps1 -Exe bin\SingleFile\CyrFlip.exe -OutDir site\assets" `
    -Pull "site\assets" -Out .
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" run -Base . `
    -Push "bin\SingleFile\CyrFlip.exe,scripts" `
    -Command "& .\scripts\site\capture-guide-locales.ps1 -ExePath bin\SingleFile\CyrFlip.exe -OutDir site\assets" `
    -Pull "site\assets" -Out .

# On-screen settings-page layout audit (compile harness locally, run on SDK-less stage):
pwsh -NoProfile -File scripts\uitest\Render-SettingsPages.ps1 -CompileOnly -Bin temp\compile\x64
pwsh -NoProfile -File "<plugin-root>/tools/harness/devices/windows-stage.ps1" run -Base . `
    -Push "bin\SingleFile\CyrFlip.exe,temp\compile\x64,temp\settings-pages\CyrFlip.Modern.Tests.dll,scripts" `
    -Command "& .\scripts\uitest\Render-SettingsPages.ps1 -DrawWith temp\settings-pages\CyrFlip.Modern.Tests.dll -Bin temp\compile\x64 -Audit bin\SingleFile\CyrFlip.exe -Language English -Output dist\settings-pages" `
    -Pull "dist\settings-pages" -Out .
```

## Contract Conformance (`CHECK-VERDICT`, `BUILD-EVIDENCE`)

All uitest test scripts adhere to the `CHECK-VERDICT` and `BUILD-EVIDENCE` contracts:
- **Subject Banner:** Every test prints the target exe path, FileVersion, PID, and environment info before testing.
- **Exit Codes:**
  - `0`: PASS - check succeeded.
  - `1`: FAIL - defect or regression detected.
  - `2`: COULD NOT VERIFY - could not verify (e.g. app not running, required log/fixture absent, target window never foreground, UAC prompt declined, human chord interaction omitted).
  - `3`: PASS WITH ADVISORIES - check passed with non-fatal advisories (e.g. `-SkipHookCheck`).
- **Verdict Line:** The last line on stdout is always machine-readable:
  `<subject>: PASS|FAIL (n)|COULD NOT VERIFY (n)|PASS WITH ADVISORIES (n)|NOT APPLICABLE (<reason>)`.
- Helper fixtures (`AuditVictim.ps1`, `TargetWindow.ps1`) are child processes spawned by checks, not standalone checks, and carry no verdict line.

## Run

```powershell
dotnet build CyrFlip.sln -c Release
.\scripts\uitest\Test-TrayMouse.ps1 -StartApp -Fresh      # exit code 0 = pass
.\scripts\uitest\Test-KeepAwake.ps1                       # three UAC prompts (powercfg needs admin)
.\scripts\uitest\Save-SettingsShots.ps1 -StartApp         # -> dist\uitest\settings-tab*.png
.\scripts\uitest\Test-DarkTheme.ps1 -Pages 0,7,8          # -> dist\uitest\theme\*.png, exit code 0 = pass
.\scripts\uitest\Audit-SettingsWindow.ps1 -Theme dark     # -> dist\uitest\settings-dark
.\scripts\uitest\Audit-SettingsWindow.ps1 -AllLanguages -RealConfig -AllModules   # -> dist\uitest\settings\report.txt
.\scripts\uitest\Test-SettingsDpiMove.ps1 -Open           # needs monitors with different scale factors
.\scripts\uitest\Get-SettingsUiaReport.ps1 -Open -All
.\scripts\uitest\Test-CapsSync.ps1 -InteropOnly           # unattended: the off-thread reading only
.\scripts\uitest\Test-CapsSync.ps1                        # then press the case chord three times (four with
                                                        # "Press SHIFT to turn off Caps Lock" set)
.\scripts\uitest\Test-ClipboardFlip.ps1 -InteropOnly      # unattended; borrows and hands back your clipboard
pwsh -File .\scripts\uitest\Test-WindowArrange.ps1             # unattended, ~3 s: exact inner/outer size, state, polite close (CYRFLP-0226; needs temp\compile\x64\CyrFlip.dll)
pwsh -File .\scripts\uitest\Test-WindowAuditLayout.ps1         # unattended: `window audit-layout` over two faulty windows (CYRFLP-0231; -Exe to ask another build)
pwsh -File .\scripts\uitest\Render-SettingsPages.ps1 -Audit .\bin\SingleFile\CyrFlip.exe -Language Deutsch   # audits each settings page on screen; -Bin draws over another build
.\scripts\uitest\Test-HooksAndChords.ps1 -InteropOnly     # unattended: side-specific scan codes
.\scripts\uitest\Test-HooksAndChords.ps1                  # then twelve scenes with physical keys
.\scripts\uitest\Test-HookThreadBlocking.ps1 -Unattended  # unattended: UI-thread pings, local path vs dead share
powershell.exe -File .\scripts\uitest\Measure-TranslateCancel.ps1   # unattended; needs Ollama with qwen2.5:3b
.\scripts\uitest\Test-SupportBundle.ps1 -NoUi             # unattended: disk half only
.\scripts\uitest\Test-SupportBundle.ps1                   # then press the About-tab button yourself
.\scripts\uitest\Test-PerUserFolder.ps1                   # Store/sideloaded package installed; Win10 22H2 and Win11
.\scripts\uitest\Test-InputLayoutApi.ps1 -Apply           # adds and removes Ukrainian, checks everything came back
.\scripts\uitest\Test-SessionEnd.ps1 -Before              # then edit a note and sign out;
.\scripts\uitest\Test-SessionEnd.ps1 -After               # after sign-in, before starting CyrFlip
.\scripts\uitest\Test-FaultStager.ps1 -SkipVolume -WithReader   # the fault stager's self-test (elevated: drop -SkipVolume)
.\scripts\uitest\Test-LongRun.ps1 -DurationMinutes 60     # watches a *running* instance; ends by
                                                        # asking you to press the history chord
```

`Test-LongRun.ps1` deliberately never synthesizes a chord: CyrFlip ignores injected keystrokes
(`LLKHF_INJECTED`), so a synthetic Ctrl+Shift+F10 would prove nothing about whether the keyboard
hook is still alive. That question is put to a human at the end of the run - and it is the one that
catches Windows having silently dropped the hook. Use `-SkipHookCheck` for an unattended run.

Ad hoc, in a session:

```powershell
Import-Module .\scripts\uitest\CyrFlip.UiTest.psm1 -Force
Get-TrayIcons                                  # every tray icon: tooltip, rect, click point
Get-TrayIcon                                   # just ours (-NameLike '*CyrFlip*')
Invoke-TrayClick -Count 2                      # open Settings the way a user does
Wait-AppWindow                                 # the settings window, by process + size
$t = Start-TargetWindow; Get-WindowLayout -Handle $t.Handle
Save-WindowShot -Handle (Wait-AppWindow).Handle -Path shot.png
```

## Preconditions

- At least two installed keyboard layouts (else there is no switch to observe).
- The tray icon **visible on the taskbar**, not behind the chevron - icons in the hidden-icons
  flyout live in another window and `Get-TrayIcon` will not find them.
- Don't touch the mouse while a script runs; it drives the real cursor.

## Traps these scripts already handle

- **DPI.** PowerShell is DPI-unaware by default: UI Automation reports physical pixels, and
  `SetCursorPos` takes virtualized ones, so on a scaled display the click lands somewhere else.
  The module sets PerMonitorV2 on import (`Enable-UiTestDpi`) before reading any coordinate.
- **The tray click steals focus.** It focuses the taskbar, which is exactly why CyrFlip acts on
  `CursorIndicator.LastActiveWindow`. A test therefore needs a separate target window that is
  never re-focused after the click - and must read the layout of *that window's thread*
  (`GetKeyboardLayout(GetWindowThreadProcessId(...))`), not of the foreground window.
- **The single click is deferred** by `SystemInformation.DoubleClickTime` (the shell delivers the
  first click of a double click as an ordinary one), so a check must wait ~2 s, not 200 ms.
- **The layout is read while the target window stays in the background.** Windows re-applies the
  system-wide current layout to a window when it activates it, so re-focusing the target between
  clicks resets it and every click then reads as the same "RU → EN" (measured 2026-07-26: a switch
  applied while the window is in the *foreground* survives; one applied to a background window does
  not - and the tray click is always the background case, since clicking the notification area
  focuses the taskbar). `Set-WindowForeground` exists for setting *up* a check, not for use between
  the clicks of one.
- **The tray icon is found through MSAA, not UI Automation.** The notification area is a legacy
  `ToolbarWindow32`; its buttons are bridged into the UIA tree only under Windows PowerShell 5.1,
  and under pwsh 7 the pane comes back childless - so a UIA-based lookup "works" until it silently
  doesn't. `Get-TrayIcons` goes through `oleacc` (`AccessibleObjectFromWindow` → child ids), which
  answers in both shells and yields the tooltip as `accName`, matched with `-like '*CyrFlip*'`.
  It also lists every *other* app's icon - a hard-coded coordinate copied from a previous run
  points at whichever icon has since taken that slot.
- **The settings window is found by process + size, not by title.** The caption is localized
  ("Настройки CyrFlip" / "CyrFlip Settings"), and any editor with this repo open has "CyrFlip" in
  its title; the size test also rejects the launcher's 1x1 taskbar window.
- **Tab walking is driven by the registry.** The owner-drawn `TabControl` exposes no UIA
  `TabItem`s, so `Save-SettingsShots.ps1` sends Ctrl+Tab and reads the position back from
  `HKCU\Software\CyrFlip\SettingsTab` (which the app writes on every tab change) - it rewinds to
  tab 0 first and stops when the index wraps, so it needs no hard-coded tab count.
- **Screenshots** use `PrintWindow` with `PW_RENDERFULLCONTENT` (2); plain BitBlt returns blank
  for DWM-composed WinForms windows, and a background window captures fine this way.
- **A real `mouse_event` click, not a UIA `Invoke`.** The tray path is only meaningful when it is
  driven the way a user drives it.
- **Only `powercfg /requests` can confirm keep-awake, and it needs administrator rights.**
  `SetThreadExecutionState` returns the *previous* state, never a confirmation, so from inside the
  process an ignored request is indistinguishable from a granted one. `Test-KeepAwake.ps1` elevates
  that one call per reading and matches on `net48\CyrFlip_x86.exe` - powercfg prints a device path
  (`\Device\HarddiskVolumeN\..`), not a drive letter, so a literal full-path comparison never hits.
  Expect other processes in the same lists (PowerToys Awake, "Legacy Kernel Caller"); they are not
  ours and must not be asserted on.
