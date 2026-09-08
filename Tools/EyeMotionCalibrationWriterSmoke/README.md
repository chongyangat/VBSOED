# Eye motion calibration writer host regression

Run from the repository root with the .NET 9 SDK:

```powershell
dotnet run --project VR_project/VBSOED/Tools/EyeMotionCalibrationWriterSmoke/EyeMotionCalibrationWriterSmoke.csproj
```

This dependency-free console harness compiles the **production** calibration
writer, calibration protocol, and eye geometry codec. The only substitutes are
minimal `Vector3`, `Quaternion`, `NetworkMessage`, and `RigidPoseValue` host types.

Coverage:

- Fixed CSV schema, rectangular Session / Status / Eye / Nokov / End rows.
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
- Protocol stage boundaries at 0 / 5 / 10 / 22 / 34 / 46 seconds and active-stage
  classification; negative finite elapsed clamps to preparation, while NaN and
  either infinity fail explicitly with zero stage elapsed.
- Native subscriber snapshot isolation across sessions: an in-flight callback
  keeps the old subscription, whose stopped writer rejects the late frame; a
  fresh snapshot reaches only the new writer. Both CSVs contain only their own
  accepted frames, and test subscriptions are removed in a finally block.

Generated CSV files stay under `bin/.../smoke-artifacts/` and are retained for
inspection. No Unity editor, headset, Nokov system, or network service is needed.
These tests exercise host-side storage, **not** timing accuracy, Quest sampling,
Mirror serialization, native SDK callback correctness, or Unity compilation.
The two timeout cases intentionally take about ten seconds in total.
