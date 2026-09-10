# 13-point eye validation host checks

Run from the collection project root:

```powershell
dotnet run --project Tools/EyeTrackingValidationSmoke/EyeTrackingValidationSmoke.csproj -c Release
```

`UnityEditorPath` can be overridden with `-p:UnityEditorPath=...`. This harness links the actual production metric, protocol, writer, scientific geometry and pose payload sources. It references the installed Unity CoreModule and the project's actual Mirror assembly; it provides no replacement Unity vector, protocol or algorithm implementations. All synthetic expected angular values are computed analytically.

The 27 checks cover known bias/noise, independent eye origins, confidence 0.5, invalid/repeated/untimed data, timestamp/application gaps, phase/target boundaries, equal weighting despite unequal sample counts, incomplete and absent data, head-motion metadata, target identities, reproducible 13-point permutations, and invariant CSV output. The actual background writer is exercised with invalid and repeated rows, foreign sessions, value-copy retention, 39 complete trials (4,719 sample rows), cancellation with all data present, draining and file closure, repeated stop/dispose, refusal of late writes, CSV/event escaping and `CreateNew` protection. Three additional failure-path checks inject `StreamWriter.Flush`/`Dispose` exceptions into an empty, idle writer under its own queue lock, without changing production APIs. They verify that the independent events handle closes, `End` is flushed, both cleanup errors are retained when both writers throw, and `Stop`/the report cannot falsely succeed. Results with source SHA-256 values and a clearly labeled synthetic report are emitted into a unique `results` subdirectory.

Metric/report semantics:

- Only valid, timed, distinct SDK expression timestamps in `Measuring` contribute to estimates. All application reads remain in the raw CSV and `AllRows`; duplicates are explicit SDK repeat flags or actually reused expression timestamps. Confidence is not thresholded.
- Angular accuracy uses each eye's own origin. Precision uses signed horizontal/vertical target-direction residuals: SD uses sample variances (`n-1`); RMS-S2S uses only adjacent valid distinct samples with positive expression and application intervals no greater than 50 ms. Invalid, duplicate, untimed, phase and trial boundaries break RMS pairs.
- `TimeInterval*` describes intervals between distinct expression timestamps in a measurement trial, including intervals around invalid geometry and intervals over 50 ms. `LargeGapCount`, `NonMonotonicTimestampCount`, and maximum application-read interval expose timing quality separately from the RMS pairs.
- At least 20 distinct timed valid samples, 2 s summed valid continuous intervals, and 50% unique valid row coverage are software sufficiency thresholds for each trial/eye. They do not reject errors based on gaze distance and are not hardware certification thresholds.
- Sufficient repetitions have equal weight per target; target means have equal weight overall. Means of trial medians/P95 are named accordingly. Partial estimates retain contributing counts and cannot pass whole-task sufficiency. Missing values require checking `HasMetrics`/`HasPrecision`/`HasRms`; unavailable CSV metrics are blank.
- Head movement reports the render pose's maximum displacement in Quest TrackingSpace metres and maximum angle relative to the first valid measurement render pose. It does not imply an eye-synchronous pose or enforce physical head immobilization.

These are host checks, not Unity scene, headset, display-onset, Meta sensor or hardware accuracy tests. A successful report's `QualitySufficient` means the recorded data meet declared software sample-sufficiency thresholds, not that the participant or tracker passed a particular accuracy specification. Actual 13-point trial data must be collected on Quest after system calibration.
