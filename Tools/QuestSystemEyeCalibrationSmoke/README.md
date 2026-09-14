# Quest system eye calibration backend smoke checks

The executable links the production `QuestSystemEyeCalibrationAdb.cs` directly. Default execution uses fake ADB responses and local child processes only; it does not send commands to a headset.

From the repository root:

```powershell
dotnet run --project Tools/QuestSystemEyeCalibrationSmoke/QuestSystemEyeCalibrationSmoke.csproj --configuration Release
dotnet build Tools/QuestSystemEyeCalibrationSmoke/BackendCompatibility.csproj --configuration Release
```

The second command separately checks the Unity 2022 .NET Standard 2.1 API surface. Checks cover unique authorized Quest Pro selection, refusal of unauthorized/offline/ambiguous devices, exact command arguments, launch failures and timeouts, retained device serial for recovery, Activity visibility versus historical records, concurrent stdout/stderr draining, argument quoting, bounded child-process cancellation, and bundled ADB discovery.

Optional read-only real-device query (substitute the authorized serial):

```powershell
dotnet run --project Tools/QuestSystemEyeCalibrationSmoke/QuestSystemEyeCalibrationSmoke.csproj --configuration Release -- --query 230YC01D7L00RW Tools/scrcpy/scrcpy-win64-v4.1/adb.exe
```

Optional real-device launch, which opens the system calibration page in the connected Quest Pro:

```powershell
dotnet run --project Tools/QuestSystemEyeCalibrationSmoke/QuestSystemEyeCalibrationSmoke.csproj --configuration Release -- --start Tools/scrcpy/scrcpy-win64-v4.1/adb.exe
```

Launch success means Android returned `Status: ok`; it does not establish successful calibration. Visibility query failure is unknown and must not be used as proof that calibration ended. A successful invisible result says only that the Activity is no longer displaying. This bridge never calls `kill-server`, force-stops Android apps, or modifies recording/session data.
