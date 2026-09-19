# Nokov frame reader smoke tests

Run with Python 3.11+ and the same installed Unity version as the project:

```powershell
python Tools/NokovFrameReaderSmoke/run_unity_smoke.py --unity 'D:/Program Files/unity/2022.3.62f3/Editor/Unity.exe' --output 'D:/vrcontent/MOSAIC-VR/ValidationRuns/mocap-gc-optimization-20260919'
```

The runner copies the current production `Client.cs`, `NokovFrameReader.cs`, and unchanged `CSNokovSDK.dll` into an independent minimal Unity project. Unity runs hidden in batch mode and exits after the tests. The existing application project and running Unity instances are untouched. Copied-input hashes, the Unity version, Mono runtime, actual SDK sizes/offsets, test results, and allocation measurements are recorded in each timestamped output directory.

The native fixtures use the real SDK `sFrameOfMocapData` and `Marshal.StructureToPtr`. The differential oracle uses the original full `Marshal.PtrToStructure` decoder and independently copies its skeleton and unlabeled-marker pointees before comparing every field consumed by the application. Tests cover empty/populated/boundary counts, growth/shrink/refill, native-buffer lifetime, malformed counts/null pointees, lazy shared data, two concurrent callbacks, reentrant callbacks, and callback exception recovery. No `CNokovSDK.CreateClient` call or native SDK connection is made.

Warm steady loops use Unity's `ProfilerRecorder` for `GC.Alloc`, filtered to the current thread and retaining individual events. Fixture setup, warm-up, output and assertions are outside the measured loop. The old full decoder is an allocating positive control. Reader and callback loops must produce zero allocation events after warming their capacity. `GC.GetAllocatedBytesForCurrentThread` is recorded only as a diagnostic: in this Unity Mono version it exists but returned zero even for the old allocating decoder, so it cannot validate allocation behavior.

The recorder follows Unity's [current-thread GC.Alloc example](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/Unity.Profiling.ProfilerRecorderOptions.CollectOnlyOnCurrentThread.html). The report preserves the recorder's actual value unit rather than assuming every value represents bytes. These are synthetic managed-path measurements, not measured end-to-end network latency, GC-pause improvement, or a hardware acceptance test.
