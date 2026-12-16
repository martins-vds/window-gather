# Architecture and verification

## Dependency direction

| Project | Responsibility | Dependencies |
| --- | --- | --- |
| `WindowGather.Domain` | Pure geometry, window/display values and shortcut rules | BCL only; portable `net10.0` |
| `WindowGather.Application` | Gather/Restore/Forget orchestration, ports, shortcut transactions and operation coordinator | Domain; portable `net10.0` |
| `WindowGather.Infrastructure.Windows` | Native desktop operations, recovery/shortcut DTOs and storage, global hotkeys, tray and Identify overlays | Application/Domain; Windows |
| `WindowGather.Presentation` | Observable state, commands, shortcut editor and UI-dispatcher port | Application/Domain, CommunityToolkit.Mvvm; portable `net10.0` |
| `WindowGather.WinUI` | XAML, dialogs, window lifecycle and composition root | Presentation and Windows infrastructure |

`GatherEngine` is application orchestration, not a domain aggregate. Domain has
no Windows target, persistence annotations, native API, WinForms, WinUI or
Toolkit dependency. Viewmodels never construct Windows adapters.
`App.xaml.cs` is the composition root. Project and compiled-assembly tests
enforce these boundaries, including rejection of native imports in portable
assemblies.

The original WinForms frontend remains a regression consumer, and the existing
1.2 release is not replaced or deleted. Original public model namespaces and
legacy executable type forwarders preserve the extracted types' assembly
resolution. Characterization tests cover forwarders and persisted contracts;
this is not a claim that every possible external reflection consumer was tested.

## Preserved contracts and concurrency

- `%LOCALAPPDATA%\WindowGather\session.json` keeps schema 1 and the original
  field names through explicit infrastructure DTO mappings. Writes retain
  exclusive random-name temporary-file creation, flush-to-disk and atomic replacement.
  Windows ACLs restrict local state to its owner and SYSTEM; symlink/junction paths are rejected.
- `%LOCALAPPDATA%\WindowGather\shortcuts.json` retains numeric Windows
  virtual-key values. The portable `ShortcutKey` replaces WinForms `Keys`
  without rewriting existing settings. Shortcut replacement reserves new
  registrations, saves, switches mappings, then releases old registrations;
  failures before commit retain the previous registrations.
- `Local\WindowGather.DesktopUtility` excludes concurrent legacy/WinUI
  frontends. Close hides the window; explicit Exit releases native resources.
- Gather saves recovery before moving anything, excludes destination-resident
  windows and blocks a second Gather while recovery exists. Identity uses
  handle, process ID/start time, class and per-session native markers, not titles.
- Restore checks original physical monitor identity, adapts changed layouts and
  retains failed entries for retry. Resolved completion or remaining recovery is persisted before
  unmarking. Storage failures are reported rather than treated as success.
- The proven native `WINDOWPLACEMENT`, workspace/physical-coordinate, DPI,
  minimized/maximized, no-activation and delayed-verification behavior remains
  in `NativeDesktop`. WinUI `AppWindow` is not used to move other applications.

One `OperationCoordinator` gates button, tray and hotkey use cases, including
Restore and Forget. Conflicting requests get an explicit busy response rather
than being queued. State is revalidated inside the gate; pointer-target Gather
resolves the display once before moving windows. Blocking native/storage work
runs off the UI thread, without unsafe cancellation of an operation in progress.
Immutable snapshots carry increasing revisions so viewmodel/tray dispatchers
can reject stale notifications. Rejected shutdown notifications are logged.

The preview and dropdown share one selected display. Recovery locks selection.
The main content scrolls independently of the pinned shortcut/warning footer.
There is one completion summary, with details only for actual problems.
Generated commands receive real CanExecute invalidation.

`WindowsShell` owns a lifetime-bound native message receiver, `RegisterHotKey`
registrations and `Shell_NotifyIcon` tray integration. Registration is marshaled
to the receiver's owning thread. The tray supports reopening, operations and
explicit exit; `TaskbarCreated` restores its icon after Explorer restarts.
Identify uses topmost, tool, no-activate native labels and dismisses after three
seconds. Local verification simulated taskbar recreation; it did not kill
Explorer. The legacy Ctrl+Alt+F12 default is preserved, with its documented
Windows debugger reservation shown in settings.

