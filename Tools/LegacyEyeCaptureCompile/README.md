# Real Unity-reference compilation check

Run from PowerShell:

```powershell
./Tools/LegacyEyeCaptureCompile/Compile.ps1
```

The script selects cached Unity 2022.3 Editor response files for the PC server
and Android profiles, and compiles the current production sources for
`MetaQuestProEyeGazeUDP`, `GameMain.Runtime`, and `GameLogic` in dependency order.
References to assemblies rebuilt in this run point to the new output, not stale
Unity cache assemblies. Remaining SDK/Unity references and compiler options
come from Unity's real cached response files, without test stubs.

Every invocation writes only to a new unique `Temp/LegacyEyeCaptureCompile`
directory. It does not launch Unity, replace Library assemblies, import assets,
run Mirror weaving, build an APK, or verify runtime/device behavior. A successful
result is C# source/reference compatibility verification, not a Unity or Quest
runtime test. Keep normal Unity compilation/build and device verification as
separate checks.
