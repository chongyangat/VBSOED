# Eye / motion calibration bridge compile check

Run from the VBSOED project root, after finishing source edits:

```powershell
./Tools/LegacyEyeCaptureCompile/Compile.ps1 -Profile Both
./Tools/EyeMotionCalibrationCompile/VerifyBridges.ps1 -Profile Both
```

The second command selects the latest complete dependency build automatically.
For an explicit build, pass `-FreshCompileRoot 'D:/.../Temp/LegacyEyeCaptureCompile/<run>'`.
It is the caller's responsibility to rebuild dependencies after changing their
sources; selecting a successful older output is not source freshness validation.

The bridge check uses Unity's cached **Desktop manager** and **Android client**
`Assembly-CSharp.rsp` files. It preserves their compiler options, references,
defines and complete quoted C# source lists, then includes the new
`EyeMotionCalibrationAlignmentGuard.cs` and `EyeMotionCalibrationNokovBridge.cs`.
A missing cached source is an error, never a silently filtered entry.
New unrelated default-assembly sources absent from the cache are not discovered;
run a normal Unity import/compilation when validating such additions.

References to the rebuilt `GameMain.Runtime`, `MetaQuestProEyeGazeUDP` and
`GameLogic` outputs are substituted **only where those references already exist**.
In the current cache the default assembly does not reference the non-auto-referenced
hotfix `GameLogic` assembly; this tool does not invent a new dependency.

Every invocation creates a unique `Temp/EyeMotionCalibrationCompile` directory
containing response files, compiler logs, assemblies and a results manifest with
bridge source SHA-256 hashes. It never starts Unity, edits scene/prefab assets,
replaces Library assemblies, runs a native NOKOV plugin, builds an APK or tests
Quest behavior. Successful C# compilation is not Mirror weaving, IL2CPP, hardware
tracking, UI rendering or timing-accuracy validation.

## Mirror serialization verification route

An executable offline check is available (prefer a fresh PowerShell process to
avoid reusing previously loaded versions of Unity/Mirror assemblies):

```powershell
./Tools/EyeMotionCalibrationCompile/VerifyMessages.ps1 -Profile Both -FreshCompileRoot 'D:/.../Temp/LegacyEyeCaptureCompile/<run>'
```

It runs the installed repository Mirror IL postprocessor on each fresh Runtime
assembly **in memory**, fails on Error diagnostics, and verifies generated Read
and Write methods for the three messages and nested sample. It verifies that
the input DLL hash did not change. Woven DLLs/PDBs and diagnostics are saved only
under a unique `Temp/EyeMotionCalibrationWeaver` directory. This is a serialization
code-generation check, not packet round-trip, IL2CPP or headset verification.

The repository provides `Mirror.Weaver.ILPostProcessorHook` (Unity 2020.3+ path)
and `CompiledAssemblyFromFile` in `Assets/Mirror/Editor/Weaver/EntryPointILPostProcessor`.
For an independent offline check, use a **copy** of the freshly built
`GameMain.Runtime.dll` and its portable PDB, implement/supply `ICompiledAssembly`
with its exact compiler defines and resolved dependency paths, call
`WillProcess` then `Process`, and reject every Error diagnostic. References named
`Mirror.ref.dll` must resolve as the actual `Mirror.dll` runtime dependency for
`WillProcess`'s filename check. Retain the returned DLL/PDB only under Temp and
inspect generated readers/writers for `EyeMotionCalibrationControl`,
`EyeMotionCalibrationStatus`, `EyeMotionCalibrationBatch` and their nested sample
value types. Run both profiles because platform defines change call sites.

Avoid invoking `ILPostProcessorFromFile.ILPostProcessFile` on project or Library
assemblies: that helper overwrites its input and calls Unity `Debug.Log`.
A normal Unity build still supplies the authoritative Weaver and IL2CPP check.
