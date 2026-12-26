# Linked preset controls

**English** | [简体中文](PRESET-CONTROLS.zh-CN.md)

## Acceptance status

Live acceptance passed on 2026-11-06 for the audited Aurora R16 / i9-14900KF and
AWCC 6.14.105.0. The consolidated run verified Balanced/Off, Quiet/Off,
Performance/OC01, Performance cooling with OC Off, both directions of independent
OC switching, and rejection of OC01 under Quiet and Balanced. It restored the
original Performance/OC01 state, with PL1/PL2 both reading 253 W.

The OC02 follow-up also passed: OC01 -> OC02 -> OC01, repeated OC02, OC02 -> Off,
Off -> OC02, OC02 -> Quiet/Off, OC02 rejection under Quiet/Balanced, and the main
Performance mapping back to OC01. The run restored the original P/OC01 state and
observed no visible AWCC process on the input desktop (100 ms sampling). Native
AWCC logs corroborated Overclock 02 activation and BIOS profile index 2 without a
reboot request. Evidence: `.local/oc02/live-result.json`.

The reviewed automated run passed 395 checks: 51 sensor/configuration/voltage, 32 window
state, 27 network, 49 preset policy/verification, 26 lifecycle/readback,
181 display, and 29 packaging/worker-protocol checks.
The 1080p fullscreen layout fits without scrolling at 100% and 125% scaling.

CPU readback uses `GetAllControls().ActiveValue` after the inspected
`RefreshActiveValuesFromHardwareAccess` operation. This refresh updates the service's
read cache; it does not propose/apply tuning changes. The earlier scalar getter that
returned zeros is not used. Live data validates 53 required control values.

Local evidence: `.local/awcc-sync/linked-presets-live.json`,
`cooling-policy-live.json`, and `cold-start-result.json`.

The OC02 executable and view were deployed to the project root. The previous build
and matching view/config are backed up in `.local/before-oc02`. The dashboard was
reopened with administrator access and its saved window settings. A read-only UI
check confirmed live data, P/OC01 current highlights, and an available, visible OC02
button with no pending request. The initial standard-permission UI probe could only
see the elevated window's title bar; the matching-permission probe succeeded.
Evidence: `.local/oc02/dashboard-smoke-admin.txt`.

## Controls

| Control | Cooling target | OC target |
| --- | --- | --- |
| Main Quiet | Quiet | OEM Off |
| Main Balanced | Balanced | OEM Off |
| Main Performance | Performance | OEM OC01 |
| Cooling Q / B | Quiet / Balanced | Force OEM Off |
| Cooling P | Performance | No OC target, even if OC is unknown or XTU is unavailable |
| OC Off | Retain selected standard cooling | OEM Off |
| OC01 | Requires Performance cooling already selected | OEM OC01 |
| OC02 | Requires Performance cooling already selected; manual only | OEM OC02 |

The five recognized combinations are Quiet/Off, Balanced/Off, Performance/Off,
Performance/OC01 and Performance/OC02. Main presets never choose OC02; main
Performance always returns to OC01. Quiet/Balanced cooling rejects both OC levels in
the UI and in the worker policy. The linked main preset is highlighted only when
the observed CPU and cooling combination matches; Performance cooling with CPU Off
or OC02 is shown as Independent. Pending requests lock every control, and duplicate requests
for an already verified combination perform no write.

**Cooling P** works even when the CPU preset is unknown, stale or unreadable.
The dashboard still requires live thermal data and locks all controls during a request.
The worker checks administrator access, the R16 / i9-14900KF identity reported by
Windows, the WMI control method, current mode and discovered P support in both
firmware and AWCC thermal profiles. It skips the write when P
is already active. Otherwise it sends only the allowlisted P command, without launching
AWCC or selecting any CPU profile. A rejected write is reported without a retry.

Four consecutive WMI reads must confirm P. The final combined read rechecks P and
reports CPU and power separately. Unknown OC or unverified power limits are flagged.
Only the thermal change succeeds in that case. Full presets, Q/B and OC controls
retain their CPU and power checks.

## Firmware startup classification

