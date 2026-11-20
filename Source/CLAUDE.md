# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this repository is

MotorWorkbench is a Windows WinForms bench-control application for an ENCOS single-axis joint module. It drives the motor through a USB-CAN adapter over a COM port and records motor setpoints, raw CAN/serial frames, driver feedback, and run events. It is used to reproduce gearbox load tests on a bench.

The external DYN-200 torque sensor is **not integrated**. Every "torque" value in recipes, waveforms, and logs is a motor command setpoint; there is no measured-torque feedback loop, no peak detection, and no pass/fail judgement.

Current release line: **v1.6.1+** (see `AssemblyInfo.cs` and `README_3_版本清单_v*.txt`). Requires Windows + .NET Framework 4.8. AntdUI 2.4.19 is embedded inside the single `MotorWorkbench.exe`; there is no installer or other runtime dependency.

Read these before changing behavior:

- `AGENTS.md` — mandatory rules for version numbers, the three `README_*.txt` files, and releases.
- `DEV_STANDARDS.md` — **authoritative UI/parameter matrix, coding & validation standards, and 6-step feature workflow**.
- `README.md` — protocol byte tables, CAN commands, file formats, and current limits.
- `TRIAL_EDITOR.md` — trial-composer specification and compatibility contracts.
- `MIGRATION.md` / `使用说明.md` — bench setup and operator workflow.
- `DEVLOG.md` — chronological change record.

## Build and test

