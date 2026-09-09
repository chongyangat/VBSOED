# Eye motion calibration writer host regression

Run from the repository root with the .NET 9 SDK:

```powershell
dotnet run --project VR_project/VBSOED/Tools/EyeMotionCalibrationWriterSmoke/EyeMotionCalibrationWriterSmoke.csproj
```

This dependency-free console harness compiles the **production** calibration
writer, calibration protocol, and eye geometry codec. The only substitutes are
minimal `Vector3`, `Quaternion`, `NetworkMessage`, and `RigidPoseValue` host types.

Coverage:

- Fixed 146-column CSV schema, rectangular Session / Status / Eye / Nokov / End
  rows, and protocol version 2 in the existing `schemaVersion` column.
- Invariant numeric formatting under a decimal-comma culture; CSV quotes, commas,
  and the writer's single-physical-line newline encoding.
- Value snapshots, nonmatching-session rejection, an empty recording, complete
  queue draining, file-handle closure, idempotent Stop / Dispose, and rejection
  after stop.
- CreateNew collision safety, including byte-for-byte preservation of an existing
  file.
- Concurrent producers: no loss or duplicates and FIFO within each producer;
  deliberately no assumed global order between different threads.
- Writer I/O failure injected by disposing its private output stream; failure
  must be observable and Stop must not claim success. Reflection is limited to
  this fault test and the blocked-output tests; normal success-path tests call
  the public API.
- Independently blocked writes and flushes: Stop returns failure after its
  five-second budget, repeated Stop / Dispose return promptly, timeout does not
  imply dropped samples, and the worker retains ownership until released and
  closes safely. Late callbacks are rejected before and after worker completion.
- Deterministic queue overflow with one blocked in-flight sample and all 8,192
  pending slots filled: the next sample fails explicitly, admission closes, and
  every accepted row still drains in order before End and file closure.
- Raw-pose unavailability produces empty raw fields while render-only data
  survives; unsynchronized samples do not claim PC-time estimates.
- Protocol v2 boundaries at 0 / 10 / 15 / 25 / 37 / 47 / 59 / 69 / 81 seconds:
  Preparing (baseline instructions), Baseline, YawInstruction, Yaw,
  PitchInstruction, Pitch, ValidationInstruction, Validation, then Completed.
  Four 10-second instruction periods plus 5 / 12 / 12 / 12-second measurements
  total exactly 81 seconds. Checks include each exact boundary, midpoint, final
  representable instant before the next stage, and per-stage durations.
- Stable stage wire values 0–8, appended instruction values 9–11, and explicit
  instruction / measurement / active classification for all 256 byte values,
  including terminal and undefined enums. This catches the old enum-range test
  accidentally treating the appended instruction stages as inactive.
- Negative finite elapsed clamps to preparation, while NaN and either infinity
  fail explicitly with zero stage elapsed; completion remains stable for all
  tested finite elapsed values at or beyond 81 seconds.
- Instruction and measurement Eye / Status rows are both retained with distinct
  stage names, correct elapsed clocks, and unchanged eye / raw-head fields, so
  offline analysis can select measurement phases without losing instruction data.
- Native subscriber snapshot isolation across sessions: an in-flight callback
  keeps the old subscription, whose stopped writer rejects the late frame; a
  fresh snapshot reaches only the new writer. Both CSVs contain only their own
  accepted frames, and test subscriptions are removed in a finally block.

Generated CSV files stay under `bin/.../smoke-artifacts/` and are retained for
inspection. No Unity editor, headset, Nokov system, or network service is needed.
These tests exercise host-side storage, **not** timing accuracy, Quest sampling,
measurement-only valid-eye counting in the Unity collector, Mirror serialization,
native SDK callback correctness, or Unity compilation.
The two timeout cases intentionally take about ten seconds in total.

## PC first-person reconstruction geometry (2026-09-09)

The project also links the production `EyeMotionCalibrationProjection` helper.
Six extra host tests cover tracking TRS composition, render-only head selection,
finite/quaternion validation, known angular target errors, confidence/flag gates,
and independence from legacy/physics hits. Total: 20 tests. This does not execute
the Unity camera, UI, RenderTexture or headset optics.
