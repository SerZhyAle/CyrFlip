# Publishing a Windows desktop app to the Microsoft Store (MSIX) - reusable playbook

A step-by-step, reusable guide distilled from publishing **CyrFlip**. For a second product,
work top to bottom: copy the scripts, swap the app-specific values, reuse the text templates.

## Why this path (Path A: MSIX)

- **Developer account is free** (individuals since late 2025, companies since May 2026).
- **Microsoft re-signs the MSIX during certification** - you do **not** need to buy a code-signing
  certificate. (The alternative "unpackaged exe/MSI" path *does* require a paid cert chaining to a
  Microsoft-trusted root.)
- A Store-signed, Store-distributed build also defuses antivirus heuristic false positives
  (e.g. Avast/AVG `IDP.Generic`) better than anything else.

---

## Phase 1 - Make the app MSIX-ready (code)

MSIX runs a desktop app in a light container with **file/registry virtualization**. The same exe
ships packaged and unpackaged, so detect which at runtime and branch where it matters.

| Concern | Why it breaks under MSIX | Fix (CyrFlip reference) |
| --- | --- | --- |
| "Am I packaged?" | need to branch behaviour | `GetCurrentPackageFullName` → `src/CyrFlip/PackageInfo.cs` |
| Autostart | a packaged `HKCU\..\Run` write is **virtualized and ignored** at sign-in | declare a manifest `windows.startupTask`; the checkbox opens `ms-settings:startupapps` and **reads** the task state from `..\AppModel\SystemAppData\<PFN>\<TaskId>\State` so it isn't stuck on "off" (`Autostart.cs`, `PackageInfo.FamilyName`) |
| Files read by *other* processes | `%LOCALAPPDATA%` is redirected into the package container | write to `%ProgramData%` when packaged (`LayoutPublisher.cs`); have the reader check both paths |

**Rule of thumb:** anything that writes to `%LOCALAPPDATA%` / `HKCU` and must be visible outside the
process (or survive across the real logon) needs an MSIX-aware path.

`runFullTrust` (declared in the manifest) keeps every Win32 API working - global hooks, `SendInput`,
clipboard, `SetSystemCursor`, etc. - so the desktop app behaves exactly as unpackaged.

---

## Phase 2 - Packaging artifacts

| File | Role |
| --- | --- |
| `publishing/msix/AppxManifest.xml` | Package manifest: Identity placeholders, `runFullTrust`, `startupTask`, visual assets. |
| `publishing/msix/identity.json` | The Store identity (name, publisher, display name, Store ID, package family name) - read first by the build script, which stops without it. |
| `publishing/msix/build-msix.ps1` | build → version remap → stage payload → generate logos → fill manifest → `makeappx pack` → optional self-sign. |
| `publishing/msix/README.md` | Build/submit instructions. |

**Version gotcha (important):** the Store requires a 4-part version with the **revision = 0**
(`Major.Minor.Build.0`), and each part ≤ 65535. The build script remaps the app's `YY.M.D.HHmm`
stamp to `YY.(M*100+D).HHmm.0` - monotonic over time and unique per minute.

Tooling needed: the Windows SDK (provides `makeappx.exe` + `signtool.exe`):
```powershell
winget install Microsoft.WindowsSDK.10.0.26100
```

---

## Phase 3 - Verify locally before uploading

```powershell
.\publishing\msix\build-msix.ps1 -SelfSign
# prints two commands: Import-Certificate (run as admin) + Add-AppxPackage
```
Pitfalls hit in practice:
- `Square310x310Logo` requires a paired `Wide310x150Logo` - drop the large tile if you don't have a
  wide one.
- `Add-AppxPackage` **installs but does not launch** - start it from the Start menu, or
  `explorer.exe "shell:AppsFolder\<PackageFamilyName>!<AppId>"`.
- A path-independent single-instance mutex makes the packaged copy exit if a dev copy is already
  running. Close the dev copy when testing the package.

---

## Phase 4 - Partner Center: account + identity

1. **Account settings → Programs → Windows → Get started** (NOT "Windows Desktop Applications" - that
   one is telemetry for EV-signed Win32 apps). Registration is free (choose **Individual**).
2. **Create a new product → MSIX or PWA app** → reserve the app name.
3. **Product ▸ Product identity** → copy three values into `publishing/msix/identity.json`:
   - `Package/Identity/Name` → `IdentityName`
   - `Package/Identity/Publisher` (e.g. `CN=..`) → `Publisher`
   - `Package/Properties/PublisherDisplayName` → `PublisherDisplayName`

   Beside them the file carries the product's `StoreId` and `PackageFamilyName`.
4. Build the Store package (no `-SelfSign`) - the script reads the identity from that file - and upload
   the **unsigned** `.msix`:
   ```powershell
   .\publishing\msix\build-msix.ps1 -ReleaseZip <the tag's release ZIP> -Version <YY.M.D.HHmm>
   ```

---

## Phase 5 - Listing materials

| Item | Requirement / gotcha | How CyrFlip did it |
| --- | --- | --- |
| **Privacy policy** | Required when the app touches keyboard/clipboard/personal data | `site/privacy.html` on GitHub Pages → URL (text variant also accepted) |
| **Screenshots** | At least 1, PNG **≥ 1366×768** | `scripts/store/make-screenshot.ps1` composes a promo image from brand assets |
| **Store logos** | Optional (Store falls back to package logos), but Box art improves the page | `dotnet run --project tools/IconGen -- store` → branded Box art + tile icons + 9:16 poster |
| **Description** | Required | see template below |
| **Product features** | Bullet list, each ≤ 200 chars | see template below |
| **Pricing** | "Free" = pick it in the **Retail price** dropdown (base price) | - |
| **runFullTrust justification** | Required for every desktop MSIX; **has a ~1000-char limit** | see template below (long + short) |
| **Age rating** | Short questionnaire | fill it in |

