# 13-point manager lifecycle host checks

From the VBSOED project root:

```powershell
dotnet run --project Tools/EyeTrackingValidationManagerSmoke/EyeTrackingValidationManagerSmoke.csproj -c Release
```

The harness links the **current production** 13-point and 81-second managers,
both threaded writers and protocols, the validation metrics, and the eye codec.
Only Unity lifecycle, clock, value types, JSON serialization and Mirror transport
are host substitutes. Messages are delivered through registered production
handlers; CSV files and metadata are actually created and closed. Every run
preserves its own evidence under `bin/Release/net9.0/smoke-artifacts/`.

Checks cover both directions of task exclusion, the existing Quest/clock
readiness guards, full 39-target identity sequence and sample flush, foreign
messages, sample sequence/identity/timing integrity, terminal count mismatch,
Record event independence and watchdogs, cancellation and partial results,
disconnect, and writer failure. The deterministic clock avoids real-time waits.

This does **not** run a Unity player, render the task, use native JsonUtility,
send real Mirror packets, perform IL2CPP/Android builds, or measure a Quest.