## Monitor-disconnect behavior

The user selected automatic return of available borrowed windows when the
gathering destination disconnects. The WinUI frontend implements this policy;
the retained legacy frontend is a regression reference, not a hotplug observer.
Both frontends share the updated explicit Restore placement rules.

| Situation during an active session | Required behavior |
| --- | --- |
| An origin disconnects; destination remains connected | Leave borrowed windows on the destination and preserve their return records. |
| The destination disconnects | Automatically return only borrowed windows whose original physical monitors are available. |
| An original monitor is unavailable | Do not choose a substitute origin. Leave the window where Windows places it, keep its recovery entry and report it as pending. |
| An available origin has a different layout/work area | Adapt the saved placement relative to that monitor's current work area, fit normal windows safely and preserve minimized/maximized state. |
| A missing monitor reconnects | Refresh availability and allow explicit Restore of pending windows; do not unexpectedly move them on reconnect. |

The original recovery snapshot must not be replaced with Windows' temporary
post-disconnect positions. Destination-resident and newly opened windows remain
outside the session, even if Windows itself relocates them. Window Gather cannot
prevent Windows from repositioning windows when the desktop topology changes.

Automatic return uses the same operation gate, identity checks, native
no-activation/no-z-order behavior and save-before-unmark completion ordering as
explicit Restore. Process only a settled, freshly validated topology. If a
topology change arrives during another operation, retain a pending topology
recheck and evaluate after that operation finishes; do not interrupt it or lose
the notification to a busy rejection.

The hidden native receiver debounces `WM_DISPLAYCHANGE` and work-area
`WM_SETTINGCHANGE` broadcasts for 500 ms. Inside the operation gate, two matching
physical-ID/bounds/work-area snapshots 250 ms apart establish stability; up to
five comparisons tolerate intermediate layouts. Failed, invalid or ambiguous
enumeration never counts as removal. Each return revalidates its origin, and the
native adapter checks identity and layout again immediately before placement.

An optional schema-1 `AutomaticReturnAttempted` field is omitted when false,
so old recovery files round-trip unchanged. Before automatic movement, the
decision is atomically saved with every original return point. Partial completion
preserves this flag, and reconnects never automatically retry that session.
Even if saving the decision fails, an in-memory latch prevents reconnect-driven
retries; explicit Restore remains available. At startup, a session whose
destination is already absent is treated as pending recovery and requires
explicit Restore, rather than retroactively moving windows. A connected
startup destination can still trigger automatic return on a subsequent
disconnect. No return points are rewritten with adapted or OS-relocated geometry.

Successful returns are resolved durably; missing, unsafe or failed returns stay
retryable. Do not infer monitor removal from enumeration failure. While recovery
remains, block a new Gather until Restore completes or the user explicitly
confirms Forget. Show one return summary and a persistent pending-recovery
warning where applicable. A restart must retain unresolved entries.

Acceptance cases include origin-only removal, destination-only removal, removal
of both destination and origins, partial return, changed origin layout,
reconnection without automatic movement, mid-operation topology changes,
enumeration/storage/native failures and restart with pending recovery. All
automatic paths must exclude resident/unrelated windows.

The current source adds this behavior after the immutable 2.0.1 release;
previously generated release binaries are unchanged. Automated verification
uses simulated topology, an isolated real-XAML composition, native broadcast
messages and owned disposable windows. Actual cable-disconnect and cross-monitor
movement checks require a multi-monitor desktop.

## Toolchain and quality gates

`global.json` pins SDK 10.0.401, and `Directory.Build.props` selects stable
C# 14 explicitly. Windows App SDK is 2.7.2; CommunityToolkit.Mvvm is 8.4.2.
NuGet lock files and the local tool manifest pin dependencies and tools.
Testing uses VSTest, xUnit and coverlet.collector, not the separate MTP
integration. Local tools are Stryker 5.2.0 and ReportGenerator 5.6.3.
The WinUI composition also pins Velopack SDK and local `vpk` CLI to 1.2.161.