---

## Phase 6 - Submit → certification (~ a few business days)

A global keyboard hook + clipboard can draw extra review (looks like a keylogger). The runFullTrust
justification + a clear description pre-empt most questions.

---

## Phase 7 - Publishing an update (existing app)

The identity is fixed once the app is reserved, so an update is just a new submission:

1. Rebuild the package - the **same** identity is read from `publishing/msix/identity.json`, and the build's
   read-back fails when the packed archive differs from it. The version remap (`YY.(M*100+D).HHmm.0`) is monotonic, so the new package is automatically newer
   - no manual bump. Verify it exceeds the currently published version.
2. Partner Center ▸ **Create new submission** ▸ replace the package ▸ refresh the listing(s) ▸ submit.
3. **Localized listings**: all 13 live in `publishing/msix/store-listing-export.csv`, the source of truth, and go
   in through *Store listings ▸ Import* (see `publishing/msix/README.md` for the export-then-merge cycle and the
   import-folder trap). A language must exist on the submission first: *Manage additional languages* ▸
   add the locale, or its CSV column is dropped without a word. Pasting by hand is the fallback only -
   `publishing/msix/store-listings.md` and `publishing/store/listing-*.txt` hold EN/RU/UK for that case and are **generated**
   from the CSV by `publishing/msix/render-listing-mirrors.ps1`, so never edit the copy in them. A listing
   language is independent of the package's `<Resource Language>` set, so an English-UI app can still
   have a Russian product page.

> **The Store machine channel (`msstore`):** it needs a service principal - a Microsoft Entra
> application with the Manager (Windows) role in Partner Center - because the interactive
> `msstore reconfigure` **fails on an individual developer account** ("Error while retrieving
> Organization"). Read-only calls work (`msstore apps list`, `msstore submission status <Store ID>`,
> `msstore submission get <Store ID>`); no write call has ever been made through it, and the
> Partner Center web submission stays the way a submission is created, uploaded and sent. The release
> preflight reads the live state through it once, before the tag (shared canon script, one
> `submission get`, a refusal stops the release, an unavailable channel prints that the Store step is
> manual). What may be run, the credential rules, the preflight and the output traps are in
> [publishing/msix/README.md](publishing/msix/README.md).

---

## Reuse checklist for the next product

1. Copy **`publishing/msix/`** → edit `AppxManifest.xml` (`DisplayName`, `Description`, `Application Id`) and the
   `publishing/msix/identity.json` (the identity the build script reads).
2. Copy **`scripts/store/make-screenshot.ps1`** and the **store branch of `scripts/IconGen`** → point at the
   new app's assets.
3. Copy **`site/privacy.html`** → rewrite the "what the app accesses" section for the new product.
4. If it's also a tray/desktop app, reuse the **code patterns**: `PackageInfo`, `startupTask` instead of
   `HKCU\Run`, `%ProgramData%` instead of `%LOCALAPPDATA%` for externally-read files.
5. Rewrite the **text templates** below for the new product (same structure).
6. The **Partner Center account already exists** - just "Create a new product" + new identity.

Not needed again: account registration, buying a certificate (Store signs), re-learning the
version/virtualization pitfalls (already encoded in the scripts).

---

## Text templates (rewrite per product)

### Description
```
<App> is a tiny Windows app that <one-sentence value prop>.

<2-4 sentences on the main feature(s) and how to use them.>

It runs in the system tray, uses little memory, and needs nothing extra installed on Windows 10/11.

Note: <App> uses <list any sensitive access, e.g. a keyboard hook / clipboard> only to <purpose>. It does not log keystrokes, collect data, or use the network. It is open source: <repo URL>
```

### Product features (one per line, ≤200 chars each)
```
<feature 1 - the headline capability>
<feature 2>
<feature 3>
Configurable global hotkey (if any)
Runs quietly in the tray, low memory, nothing extra to install
Open source - no telemetry, no network, no data collection
```

### runFullTrust justification (keep under ~1000 chars)
```
<App> is a full-trust Win32 desktop app (<framework>), not a UWP app, so runFullTrust is required to run as a normal desktop process and to call the Win32 APIs its core features depend on:
- <API/capability 1>: <why>. <privacy reassurance if it touches keyboard/clipboard>.
- <API/capability 2>: <why>.
These APIs are available only to full-trust desktop apps. The app runs entirely locally, makes no network connections, and collects no user data. Open source: <repo URL>
```

### Privacy policy (host as a page; key points)
```
<App> does not collect, store, log, or transmit any personal data. It runs entirely on your device,
has no servers, makes no network requests, and contains no telemetry/analytics/ads/accounts.

What it accesses and why: <list each sensitive access and its sole purpose>.
Local files it writes: <list, note they never leave the device>.
Data sharing: none. Children: no data collected. Open source: <repo URL>. Contact: <email>.
```

---

_Generated while publishing CyrFlip. See `publishing/msix/README.md` for the packaging detail and `site/privacy.html`
for the live privacy-policy page._
