# Changelog

## 26.1228.1512

- Fixed: a read stuck on a clipboard owner that does not answer no longer makes every later call of the process wait 2 seconds and fail (`CYRFLP-0626`). Waiting for another session of the process and for `OpenClipboard` now share the one budget of 12 x 15 ms; `SessionWaitMs` is that budget (180, was 2000). The attempts are paced from the start, so the coarse Windows timer no longer stretches the budget past 300 ms.
- A session that is waiting for the owner and is at least 5 seconds old (`StuckReadMs`, `CLIPBOARD-GUARD` item N) gives the clipboard up to the next call. Its later reads fail, its writes answer false, its close does nothing, and a handle that arrives late is not touched. A session that is not waiting for the owner is never taken.
- Added `IClipboardSessionState.SessionLost`. `ClipboardBackupEngine.Capture` refuses (`Unreadable`, nothing restorable) when its session was taken; a program with a backup of its own over `Win32Clipboard.Reader` has to ask too, before `Close`.
- A nested open on the same thread joins its session; only the outer close closes the clipboard.
- Limit of Windows, not of the library: a write over an owner that does not answer waits about 5 seconds inside `EmptyClipboard` and then succeeds. A program that writes from its UI thread sees that wait.

## 26.1228.0110

- Initial standalone `Sza.ClipboardGuard` library multi-targeting `net48`, `net8.0-windows`, and `net10.0-windows` with zero external runtime dependencies and zero host references.
- Implemented direct pump-free Win32 clipboard access with in-process `Monitor.TryEnter` serialization, bounded `12 x 15 ms` `OpenClipboard` retry, and unconditional `CloseClipboard`.
- Implemented single-pass multi-format atomic backup and restore (`CF_UNICODETEXT`, `CF_DIB`, `CF_HDROP`, companions, and privacy markers), refusal on unreadable backup, and in-open restore decision (`Restore`, `Unchanged`, `TakenOver`, `NothingToRestore`) per `CLIPBOARD-GUARD` 0.12 section 7 items D and J.
- Implemented privacy marker writers and readers (`ShouldSkip`, unreadable DWORD = 0, never reading text when skipped) and single-pass received writers per section 7 item I and section 8 item Q.
- Implemented exchange read-order reader (`CF_HDROP`, else `PNG`/`CF_DIBV5`/`CF_DIB`, else `CF_UNICODETEXT`; first present kind is final) with a pure-managed `IClipboardImageCodec` per section 8 and section 9 item S.
- Added privacy-safe `ClipboardLogHelper.SizeClass` logging helper (`xs`, `s`, `m`, `l`, `xl`) and typed `ClipboardFailureReason` / `ClipboardOperationResult` outcome mapping.
