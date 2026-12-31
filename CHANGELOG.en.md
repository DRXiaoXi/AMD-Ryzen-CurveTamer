# CurveTamer changelog

Browse [earlier releases, development logs and commits](HISTORY.md) for the desktop, calculation service and compute node.

## 1.0.1 2026-12-31

- Add AMD Ryzen 8000HX profiles for the 8945HX, 8940HX, 8840HX and 8745HX. Fix the single-CCD fallback and missing standard FMax that blocked automatic calculation on the 8945HX. With all 16 cores active, CCD0 covers cores 0–7 and CCD1 covers cores 8–15. Standard FMax is 5425 MHz.
- Use capsule switches (ToggleSwitch) for key controls in both main views and the dual-CCD scheduler. Scheduling and Start in Tray at Sign-in now sit side by side at the top. Wider rule labels show longer process names and binding modes.
- Confirm removal of recognized old startup tasks without losing saved CO/FMax settings. Lightweight GitHub update checks let you skip a version and open GitHub or the Quark Drive mirror in your browser.

## 1.0　2026-12-31

CurveTamer v1.0 builds on Terry577’s AMD Ryzen CurveAlign v1.0.1.

- Scan FMax in 25 MHz steps and compare voltage cost against clock gains across CCDs. Exclude limited or saturated samples.
- Add laptop CO floor presets (−20 by default, −30 and −40 optional), voltage floor checks and a compact status view.
- Add per-game dual-CCD scheduling, tray controls and optional startup at sign-in.
- When opening Apply Results, confirm removal of a recognized startup task from a previous installation. For a dual-CCD tray sign-in conflict, select “Remove Old Task” and confirm. Unrecognized tasks and saved CO/FMax values are preserved.
- Check GitHub for updates manually, turn off startup checks or skip a version in Settings. GitHub and the Quark Drive mirror open in your browser. The app never downloads installers.
- The Inno Setup 6 wizard follows the Windows display language (Simplified Chinese or English), adds branded artwork, a destination picker and optional documentation shortcuts. Check Windows, .NET 10 Desktop Runtime and PawnIO, open dependency download pages and recheck prerequisites.
- Uninstall keeps settings, history and backups by default. Only explicit confirmation during interactive uninstall removes `%ProgramData%\CurveAlign\Local`.
- New CMD and PowerShell wrappers build installers from a portable ZIP or an extracted folder. Portable and corresponding source archives remain available.

## Upstream CurveAlign 1.0.1 2026-12-23

- Adopt **AMD Ryzen CurveAlign** throughout the app. The executable is now `AMD-Ryzen-CurveAlign.exe`. The Windows ZIP, source ZIP and checksum files share the same prefix.
- Keep local settings, history and report formats. Startup tasks and snapshots are checked against the full executable path. If you use startup apply, disable it in the old app before upgrading and enable it again when ready. See the [upgrade guide](docs/Guide.en.md).
- Add startup path tests and exercise both languages using sample data in the packaged Windows executable.

## 1.0.0　2026-12-21

- Retain per-core calculations, pre-write checks, recovery and local history from local.5. See [verification notes](docs/Verification.en.md) for hardware coverage.
- Ship the unsigned Windows x64 ZIP with matching source and SHA-256 checksums. Add optional Windows signing and verification tools for maintainers.

## 1.0.0-local.5　2026-12-20

- Check live values before applying offsets, FMax, combined presets or startup settings. Stop before writing if values have changed. Recheck offsets after setting or restoring FMax in a combined configuration.
- Revert the last-applied cache if the linked startup snapshot fails to save. If a workload stop cannot be confirmed, keep the recovery marker without repeating an already verified write to the same target.
- Fix the missing English changelog in Settings. Verify both embedded changelogs against the source during packaging.
- Exercise recovery and bilingual WPF views in Windows CI. Refresh the preview screenshots and document the hardware tests, builds and release checks.

## 1.0.0-local.4　2026-12-20

### Controlled Windows tests

- Fix intermittent telemetry timeouts when switching to the logical processor running a pinned boost probe. Raise scheduling priority only for a synchronous snapshot and restore it on exit. Keep the original acquisition deadline and workload.
- Restore the original checkup protocol. Temperature informs trends, headroom and reports without stopping the workload. Keep the helper's allocation check and remove the extra memory preflight.
- Anchor the helper's 500 ms heartbeat to elapsed run time to prevent cumulative polling drift. Skip missed periods and keep the existing workload and stability criteria.
- Restore the original FMax policy and remove the extra option. Valid results target catalog FMax. Cancellation, failure and invalid results target pre-run FMax.
- Check combined Arca restoration with a separate process. Bound retries on cancellation and failed restoration. Support rollback to existing positive CO after a preset save error while continuing to reject positive targets.
- Explain how to export a saved session again after report I/O errors.

### Windows read-only testing

- Use PawnIO for Arca CPU access. Remove the InpOut DLL that could install an automatic kernel service during detection. Reject driver payloads during packaging and extraction. Leave existing services under administrator control.
- Separate catalog FMax from the detection snapshot in compact view. Correct the AM5 label on Granite Ridge desktops without changing the underlying package ID or tuning parameters.
- Show the Windows processor inventory and a specific missing PawnIO message. Disable Start until hardware, sensor and automatic topology checks pass. Record blocking preflight codes locally.
- Wait for checkup windows to close between captures. Use isolated fixture preferences and cover both languages, history, backup and the three licensing documents.
- Keep result rows and progress visible in the minimum detailed layout. Adjust English labels and initial sizes on small desktops.
- Reject reparse points for applied and startup snapshots, hardware cache and audit logs. Correct the bundled Arca message about the separate driver installer.

## 1.0.0-local.3　2026-12-19

- Licensed CurveAlign code under GPL-3.0-only and moved to .NET 10 LTS. Install the x64 Desktop Runtime separately.
- Build Arca and ZenStates-Core from source. Exclude obsolete 32-bit payloads. Keep Legacy optional, locally supplied and verified.
- Include corresponding source, history, attribution and file inventories. Read licensing and rebuild instructions in Settings.

## 1.0.0-local.2　2026-12-19

- Added per-run sweep selection and a sampling estimate. The limit-search dialog now separates continuing, finishing with completed profiles and cancelling the entire run.
- Added local run history, full decision and evidence exports, regeneration of five report files, reviewed batch imports and backup verification.
- Added independent review of checkup trends and workload coverage, checkup deletion and separate storage for read-only references.
- Updated SQLite dependencies. Packaging checks first-party code and assemblies and verifies the component manifest in the final executable.

## 1.0.0-local · 2026-12-19

Development preview. Windows Ryzen hardware validation is pending.

- Combined the desktop interface, calculation engine and local history in one offline application.
- Per-core alignment and voltage-limit searches run locally. Valid runs restore original CO and standard FMax. Cancellation, invalid results and failures target original CO and original FMax. Unverified recovery blocks further writes.
- Optional curve measurement is off by default. Tuning presets use one complete run. Quality charts show local measurements and can display an imported read-only reference.
- Local checkups report insufficient evidence for missing temperature limits.
- Added SQLite history and separate active, last-applied and boot records. Import selected preferences or the final alignment from compatible v2 reports. Export reference curves, checkups and a machine backup.
- Explicit boot registration leaves existing legacy tasks untouched.

Earlier development history is archived separately. This preview is unpublished.