There is no solution or `.csproj`. Both scripts compile the flat root `*.cs` files directly with the .NET Framework compiler (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`).

```powershell
.\verify.ps1                                  # offline regression + UI renders
.\build.ps1                                   # writes MotorWorkbench.exe in the repo root
.\build.ps1 -OutputDirectory ..\build-output  # alternate output directory
```

- `build.ps1` compiles every root `*.cs` into `MotorWorkbench.exe`, embeds AntdUI and the license notices as resources, and refuses to overwrite an EXE that is currently running. `Bootstrap` in `UiKit.cs` loads the embedded AntdUI assembly at startup.
- `verify.ps1` compiles root sources plus `tests/*.cs` to `%TEMP%\motorworkbench-v070-check\check.exe`, runs `MotorWorkbench.Regression` (see `tests/Regression.cs`), and prints one `PASS:` line per check group. It exits nonzero on failure and writes UI screenshots to the same temp directory. It needs an interactive Windows desktop because the checks show WinForms windows, pump messages, and call `DrawToBitmap`.
- There is no test framework and no per-test selector. To iterate on one group, temporarily comment out the sibling `...Checks.Run(...)` calls in `tests/Regression.cs:34`, run `.\verify.ps1`, and revert before committing. The compiled `check.exe` can be rerun directly, but source edits require recompiling.
- `restore-ui.ps1` resolves AntdUI from `.deps/`, then the sibling `packages/`, then NuGet. It pins `2.4.19`, verifies the file version and SHA-256, and prints the DLL path. If AntdUI is ever bumped, update this pin, `build.ps1`, the ShellPrototype build, licenses, and docs together.
- All checks use `ICanLink` / `IG474Link` test doubles. They never open a real COM port or move hardware. A passing `verify.ps1` is offline/simulated evidence only; bench acceptance (real motion, long load, actual DPI/cross-screen) is separate.
- Regression covers 12 check groups in `tests/Regression.cs` (core queue + 9 sub-suites + G474/Timeline/MixedPosition).

`..\ShellPrototype\build.ps1` builds `bin\QueueShell.exe` + `AntdUI.dll`. It is a UI-review prototype that compiles selected MotorWorkbench sources (`Protocol.cs`, `Waveforms.cs`, `QueueProgram.cs`, `WaveCanvas.cs`); it is not a release path.

The G474 firmware under `..\G474_CANFD测试板 优化\G474_v1.1_vofa` is a separate repository with a Keil MDK (`MDK-ARM`) project. It is not built by these scripts.

## Architecture

```text
Bootstrap (UiKit.cs) → Dashboard
  ├─ Adapter : ICanLink (Protocol.cs) — COM 115200/8N1 → USB-CAN packet → CAN bus
  ├─ TrialComposer → TrialDocument.Compile → TrialSchedule.Plan
  │                 → QueueProgram.Execute → Encos frames → ICanLink
  ├─ ManualControl → TimedMotion → ICanLink
  ├─ G474Window → G474Session → separate text serial path
  └─ SettingsStore (RuntimeSettings.cs) / WaveCanvas (GDI+ plots)
```

- **Transport seam.** `ICanLink.Query(request, matches, log, timeout)` is the only boundary between control logic and the wire. `Adapter` clears the receive buffer, writes `AA | CAN ID high | CAN ID low | length | CAN data | checksum`, and waits for a matching reply. One serial owner, one query at a time; do not open a second port or interleave raw bytes. Tests replace this interface wholesale.
- **CAN protocol.** `Encos` in `Protocol.cs` encodes/decodes the implemented subset: discovery `0x7FF`, parameter read `0xE0`, current `0x61`, torque `0x65`, velocity `0x41`, and the position bitfield (`[63:61]=1`, absolute float32 + speed + current limit). Replies are type 1 (control feedback) or type 5 (parameter), with a 5-bit fault code.
- **Waveform model.** `Segment.At` in `Waveforms.cs` is the single source of truth for target values across shapes (`恒值`, `线性斜坡`, `正弦`, `三角`, `正弦弧`, `脉冲`, `CSV`). `WaveCanvas` preview and execution both call it. TrialComposer runs at **5 ms (nominal 200 Hz)** for regular modes (`WaveRunner.TrialPeriodMs`, minimum segment `5 ms`) and **50 ms (20 Hz)** for ENCOS mixed-position mode (`WaveRunner.PeriodMs`); `WaveRunner.Play` anchors each point to a monotonic `Stopwatch`, applies the configured late-sample policy (`skipped_late`), and enforces a half-period minimum send gap instead of dumping a backlog.
- **Execution.** `QueueProgram.Execute` is the shared runtime for both legacy queues and the trial composer. It owns mode transitions (zero-current attempt, entry-speed check, one-time position-origin read), configured rate/feedback monitors, per-sample frame encoding, late/reply-timeout policy, CSV logging, and zero-current shutdown if any motion command was sent. `adapter == null` means offline run.
- **Trial layer.** `TrialProgram.cs`: `TrialDocument` owns `TrialBlock`s (组合) containing `Segment` steps (段). `Compile(live)` deep-copies, validates, resolves "join previous segment", and returns a `TrialSchedule` whose `Plan()` is a lazy generator. Repeat modes are `Once`, `Count`, `Duration`, `Forever`; an infinite block must be last. `TrialComposer`/`TrialEditor`/`TrialPointsEditor` provide the AntdUI editing and draft/apply layer.
- **Settings.** `WorkbenchSettings` + `SettingsStore.Current` are persisted to `workbench.settings.xml` beside the EXE; `Validate()` enforces encoding ranges, and monitor actions are `关闭` / `告警` / `停止`. Relative log directories resolve against the EXE directory. `Execute` snapshots settings at start, so mid-run edits affect the next run only.
- **Manual controls.** `ManualControl`/`TimedMotion` provide the timed basic-debug motions; `MotorDiagnostics` owns the 22 read-only parameter queries (including the multi-reply UUID query). Both reuse `ICanLink` and the same monitor policies.
- **G474 path.** `G474Protocol.cs`/`G474Window.cs` are an independent text protocol (USART2, `TP=`/`TS=`/`TT=`/`T=18`) that also parses streaming telemetry; it must not run while the USB-CAN COM port is open.
- **Legacy UI (archived).** `WaveQueue.cs`, `WaveEditor.cs`, and `CurveEditor.cs` retain the old 20 Hz queue UI only for legacy regression coverage; the main Dashboard opens `TrialComposer`, not `WaveQueue`. Do not add new features or limits to legacy files.

## Safety and domain invariants

- Torque/current are **commands**, not measurements. Run CSV `target` is the motor setpoint, `feedback_*` is driver feedback, and the `start` event records that external torque was not collected. `group_iteration` counts attempted loops, not qualified cycles. Never describe output as measured torque, closed-loop, or pass/fail.
- The two enables (`电机使能`, `模式使能`) are **software permissions**, not hardware enable states.
- Position segments are relative: on first entry into position mode the cumulative output angle is read once, stored as the origin, and shared by every group and iteration. It is never reset per cycle. The absolute command is `origin + target`.
- A zero-current reply does **not** prove the shaft has stopped; if zero current is unconfirmed, the bench stop procedure is required. Zero current is attempted only if a motion command was actually sent.
- 20 Hz is nominal, not hard real-time. Serial reply latency, OS scheduling, and synchronous CSV I/O affect timing. Smooth previews are not a promise of motor tracking quality.
- A reply timeout must not cause a stale motion command to be retried. Late samples are skipped or stop the run according to configured policy. Preserve these semantics.
- The encoding-range and file validations are safety barriers (current/torque, servo current 0.1–409.5 A, position speed, timeout/late limits). Do not loosen one without updating the UI, validation, recipe loaders, logs, tests, and `README.md` together.
- Offline/simulated tests cannot replace bench acceptance for real motion, communication loss, 5-hour load, high DPI, or cross-screen behavior.

## File and data formats

- **Control-point CSV:** `time_s,value`; starts at 0 s, strictly increasing times, linear interpolation (or step-hold), ≤100,000 points. Legacy `time_s,torque_nm` is read as torque.
- **Trial XML:** root `MotorWorkbenchTrial version="1" waveVersion="4"`. Legacy `MotorWorkbenchQueue` versions 1–4 are loadable and converted; older builds cannot read the new trial format. Saves use temp-file + atomic replace.
- **Legacy queue XML:** `MotorWorkbenchQueue` versions 1–4, with `wave` attributes and nested CSV `point` elements.
- **Run CSV:** header-driven. Events include `start`, `sample`, `skipped_late`, `reply_timeout`, `position_reference`, `terminal`, and `end`; columns cover planned/actual dispatch/reply times, target, feedback, raw frames, position origin/command/feedback, temperatures, group, iteration, and segment-local time. Read new columns by name.
- **Run snapshots:** each trial run writes `yyyyMMdd-HHmmss-trial-<8hex>.csv` plus `.trial.xml` and `.settings.xml` snapshots. Default log directory is `Logs/` beside the EXE unless configured relative to it.
- **Device profile:** `workbench.settings.xml`; import/export uses the same XML schema.

## Conventions

- Source files are flat in the repo root and all root `.cs` files ship in the EXE. Put experiments in `tests/`, `ShellPrototype`, or a location excluded from the glob.
- Keep WinForms + AntdUI 2.4.19. Use `UiKit` helpers for consistent buttons, headings, colors, and version dialog.
- UI text, validation messages, and user documentation are Chinese; code identifiers are English.
- Adding a control mode requires coordinated updates: `QueueProgram.ModeNames`/units/peak tables (see the comment at `QueueProgram.cs:18`), an `Encos` encoder, validation, editor UI, Trial/queue XML, logs, and tests.
- Preserve compatibility: legacy queue/recipe files, legacy CSV headers, column-name-based log readers, and the old waveform editing regression path.

## Versioning and release workflow

- Follow `AGENTS.md`. `AssemblyInfo.cs` is the version source.
- When releasing a new version: bump `AssemblyInfo.cs`; add an entry at the top of `README_2_版本记录_v1.6.1.txt` and refresh its header; update the header and newest row/star in `README_3_版本清单_v1.6.1.txt`; update `README_1_开发_v1.6.1.txt`/`DEVLOG.md` for larger changes. Rebuild the EXE/ZIP and checksums when shipping.
- Release ZIPs, `.sha256` files, and pre-change backups live in the parent workspace `D:\上位机` (for example `MotorWorkbench-v1.1.1.zip` and `backups/`). ZIP layout and per-iteration rules are in `AGENTS.md` and `MIGRATION.md`.
- Pure documentation changes do not bump the software version; record them under `README_2`'s "文档变更".
- Git is local-only (no remote configured). The local executable is gitignored (`*.exe`) and must be rebuilt, not assumed to match the current source.

## Reference material (read-only unless the task asks)

- `README.md` — authoritative protocol tables, file formats, and current behavior.
- `docs\ENCOS调试技术手册+-+V1.20EAP.pdf` and `技术资料\` (parent workspace) — vendor manual and bench tooling.
- `..\G474_CANFD测试板 优化\G474_v1.1_vofa` — STM32 G474 firmware and VOFA+ configs for the legacy text-protocol path; it has its own Git history and version numbering.
- `LIMITS_REVIEW.md` — 2026-11-11 audit of the old hard-coded limits. It is partly superseded by the configurable rc2+ settings; keep it as history, not current behavior.