The audited post-boot R16 / i9-14900KF control values differ from AWCC's applied
Off profile. An exact match of all 53 required values, together with Balanced
cooling and its verified power policy, displays **Firmware / Startup state**:

| Control group | Confirmed startup value |
| --- | --- |
| 1-2 active P-core limits | 60 |
| 3-8 active P-core limits | 57 |
| Individual P-core IDs 120/121 | 61 |
| Other individual P-core IDs 116-123 | 58 |
| All individual and active-count E-core limits | 44 |
| IccMax, ID 102 | 316 A |
| Voltage offset / mode, IDs 34/88 | 0 / 0 |
| PL1 / PL2, IDs 48/47 | 180 / 253 W |
| Cooling | Balanced, 160 |

This identifies the observed parameter pattern, not the history of how it was set.
It is not an uptime-based grace period, a catch-all for unknown values, or a load
stability claim. Missing, stale, changed, or inconsistent values cannot receive the
startup label. The fingerprint is intentionally scoped to this audited configuration,
including the captured favored-core indices.

The CPU preset value stays null and the separate firmware marker is informational.
It never satisfies an Off/OC01/OC02 target or lights a linked main preset.
Cooling P is available directly from startup. Leaving Balanced clears the startup
label. An explicit main preset still applies the original AWCC workflow and must
pass four matching readbacks. A failed request remains visibly failed even when the
actual state still matches the startup pattern. No preset is applied automatically.

## Live CPU limits

The read-only strip shares the verified XTU readback, with a one-second cache and
forced refresh after preset requests or observed cooling changes. Known references
remain visible; only an exact current match is highlighted. Other values are shown
explicitly, mixed per-core groups show **Mixed**, and unavailable/stale values show
an em dash. Hover details include all eight individual P-core ceilings and the
separate 1–8 active-P-core-count limits. The E-core group shows 44×/45× references;
it highlights a value only when all 16 individual and all 16 active-count limits
agree. Otherwise it shows **Mixed** or the unavailable marker. Its tooltip lists
both groups separately, and E-core display does not require favored-P-core metadata.

| Observed state | IccMax | Favored P-core ceiling | Other P-core ceiling | E-core ceiling |
| --- | --- | --- | --- | --- |
| Firmware / Startup state | 316 A | 61× | 58× | 44× |
| OEM Off | 307 A | 60× | 57× | 44× |
| OEM OC01 | 316 A | 61× | 57× | 44× |
| OEM OC02 | 316 A | 61× | 57× | 45× |

IccMax is a configured current ceiling, not measured current. Ratios are clock
ceilings: at a 100 MHz base clock, 60× corresponds to 6.0 GHz. Active-count limits,
power/current and temperature constraints also govern attainable clocks. These
displayed settings alone do not verify a complete preset. The full 53-value check
and OC/cooling guards remain authoritative.

