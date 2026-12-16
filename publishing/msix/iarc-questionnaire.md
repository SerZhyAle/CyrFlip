# IARC Age-Rating Questionnaire Record - CyrFlip

Sanitized factual record of the International Age Rating Coalition (IARC) questionnaire answers for **CyrFlip** (`SZA.CyrFlip`, Store ID `9NB4W41NGQJ4`), satisfying `WINDOWS-STORE` 0.7 rule 18. This file contains no account identifiers, credentials, or secrets.

## 1. Product Profile

- **Product name:** CyrFlip
- **Category:** Utility / tray toolkit for keyboard and desktop (Windows 10/11)
- **Store Identity:** `SZA.CyrFlip` (`publishing/msix/identity.json`)
- **Privacy policy:** `site/privacy.html` (`https://serzhyale.github.io/CyrFlip/privacy.html`, all 13 locales)
- **Listing copy:** `publishing/msix/store-listings.md` / `publishing/msix/store-listing-export.csv`

## 2. Questionnaire Answers

| Section / Question | Answer | Basis (matches `site/privacy.html` and `publishing/msix/store-listings.md`) |
| --- | --- | --- |
| App category | Utility / Productivity / Tools | Keyboard layout indicator, text layout/case conversion, screen-region capture, optional local utilities. |
| Violence, blood, gore, weapons | No | Pure desktop utility; ships no violent imagery or themes. |
| Sexual content, nudity | No | None. |
| Language (profanity, crude humor) | No | Technical UI strings in 13 languages only. |
| Controlled substances (alcohol, tobacco, drugs) | No | None. |
| Gambling or simulated gambling | No | None. |
| Fear / horror | No | None. |
| User-to-user interaction / open chat / public content sharing | No | No public chat, no social feed, no third-party content discovery. The optional exchange-server clipboard and external-control features are **off by default** and communicate only between the user's own signed-in devices through their chosen exchange server, with client-side encryption. |
| Uncurated third-party web / media browsing | No | CyrFlip is not a browser or media catalog; optional Quick launch runs only user-configured local programs, scripts, or commands. |
| Shares personal information with third parties | No | Zero telemetry, zero analytics, zero advertising, zero developer servers (`site/privacy.html`). Optional local translator defaults to `http://localhost:11434` (local Ollama); sending text to another server requires explicit user configuration and consent. |
| Shares user's physical location | No | No geolocation access. |
| Allows users to purchase digital goods (in-app purchases) | No | Free, open-source software; no IAP, no subscriptions, no ads. |
| Unrestricted internet access / browser | No | No embedded browser. |

## 3. Expected Rating & Coverage Guard

- **Expected rating:** Everyone / PEGI 3 / USK 0 / IARC 3+ (all ages).
- **Coverage regression guard (`WINDOWS-STORE` rule 18, `RELEASE_AND_DISTRIBUTION` section 3):** A stricter age rating than the last shipped submission is a reach regression and must be reviewed before releasing. Never copy another product's `IarcRatingId`.

## 4. `IarcRatingId` Lookup (Partner Center, manual)

`publishing/msix/identity.json` intentionally holds no `IarcRatingId` until the owner records it from Partner Center. To verify or record the live rating certificate ID without storing any account secret:

1. Open **Microsoft Partner Center** -> **Apps and games** -> **CyrFlip** (`9NB4W41NGQJ4`).
2. Open the current submission -> **Age ratings**.
3. Confirm the questionnaire answers match Section 2 above and that the resulting rating is **3+ / Everyone** (no reach regression).
4. Copy the public **IARC Rating ID** (certificate GUID/string) if needed for submission notes or future `identity.json` pinning. Do **not** paste Partner Center account IDs, tenant IDs, or bearer tokens into the repository.
