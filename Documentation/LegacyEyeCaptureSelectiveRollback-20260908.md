# Legacy eye analysis baseline with selective capture fixes

## Request and Git safety

On 2026-09-08 the user requested a rollback to `682ceb17`, followed by
independently verifiable capture fixes and a Git commit. This is **not** a
replacement of the third-party fixation algorithm.

- Baseline: `682ceb17` (`fix(recording): preserve complete product movement sessions`).
- Previous HEAD: `38c67491` (`眼动重大变更`).
- Recoverable previous HEAD: `backup/before-eye-682-selective-20260908-165045`.
- Pre-existing tracked worktree snapshot:
  `refs/codex/backups/before-eye-682-selective-20260908-165045`
  (`536463f714c282a0a065b4264367a150bcad13cd`).
- Used `git reset --keep 682ceb17`, not a hard reset or file cleanup.
- Existing edits in `ExperimentSchemeDataFileCatalog.cs` and
  `Assets/XR/Settings/Open XR Package Settings.asset` remain outside this change.
  Existing untracked FunctionalVision files, documentation, build artifacts and
  smoke-test outputs are not removed or included in this commit.
- The separate `EyeTrackingResearcher` repository is not changed.

## Boundaries deliberately preserved

The third-party `EyeTrackingNative.dll`, `NativeFixationDataModule.cs`,
`EyesTrackingMetricsSystem.cs`, `GetGazePoint.cs`, `PointDraw.cs`, gaze DTO,
`UDPClockSync.cs`, and experiment start/stop file-registration entry points
remain identical to `682ceb17`.

Consequently:

- Original native analysis remains the production path: 40-pixel threshold,
  100-ms minimum fixation duration, original PC Update input and timing contract.
- Recording still produces both `EyesTracking_*.csv` (36 columns) and
  `GazeTracking_*.csv` (15 columns), with the original column order/definitions.
- Legacy ray construction, display-offset point meaning, three-decimal-place
  network coordinates and configured sampling/sending intervals are unchanged.
- No C# spherical-angle detector, protocol-v2 ray/surface expansion, 107-column
  Eyes CSV, 88-column Gaze CSV, new confidence filter or sender FIFO is restored.
- No four-timestamp clock-sync algorithm, IP, Mirror rate, hand/avatar/QuestPose
  module, XR build configuration, or researcher analysis is changed.

Preserving this baseline supports comparison with existing experiments; it is
not a claim that the closed-source DLL has been scientifically validated.

## Selected capture fixes

1. **Exactly one saving callback per received gaze datagram in Launcher.**
   Remove only `OnReceivedGazePointInUpdate -> GazeDataSaver.OnRecieved`.
   Retain the packet callback for Eyes recording and the Update callback for
   display and the original fixation analysis.
2. **Recording lifecycle and low-overhead persistence.** Set the CSV path and
   create its header before accepting samples. Freeze each recording's path;
   Stop's directory argument cannot replace that CSV path. Close admission,
   drain accepted snapshots and flush before Stop returns. Capture HMD and
   clock-sync state with each accepted row; format on the background writer and
   reuse a buffered writer within a session instead of reopening per row. Flush
   periodically (250 ms) and at Stop. A queue-capacity (8192 rows) or I/O failure
   explicitly closes Eyes admission and reports an error, rather than claiming
   a complete recording. Accepted/written/flushed counters remain inspectable.
3. **Locale-independent wire parsing/serialization.** Parse exactly three
   finite coordinates using invariant culture; malformed vectors become invalid
   points rather than terminating the receive callback. Serialize the same
   legacy F3 coordinates with invariant decimal points. No coordinate conversion
   or additional precision change is introduced in the wire format.
4. **UDP buffer safety.** Increase the reusable receive array from 1024 to 65535
   bytes. Use a per-call send buffer rather than a mutable shared buffer; remove
   the redundant 1024-byte allocation before UTF-8 encoding. Socket timing
   boundaries and clock-sync formulas are unchanged.

## Timestamp and completeness limits

- API-read time is the Quest-local time of the existing SDK read, not physical
  eye-camera exposure time. `EyeGazesState.Time` remains the SDK pose-expression
  time returned for `Step.Render`. Mapping to PC still subtracts the existing
  clock-sync snapshot offset.
- The first date/time columns retain their PC callback-time meaning, not the
  later disk-write time. HMD columns remain the latest available PC-side HMD
  snapshot, not a newly hardware-synchronized eye/HMD sample.
- Eyes rows represent accepted received **datagrams**, not unique physical
  sensor samples. The baseline sender may resend the same sampled pose at its
  configured interval; this patch does not deduplicate those transmitted packets
  or alter the native detector's input cadence.
- Larger buffers do not make UDP lossless. These changes do not prove device
  sampling rate, packet-delivery completeness, clock-sync accuracy or physical
  eye timestamp accuracy.
- Session admission isolates callbacks already associated with a recorder
  session. The unchanged protocol has no recording ID; it cannot identify an old
  datagram still in the network/processor queue before entering the callback.
- Stop waits for the writer, so a slow disk can delay Stop. StreamWriter.Flush
  does not promise survival of power loss. While recording, a live file reader
  must use `FileShare.ReadWrite`; ordinary readers can open the closed CSV after
  Stop. The existing scheme catalog checks file existence, not live contents.
- On overflow the first refused row increments the rejection counter and closes
  admission. Subsequent callbacks while closed are ignored, not counted as
  individual rejections. An incomplete-session error is therefore essential;
  counters do not establish end-to-end sample completeness.
- This conservative selection intentionally does not claim to solve the
  baseline's independently read Transform/SDK geometry-time correspondence.
  Changing that geometry requires a separate input-contract validation.

## Validation

Passed on 2026-09-08:

- `Tools/LegacyEyeCaptureSmoke`: **16/16** host regression tests pass, compiling
  the actual production recorder, receiver, sender, UDP and legacy DTO sources.
  Includes original 36-column headers/values; empty recording; concurrent input
  and Stop; successive sessions; HMD/DTO/clock snapshots; invariant sender and
  receiver; startup failure; overflow; injected write/flush failures; concurrent
  loopback sends; preserved baseline source hashes and single scene binding.
- `Tools/LegacyEyeCaptureCompile/Compile.ps1`: **6/6** compilations pass using
  Unity 2022.3.62f3's actual compiler and cached SDK/Unity reference assemblies:
  `MetaQuestProEyeGazeUDP`, `GameMain.Runtime`, `GameLogic`, each for the Desktop
  and Android Editor define/reference profiles. Only existing CS0414 unused-field
  warnings remain. Output is isolated under `Temp/LegacyEyeCaptureCompile`;
  existing Library assemblies are not replaced.
- `git diff --check` passes. Protected legacy/native/clock source files match
  `682ceb17`; the two unrelated tracked edits match the pre-task snapshot.

The host tests stub Unity/JSON/clock boundaries and never invoke the eye SDK or
native fixation DLL. The separate compiler checks use real Unity references,
but do not run Unity, import assets, run Mirror weaving or IL2CPP. Neither check
is a Quest runtime/performance or closed-source algorithm validation.

No APK build or device installation is part of this request. Git rollback does
not change the APK already installed on Quest; use a build from this source
revision for a paired PC/Quest experiment.
