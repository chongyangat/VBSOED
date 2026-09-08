# Legacy eye-acquisition smoke checks

Run from the VBSOED project root with the installed .NET 9 SDK:

```powershell
dotnet run --project Tools/LegacyEyeCaptureSmoke/LegacyEyeCaptureSmoke.csproj --configuration Release
```

An optional test-name fragment after `--` runs a subset. No NuGet test framework or Unity editor is required. The `.csproj` directly compiles the **production** `GazeDataSaver`, `GazeDataReceiver`, Quest `GazeDataSender`, `UDP`, legacy packet DTO/package sender and timestamp-provider interface. `Stubs.cs` supplies only the Unity/event/JSON/clock/monitor host boundary. The timestamp snapshot is a deterministic fake: these checks do **not** validate or replace the real four-timestamp algorithm. The OVR stub throws if accidentally called: the sender test preloads copied fields and runs one actual send/serialization iteration, without simulating SDK acquisition.

Coverage:

- The original `682ceb17` EyesTracking header and all 36 columns, including missing-value semantics.
- Header availability when Start returns, including a recording with no samples.
- One row per explicit delivery, no timestamp/sequence deduplication hiding duplicate event binding.
- Concurrent producers, queue order, Stop drain/flush and late-callback rejection.
- Independent successive sessions, direct Start-switch/OnDisable drain, closed file handles, startup failure and retry.
- Deterministic 8192-row overload and injected writer failure: explicit error/accounting, no silent loss claim, accepted rows drain on overload and the next session can recover.
- Coherent HMD position/rotation and immutable DTO/clock snapshots while disk formatting happens later.
- `de-DE` culture, invariant decimal/exponent vectors, non-finite or malformed vectors, preservation of other valid eyes.
- Actual Quest sender JSON under `en-US` and `de-DE`, preserving F3 precision, legacy keys, sequence and send-time field.
- Concurrent loopback string/byte UDP sends, including payloads larger than 1024 bytes; check the production receive-buffer size.
- Read-only Git-object guards for native DLL, native wrapper, online metrics, SDK eye acquisition, legacy DTO, four-timestamp synchronization and both output entry points versus `682ceb17`.
- Scene-source guard: only the UDP event invokes the saver; the Unity Update event and legacy analysis remain.

Temporary test recordings are created under a unique `VBSOED-LegacyEyeSmoke-*` OS temp directory and removed on completion. These are synthetic host tests, **not** Unity/Quest runtime tests, DLL algorithm validation, real network packet-loss tests or a performance benchmark. The UDP loopback test exercises the actual send methods but does not start the unchanged Unity UDP receive-thread lifecycle.

`Tools/RawEyeRecordingSmoke` and its pre-existing build artifacts are not used or modified.
