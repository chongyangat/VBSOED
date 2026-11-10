# Legacy-compatible eye-acquisition smoke checks

Run from the VBSOED project root with the installed .NET 9 SDK:

```powershell
dotnet run --project Tools/LegacyEyeCaptureSmoke/LegacyEyeCaptureSmoke.csproj --configuration Release
```

An optional test-name fragment after `--` runs a subset. No NuGet test framework or Unity editor is required. The `.csproj` directly compiles the **production** `GazeDataSaver`, `GazeDataReceiver`, Quest `GazeDataSender` and its `Geometry` partial, `EyeGeometrySample`/codec, `UDP`, legacy packet DTO/package sender and timestamp-provider interface.

`Stubs.cs` supplies the Unity/event/JSON/clock/monitor host boundary and **synthetic** SDK/Physics providers. Unconfigured SDK/Physics calls throw; geometry tests explicitly install deterministic eye poses, read times and hit/miss responses. Transform/quaternion operations are small host math adapters, with the SDK-v72 handedness conversion copied into a test adapter. These tests exercise production sampling control flow and geometry calculations using known synthetic inputs, **not hardware/native SDK semantics or a Unity scene**. The clock snapshot is also fake: these checks do not validate or replace the real four-timestamp algorithm.

Coverage:

- The exact original `682ceb17` EyesTracking **first 36 column names/order and data semantics**, with 56 unchanged geometry columns and the new sceneLoadEpoch column appended (93 total), including missing-value semantics.
- Header availability when Start returns, including a recording with no samples.
- One row per explicit delivery, no timestamp/sequence deduplication hiding duplicate event binding.
- Concurrent producers, queue order, Stop drain/flush and late-callback rejection.
- Independent successive sessions, direct Start-switch/OnDisable drain, closed file handles, startup failure and retry.
- Deterministic 8192-row overload and injected writer failure: explicit error/accounting, no silent loss claim, accepted rows drain on overload and the next session can recover.
- Coherent HMD position/rotation and immutable DTO/clock snapshots while disk formatting happens later.
- `de-DE` culture, invariant decimal/exponent vectors, non-finite or malformed vectors, preservation of other valid eyes.
- Actual Quest sender JSON under `en-US` and `de-DE`, preserving F3 precision, legacy keys, sequence and send-time field, with and without the optional geometry extension.
- Concurrent loopback string/byte/counted reusable-buffer UDP sends, including payloads larger than 1024 bytes; check the production receive-buffer size, exact count (no stale capacity bytes), and immediate caller reuse after synchronous SendTo.
- Buffered sender: 80 whole-packet comparisons against the previous formatting recipe across four cultures (including a custom negative sign), missing/nonfinite/extreme vectors and timing, and optional geometry. Field order, F3 float precision, R doubles, sequence, send-time boundary and missing-value conventions stay unchanged.
- Caller-owned Base64 buffers match an independent 170-byte little-endian BinaryWriter reference, including NaN payload bits and negative zero. Growing and shrinking UTF-8 content preserves Unicode/replacement bytes and excludes stale tails.
- A warmed 4096-packet send-loop allocation microcheck runs on .NET 9 with a stubbed socket-send boundary. It checks that repeated formatting/encoding does not allocate per packet. The independently allocating reference is a positive control, **not** an old-runtime allocation baseline; this does not measure Unity Mono/IL2CPP, SDK/socket allocations, Quest FPS or GC pauses.
- Read-only Git-object guards for the retained native DLL, native wrapper, legacy metrics implementation, original SDK/display-eye acquisition and four-timestamp synchronization versus `682ceb17`; the legacy package sender body and original DTO field names/types/order are preserved, allowing only the added `eyeGeometryV1` string.
- Scene-source guard: only the UDP event invokes the saver; the Unity Update event remains serialized. Collection does not register `EyesTrackingMetricsSystem` or construct/start/stop a derived Gaze output, while the raw Eyes start/stop, other registered systems, actual-file manifest reconciliation and legacy Gaze import/event contract remain.
- Fixed 170-byte/base64 v1 geometry codec: float/double bit-exact round trips (including negative zero/subnormal values), exact length, version handling and malformed/inconsistent-data rejection.
- New CSV columns distinguish true unshifted hit, raycast miss, invalid SDK read, missing old-peer extension, malformed extension and unsupported version. Legacy display-offset points are untouched. Queued extension snapshots survive later DTO mutation.
- Capture-session/sequence annotations (`New`, `Repeat`, `OutOfOrder`, wraparound) retain every accepted packet row.
- Existing 36-column files are rejected byte-for-byte unchanged rather than silently receiving 92-column rows.
- Real send-loop payload with optional geometry: representative data and nine extreme legacy F3 coordinates (including `float.MaxValue`) remain within 1200 UTF-8 bytes; locale does not change payload bytes.
- Same SDK call supplies scientific rays and time; left/right origins and directions remain independent and use the explicit rig transform. Combined hit uses one raycast with `QueryTriggerInteraction.Ignore` and no display offset.
- LateUpdate fallback represents no-legacy-hit and invalid frames; a same-frame fallback does not query SDK/raycast again. Low-confidence rays remain recorded while hit raycasting is gated. Missing rig/invalid eye cannot invent binocular world geometry.

The expanded suite has 31 test cases, including the calibration-hook regression and four buffered-encoding checks. A payload-size assertion is not a path-MTU or no-fragmentation guarantee for arbitrary VPN/network headers.

Temporary test recordings are created under a unique `VBSOED-LegacyEyeSmoke-*` OS temp directory and removed on completion. These are synthetic host tests, **not** Unity/Quest runtime tests, sensor accuracy/completeness/capture-time validation, DLL algorithm validation, real network packet-loss tests or a performance benchmark. The UDP loopback test exercises the actual send methods but does not start the unchanged Unity UDP receive-thread lifecycle.

`Tools/RawEyeRecordingSmoke` and its pre-existing build artifacts are not used or modified.

## Collector / researcher boundary

The PC collector now starts only the raw `EyesTracking_*.csv` eye recorder.
`EyesTrackingMetricsSystem`, its event contracts and the native DLL are retained
without automatic registration. New collection sessions therefore do not create
`GazeTracking_*.csv`; the research application's offline pipeline owns that
derived output. Other recording modules and the Quest / Mirror / clock data flow
are unchanged. The manifest still discovers files that actually exist, including
legacy Gaze files; it does not declare a future derived file.

To deliberately restore online analysis later, restore both the metrics system
registration and its SchemeSys Gaze start/stop calls together. Restart the PC
application (or stop and re-enter Unity Play mode) to apply the lifecycle change;
changing source does not unregister an instance in an already-running session.
