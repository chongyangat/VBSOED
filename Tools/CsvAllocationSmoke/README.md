# CSV formatting and allocation smoke tests

Run from the VBSOED repository root with Python 3.11+ and the installed Unity
2022.3.62f3 Editor:

```powershell
python Tools/CsvAllocationSmoke/run_unity_smoke.py `
  --unity 'D:/Program Files/unity/2022.3.62f3/Editor/Unity.exe' `
  --git 'C:/Users/zhouc/.cache/codex-runtimes/codex-primary-runtime/dependencies/native/git/cmd/git.exe' `
  --output 'D:/vrcontent/MOSAIC-VR/ValidationRuns/csv-gc-optimization-20260919'
```

The tool creates a timestamped, isolated Unity project under `--output`. It does
not open or modify the application project, alter the incremental-GC setting,
stop an existing Unity process, or require a headset or native motion-capture SDK.
The helper window is hidden. A timeout stops only the helper it started.

The independent baseline is extracted with `git show` from
`f8fd26dd73e0a429c3966607bab8ebbbda9972d6` by default. `--baseline` can select a
different compatible commit. Gaze, hand and network writer classes are renamed
`Legacy*`; the former eye-geometry codec is independently extracted as well.
Production and legacy formatting/queue code are unchanged apart from
`private` → `internal` visibility in the **isolated copies**, allowing typed
calls without reflective boxing in the allocation measurement. Production value
types and the Unity runtime are used; external events, clock snapshots and DTOs
are deterministic host adapters. The network UTC+8 adapter keeps the original
`FormatTimestamp` implementation. The smoke project is not a whole-game build.

The suite checks:

- The original 92 gaze columns plus the new epoch column, 60-column hand and 23-column network lines against the
  baseline, including valid full eye geometry, no-hit and unavailable geometry,
  unknown decode enum, missing fields and four cultures.
- Numeric extrema, rounding boundaries, NaN/infinity, integer extrema, date
  formats, decimal-comma and custom negative-sign cultures, and oversized-format
  compatibility fallback.
- UTF-8 output, newline variants, long-row buffer growth and one AutoFlush per row.
- 2,000 queued rows per writer, immediate stop/drain, FIFO/complete line equality,
  closed-file ownership, and absence of old rows in a new session.
- A stream blocked for more than 1.2 seconds: network Stop must wait for the
  writer and drain accepted work before disposal. Concurrent calls after closure
  and a producer already waiting at the admission lock must be rejected.
- Warmed formatting + `CsvLineBuffer` + `StreamWriter` UTF-8 writes to a
  pre-created nonallocating stream under **actual Unity Mono**. The original
  `ToString` code is a positive allocation control for every writer.

`ProfilerRecorder` collects `GC.Alloc` on the current thread only. The primary
quantity is **allocation events per row**, not allocated bytes. Unity 2022.3 may
report its `Value` unit as `TimeNanoseconds`; those raw values are retained with
their unit and must not be labelled bytes. No MiB/s or live-session GC reduction
is inferred from this isolated measurement. Separate date-only diagnostics help
explain remaining events without replacing the runtime's date formatting.

Outputs include `test-results.csv`, `summary.json`, the complete drained CSVs,
the Unity log, source/baseline manifests and an `execution.json` check that all
original input files remained unchanged. Startup allocation, queue admission,
sensor/network traffic, full application behavior and real-disk timing remain
outside the allocation microbenchmark; they need a new live Profiler capture.
