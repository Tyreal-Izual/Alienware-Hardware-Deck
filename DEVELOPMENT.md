# Development

**English** | [简体中文](DEVELOPMENT.zh-CN.md)

HardwareDeck is a single Windows .NET Framework 4.8 executable with a runtime-loaded
WPF view. Building requires the Windows Framework C# compiler; no NuGet restore or
.NET SDK is needed. It is developed and released as a standalone repository.

## Build and validate

Run from the repository root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Build.ps1 -OutputPath .local/build/HardwareDeck.exe
powershell -NoProfile -ExecutionPolicy Bypass -File Test.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Packaging.Tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Startup.Tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Gpu.Tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Display.Tests.ps1
```

Use `Build.ps1` without `-OutputPath` to update the root executable after closing the
running dashboard. The build copies the view and runtime configuration, creates sensor
labels only when missing, and embeds the application icon. Local sensor preferences
are preserved. Launch scripts build only when needed; source edits require a rebuild.

[scripts/Compiler.ps1](scripts/Compiler.ps1) owns the compiler location, framework
references, and production source discovery used by the application and test scripts.
All production C# files directly in `src` are compiled together. The core test executable selects
its own entry point, so tests can access internal classes without maintaining a second
list of production files. Display tests use the actual built application assembly.

| Check | Scope |
| --- | --- |
| `Test.ps1` | Sensor contracts, window state, network rates, preset policy, readback, worker lifecycle |
| `tests/Packaging.Tests.ps1` | First build, resource copying, launcher behavior, invalid worker requests |
| `tests/Startup.Tests.ps1` | Startup task validation, launcher routing and cancellation with simulated tasks |
| `tests/Gpu.Tests.ps1` | Child crashes/hangs, recovery, pipe validation, parent-exit cleanup, and bounded logs |
| `tests/Display.Tests.ps1` | Actual WPF layout, power/OC states, stale data, and 1080p scaling |

Automated tests use fixtures or fake hardware backends and do not change hardware modes.
Display previews are written to `.local/display-tests/renders`. CI runs the same commands;
it has no Alienware hardware. See [VERIFICATION.md](VERIFICATION.md) for live acceptance.

Read-only diagnostics and preview exports:

```powershell
.\HardwareDeck.exe --probe C:\path\snapshot.json
.\HardwareDeck.exe --preview C:\path\preview.png
```

The probe collects a snapshot and exits. Preview captures the live dashboard, rather
than fixture data. Neither changes saved window placement. Full sensors still require
administrator access. Diagnostics contain machine information and stay local by default.

## Source map

| Area | Files and responsibilities |
| --- | --- |
| Entry point | [Program.cs](src/Program.cs): dashboard, probe/preview, and internal worker command routing |
| Dashboard | [DeckWindow.cs](src/DeckWindow.cs): window lifecycle, sampling, layout, and reading updates |
| UI sections | [DeckWindow.Presets.cs](src/DeckWindow.Presets.cs): control states and requests; [DeckWindow.History.cs](src/DeckWindow.History.cs): charts; [DeckWindow.Tiles.cs](src/DeckWindow.Tiles.cs): reusable sensor tiles |
| View | [View.xaml](View.xaml): English labels, layout, and styles |
| Sampling | [Collector.cs](src/Collector.cs): coordinates readers; [Snapshot.cs](src/Snapshot.cs): shared data and explicit snapshot serialization |
| Sensors | [SystemReader.cs](src/SystemReader.cs), [CpuTelemetry.cs](src/CpuTelemetry.cs), [XtuVoltageReader.cs](src/XtuVoltageReader.cs), [NetworkReader.cs](src/NetworkReader.cs) |
| GPU isolation | [NvidiaReader.cs](src/NvidiaReader.cs): nonblocking cache and recovery; [GpuProcess.cs](src/GpuProcess.cs): owned process/job; [GpuWorker.cs](src/GpuWorker.cs): pipe protocol; [NvmlReader.cs](src/NvmlReader.cs): child-only native getters |
| Shared infrastructure | [ProcessJob.cs](src/ProcessJob.cs) creates separate Windows jobs for the GPU worker and temporary AWCC frontend. [XtuConnection.cs](src/XtuConnection.cs) manages independent read-only channels for CPU presets and voltage. |
| Diagnostics | [DiagnosticLog.cs](src/DiagnosticLog.cs): bounded fault/recovery and managed-error logs |
| Firmware | [AwccReader.cs](src/AwccReader.cs): WMI temperatures, fans, and guarded cooling writes; [ThermalModes.cs](src/ThermalModes.cs): discovered preset metadata |
| Configuration | [SensorConfiguration.cs](src/SensorConfiguration.cs): sensor labels and CPU-temperature selection |
| Preset rules | [PresetControl.cs](src/PresetControl.cs): standard mode constants/order/names, target resolution, and verification transaction |
| Preset execution | [PresetBackend.cs](src/PresetBackend.cs): real readers and actions; [AwccPresetBridge.cs](src/AwccPresetBridge.cs): original AWCC controls and private desktop ownership |
| Worker protocol | [PresetWorker.cs](src/PresetWorker.cs): bounded JSON input, process isolation, session mutex, result handling, and timeouts |
| CPU readback | [CpuPresetReader.cs](src/CpuPresetReader.cs): read-only XTU contract and OEM profile matching; [CpuLimits.cs](src/CpuLimits.cs): current limits and core metadata; [DeckWindow.CpuLimits.cs](src/DeckWindow.CpuLimits.cs): read-only limit strip |
| Window state | [WindowPreferences.cs](src/WindowPreferences.cs), [WindowPlacementSession.cs](src/WindowPlacementSession.cs): persistence, display identity, and DPI restoration |
| Appearance | [WindowAppearance.cs](src/WindowAppearance.cs): native frame and embedded icon |

The dashboard sections are partial declarations of the same `DeckWindow` class.
They share one sampling lifecycle and one request state; splitting the files does not
create additional windows, collectors, or control paths.

## Execution paths

**Monitoring:** `Collector.Sample` reads system, CPU, GPU, AWCC, and network data into a
snapshot. It forces a fresh CPU-limit read when the cooling mode changes. The window
updates on its dispatcher and retains 120 seconds of chart history in memory. A newer
worker result takes precedence over an older sampling snapshot. Invalid or future
sample times disable preset changes. A backward clock correction starts a new history.
Charts reuse their controls and rebuild axes only when the size or scale changes.
Missing values break the trace until readings resume.

**XTU monitoring** uses one [XtuPoller](src/XtuPoller.cs) thread per read-only
channel. Each waits one second after success and 2/4/8 seconds after repeated failures.
Monitoring WCF operations have a 1.5-second timeout. A monotonic clock rejects replies
taking four seconds or more. After a failure or four seconds without fresh readings,
the previous sample is display-only until its age reaches 15 seconds. Cooling changes
and preset completions discard prior results. The separate preset worker still uses
forced synchronous reads with a 650 ms operation timeout.

[SensorTiming](src/SensorTiming.cs) records slow calls (750 ms or more), failures
and recoveries in the bounded local runtime log. It limits repeated reports of the same
condition to one per source per 30 seconds. Ordinary samples stay in memory.

**GPU sampling:** the same EXE's internal `--gpu-worker` entry reads NVML once per
second and sends bounded JSON lines. It loads no view and changes no hardware settings.
The parent assigns a kill-on-close Windows job before sending the startup handshake;
the collector only reads an in-memory cache. A five-second response deadline and
monotonic freshness check discard stalled data. Failure clears GPU values, closes the
owned child, and retries after 5/10/20/40/60 seconds (60-second cap). Ten healthy frames
reset the backoff. Closing the dashboard cancels retries and releases the job.
Tests use separate fixture executables, including windowed EXE pipes and silent-startup timeouts.

**Preset changes:** the UI resolves the request through `PresetPolicy`, locks the
controls, and starts `PresetWorker`. The worker obtains fresh state and uses
`LocalPresetBackend` to invoke AWCC or the allowlisted cooling setter. Four matching
reads confirm completion. The UI then invalidates cached readback and displays actual
state. The background bridge owns and cleans up only the frontend it starts.

Keep the hardware-specific rules in the preset/firmware layer. UI code should consume
readback and the shared mode catalog; it should not infer OC state from a clicked button
or duplicate firmware IDs. Preserve bounded requests, failure states, and ownership
checks when changing the worker. The detailed contract is in [PRESET-CONTROLS.md](PRESET-CONTROLS.md).

## Conventions and local files

C# uses four-space indentation, expanded control flow, and braces on their own lines;
see [.editorconfig](.editorconfig). Keep each reader or transport focused on one source.
Add new production files directly in `src`; application and core test builds discover
them automatically.
Maintain English UI text and document externally visible changes in [CHANGELOG.md](CHANGELOG.md).

The icon source is [assets/HardwareDeck.svg](assets/HardwareDeck.svg). Regenerate it with
`powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Build-Icon.ps1`.

Executables, local sensor labels, inspection output, and test artifacts are Git-ignored.
Use `.local` for development output. User window preferences and startup errors live
under `%LOCALAPPDATA%\HardwareDeck`; normal monitoring does not periodically dump data.

## Managed startup

Daily launch uses the protected task installation described in [STARTUP.md](STARTUP.md).
`scripts/StartupTask.ps1` defines the fixed task contract, validation, and launcher
routing; `scripts/Manage-Startup.ps1` owns the elevated setup/repair/removal operations.
`DashboardInstance.cs` guards normal GUI instances by user and session, without
blocking probes, previews, or preset workers. The manifest stays `asInvoker`.

A checkout update does not replace the privileged installed copy automatically.
Use `Manage-HardwareDeck.cmd Repair` from a normal terminal to stage a new build and
approve its installation. The same step deploys changes to local sensor labels.
The startup scripts import OS modules from their own PowerShell runtime so shortcuts
also work when a PowerShell 7 parent passes a different module search path.

## Documentation languages

English files (`*.md`) are the default entry points. Each has a matching Simplified
Chinese file (`*.zh-CN.md`) and a language switch below the title. When changing a
document, update both versions: preserve section coverage, commands, identifiers,
configuration examples, dates, and validation limits. Chinese document links should
point to Chinese counterparts; source and external links keep their original targets.
Keep upstream license notices in their original wording.