`AppUpdateFlow` exposes the update-consent/retry/restart seam in Application,
without a third-party dependency. The WinUI `VelopackUpdates` adapter uses the
public repository's stable GitHub Releases, no embedded credential, and explicit
`win-x64`/`win-arm64` channels. It never allows a version downgrade. Velopack
initializes in the explicit STA entry point before XAML or the desktop mutex;
automatic application of downloaded updates at startup is disabled. Normal
startup checks and the manual button share one in-flight request guard.
Downloads and restarts require separate default-decline confirmations. The
restart callback runs on the UI thread and checks the live operation coordinator,
pending shortcut confirmation and dialogs before handing off to Velopack.
Failures stay visible in a separate update InfoBar. Isolated XAML tests skip
bootstrap/network access and exercise the real consent/error controls.

The installer owns `%LOCALAPPDATA%\WindowGather.Desktop`, not the existing
`%LOCALAPPDATA%\WindowGather` recovery/settings directory. Portable single-EXE
archives remain available and use manual downloads instead of self-replacement.
Both installed and portable variants keep the shared desktop mutex and state
schemas. Update checks never enumerate or transmit window data.

```powershell
.\scripts\Verify.ps1
.\scripts\Verify.ps1 -Native -LegacyUi -Mutation
```

The portable suite uses fake desktop services. Native tests touch only owned,
disposable windows and need an interactive multi-monitor Windows desktop.
The retained WinForms UI suite is distinct from the WinUI XAML parity harness.
On an ARM64 SDK host the portable test executable targets ARM64 so Stryker's
Windows VSTest discovery does not accidentally require an absent x64 .NET
installation; production portable assemblies remain AnyCPU.

Measured local results after the migration:

| Measure | Domain | Application |
| --- | ---: | ---: |
| Line coverage | 100% | 100% |
| Branch coverage | 96.96% | 93.05% |
| Mutation score | 100% | 95.54% |
| Killed / survived eligible mutants | 77 / 0 | 107 / 5 |

The portable suite passed 78 tests. The combined retained/native/UI harness
passed 35 checks. Across 54 reported core methods, the maximum method CRAP
was 20 (`GatherEngine.Restore`). The initial measured mutation baseline was
85.71% Domain and 72.32% Application; additional behavior assertions improved
it before enabling an 80% break threshold (high 90%, low 80%).
Compilation-error and default Stryker block-filter exclusions are not counted
as kills. Five Application mutants still survive; there are no blanket custom
logical/equality exclusions or mutation-dashboard uploads.

After the monitor-disconnect implementation, the portable suite passed 108
tests. Domain/Application line coverage remains 100%, with branch coverage
96.96%/95.96%. Across 68 reported core methods, maximum CRAP is 24
(`GatherEngine.Restore`). The changed Application project measured 94.06%
mutation: 205 killed, one timeout and 13 surviving eligible mutants; the existing
80% break threshold is unchanged. Domain source is unchanged, so its historical
mutation result above was not rerun for this feature.

The combined legacy/native/UI harness passed 33 checks on the current
single-monitor desktop, including fresh-layout/identity rejection and exact
normal/minimized/maximized restoration on owned windows. Cross-monitor native
round trips were explicitly skipped. The final isolated WinUI XAML harness
passed disconnect/pending-warning/reconnect behavior, simultaneous pinned
warnings, responsive layout and the existing parity cases. No real cables,
display settings or user windows/recovery/settings were changed.

Feature verification artifacts are
`artifacts\coverage-616b2647996546549763f1cb4179a577\report`,
`artifacts\mutation-disconnect-complete\reports` and
`artifacts\disconnect-ui-final\ui-parity-results.txt`.

Line coverage, branch coverage, mutation and CRAP are separate measures.
The tested method gate reads ReportGenerator's per-class XML generated from
Cobertura. It validates method line coverage, cyclomatic complexity and the
rounded formula `CC^2 * (1 - lineCoverageFraction)^3 + CC`. Empty, malformed,
nonfinite or missing core-assembly metrics fail the gate. This tooling uses
method line coverage, not the original CRAP definition's basis-path coverage.
Current gates require each core assembly's line coverage >=95%, branch
coverage >=80% and every reported core method's CRAP <=30. These are
baseline policies, not a substitute for behavioral/native testing.

