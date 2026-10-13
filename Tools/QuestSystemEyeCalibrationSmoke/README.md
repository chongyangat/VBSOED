# Quest system eye calibration backend smoke checks

The executable links the production `QuestSystemEyeCalibrationAdb.cs` directly. Default execution uses fake ADB responses and local child processes only; it does not send commands to a headset.

From the repository root:

```powershell
dotnet run --project Tools/QuestSystemEyeCalibrationSmoke/QuestSystemEyeCalibrationSmoke.csproj --configuration Release
dotnet build Tools/QuestSystemEyeCalibrationSmoke/BackendCompatibility.csproj --configuration Release
```

The second command separately checks the Unity 2022 .NET Standard 2.1 API surface. Checks cover unique authorized Quest Pro selection, refusal of unauthorized/offline/ambiguous devices, exact command arguments, launch failures and timeouts, retained device serial for recovery, Activity visibility versus historical records, concurrent stdout/stderr draining, argument quoting, bounded child-process cancellation, and bundled ADB discovery.

The production PC manager now separates page launch from the operator's **Start 校准** action. If `CalibrationNuxActivity` is already visible, it adopts that page instead of launching a second one; Start is still a separate operator action when the Start card is visible. A historical `CalibrationNuxActivity` record with missing visibility fields is not treated as active automatically: the bridge checks the current top Activity, adopts only when that evidence confirms the page, and otherwise continues the normal launch path. For a new or adopted Start card, the second action waits for the visible input window in `dumpsys input`, requires the Start card in `dumpsys activity top`, and sends one `shell input touchscreen -d <display> tap 342 398`. It reads the view once afterward; if the Start card is still visible, it tries one display-targeted `dpad` confirmation and observes the card once more. If the card cannot be read, it skips input to avoid advancing a later calibration step. While the calibration page remains visible, the manager checks the accessibility XML and sends a targeted tap only when it finds a unique enabled/clickable completion control: the stable exit-confirmation node, or a Guidebook Done/Confirm/Continue control together with a completion marker such as `Calibration is complete`. A transient confirmation failure is retried at most three times; generic intermediate controls remain ignored. A successful ADB input command is reported as sent, not as proof that Meta's private calibration page accepted it. The smoke suite covers fresh launch, existing-page adoption, stale/unknown Activity records, the separate PC Start action, VR display selection, the Start precondition, post-input observation, guarded fallback, completion parsing and bounded retry behavior. The default `StartAsync(token)` remains the legacy manual flow for older integrations.

Automatic return checks additionally cover selecting one truly resumed and visible experiment among multiple historical app versions, rejecting similar package-name prefixes, preserving the captured component and Activity/task identity, refusing to start calibration without a known return target, refusing to steal another app's foreground, refusing to cold-start a destroyed experiment, tolerating known transition frames after intent delivery, idempotent return when the target is already visible, manual reopening with a rebuilt-state notice, rejecting `Status: ok` without observed foreground return, and detecting the dynamic 1280x800 `AndroidPanelLayer-com.oculus.systemux-#main` XR pause card. The bridge does not send a guessed center tap: Quest exposes this card as a non-focusable Meta-private virtual display, so ordinary ADB input returns successfully without dispatching to Resume. The operator must select Resume in the headset and then use PC “重试返回”; the smoke suite verifies this failure is explicit and never claims a false dismissal.

Optional read-only real-device query (substitute the authorized serial):

```powershell
dotnet run --project Tools/QuestSystemEyeCalibrationSmoke/QuestSystemEyeCalibrationSmoke.csproj --configuration Release -- --query 230YC01D7L00RW Tools/scrcpy/scrcpy-win64-v4.1/adb.exe
```

Optional real-device launch, which opens the system calibration page in the connected Quest Pro. First open the desired VBSOED experiment version in the headset and keep it visible; otherwise startup fails before sending the calibration intent:

```powershell
dotnet run --project Tools/QuestSystemEyeCalibrationSmoke/QuestSystemEyeCalibrationSmoke.csproj --configuration Release -- --start Tools/scrcpy/scrcpy-win64-v4.1/adb.exe
```

Optional complete real-device roundtrip, for use only when a participant is wearing the awake headset with their selected experiment open:

```powershell
dotnet run --project Tools/QuestSystemEyeCalibrationSmoke/QuestSystemEyeCalibrationSmoke.csproj --configuration Release -- --roundtrip Tools/scrcpy/scrcpy-win64-v4.1/adb.exe
```

This explicit mode uses one production backend instance to capture the foreground experiment, start calibration, and observe its visibility every two seconds. It first requires a visible calibration observation, then two successful invisible observations before trying return. Observation ends after 180 seconds; it never closes or cancels the headset calibration itself. Output includes the captured return component and the verified return result. Default smoke execution does not enable this mode.

The return command is `am start -W -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -n <captured-component> -f 0x10000000`. The project's merged Android manifest declares UnityPlayerActivity as `singleTask`; the only requested flag is `FLAG_ACTIVITY_NEW_TASK`. Android documents that an existing matching task is brought forward with its previous state. See [Android Intent flags](https://developer.android.com/reference/android/content/Intent#FLAG_ACTIVITY_NEW_TASK) and [activity launch modes](https://developer.android.com/guide/topics/manifest/activity-element#lmode). The bridge does not request task reset, clear-top, clear-task, or force-stop. It only sends this return command if the captured original Activity/task still exists with a live process and the current foreground is the selected app or a known system home/shell. Returning through the same backend instance is required.

Launch success means Android returned `Status: ok`; it does not establish successful calibration. Visibility query failure is unknown and must not be used as proof that calibration ended. A successful invisible result says only that the Activity is no longer displaying. Return success additionally requires the selected component to be resumed and visible. If the participant has manually reopened that same component, the backend recognizes it without sending another start command and reports that the original Activity was rebuilt. It does not claim that a scene, recording, or calibration outcome was restored. This bridge never calls `kill-server`, force-stops Android apps, or modifies recording/session data.
