CyrFlip long-run soak test - portable ZIP
==========================================

Leave this running for hours on any Windows 10/11 64-bit machine, then read
the report it leaves behind. Run it again after a fix and compare the two
reports: that is how you measure whether the fix worked.

Contents
--------
  Start-LongRun.ps1          one entry point: starts the app, watches it, writes the report
  app/CyrFlip.exe            the x64 self-contained app under test (no install needed)
  app/cyrflip.com            console companion (when the staged build ships one)
  scripts/uitest/            the watch (Test-LongRun.ps1), its runner and helpers
  scripts/checks/            the shared verdict helper (CheckVerdict.psm1)

Quick start
-----------
1. Copy this whole folder to the test machine and open PowerShell there.
2. Run (defaults: 240 minutes, one sample every 30 seconds):

     pwsh -NoProfile -ExecutionPolicy Bypass -File Start-LongRun.ps1

   Shorter smoke run first, to prove the harness works here:

     pwsh -NoProfile -ExecutionPolicy Bypass -File Start-LongRun.ps1 -DurationMinutes 2 -SampleSeconds 10 -SkipHookCheck

3. Leave the machine alone while it runs. Each cycle switches the layout of
   its own throwaway window and nudges the mouse by one pixel, so the
   machine is exercised but your own windows are never touched.
4. At the end read report-<stamp>.md next to the runner, plus the verdict
   line printed on the last line of the output.

Useful options (pwsh -File Start-LongRun.ps1 -<name> <value>)
------------------------------------------------------------
  -DurationMinutes 240   how long to watch (use 2 for the smoke run above)
  -SampleSeconds 30      sampling period (use 10 for the smoke run)
  -SkipHookCheck         skip the manual hook-liveness step at the end
  -HookCheckTimeoutSeconds 30   how long to wait for the chord press
  -GdiGrowthLimit 200 -UserGrowthLimit 200   handle-growth FAIL thresholds
  -SettingsToggles 0     extra settings-refresh scene (needs the scenario
                         launcher on); 0 skips it

The hook-liveness check (both paths)
------------------------------------
CyrFlip ignores injected keystrokes by design, so no script can prove the
keyboard hook is alive. By default the run ends by asking YOU to press the
clipboard-history chord (default Ctrl+Shift+F10) within the timeout: a window
reacting means the hook survived the whole run. On a machine nobody sits at,
pass -SkipHookCheck instead; the report then records the check as skipped.

Reading the report
------------------
report-<stamp>.md states, for the matching longrun-<stamp>.csv beside it:
  * GDI and USER handle growth (second sample to last) vs their limits
  * private bytes at start and end (reported only, never judged: the
    clipboard history is unbounded by design, so growth is expected)
  * whether the process survived the whole run
  * PASS or FAIL against the limits above

Re-running after a fix
----------------------
Every run writes a fresh timestamped pair (longrun-<stamp>.csv and
report-<stamp>.md), so runs never overwrite each other: just run again and
diff the two reports. Same machine, same -DurationMinutes and
-SampleSeconds, and the GDI/USER growth numbers are directly comparable.

Notes
-----
  * Needs no repository checkout and no .NET install on the test machine.
  * Do not rename or move files inside this folder: the runner resolves the
    watch and the app by their relative paths.
  * The 2-minute smoke run above is the self-test of this package.