Reports stay under ignored `artifacts`: fresh coverage runs have unique
`coverage-<id>\report` directories; mutation reports are in
`mutation-domain\reports` and `mutation-application\reports`.
The GitHub workflow builds, runs portable quality gates, publishes both x64
formats and runs separate mutation jobs. The workflow itself has not yet been
executed on GitHub; interactive native/UI checks are deliberately local.

## WinUI parity and distribution

An isolated compile-time test composition uses fake desktop services and
disposable storage, never the user's recovery file. To reproduce:

```powershell
dotnet publish .\WindowGather.WinUI\WindowGather.WinUI.csproj -c Release -r win-x64 --self-contained true -p:UiTestBuild=true "-p:NuGetLockFilePath=obj\packages.ui-test.lock.json" -o .\artifacts\ui-test
# Launch artifacts\ui-test\WindowGather.WinUI.exe on an interactive desktop.
# Inspect artifacts\ui-test\ui-parity-results.txt after it exits.
```

The real-XAML harness passed synchronized selection, command invalidation,
recovery selection lock, durable recovery, resident exclusion, partial Restore,
error visibility, pinned footer, one summary, restart, close-to-hide and reopen.
Ordinary builds explicitly select `UiTestBuild=false` and do not include this
test composition. Fake desktop parity does not replace native movement tests.

```powershell
.\scripts\Publish.ps1 -Format Folder
.\scripts\Publish.ps1 -Format SingleFile
.\scripts\Publish.ps1 -Format Folder -Runtime win-arm64
```

The x64 folder and single-file distributions were built and launched locally.
Both loaded existing recovery, kept selection locked and displayed the pinned
footer; the folder distribution's shortcut dialog was inspected with all
controls visible. Neither smoke test moved windows or changed recovery or
saved shortcuts. The single-file directory contains exactly
`WindowGather.WinUI.exe` (232,677,970 bytes at this verification).

Single-file means one **distributable** executable with runtime extraction,
not extraction-free execution. Publishing sets `WindowsPackageType=None`,
`WindowsAppSDKSelfContained=true`, `SelfContained=true`,
`EnableMsixTooling=true`, `PublishSingleFile=true` and
`IncludeAllContentForSelfExtract=true`. It uses separate
checked-in `packages.publish-<RID>-<Format>.lock.json` restore graphs so RID/ILLink
dependencies do not alter checked-in ordinary restore locks.

Outputs are `artifacts\publish-win-x64-folder`,
`artifacts\publish-win-x64-singlefile` and
`artifacts\publish-win-arm64-folder`. Native ARM64 folder publishing passed,
but its executable has not been run. x64 startup passed under emulation on
the ARM64 host without an installed x64 .NET host. No clean VM or entirely
runtime-free Windows installation was available, so clean-machine validation,
older supported Windows versions and an actual Explorer restart remain
unverified. These local artifacts are not a new signed release.

## Tag-driven release engineering

The separate [release pipeline](RELEASE.md) gates Windows x64 and ARM64
single-executable archives on the existing portable quality/mutation checks.
An exact stable tag drives managed, native-manifest and app-title versions;
source identity is recorded separately. RID/format-specific checked-in lock graphs
leave normal development restores unchanged.

From a clean committed checkout, use `scripts\Release.ps1 -Tag vX.Y.Z
-Runtime win-x64` (or `win-arm64`) for release candidates rather than the
development publishing commands above. The six-entry archive contains the
EXE, usage, VERSION, manifest, checksums and the exact committed `source.zip`.
Default signing is disabled; protected OIDC signing must be explicitly
configured. Required signing failures block publication, and existing GitHub
assets are never clobbered. Local packaging does not create a tag or release.
All publication requires approval in the protected `release` environment.
Enabling the repository signing policy cannot be undone by a manual disabled
input; signatures are rechecked from the final archive before publication.

Both frontends reject elevated launches and confirm shortcut movement before
execution. WinUI's shared `ShortcutMovement` captures the pointer destination before
confirmation, rejects overlapping prompts and routes approved movement through
the operation coordinator. Same-user Windows messages and window properties
are not authentication boundaries.
