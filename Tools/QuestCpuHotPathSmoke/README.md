# Quest CPU hot-path host regression

Run `dotnet run --project Tools/QuestCpuHotPathSmoke -c Release` with Python 3 and
.NET 9 installed. This does not start Unity, a native SDK client, ADB, or a build.

The actual production `NetworkPerformanceMonitor.Data`, `.Storage`, and
`.Statistics` partial classes are linked into the harness. A pre-build extractor
copies the exact production marker pool and snapshot accessor method bodies into
a host wrapper; Unity lifecycle and native SDK acquisition are not executed.
It also checks that the Android branch keeps legacy marshaling/pointer copying,
uses the scratch array, and retains per-frame dictionary clearing.

The oracle independently filters and fully sorts the recorded ring contents,
using the prior median and percentile interpolation definitions. Tests cover
empty/single/even/odd windows, repeated values, invalid values, NaN/infinity,
zero, many ring wraps, replacement, resets, independent links and concurrent
window reads. Marker tests cover duplicate/changing/disappearing IDs, empty
frames, stale-field reset, peak-bounded reuse and independent copied snapshots.

Allocation results and timings are .NET host microbenchmarks only. They exclude
Unity/IL2CPP, full SDK marshaling, native callbacks, transport and the device's
GC pauses. They must not be reported as measured Quest FPS or byte savings.
Quest old SDK decoding and the build's existing incremental-GC policy stay
unchanged; arrival/clock/sequence capture is not moved out of the callback lock.