Favored-core grouping comes from XTU's explicit `IsFavoredCore` field, never inferred
from higher ratios. The audited machine flags P4/P5; these are zero-based XTU core
indices, not Windows logical-processor numbers. The label follows live flags. Missing
flags disable grouping rather than guessing. Both groups are P-cores; E-cores are
separate. Intel describes favored cores as those with greater maximum-frequency
potential, used by Turbo Boost Max Technology 3.0 for suitable workloads. See
[Intel's explanation](https://www.intel.com/content/www/us/en/support/articles/000021587/processors.html)
and [the local evidence](AWCC-LOCAL-PROFILES.md#favored-core-identification).

## Application path

Main presets invoke AWCC's original accessible preset control. Its own service
applies the full preset, including the relevant CPU and thermal operations. A small
out-of-process worker keeps the dashboard/sensor sampling responsive and serializes
changes across HardwareDeck instances in the same Windows session.

When AWCC is closed, the worker starts the installed frontend on a private Windows
desktop, without switching the user's input desktop. A Windows job owns this temporary
frontend and cleans it up even if the worker exits unexpectedly. No Dell service is
terminated. This startup mechanism was inspected live: controls became available in
about four seconds and no AWCC window was found on the input desktop.

An existing user-owned AWCC frontend is reused and minimized; it is not killed.
It must expose its Dashboard/Performance preset controls. Other pages, unavailable
controls, dialogs or unsupported versions fail instead of sending blind mouse/key
input or dismissing prompts. When needed, keyboard focus is returned only to the
requesting HardwareDeck window, after checking its owning process.

OC02 uses AWCC's native Custom CPU editor on the private desktop. Close an existing
AWCC frontend before selecting OC02; the worker will not navigate or save over a
user-owned editor. Entering Custom can apply its saved thermal policy, so the worker
reestablishes and verifies Performance cooling before selecting and saving OC2. It
checks P again immediately before SAVE, then verifies the actual CPU and cooling.
AWCC stores this as its Custom CPU choice. Main preset clicks leave Custom and
apply the normal Off/OC01 mapping. The original display-view preference is restored.

When selecting OC Off under Performance cooling, AWCC Balanced can establish stock OC settings first, then
the existing allowlisted thermal setter selects Performance cooling after OC
confirmation. Selecting lower cooling while OC is active uses the corresponding
full AWCC preset, and CPU Off must be confirmed. If a change cannot be verified and
CPU state is unknown/OC remains active, the worker attempts to retain or restore
Performance cooling and reports failure. External AWCC automation can still override
manual component combinations; subsequent readback updates the displayed state.

## Cooling power policy

The BIOS cooling mode changes PL1 independently of the OC clock/current settings.
Live reference measurements on this machine established:

| Cooling | Long-term limit (PL1) | Short-term limit (PL2) |
| --- | --- | --- |
| Quiet | 170 W | 253 W |
| Balanced | 180 W | 253 W |
| Performance | 253 W | 253 W |

Performance cooling with OC Off therefore keeps the stock 60x favored P-core target
and 307 A IccMax, but uses the 253 W cooling policy. It must not be compared against
the Off file's 180 W PL1 field alone. OC identity and cooling power are verified
separately. A power mismatch prevents full preset verification and a linked-preset
highlight. Cooling P can still be confirmed through thermal readback alone.

Independent combinations are live overrides. AWCC may still display the standard
preset used to establish CPU Off, and its game/power automation can override the
manual cooling choice. HardwareDeck displays the actual combined readback.

## Verification

- CPU/OC: a batched XTU read includes favored/active P-core ratios, all E-core
  individual ratios and all 16 active E-core count limits, IccMax, voltage mode and voltage offset. The OC fingerprint must match
  the local OEM Off/OC01/OC02 definition. Missing IDs, invalid/zero-filled responses,
  custom or mismatching values in those controls never count as a verified OEM OC preset.
- Full verification uses the actual firmware thermal mode through WMI and checks XTU PL1/PL2
  against the measured policy above. Together, these checks cover 53 control values.
- Completion: require four consecutive matching reads after the request. UI selection
  alone and requested settings never determine success. A fresh worker result cannot
  be overwritten by an older cached sensor snapshot.
- Sampling: reuse the XTU connection and cache ordinary CPU-preset reads for one
  second. Requests and observed cooling changes force fresh reads, so a new cooling
  mode is not paired with the previous mode's cached CPU state. The readback interface exposes no tuning
  setter, SDK initialization, driver installation or voltage-write operation.

The audited hardware scope remains the R16 / i9-14900KF. Administrator access is
required for CPU and firmware readback. AWCC frontend automation accepts 6.x from
6.14.105.0 subject to live UI checks. An unknown major version, changed product or
unavailable frontend blocks AWCC actions. Explicit Cooling P stays independent of
frontend version and OC profile availability. Missing thermal readback blocks all changes.

The verifier checks runtime CPU targets and cooling, not stability under load or
every firmware parameter. It does not automatically reboot or accept AWCC warning
dialogs. The read-only local profile research is in [AWCC-LOCAL-PROFILES.md](AWCC-LOCAL-PROFILES.md).

Closing the dashboard stops sampling and rejects queued UI updates. An already-started
preset worker may finish its authorized operation and cleanup; a closed result pipe is
handled quietly. A timeout remains a failure even if the worker returns later. Startup
failures terminate only the suspended frontend created by that worker, using its retained
native handle. These shutdown/failure paths are regression-tested without hardware writes.
