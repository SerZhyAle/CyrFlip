![CyrFlip - a tray toolkit for your keyboard and desktop](assets/banner.png)

# CyrFlip

[![GitHub release](https://img.shields.io/github/v/release/SerZhyAle/CyrFlip)](https://github.com/SerZhyAle/CyrFlip/releases/latest)
[![winget](https://img.shields.io/winget/v/SerZhyAle.CyrFlip)](https://winget.run/pkg/SerZhyAle/CyrFlip)
[![Microsoft Store](https://img.shields.io/badge/Microsoft%20Store-CyrFlip-0078D4)](https://apps.microsoft.com/detail/9NB4W41NGQJ4)
[![VS Code Marketplace](https://img.shields.io/visual-studio-marketplace/v/SerZhyAle.cyrflip-vscode)](https://marketplace.visualstudio.com/items?itemName=SerZhyAle.cyrflip-vscode)
[![License: MIT](https://img.shields.io/github/license/SerZhyAle/CyrFlip)](LICENSE)

**CyrFlip is a tray toolkit for your keyboard and desktop on Windows.** Out of the box it keeps you in the right layout and fixes text typed in the wrong one; everything else is an optional module you switch on when you need it, and by default nothing leaves your computer.

**Type in the right layout** - on from the first start:

1. **A live layout indicator where you type.** The marker follows both the I-beam and the blinking caret. The curated set covers EN, ZH, HI, ES, FR, AR, BN, PT, RU, UR, DE, IT and UK, while any Windows layout still gets its own live two-letter code.
2. **A table of layout conversions.** Keep the familiar EN ⇄ RU flip or add as many "from layout ⇄ to layout" rows as you like, each with its own global hotkey. Conversion follows **physical key positions** (so AZERTY and QWERTZ are handled correctly), works **in both directions** - if the pair's second layout is already active, the same chord converts back - and switches to the matching layout afterwards.
3. **Fix CapsLock.** A second hotkey (**Ctrl+Shift+F11**) inverts the case of the selection, optionally setting the physical CapsLock key to match the corrected text.
4. **A settings window that also replaces the Windows language pane.** Install, reorder and remove keyboard layouts, pick the whole-cycle switch chord, and assign per-language switch shortcuts that **Windows** handles (so they keep working when CyrFlip is closed). Nothing is downloaded - the layouts already ship with Windows.

**Act on what you selected** - opt-in, off by default:

5. **A context menu of CyrFlip's own.** Hold **Ctrl** and right-click a selection: Copy/Cut/Paste, your layout conversions, the case fix, your translation rows, Quick launch and the clipboard history, all at the pointer. The menu never takes the focus, so the selection survives it; **Ctrl+Shift+Alt+M** opens the same menu at the caret. While it is off, the mouse hook is not installed at all.
6. **A translator that runs on your own computer.** Select text anywhere in Windows, press a chord, and the translation appears in a small window next to the mouse pointer, filling in as the model writes it. It runs on [Ollama](https://ollama.com), a free program you install once yourself - no account, no key, and no text sent to the developer or to a cloud service.

**Keep what you copy and write** - opt-in, off by default:

7. **An encrypted clipboard history** with search, pins and a compact strip on **Ctrl+Shift+F10**.
8. **Quick notes.** Press **Ctrl+Shift+Alt+N**, type or paste, close. The text is kept exactly as it is - no Markdown, no highlighting, no auto-formatting - so a fragment of code pastes back into the editor without a single change, and search looks inside the body, because most notes never get a name. Stored only on your machine, encrypted with Windows DPAPI. Notes and clipboard history move to another computer as one plain-text exchange file you export yourself.
9. **The clipboard on your own exchange server.** Send what you copied - a text, a picture or one file - to your other devices through a server you or someone you trust runs, and get it back there; it is encrypted on your computer first, sent only when you press the button, and off until you switch it on.

**Launch and capture:**

10. **Screen capture.** **Ctrl+F12** (or the tray item) freezes the screen, you drag a region, and the picture goes to the clipboard; **Ctrl+F11** takes every screen at once. **Ctrl+Alt+F12** and **Ctrl+Alt+F11** do the same but open a drawing step first - ellipses, rectangles, lines, arrows, freehand pen, translucent highlighter, mosaic/blur redaction, text callouts, numbered step badges, an object eraser, three stroke widths, eight colours, and Undo/Redo (**Ctrl+Z** / **Ctrl+Y**) - and only then copy the picture. Every capture is also saved as a PNG into your Screenshots folder (a switch), and while saving is on, **Ctrl+F10** opens that folder.
11. **A quick-launch module (the absorbed [OneClickRunner](https://github.com/SerZhyAle/OneClickRunner)), opt-in.** Your programs, scripts and yt-dlp downloads as scenarios, launched from the tray, the settings table, an optional per-scenario global hotkey, or the taskbar **Jump List**. Until you enable it, CyrFlip behaves exactly as before.
12. **Two keep-awake switches** - no sleep, no screen blanking - remembered across restarts.

**Yours alone:** no account, no telemetry, nothing sent to the developer; a UI in **13 languages**, right-to-left included; a light, dark or Windows-matching theme; one portable exe with nothing to install. How the product is introduced everywhere is set in [POSITIONING.md](POSITIONING.md).

![CyrFlip's layout-aware text cursor showing EN, RU, ZH and AR](assets/cursor-preview.png)

On your first launch, a five-step welcome tour introduces CyrFlip and offers to open Settings on General for initial setup. Skip or close it to keep the defaults. Updates do not show it again; replay it from About. Start CyrFlip with Windows stays off until you choose it.

## Install

1. **[Microsoft Store](https://apps.microsoft.com/detail/9NB4W41NGQJ4)** - the recommended way (Windows 10/11 x64): Microsoft signs the package, so there is no SmartScreen warning, and the Store keeps it updated.
2. **winget** - `winget install SerZhyAle.CyrFlip` (the self-contained x64 portable build, same as the x64 ZIP below).
3. **Portable ZIP** from [GitHub Releases](https://github.com/SerZhyAle/CyrFlip/releases/latest) - unpack `CyrFlip-<ver>-windows-x64.zip` to a permanent folder and run `CyrFlip.exe` (self-contained `.NET 10` x64, nothing extra to install). A separate `CyrFlip-<ver>-windows-x86.zip` (`CyrFlip_x86.exe`, `.NET Framework 4.8` maintenance-only edition) is published alongside it for 32-bit Windows 10/11. The ZIPs are unsigned, so Windows may warn - see [Windows or antivirus warnings](#windows-or-antivirus-warnings).

Step by step, with what to expect after the first start: [Install and run CyrFlip](https://serzhyale.github.io/CyrFlip/guide.html#install) in the guide.

## Status

CyrFlip is made and supported by one person, so an answer to an issue may not be instant. What to attach to a report is in [Reporting a problem](#reporting-a-problem).

<!-- release-notes:start -->
## What's new in v26.12.28.1549

What is new since 26.12.16:

- Scheduled file operations (64-bit edition, off by default): copy, move, delete, archive and back up folders on a schedule, with a history of every run.
- My devices: link your devices once with a QR picture, a link file or a 6-digit code. Linked devices share the clipboard and quick notes and accept commands from each other without asking each time.
- Quick notes changed on another device now arrive by themselves, and you can sign in to an exchange server with a one-time pairing code.
- Safer text fixing: a very large picture on the clipboard is no longer lost, and a conversion stops if you switch to another window.
- Fixing the last typed word takes the whole word, back to the previous space. New installs also switch the layout and CapsLock after a fix.
- Pause all hotkeys from the tray menu, and use the keypad Enter in shortcuts.
- Windows stay readable and on screen at large scale, with touch and in High Contrast.
- For scripts: convert a whole file of lines, manage schedules and read the traffic light.
<!-- release-notes:end -->

## How it works

1. CyrFlip watches the active keyboard layout and shows its two-letter code in three places: next to the blinking **text caret**, on the system **I-beam** mouse cursor (optional), and on the **tray icon**. Beside the caret and on the mouse pointer the marker is **translucent**, so the text under it stays readable, and its letters are fitted to the badge with one pixel of border around them. When CapsLock is on, all three get a thin coloured frame.
   The **letters name the language** - US and Dvorak both read `EN` - and the **colour names the layout**: each of the 25 keyboard layouts of the 13 curated languages, and the British English keyboard, has its own shade of its language's colour, so Russian is always red but Russian Typewriter is a different red, and US and British English are two different blues. That is what the compact **dot style** shows, where the colour is the whole marker. Any other layout keeps its language's letters (`PL`, `JA`, `TR`) and one neutral colour. [The full table is in the guide.](https://serzhyale.github.io/CyrFlip/guide.html#layout-colours)
2. A global low-level keyboard hook listens for the hotkeys; on trigger, the selection is copied, transformed, and pasted back. Two fixed chords - the **case fix** (**Ctrl+Shift+F11**) and the **clipboard manager** (**Ctrl+Shift+F10**) - plus every row of your conversion table, which starts life with **EN ⇄ RU on Ctrl+Shift+F12**.
3. **Clipboard history** is opt-in. It keeps Unicode text in a compact topmost strip titled **Clipboard**; choose an item with the mouse (or enable direct plain-text paste into the previous window in Settings, or use **Shift+Enter** / **Paste now** on demand), pin or delete it, correct its text in place (right-click the text or press **F2**; **Enter** or a click outside saves, **Shift+Enter** starts a new line, **Esc** cancels), search and filter the history by pinned status or source program, or toggle the strip with **Ctrl+Shift+F10**. The encrypted local history is protected with Windows DPAPI and can be paused or cleared.

> The cursor change is system-wide (`SetSystemCursor`) and is restored when CyrFlip exits. Only the text I-beam is changed, not the normal arrow pointer.

## Using CyrFlip

- **Run it** - launch `CyrFlip.exe`. It sits quietly in the notification area (system tray) and its icon shows the active keyboard layout.
- **Convert text** - select the `ghbdtn` you meant as «привет», press **Ctrl+Shift+F12**, and it's replaced in place. Works in any app (Notepad, Word, browsers, ..). That chord is simply the EN ⇄ RU row the conversion table starts with; add rows for any other pair of installed layouts, each with its own chord. [Correcting text, in the guide.](https://serzhyale.github.io/CyrFlip/guide.html#convert)
- **Fix CapsLock** - select the `hELLO` you meant as `Hello` and press **Ctrl+Shift+F11**. [The case fix, in the guide.](https://serzhyale.github.io/CyrFlip/guide.html#convert)
- **Keep a fragment** - press **Ctrl+Shift+Alt+N**, paste the code or type the thought, close the window. It is saved without a name if you don't give it one, and found later by any part of its text.
- **Tray menu** (right-click the icon) keeps the frequent switches: show/hide history, clipboard history on/off, pause capture, the three indicator toggles, the two keep-awake switches, the **Quick launch** submenu, **Translate clipboard** and **Quick notes** (each shown only while its module is enabled), **Settings...** and **Exit**. Double-clicking the icon opens Settings.
- **Settings** (thirteen tabs, every change applied at once, no restart). Each page opens with its title and what it is for, and its sections fold away one by one. The **Guide** link beside the page title opens the section of the online guide that covers that page ([every page, in the guide](https://serzhyale.github.io/CyrFlip/guide.html#settings)). **Find a setting...** (or **Ctrl+F**) searches every setting by its name and its description and takes you straight to it; **Expand all** / **Collapse all** act on the current page. The window remembers its size and position, which sections you left open and where each page was scrolled, and it opens on the monitor you are working on. The mouse wheel over a dropdown or a number field scrolls the page instead of changing the value:
  On General, export CyrFlip settings to JSON, preview changes before importing, or restore settings before the last import. Three snapshots from before the latest imports stay locally, and a rolling backup of the last three settings states is kept in Documents\CyrFlip\Backups - a fresh install offers to restore it. The file carries chords, tables, switches, traffic-light targets and Quick launch scenarios; it excludes notes, clipboard history, recorded content, credentials and Windows system settings. Enabling history or notes and sending selections to another translation server require separate consent. [Settings transfer, in the guide.](https://serzhyale.github.io/CyrFlip/guide.html#settings-transfer)
  - **General** - in four groups: **language and theme** (the interface language, 13 to choose from, and the **theme** - same as Windows (the default), light or dark; every window, dialog and menu follows it at once, and in "same as Windows" it follows Windows switching while CyrFlip runs), **startup** (start with Windows, the Start menu and desktop shortcuts), **power and screen** (keep the computer awake, keep the screen on - both remembered across restarts) and the settings transfer above.
  - **Indicators** - what you see before you type: the I-beam cursor marker (off by default), the caret marker (on by default), the compact dot style and the marker size.
  - **Windows languages** - install / reorder / remove Windows keyboard layouts, choose the cycle chord (Alt+Shift, Ctrl+Shift, `` ` `` or off), and assign direct per-language shortcuts that Windows itself handles. Both sections take a one-time backup of your pre-CyrFlip state with a one-click restore.
  - **Text correction** - the two fixes of mistyped text: one table holding **every** chord that converts text between layouts, EN ⇄ RU included (each row is a pair of installed layouts plus its own combination and on/off switch, and each works in both directions), "change layout after converting text", whether punctuation is converted with the text, the **case fix** - its chord and "synchronize CapsLock after case correction", and an opt-in fallback to fix the last typed word before the cursor when nothing is selected.
  - **Selection menu** - CyrFlip's own menu over the selected text (off by default): the switch, the mouse chord that opens it, and the keyboard chord that opens it at the caret.
  - **Symbols window** - the palette of rare characters (off by default): the switch, its own hotkey, and the filter that hides symbols your layouts can already type. Search by name, keyword or Unicode code; a click copies the character.
  - **Translation** - the local translator (see below): the Ollama address and model, the buttons that install, start and check it, the table of translation directions, and what to do with the result.
  - **Clipboard** - the history switch and pause, its chord, the history window's transparency and search, and clearing.
  - **Quick notes** - the local notepad (see below): the switch, its chord, whether the editor wraps long lines and numbers them, the sync with your other devices, the export of every note to one Markdown file, and the button that destroys the lot.
  - **Screenshots** - the **screen captures**: the chords for a region (**Ctrl+F12** by default), the whole screen (**Ctrl+F11**) and the same two with drawing (**Ctrl+Alt+F12**, **Ctrl+Alt+F11**, behind one switch for the drawing), a **Capture a region** button, and the saving of every capture as a PNG into a folder you choose (on by default); the folder opens on its own chord (**Ctrl+F10** by default), bound only while saving is on. The capture always goes to the clipboard; the same commands are in the tray menu.
  - **Quick launch** - the scenario launcher (see below).
  - **Exchange server** - the optional clipboard on the server (see below): the switch, the accounts, the two chords, the desktop shortcuts and the folder for received files.
  - **Hotkeys** - the master switch and the option to yield the chords to a focused remote-desktop client, then every CyrFlip chord in one list: what it does, whether it works right now and why not, with change, switch and reset on each row. A chord's own switch stays on the page of its feature.
  - **About** - the **build version**, licence, privacy, downloads, support, required resources and related products. **Export diagnostics...** saves a local log archive without sending it; **Send logs to the author..** keeps its separate message-preview workflow. Caret-position diagnostics and offline Help are available here too.

CyrFlip is a normal desktop app, not a Windows service: a global keyboard hook and the layout indicator must run in your interactive session, so "autostart" is a per-user startup entry rather than a service.

## Quick launch (scenario launcher)

An optional module that absorbs [OneClickRunner](https://github.com/SerZhyAle/OneClickRunner) into CyrFlip - one tray process instead of two. **Off by default**; enable it on Settings → **Quick launch**.

- **Scenarios** are either *program/script* (path, arguments, working folder, an optional "run as administrator") or *yt-dlp* (download folder + extra options; the link is asked for on every run, and the external `yt-dlp` tool must be on `PATH`). Add, edit, clone, reorder, search, export and import them in the settings table.
- **Four ways to run one:** the tray **Quick launch** submenu, the settings table (double-click / Enter), an optional **global hotkey per scenario**, and the taskbar **Jump List** - right-click the CyrFlip icon on the taskbar (pin it to have the list handy even when CyrFlip isn't running: a Jump List click then does a one-shot launch without starting the tray).
- **Storage:** one XML per scenario in `%APPDATA%\CyrFlip\Scenarios`, format-compatible with OneClickRunner. Disabling the module clears the tray/Jump List surfaces but keeps the files.
- **Migration:** on first enable CyrFlip offers to copy your existing OneClickRunner scenarios (`%APPDATA%\OneClickRunner\Scenarios`); the originals are never modified, and the "Import from OneClickRunner..." button repeats the import any time. `.ps1` runs via PowerShell with a one-off `-ExecutionPolicy Bypass`, `.bat`/`.cmd` via `cmd.exe`; elevation is asked only for scenarios marked "run as administrator".
- **Scenario files:** the copy keeps OneClickRunner's order and each scenario's identity; a file that cannot be read is skipped and named, never fatal. Running the import again skips the scenarios already copied (same identity and content) and says how many; one you have edited since arrives as a separate copy under a new identity. The per-scenario hotkey is CyrFlip's own field: OneClickRunner ignores it and drops it if it saves that file. An exported scenario is a plain XML file carrying its path and arguments as written, so never put a password in the arguments.

### Interface languages

The UI ships in **English, Русский, Українська, Deutsch, Italiano, Español, Français, Português, العربية, हिन्दी, বাংলা, اردو and 中文**. A fresh install follows the Windows display language and falls back to English. Arabic and Urdu are mirrored right-to-left. Translations for the languages the author does not speak are machine-made and not proofread - corrections are welcome via an issue or a pull request.

## Scheduled operations (opt-in)

An optional module for scheduled file operations and remote tasks, shipped inside the single x64 `CyrFlip.exe` and **off by default** (no separate package, no installer, no download; not included in the `net48` x86 edition).

- **Shared store outside AppData:** The schedule list lives at `%USERPROFILE%\SZA\ScheduledOperations\` so Store (MSIX) and non-Store copies of CyrFlip and FMS_Win see one real folder without MSIX `AppData` write virtualization. A Store copy refuses an override pointing under `%USERPROFILE%\AppData`.
- **Store (MSIX) copy limits:** The Store copy cannot register a Windows service and shows no service-mode switch. Next to a running service from a non-Store copy, it stays a non-host.

## Translation (local Ollama or OpenAI-compatible server)

An optional module that translates selected text or runs quick text actions (fix grammar and spelling, summarize briefly, explain simply, or a custom prompt) with a language model running **on your own computer** or local network. **Off by default**; enable it on Settings → **Translation**. While it is off no hotkey is bound, there is no tray entry, and CyrFlip opens no network connection at all.

- **How it goes:** select text anywhere in Windows, press the chord (the row created on the first enable uses **Ctrl+Shift+F8**, since F12 is the layout flip, F11 the case fix and F10 the clipboard manager), and a small window appears next to the mouse pointer and fills in as the model writes.
- **[Ollama](https://ollama.com) or OpenAI-compatible local servers** - choose Ollama (default `http://localhost:11434`) or an OpenAI-compatible server such as LM Studio, llama.cpp server, or vLLM (default `http://localhost:1234`) with an optional locally encrypted access key. CyrFlip bundles no models, has no cloud account, and warns explicitly whenever a non-local server address is entered.
- **Directions and custom prompt presets:** each row in the table has its own global hotkey and either translates into a target language (including **the interface language** or **the language of the active layout**) or runs a starter/custom prompt without saving prompt history to disk.
- **The result** can be copied to the clipboard - where the optional clipboard history records it like any other copy - or pasted straight over the selection. Both off by default.
- **One-press helpers** on the settings tab: install Ollama, start it, check the connection, and download a model. The recommended ones are `aya-expanse:8b` (~4.7 GB, the default - the best translation of those tested) and `gemma2:9b` (~5 GB). Models under 4 GB failed the Russian and Ukrainian check outright, so `gemma2:2b` (~1.5 GB) is there only for a machine short on space, and it will make mistakes. The model is held in memory by the **Ollama** process, not by CyrFlip itself (the x86 `.NET Framework 4.8` maintenance edition also keeps an idle footprint under 50 MB). In the Microsoft Store build the install button only opens ollama.com - a Store app must not download and run an installer.
- **Worth knowing:** the quality is the local model's; the first translation after a cold start takes a while, because the model has to load; Ollama and a model are a multi-gigabyte download you make once; and of a long selection the first 4000 characters are translated, which the window tells you.

## Quick notes

A small local notepad for the thing you want to keep right now and find again later. **Off by default**; enable it on Settings → **Quick notes**. While it is off CyrFlip neither reads nor creates the notes file, there is no tray entry and no chord is bound. [Quick notes, in the guide.](https://serzhyale.github.io/CyrFlip/guide.html#notes)

- **One gesture:** **Ctrl+Shift+Alt+N** opens the window with a new note and the caret already in the body. You can also open the list from the tray, or save a selection straight from CyrFlip's own context menu.
- **The text stays text.** No Markdown rendering, no syntax colouring, no smart quotes, no tab expansion - the point is that a fragment of code can be pasted back where it came from without a single change. The editor is monospace and does **not** wrap long lines by default, which is a setting.
- **A name is optional.** Most notes never get one; the list shows the first non-empty line instead, and that caption is derived on the way to the screen rather than stored, so changing the first line later spoils nothing.
- **Search is the index.** It looks in the name, the body and every checklist item at once, from the first character typed, and the results keep the standard order rather than an invisible relevance score.
- **Newest first, by creation.** Editing an old note never moves it: the creation date is assigned once and never changes, and the modification date is metadata.
- **Checklists** are the second kind of note: one level of tickable items you can add, rename, reorder and delete. A note can be converted between the two kinds, and CyrFlip says so first when the conversion would lose the tick marks or the exact line endings.
- **Stored locally and encrypted.** An append-only journal in the same folder as the other CyrFlip data, each record protected by Windows DPAPI for your account - title included, not just the body. Nothing goes to the network unless you turn on the sync below, nothing is indexed by Windows Search, and the clipboard history is never turned into notes by itself. It is **not** a secret store: don't keep passwords, production tokens or private keys there.
- **Getting text out:** copy, export one note as `.txt` or `.md`, export every note into a single Markdown file, or **Copy for Google Keep** - the text goes to the clipboard and CyrFlip offers to open Keep, where you paste it. That is the honest limit: Google's Keep API is a Workspace-administrator interface, not something a personal account can use, so CyrFlip does not pretend to synchronize with Keep.
- **Sync with your other devices.** Off by default. **Sync the notes with my other devices** on the quick-notes settings page sends the notes through the exchange server to the other devices of one account you signed in to (see below) - the FastMediaSorter phone Notes included - and brings their changes back. Each note is encrypted on this computer for your own devices; whoever runs the server sees only how many notes there are, their sizes and when they changed. It runs a few seconds after you change a note, when another device changes one, when the notes window opens, and on **Sync now**. A note changed on two devices at the same time is kept twice, the copy from this computer carrying its name in the title; a note deleted on one device stays deleted everywhere; a note too large to sync stays on this computer and says so. Turning it off deletes nothing, here or on the server.

## <img src="site/assets/exchange-mark/exchange-mark-small.svg" width="32" height="32" alt="Exchange server"> Clipboard on the server

An optional module that passes **one thing you copied** - a text, a picture or one file - to your other devices through an **exchange server** that you or someone you trust runs. CyrFlip becomes one more device of your account there; it signs in to an existing account (ask whoever runs the server for an invitation) and does two things: **Send clipboard to server** and **Get clipboard from server**. **Off by default**; enable it on Settings → **Exchange server**. While it is off, CyrFlip opens no connection for it, and its tray items, shortcuts and chords are unavailable. [Clipboard on the server, in the guide.](https://serzhyale.github.io/CyrFlip/guide.html#exchange)

- **Exactly what is on the clipboard.** Send puts what the clipboard holds at that moment on the server - a password you copied a minute ago included. There is no preview, no confirmation and no filter; press it only when you mean it. Nothing is ever sent by itself: no monitoring, no timer, no send at start.
- **The server cannot read it.** The value is encrypted on your computer for your other devices before it leaves; the server keeps only the last value, in its memory, for your account alone. It does see that you are online, which devices you have, and how much is sent and when.
- **One object at a time.** Several files or a folder go as one archive you make first.
- **Get takes the newest.** With several accounts it places the value that is newest by the server's own time. A received text is an ordinary copy, so the clipboard history records it like any other; a received file lands in `Downloads\CyrFlip` (changeable) and never overwrites a file that exists.
- **Standard settings.** Beside an account whose server keeps standard settings, **Save as STANDARD** saves the groups of settings you tick on the page to the server - it replaces the standard saved there - and **Read STANDARD** on your other computer applies them after showing every change. Both ask first; nothing is sent or read by itself, and a later change on one computer stays there. Passwords, folders, addresses, window positions and the display size never leave the computer, and whoever runs the server can read the saved settings.
- **External control.** Run `CyrFlip.exe show --page external-control` on this PC to open or raise the window. Off by default. Your other devices of the same account - FastMediaSorter for Web, or an agent through its own client - can ask this CyrFlip for its state, pause and resume its key combinations, keep the PC awake, open the settings or close it. The Exchange server page holds the switch **Listen to commands from my other devices** and **Open External control**; the External control window holds everything else: whether this PC can be asked now, the requests waiting for your answer, the devices of the account with **No access**, **Ask each time** or **Always allow** for each kind of command, the commands CyrFlip accepts, and the last 20 requests with **Open the full log** (`remote-commands.log`). A request set to ask comes up in a small window on top of the others without taking the focus; **Decline** answers Enter and Escape, and no answer within 60 seconds means it is not run. A request is encrypted on the other device for this PC alone; while the clipboard on the server is on, CyrFlip keeps one connection to each server that carries commands. No command, settings file or other device can turn listening on. An account added before this version signs in again once to take commands. This PC answers the Windows device verbs too - `device status`, the volume, media, keep-awake, brightness, notification and find-me verbs, and the power verbs `device lock`, `device screen-off`, `device sleep`, `device hibernate`, `device restart` and `device shutdown`: their kind starts at **No access** for every device, you grant it per device yourself, and a power action always shows a 15-second countdown that cancels it, force-closing nothing. It can also be asked to open the symbols, quick notes, clipboard history or traffic light window (`symbols show`, `note show`, `clipboard-history show`, `trafficlight show`), switch the layout (`layout switch`), convert a text between layouts or flip its case (`text convert`, `text flip-case`), and take a screenshot with `device screenshot`: one PNG saved in the folder where files from your other devices land, the answer naming only its path. The window works both ways: below the requests, **Devices you can control** lists the devices of your account that accept commands - pick one, **Commands** shows what it answers with a field per argument, **Send** asks first for the kinds that change data, leave this PC or control power, and **Sent commands** keeps the last 20 you sent. Every device is reached through the exchange server.
- **My devices.** Link your devices once and they work together without asking each time: External control → **My devices** → **Add device** shows a QR picture and offers a one-time link file or a 6-digit code. A linked device shares the clipboard and the notes and can run every command CyrFlip accepts without a question, while **Listen to commands from my other devices** is on. **Remove** takes a device out. The **Strict** access mode keeps separate permissions for each device instead. Nothing changes on this PC until you link a device, or until another program on this PC that is already linked adds CyrFlip - CyrFlip then says so and offers **Undo**.
- **Password or pairing code.** Sign in with the account password or with a one-time pairing code issued by another device of the account.
- **Trust before the password.** The sign-in dialog shows the server and its certificate before you type the password and says where the password will go; a self-signed certificate is pinned once you accept its fingerprint, and a different one is then refused. The password is used once and never stored; the device token and the key are protected with Windows DPAPI.
- **Three ways to run it:** the tray menu, a chord (both ship **without** a combination - you choose, and CyrFlip refuses one that another feature holds) and a desktop shortcut or a Jump List task. **Cancel the clipboard transfer** in the tray menu stops one in progress.
- **Explained in the program and on the portal:** the settings page says what the server can and cannot see, in the contract's own words, and links to [About the clipboard on the server](https://serzhyale.github.io/FastMediaSorter_mob_v2/docs/media-exchange-portal/exchange-clipboard.html) and [About the exchange server](https://serzhyale.github.io/FastMediaSorter_mob_v2/docs/media-exchange-portal/exchange-server.html) on the exchange portal.
## Command line

CyrFlip takes commands from scripts, shortcuts and other programs. `cyrflip <command>` (via the `cyrflip.com` console launcher shipped beside `CyrFlip.exe` in the portable ZIP and winget) waits synchronously, prints output and returns the exact exit code without piping or `Start-Process -Wait`, while `CyrFlip.exe` stays a window program that flashes no console when double-clicked. `CyrFlip.exe <command>` is carried to the copy that is already running, which does the work and answers with an exit code. `CyrFlip.exe commands` lists everything that copy accepts (add `--json` for the machine-readable form), `CyrFlip.exe status` says whether it is ready, and the full list - quick notes, clipboard history, the keyboard layout, text conversion, screenshots, the traffic light, the translator, the selection, pressing, ticking and filling in the controls of another program's window (never a password field), checking pictures without looking at them (compare, black or blank, shrink, crop, one sheet of many, find a text, numbered callout badges), checking one window for cut captions, overlapping and unnamed controls, screen facts and a time-limited temporary desktop look - is in [docs/CLI.md](docs/CLI.md). Commands that touch your files, screen, clipboard or the network run only while **Let other programs ask CyrFlip to work with my files, screen, clipboard or the network** is on, on the General page of the settings; it is off by default and only you can turn it on. Sixteen commands that only look - `screenshot full`, `screenshot window`, `window list`, `window wait`, `window read`, `window audit-layout`, `control wait`, the picture checks `picture compare`, `picture info`, `picture shrink`, `picture crop`, `picture sheet`, `picture find-text` and `picture annotate`, `tray list` and `screen list` - are the exception: the process you start does the work itself with your own Windows rights, so they run without that setting and even while CyrFlip is not running; they never read a password field's contents, write nothing but the file you name and send nothing off the PC, and `--clipboard` still needs the setting. [Commands, in the guide.](https://serzhyale.github.io/CyrFlip/guide.html#commands)

## VS Code extension

Inside VS Code the external marker can't track the caret precisely (Monaco draws its own caret).
The companion extension reads the layout CyrFlip publishes and renders the marker **exactly at the
editor caret**.

**How they link up:** CyrFlip writes the current layout code to `%LOCALAPPDATA%\CyrFlip\layout.txt` (for a Microsoft Store install, the apps own per-user folder `%LOCALAPPDATA%\Packages\SZA.CyrFlip_fdk7e19xt9z9j\LocalCache\Local\CyrFlip\layout.txt`, plus a copy under `%ProgramData%\CyrFlip` for older extension versions; the extension reads the newest per-user file, and the app removes the files when it exits)
(see [LayoutPublisher.cs](src/CyrFlip/LayoutPublisher.cs)); the extension watches that file and draws
the language code of whatever layout is active at the caret, plus a status-bar indicator - for any two or more layouts,
whatever the languages. Layouts of one language share their code, and outside the 26 layouts with a shade of their own their colour too:
US and Irish English both show `EN` in the same blue, while British English has a blue of its own. **CyrFlip must be running** for the
marker to appear.

- **Install** - from the VS Code Marketplace: search **"CyrFlip"** (publisher *SerZhyAle*), or
  install the prebuilt `vscode-extension/cyrflip-vscode-<version>.vsix` via
  *Extensions ▸ .. ▸ Install from VSIX..*.
- **Source & docs** - [vscode-extension/](vscode-extension/) (build, package, settings, publishing).

The marker only renders inside code editors; webviews (terminal, search, chat) can't host editor
decorations, so there the mouse-cursor marker and tray icon apply instead.

Step by step: [Install the VS Code extension](https://serzhyale.github.io/CyrFlip/guide.html#editor) in the guide.

## Requirements

- **x64 mainline (`CyrFlip.exe`):** Windows 10/11 (x64); self-contained `.NET 10` WPF application with nothing extra to install.
- **32-bit maintenance edition (`CyrFlip_x86.exe`):** Windows 10/11 (x86); `.NET Framework 4.8` (preinstalled on Windows 10/11 - no extra runtime to install).

## Build & run

```powershell
dotnet build CyrFlip.sln -c Release
dotnet publish src\CyrFlip.Modern\CyrFlip.Modern.csproj -c Release -r win-x64
```

Or run the local build script (stages both editions) and tests:

```powershell
.\build.ps1
dotnet test CyrFlip.sln
```

## Configuration

All settings are stored in the Windows Registry (`HKCU\Software\CyrFlip`) and are changed through Settings - no config file to edit.

| Setting | Default | What it does |
| --- | --- | --- |
| Conversion table | one EN ⇄ RU row on `Ctrl+Shift+F12` | Every chord that converts text between layouts. The first row is created on the first run and can be edited or deleted like any other; add as many pairs as you like |
| Case hotkey | `Ctrl+Shift+F11` | Inverts the case of the selection - the "I left CapsLock on" fix |
| Clipboard hotkey | `Ctrl+Shift+F10` | Shows or hides the clipboard manager strip |
| Hotkey switches | on | A master switch in Settings → Hotkeys, plus a toggle beside each chord on the page of its feature (fix-CapsLock on Text correction, clipboard on Clipboard); each conversion row carries its own switch |
| Yield hotkeys to remote desktop | off | While a remote-desktop client (mstsc/msrdc) is focused, CyrFlip lets the chord pass to the remote session, so a CyrFlip running there handles it - avoids the double-instance clash on both ends of an RDP connection |
| Commands from other programs | off | Lets scripts, shortcuts and other programs ask CyrFlip to work with your files, screen, clipboard or the network (General page); commands that touch none of those always work - see [Command line](#command-line) |
| Cursor indicator | off | Replaces the system I-beam with a layout-branded cursor |
| Caret overlay | on | Shows the layout marker next to the blinking text caret |
| Caret dot style | off | Coloured dot instead of the layout letters in the overlay |
| Change the layout after converting text | on (new installs) | After a conversion, also switches the active window to the layout the text now reads in, so you can keep typing straight away |
| Synchronize CapsLock after the case fix | on (new installs) | After a case fix, also sets the physical CapsLock key to match the corrected text - off when it ends in a small letter, on when it ends in a capital - so the next keystrokes match |
| Fix last typed word when nothing is selected | off | Opt-in fallback for layout and case-fix hotkeys: selects and converts the last word before the cursor, back to the previous space, when no text is selected (manual selection still wins; terminals, read-only fields, and trailing spaces/punctuation are skipped) |
| Interface language | OS language | 13 languages; falls back to English when Windows runs in a language CyrFlip has no translation for |
| Theme | same as Windows | Light, dark, or following Windows' own light/dark setting - live, no restart. Every CyrFlip window, dialog and menu follows it; a Windows contrast theme always wins over it. The layout marker does not change with the theme (its colour names the layout), and the balloon tips and the file dialogs are drawn by Windows itself |
| Keep awake / keep the screen on | off | Stop Windows sleeping or blanking the screen on idle. Both are remembered: leave one on and it keeps the machine awake after a restart too - CyrFlip will not watch your battery for you |
| Clipboard history | off | Encrypted local text history; toggle it from the tray or Settings |
| Show clipboard manager window | on | Remembers whether the manager window is open - close it and it stays closed on the next launch, while history keeps capturing in the background |
| Quick launch | off | The scenario launcher: tray submenu, per-scenario hotkeys and taskbar Jump List tasks. Scenarios live in `%APPDATA%\CyrFlip\Scenarios` (one XML each) and survive the switch being turned off |
| Translation | off | The local translator. Holds the table of directions with their own chords (the first row gets `Ctrl+Shift+F8`), the Ollama address (`http://localhost:11434` by default) and model (`aya-expanse:8b`), and whether the result is copied to the clipboard or pasted over the selection (both off). A row can target any language Windows knows; what the model actually handles is a question for the model, and the editor links to its page. Ollama itself is installed separately |
| Context menu | off | CyrFlip's own menu over the selection, opened by a mouse chord (`Ctrl+RightClick` by default; the right button always needs a modifier, or every context menu in Windows would be swallowed). While off, no mouse hook is installed |
| Symbols window | off | The palette of rare characters: search by name, keyword or Unicode code, a click copies the character to the clipboard; an optional filter hides symbols your installed layouts can type; its own hotkey. The window opens from the tray or the text context menu |
| Quick notes | off | The local notepad: its chord (`Ctrl+Shift+Alt+N`), whether the editor wraps long lines (off) and shows line numbers (off), the sync with your other devices (off) and its account, and the window's size and position. The notes themselves live in `quick-notes.log` beside the other CyrFlip data, one DPAPI-encrypted record per operation; the file is never created while the feature is off, and never collected by "Send logs to the author". With the sync on, `quick-notes-sync.json` beside it holds only each note's identifier and its revision on the server - no title, no text - and is never collected either |

Settings → **Windows languages** writes **Windows'** own settings rather than CyrFlip's: the installed keyboard layouts (`HKCU\Keyboard Layout\Preload` plus the modern user-profile store), the cycle chord and the per-language switch shortcuts (`HKCU\Control Panel\Input Method\Hot Keys`). Each of the two sections snapshots your pre-CyrFlip state once and can restore it.

A legacy `config.json` (next to the exe or in `%APPDATA%\CyrFlip\`) is migrated to the registry automatically on first run.

## Known issues

- **The caret marker doesn't appear in some apps.** CyrFlip locates the text caret via the Windows system caret or UI Automation. A few apps keep their caret a closely guarded secret and expose neither - chiefly **console/terminal windows** (Command Prompt, PowerShell, Windows Terminal) and the occasional app with custom-drawn text and weak UI Automation support. There the caret marker bows out gracefully; the tray icon and mouse-cursor marker still show the layout. And in some editors (e.g. VS Code and other Monaco-based ones), UI Automation reports the caret position imprecisely, so the marker may appear toward the edge of the input rather than exactly at the caret - for VS Code, use the [companion extension](vscode-extension/), which places it exactly at the editor caret.
- **The mouse text cursor (I-beam) can stay changed after a force-kill.** CyrFlip replaces the system I-beam globally and politely restores it on exit. If the process is killed hard (e.g. *End task* in Task Manager), it never gets to say goodbye, so Windows keeps the fancy cursor until you run CyrFlip again or sign out and back in.
- **IME and dead-key input.** A conversion profile changes characters Windows can resolve to one physical key. Composed/dead-key output and already composed IME text (such as Chinese Pinyin) are ambiguous and are left unchanged; the target layout still switches after a successful conversion.
- **Two layouts of one language share a code.** The indicator shows the language, not the variant, so US and Dvorak both read `EN`, and the standard Russian layout and Russian Typewriter both read `RU`. The **Windows languages** tab shows the exact KLID of each installed layout, which is what conversion profiles bind to.
- **Some Windows-language changes need a sign-out.** Installing, reordering or removing a layout, and the per-language shortcuts, are applied to the live session immediately, but Windows occasionally only settles them after signing out and back in. The Microsoft Store build additionally runs in a container, so Windows may redirect those registry writes into the package - the tab warns about this and links to the Windows settings.

## Reporting a problem

Try [Troubleshooting](https://serzhyale.github.io/CyrFlip/guide.html#support) in the guide first - most of what goes wrong has a fix there.

**Settings → About → Send logs to the author..** packs CyrFlip's own diagnostic logs
(`launcher.log`, `context-menu.log`, `translate.log`, the caret diagnostics, `layout.txt`) plus a
configuration report into one ZIP under `reports`, next to the layout file, and opens a message to
[sza@ukr.net](mailto:sza@ukr.net) with that archive attached.

- **You send it.** CyrFlip opens no network connection of its own; the transport is your own mail
  program, and the Send button is yours. Nothing happens without the button being pressed.
- **Clipboard history is never in the archive.** Before anything is sent you get the file list, the
  sizes and the archive's path, and can open the folder to read it - that, not a row of checkboxes,
  is the consent step. The logs do contain file paths; the usual ones no longer carry your Windows
  account name, but one in an unusual shape still can.
- **If your mail client can't take an attachment from a link** - webmail and the new Outlook can't,
  because `mailto:` has no attachment field at all - CyrFlip opens the message anyway and selects the
  archive in Explorer so you can drag it in. Classic Outlook and Thunderbird attach it directly.
- The archive stays on your disk either way; the five newest are kept and older ones removed.

An issue on [GitHub](https://github.com/SerZhyAle/CyrFlip/issues) works just as well - attach the same
archive there if the problem is not obvious from the description.

## Windows or antivirus warnings

Windows SmartScreen ("Windows protected your PC") or an antivirus may stop `CyrFlip.exe` from the ZIP. The full answer - what the warning is, why it appears, exactly what to click, and what CyrFlip never does - is on **[Why Windows or an antivirus may warn](https://serzhyale.github.io/CyrFlip/trust.html)**. In short:

- **It is unsigned, and that was a choice.** A code-signing certificate costs money every year; CyrFlip is free and made by one developer, so the GitHub ZIP is not signed. **winget installs that same unsigned ZIP.** Only the **Microsoft Store** build is signed (by Microsoft) and does not meet SmartScreen. SmartScreen reputation grows with downloads, so the warning fades for a build over time.
- **Behaviour heuristics are a second reason, and signing would not cure them.** Some engines - notably **Avast / AVG**, as `IDP.Generic` (Behavior Shield) - flag it because a layout indicator does exactly what they watch for: a global keyboard hook (`WH_KEYBOARD_LL`), synthesized keystrokes (`SendInput`), clipboard access, a system I-beam cursor swap. CyrFlip is open source - read what it does in [src/CyrFlip/](src/CyrFlip/). Static scanners agreed on an earlier build - [0/71 on VirusTotal](https://www.virustotal.com/gui/file/faa7534b168147a00854227c0787fbe0847d47ae82a70ab13327159b5b026dbc/detection) - but that report covers that one file only; scan your own download to check the build you have.
- **Unpack the ZIP to a permanent folder** such as `%LOCALAPPDATA%\Programs\CyrFlip\` and run it from there, never from inside the archive or `%TEMP%` - a temporary extraction path is itself a reputation flag.
- **Report a false positive** so the vendor clears the file: [Avast form](https://www.avast.com/false-positive-file-form.php) · [AVG form](https://www.avg.com/en-ww/report-false-positive). Check the SHA-256 against the `.sha256` published beside each release.

## FAQ

- **Is it a keylogger?** No. The keyboard hook looks at each key only to see whether it is one of your chords; nothing is recorded, nothing is sent to the developer, and there is no telemetry. The only text CyrFlip keeps is what you switch on yourself - the clipboard history and the quick notes (both off by default, both encrypted with Windows DPAPI). Two optional features send something, both off by default and only when you press a button: the translator (the selected text, to the Ollama address you set - by default a program on your own computer) and the clipboard on the server (what is on the clipboard, encrypted for your own devices, to the exchange server you signed in to). The [privacy policy](https://serzhyale.github.io/CyrFlip/privacy.html) is published in all 13 interface languages.
- **Does it switch the layout by itself?** No, and on purpose. It acts only on your chord, so it cannot misfire in an IDE, a terminal, a game or a password field, and there is no exclusion list to maintain. The one automatic thing is the indicator, which only shows the layout.
- **Why does the translator need Ollama?** It does not, unless you turn the translator on. It is off by default and, while it is off, CyrFlip opens no network socket. When on, CyrFlip hands the selected text to [Ollama](https://ollama.com) running on your own computer and the **model** translates it - CyrFlip sends the text, it does not translate, and it makes no promise about which languages a given model handles. No account, no key, nothing goes to the developer or to a cloud service.
- **Why does Windows warn about the ZIP?** See [Windows or antivirus warnings](#windows-or-antivirus-warnings). The Microsoft Store build avoids it.

## Author

**SerZhyAle** - [sza.od.ua](https://sza.od.ua) (more tools by the author) · [sza@ukr.net](mailto:sza@ukr.net)

## License

MIT - see [LICENSE](LICENSE).





<!-- S0075 -->
Help is available offline. Press F1 in a CyrFlip window or use its help button. [Help](https://serzhyale.github.io/CyrFlip/help/en/index.html).
<!-- /S0075 -->
