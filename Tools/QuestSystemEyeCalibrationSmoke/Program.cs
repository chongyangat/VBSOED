using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameMain;

internal static class Program
{
    private static int assertions;
    private static string Executable => Environment.ProcessPath;
    private const string ExperimentComponent = "com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Experimental/com.unity3d.player.UnityPlayerActivity";
    private static readonly string[] LaunchArguments =
    {
        "-s", "PRO123", "shell", "am", "start", "-W", "-n",
        "com.oculus.guidebook/.CalibrationNuxActivity", "--es", "uri", "/calibration_nux/EYE"
    };
    private static readonly string[] CalibrationInputArguments =
    {
        "-s", "PRO123", "shell", "dumpsys", "input"
    };
    private static readonly string[] AutoStartTapArguments =
    {
        "-s", "PRO123", "shell", "input", "touchscreen", "-d", "363", "tap", "342", "398"
    };
    private static readonly string[] ActivityTopArguments =
    {
        "-s", "PRO123", "shell", "dumpsys", "activity", "top"
    };
    private static readonly string[] AutoStartDpadArguments =
    {
        "-s", "PRO123", "shell", "input", "dpad", "-d", "363", "keyevent", "KEYCODE_DPAD_CENTER"
    };
    private static readonly string[] CalibrationUiDumpArguments =
    {
        "-s", "PRO123", "shell", "uiautomator", "dump", "--compressed", "/sdcard/mosaic_calibration_ui.xml"
    };
    private static readonly string[] CalibrationUiReadArguments =
    {
        "-s", "PRO123", "shell", "cat", "/sdcard/mosaic_calibration_ui.xml"
    };
    private static readonly string[] CalibrationUiRemoveArguments =
    {
        "-s", "PRO123", "shell", "rm", "-f", "/sdcard/mosaic_calibration_ui.xml"
    };

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--query")
        {
            var backend = new QuestSystemEyeCalibrationAdb(Array.Empty<string>(), args[2]);
            var result = await backend.QueryVisibilityAsync(args[1]);
            Console.WriteLine("Success=" + result.Success + " IsVisible=" + result.IsVisible + " Serial=" + result.Serial);
            Console.WriteLine(result.Message);
            return result.Success ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--start")
        {
            var backend = new QuestSystemEyeCalibrationAdb(Array.Empty<string>(), args[1]);
            var result = await backend.StartAsync();
            Console.WriteLine("Success=" + result.Success + " Serial=" + result.Serial);
            Console.WriteLine(result.Message);
            return result.Success ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--roundtrip")
        {
            var backend = new QuestSystemEyeCalibrationAdb(Array.Empty<string>(), args[1]);
            var started = await backend.StartAsync();
            Console.WriteLine("Started=" + started.Success + " Serial=" + started.Serial + " ReturnComponent=" + started.ReturnComponent);
            Console.WriteLine(started.Message);
            if (!started.Success) return 1;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(180)))
            {
                try
                {
                    bool observedVisible = false;
                    int absentCount = 0;
                    while (true)
                    {
                        var visibility = await backend.QueryVisibilityAsync(started.Serial, deadline.Token);
                        Console.WriteLine("Calibration query success=" + visibility.Success + " visible=" + visibility.IsVisible);
                        if (visibility.Success && visibility.IsVisible) observedVisible = true;
                        absentCount = visibility.Success && !visibility.IsVisible && observedVisible ? absentCount + 1 : 0;
                        if (absentCount >= 2)
                        {
                            var restored = await backend.RestoreExperimentAsync(started.Serial, started.ReturnComponent, deadline.Token);
                            Console.WriteLine("Restored=" + restored.Success + " ReturnComponent=" + restored.ReturnComponent);
                            Console.WriteLine(restored.Message);
                            return restored.Success ? 0 : 1;
                        }
                        await Task.Delay(2000, deadline.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    Console.Error.WriteLine("Roundtrip observation timed out; no command was sent to close calibration or force-stop an app.");
                    return 1;
                }
            }
        }
        if (args.Length > 0 && args[0] == "--child-sleep")
        {
            Console.WriteLine(Environment.ProcessId);
            Console.Out.Flush();
            if (args.Length > 1) File.WriteAllText(args[1], Environment.ProcessId.ToString());
            await Task.Delay(30000);
            return 0;
        }
        if (args.Length > 0 && args[0] == "--child-output")
        {
            for (int i = 0; i < 2000; i++)
            {
                Console.WriteLine(new string('o', 256));
                Console.Error.WriteLine(new string('e', 256));
            }
            return 0;
        }
        if (args.Length > 0 && args[0] == "--child-echo")
        {
            foreach (string arg in args.Skip(1)) Console.WriteLine(arg);
            return 0;
        }
        try
        {
            await DeviceAndLaunchChecks();
            await QueryChecks();
            await ForegroundAndRestoreChecks();
            await ProcessChecks();
            await DiscoveryChecks();
            Console.WriteLine("PASS: " + assertions + " Quest system eye calibration backend assertions.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static async Task DeviceAndLaunchChecks()
    {
        var happy = new FakeRunner();
        happy.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device product:seacliff model:Quest_Pro\n"));
        happy.Add(Model("PRO123"), Ok("Quest Pro\n"));
        happy.Add(DumpArguments(), Ok(ExperimentForeground()));
        happy.Add(LaunchArguments, Ok("Starting: Intent { cmp=com.oculus.guidebook/.CalibrationNuxActivity }\nStatus: ok\nComplete\n"));
        QuestSystemEyeCalibrationResult started = await Backend(happy).StartAsync();
        Check(started.Success && started.Serial == "PRO123", "single authorized Quest Pro launches");
        Check(started.ReturnComponent == ExperimentComponent, "captures exact foreground experiment before calibration");
        Check(started.Message.Contains("不代表"), "launch success never claims calibration completion");
        happy.Complete();

        // A stale PAUSED calibration record without visibility fields is not proof
        // that the page is active. The top-activity probe lets the normal launch
        // continue without treating historical Guidebook state as foreground.
        var staleUnknown = new FakeRunner();
        staleUnknown.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
        staleUnknown.Add(Model("PRO123"), Ok("Quest Pro\n"));
        staleUnknown.Add(DumpArguments(), Ok(Snapshot(
            Record(ExperimentComponent, "RESUMED", "true"),
            Record("com.oculus.guidebook/.CalibrationNuxActivity", "PAUSED", null, "oldcalib", 2))));
        staleUnknown.Add(ActivityTopArguments, Ok(ActivityTopWithoutCalibration()));
        staleUnknown.Add(LaunchArguments, Ok("Status: ok\n"));
        Check((await Backend(staleUnknown).StartAsync()).Success,
            "stale calibration Activity without visibility fields does not block a fresh launch");
        staleUnknown.Complete();

        // If the same incomplete record is confirmed by the current top Activity,
        // adopt it instead of resetting the participant's in-progress calibration.
        var activeUnknown = new FakeRunner();
        activeUnknown.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
        activeUnknown.Add(Model("PRO123"), Ok("Quest Pro\n"));
        activeUnknown.Add(DumpArguments(), Ok(Snapshot(
            Record(ExperimentComponent, "PAUSED", "true"),
            Record("com.oculus.guidebook/.CalibrationNuxActivity", "RESUMED", null, "activecalib", 2))));
        activeUnknown.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithoutStart()
            .Replace("com.oculus.guidebook/.CalibrationNuxActivity", "com.oculus.guidebook/com.oculus.guidebook.CalibrationNuxActivity")));
        QuestSystemEyeCalibrationResult activeAdoption = await Backend(activeUnknown).StartAsync();
        Check(activeAdoption.Success && activeAdoption.CalibrationAlreadyOpen && !activeAdoption.CalibrationStartVisible,
            "top Activity evidence adopts an in-progress calibration with incomplete visibility fields");
        activeUnknown.Complete();

        // Re-entering after the PC manager was restarted must adopt an already
        // visible Guidebook page. It must not launch a second page or inject Start.
        var existingStart = new FakeRunner();
        existingStart.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
        existingStart.Add(Model("PRO123"), Ok("Quest Pro\n"));
        existingStart.Add(DumpArguments(), Ok(ExistingCalibrationForeground("RESUMED", "true")));
        existingStart.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithStart()));
        QuestSystemEyeCalibrationResult adoptedStart = await Backend(existingStart).StartAsync();
        Check(adoptedStart.Success && adoptedStart.CalibrationAlreadyOpen && adoptedStart.CalibrationStartVisible,
            "already visible calibration Start page is adopted without relaunch");
        Check(adoptedStart.ReturnComponent == ExperimentComponent,
            "adopted Start page retains the exact experiment return target");
        existingStart.Complete();

        // A page past Start is adopted as an active calibration run so the manager
        // can continue polling for Done and later restore the captured experiment.
        var existingComplete = new FakeRunner();
        existingComplete.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
        existingComplete.Add(Model("PRO123"), Ok("Quest Pro\n"));
        existingComplete.Add(DumpArguments(), Ok(ExistingCalibrationForeground("RESUMED", "true")));
        existingComplete.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithoutStart()));
        QuestSystemEyeCalibrationAdb existingCompleteBackend = Backend(existingComplete);
        QuestSystemEyeCalibrationResult adoptedComplete = await existingCompleteBackend.StartAsync();
        Check(adoptedComplete.Success && adoptedComplete.CalibrationAlreadyOpen && !adoptedComplete.CalibrationStartVisible,
            "existing in-progress calibration is adopted without relaunch or Start input");
        existingComplete.Add(DumpArguments(), Ok(HomeForeground()));
        existingComplete.Add(RestoreArguments(), Ok("Status: ok\n"));
        existingComplete.Add(DumpArguments(), Ok(HomeForeground().Replace("state=RESUMED", "state=STOPPED").Replace("mVisible=true", "mVisible=false")));
        existingComplete.Add(DumpArguments(), Ok(ExperimentForeground()));
        Check((await existingCompleteBackend.RestoreExperimentAsync(adoptedComplete.Serial, adoptedComplete.ReturnComponent)).Success,
            "adopted calibration restores the captured original experiment instance");
        existingComplete.Complete();

        // A visible paused experiment is a valid return target while the system
        // panel owns the resumed foreground.
        var pausedTarget = new FakeRunner();
        pausedTarget.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
        pausedTarget.Add(Model("PRO123"), Ok("Quest Pro\n"));
        pausedTarget.Add(DumpArguments(), Ok(ExistingCalibrationForeground("PAUSED", "true")));
        pausedTarget.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithoutStart()));
        Check((await Backend(pausedTarget).StartAsync()).Success,
            "paused but visible experiment is accepted as the calibration return target");
        pausedTarget.Complete();

        // Calibration must never be adopted when its activity is ambiguous, the
        // experiment is only background, or another visible application is present.
        foreach (string unsafeExisting in new[]
        {
            Snapshot(Record(ExperimentComponent, "STOPPED", "false"), Record("com.oculus.guidebook/.CalibrationNuxActivity", "RESUMED", "true", "calib", 2)),
            Snapshot(Record(ExperimentComponent, "RESUMED", "true"), Record("com.oculus.guidebook/.CalibrationNuxActivity", "RESUMED", "true", "calib1", 2), Record("com.oculus.guidebook/.CalibrationNuxActivity", "RESUMED", "true", "calib2", 3)),
            ExistingCalibrationForeground("RESUMED", "true") + Record("com.example.other/.MainActivity", "RESUMED", "true", "other", 9)
        })
        {
            var unsafeRunner = new FakeRunner();
            unsafeRunner.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
            unsafeRunner.Add(Model("PRO123"), Ok("Quest Pro\n"));
            unsafeRunner.Add(DumpArguments(), Ok(unsafeExisting));
            QuestSystemEyeCalibrationResult rejectedExisting = await Backend(unsafeRunner).StartAsync();
            Check(!rejectedExisting.Success && rejectedExisting.ReturnComponent == null,
                "ambiguous or unsafe existing calibration page is rejected without commands");
            unsafeRunner.Complete();
        }

        var auto = new FakeRunner();
        auto.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
        auto.Add(Model("PRO123"), Ok("Quest Pro\n"));
        auto.Add(DumpArguments(), Ok(ExperimentForeground()));
        auto.Add(LaunchArguments, Ok("Status: ok\n"));
        auto.Add(CalibrationInputArguments, Ok(CalibrationInputDump()));
        auto.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithStart()));
        auto.Add(AutoStartTapArguments, Ok(""));
        auto.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithoutStart()));
        QuestSystemEyeCalibrationResult automatic = await Backend(auto).StartAsync(CancellationToken.None, true);
        Check(automatic.Success && automatic.AutoStartRequested && automatic.AutoStartCommandSucceeded,
            "opt-in auto-start sends one display-targeted Start tap");
        Check(automatic.AutoStartConfirmed && automatic.AutoStartMessage.Contains("VR 显示屏 363"),
            "auto-start resolves the VR input display and observes the Start card advance");
        auto.Complete();

        var remoteStart = new FakeRunner();
        remoteStart.Add(CalibrationInputArguments, Ok(CalibrationInputDump()));
        remoteStart.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithStart()));
        remoteStart.Add(AutoStartTapArguments, Ok(""));
        remoteStart.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithoutStart()));
        QuestSystemEyeCalibrationResult remoteStartResult = await Backend(remoteStart).SendStartAsync("PRO123");
        Check(remoteStartResult.Success && remoteStartResult.AutoStartConfirmed,
            "PC Start action is a separate display-targeted operation after launch");
        remoteStart.Complete();

        var confirmRunner = new FakeRunner();
        confirmRunner.Add(CalibrationInputArguments, Ok(CalibrationInputDump()));
        confirmRunner.Add(CalibrationUiDumpArguments, Ok("UI hierchary dumped to: /sdcard/mosaic_calibration_ui.xml"));
        confirmRunner.Add(CalibrationUiReadArguments, Ok(CalibrationUiWithConfirm()));
        confirmRunner.Add(CalibrationUiRemoveArguments, Ok(""));
        confirmRunner.Add(new[] { "-s", "PRO123", "shell", "input", "touchscreen", "-d", "363", "tap", "342", "398" }, Ok(""));
        confirmRunner.Add(CalibrationUiDumpArguments, Ok("UI hierchary dumped to: /sdcard/mosaic_calibration_ui.xml"));
        confirmRunner.Add(CalibrationUiReadArguments, Ok(CalibrationUiWithoutConfirm()));
        confirmRunner.Add(CalibrationUiRemoveArguments, Ok(""));
        QuestSystemEyeCalibrationResult confirmation = await Backend(confirmRunner).TryConfirmAsync("PRO123");
        Check(confirmation.Success && confirmation.ConfirmationUiDetected && confirmation.ConfirmationConfirmed,
            "completion confirmation is sent only for the uniquely identified exit-confirmation control");
        confirmRunner.Complete();
        await FailedCalibrationChecks();

        var fallback = new FakeRunner();
        fallback.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
        fallback.Add(Model("PRO123"), Ok("Quest Pro\n"));
        fallback.Add(DumpArguments(), Ok(ExperimentForeground()));
        fallback.Add(LaunchArguments, Ok("Status: ok\n"));
        fallback.Add(CalibrationInputArguments, Ok(CalibrationInputDump()));
        fallback.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithStart()));
        fallback.Add(AutoStartTapArguments, new QuestSystemEyeCalibrationAdb.AdbProcessResult {
            ExitCode = 1, StandardError = "input: unsupported touchscreen"
        });
        fallback.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithStart()));
        fallback.Add(AutoStartDpadArguments, Ok(""));
        fallback.Add(ActivityTopArguments, Ok(CalibrationActivityTopWithoutStart()));
        QuestSystemEyeCalibrationResult fallbackResult = await Backend(fallback).StartAsync(CancellationToken.None, true);
        Check(fallbackResult.Success && fallbackResult.AutoStartCommandSucceeded &&
            fallbackResult.AutoStartConfirmed && fallbackResult.AutoStartMessage.Contains("定向 DPAD_CENTER"),
            "auto-start falls back to display-targeted DPAD only after tap failure and a visible Start card");
        fallback.Complete();

        QuestSystemEyeCalibrationAdb.CalibrationInputTarget inputTarget =
            QuestSystemEyeCalibrationAdb.ParseCalibrationInputTarget(CalibrationInputDump());
        Check(inputTarget != null && inputTarget.DisplayId == 363,
            "calibration input parser selects the visible non-shell VR display");
        QuestSystemEyeCalibrationAdb.SystemMenuInputTarget menuInputTarget =
            QuestSystemEyeCalibrationAdb.ParseSystemMenuInputTarget(SystemMenuInputDump());
        Check(menuInputTarget != null && menuInputTarget.DisplayId == 99 && !menuInputTarget.Focusable &&
            menuInputTarget.Width == 1280 && menuInputTarget.Height == 800,
            "system menu parser selects the dynamic 1280x800 XR panel and preserves its non-focusable state");
        Check(QuestSystemEyeCalibrationAdb.ParseSystemMenuInputTarget(
            "0: name='panel AndroidPanelLayer-com.oculus.systemux-#main', displayId=5, focusable=false, visible=true, frame=[0,0][1083,80]") == null,
            "system menu parser ignores the 1083x80 control bar");
        QuestSystemEyeCalibrationAdb.CalibrationConfirmTarget confirmTarget =
            QuestSystemEyeCalibrationAdb.ParseCalibrationConfirmTarget(CalibrationUiWithConfirm());
        Check(confirmTarget != null && confirmTarget.CenterX == 342 && confirmTarget.CenterY == 398,
            "calibration confirm parser selects the unique enabled exit-confirmation button");
        Check(QuestSystemEyeCalibrationAdb.ParseCalibrationConfirmTarget(CalibrationUiWithGenericDone()) == null,
            "generic intermediate Done controls are not treated as calibration completion");
        QuestSystemEyeCalibrationAdb.CalibrationConfirmTarget successDone =
            QuestSystemEyeCalibrationAdb.ParseCalibrationConfirmTarget(CalibrationUiWithSuccessDone());
        Check(successDone != null && successDone.CenterX == 342 && successDone.CenterY == 398,
            "generic completion control is accepted only with the success marker");
        QuestSystemEyeCalibrationAdb.CalibrationConfirmTarget completeDone =
            QuestSystemEyeCalibrationAdb.ParseCalibrationConfirmTarget(CalibrationUiWithCompleteDone());
        Check(completeDone != null && completeDone.CenterX == 385 && completeDone.CenterY == 418,
            "Guidebook Done control is accepted on the Calibration is complete page");

        await RejectedListing("List of devices attached\n", "未检测");
        await RejectedListing("List of devices attached\nPRO123 unauthorized\n", "unauthorized");
        await RejectedListing("List of devices attached\nPRO123 offline\n", "offline");
        await RejectedListing("List of devices attached\nPRO123 device\nUNKNOWN unauthorized\n", "未启动");
        await RejectedListing("List of devices attached\nBAD;SERIAL device\n", "序列号");
        await RejectedListing("not an adb list", "格式");

        var many = new FakeRunner();
        many.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\nPRO456 device\n"));
        many.Add(Model("PRO123"), Ok("Quest Pro\n"));
        many.Add(Model("PRO456"), Ok("Quest_Pro\n"));
        Check(!(await Backend(many).StartAsync()).Success, "two authorized Quest Pros are rejected");
        many.Complete();

        var wrong = new FakeRunner();
        wrong.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nQUEST3 device\n"));
        wrong.Add(Model("QUEST3"), Ok("Quest 3\n"));
        Check(!(await Backend(wrong).StartAsync()).Success, "Quest 3 is not chosen as Quest Pro");
        wrong.Complete();

        var mixed = new FakeRunner();
        mixed.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nQUEST3 device\nPRO123 device\n"));
        mixed.Add(Model("QUEST3"), Ok("Quest 3\n"));
        mixed.Add(Model("PRO123"), Ok("Meta Quest Pro\n"));
        mixed.Add(DumpArguments(), Ok(ExperimentForeground()));
        mixed.Add(LaunchArguments, Ok("Status: ok\n"));
        Check((await Backend(mixed).StartAsync()).Serial == "PRO123", "unique Quest Pro selected by verified model among other authorized devices");
        mixed.Complete();

        foreach (QuestSystemEyeCalibrationAdb.AdbProcessResult badLaunch in new[]
        {
            Ok("Error type 3\nError: Activity class does not exist.\n"),
            Ok("Status: timeout\n"),
            Ok("Status: ok\nError: permission denied\n"),
            new QuestSystemEyeCalibrationAdb.AdbProcessResult { TimedOut = true },
            new QuestSystemEyeCalibrationAdb.AdbProcessResult { ExitCode = 1, StandardError = "adb: device offline" }
        })
        {
            var failing = new FakeRunner();
            failing.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
            failing.Add(Model("PRO123"), Ok("Quest Pro\n"));
            failing.Add(DumpArguments(), Ok(ExperimentForeground()));
            failing.Add(LaunchArguments, badLaunch);
            QuestSystemEyeCalibrationResult failure = await Backend(failing).StartAsync();
            Check(!failure.Success && failure.Serial == "PRO123", "failed launch retains serial for read-only recovery query");
            Check(failure.ReturnComponent == ExperimentComponent, "failed launch retains the captured return component");
            failing.Complete();
        }
        var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await ExpectCanceled(() => Backend(new FakeRunner()).StartAsync(canceled.Token));
    }

    private static async Task QueryChecks()
    {
        Visibility(Activity("state=RESUMED\n          mVisibleRequested=true mVisible=true mClientVisible=true\n"), true, true, "resumed visible target");
        Visibility(Activity("state=STOPPED\n          windowType=2 hasVisible=true\n          mVisibleRequested=false mVisible=false\n"), true, false, "stopped target with historical visible window");
        Visibility(Activity("rootOfTask=true task=Task{abc visible=true}\n          state=PAUSED\n          mVisible=false nowVisible=false\n"), true, false, "task visibility is not Activity visibility");
        Visibility(Activity("state=PAUSED\n          mVisible=true\n"), true, true, "paused but still visible target blocks experiments");
        Visibility(Activity("state=PAUSED\n          windowType=2 hasVisible=true\n"), true, true, "visible-window fallback with a live Activity state");
        Visibility(Activity("state=RESUMED\n          finishing=true mVisible=true\n"), true, false, "finishing target is not current calibration");
        Visibility(Activity("state=RESUMED\n"), true, true, "resumed state supports older dumpsys without visibility fields");
        Visibility(Activity("state=RESUMED\n          mVisible=false\n"), true, false, "explicit invisibility takes precedence over resumed state");
        Visibility(Activity("state=STOPPED\n          mVisible=false\n") +
            "        * Hist #1: ActivityRecord{abc u0 com.example/.OtherActivity t2}\n          state=RESUMED\n          mVisible=true\n", true, false, "unrelated next Activity visibility excluded");
        Visibility("ACTIVITY MANAGER ACTIVITIES (dumpsys activity activities)\n" +
            "  mLastPausedActivity: ActivityRecord{abc u0 com.oculus.guidebook/.CalibrationNuxActivity t1}\n" +
            "  Task{abc visible=true}\n", true, false, "last-paused history alone is not active");
        Visibility(Activity("windows=[old]\n"), false, false, "target without state is unknown");
        Visibility(Activity("state=PAUSED\n"), false, false, "paused target without visibility is unknown");
        Visibility(Activity("state=INITIALIZING\n"), false, false, "initializing target without visibility is unknown");
        Visibility(Activity("state=INITIALIZING\n          mVisible=false\n"), false, false, "initializing target must not release ownership before its page opens");
        Visibility(Activity("state=STOPPING\n"), false, false, "stopping target without visibility is unknown");
        Visibility("Permission denied", false, false, "malformed response is unknown");
        Visibility(Activity("state=RESUMED\n          mVisible=true\n").Replace("/.CalibrationNuxActivity", "/com.oculus.guidebook.CalibrationNuxActivity"), true, true, "fully qualified component accepted");

        var query = new FakeRunner();
        query.Add(new[] { "-s", "PRO123", "shell", "dumpsys", "activity", "activities" }, Ok(Activity("state=RESUMED\n          mVisible=true\n")));
        QuestSystemEyeCalibrationVisibilityResult result = await Backend(query).QueryVisibilityAsync("PRO123");
        Check(result.Success && result.IsVisible && result.Serial == "PRO123", "read-only query targets original serial");
        query.Complete();
        Check(!(await Backend(new FakeRunner()).QueryVisibilityAsync("bad;serial")).Success, "invalid query serial rejected before process");
    }

    private static async Task ProcessChecks()
    {
        var flooded = await QuestSystemEyeCalibrationAdb.RunProcessAsync(Executable, new[] { "--child-output" }, 10000, CancellationToken.None);
        Check(flooded.ExitCode == 0 && !flooded.TimedOut && flooded.StandardOutput.Length > 500000 && flooded.StandardError.Length > 500000,
            "stdout and stderr drained concurrently beyond pipe capacity");
        string[] values = { "spaces here", "quoted\"text", "C:\\path with spaces\\", "semi;colon", "$() & harmless", "" };
        var echoed = await QuestSystemEyeCalibrationAdb.RunProcessAsync(Executable,
            new[] { "--child-echo" }.Concat(values).ToArray(), 5000, CancellationToken.None);
        Check(echoed.StandardOutput.Replace("\r\n", "\n") == string.Join("\n", values) + "\n", "arguments retain exact quotes, backslashes and shell metacharacters");

        Stopwatch elapsed = Stopwatch.StartNew();
        var timeout = await QuestSystemEyeCalibrationAdb.RunProcessAsync(Executable, new[] { "--child-sleep" }, 250, CancellationToken.None);
        Check(timeout.TimedOut && elapsed.ElapsedMilliseconds < 3000, "real subprocess timeout is bounded");
        Check(!ProcessIsAlive(int.Parse(timeout.StandardOutput.Trim())), "timeout killed only owned subprocess");

        string pidFile = Path.Combine(Path.GetTempPath(), "quest-calibration-smoke-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            using (var cancellation = new CancellationTokenSource(500))
                await ExpectCanceled(() => QuestSystemEyeCalibrationAdb.RunProcessAsync(Executable, new[] { "--child-sleep", pidFile }, 10000, cancellation.Token));
            Check(File.Exists(pidFile), "cancellation fixture started child");
            int pid = int.Parse(File.ReadAllText(pidFile));
            // Kill() signals termination; Windows can take a short time to reap the process.
            for (int attempt = 0; attempt < 20 && ProcessIsAlive(pid); attempt++) await Task.Delay(25);
            Check(!ProcessIsAlive(pid), "cancellation kills owned subprocess without kill-server");
        }
        finally { if (File.Exists(pidFile)) File.Delete(pidFile); }
    }

    private static async Task ForegroundAndRestoreChecks()
    {
        var target = QuestSystemEyeCalibrationAdb.FindForegroundExperiment(ExperimentForeground());
        Check(target.Component == ExperimentComponent, "identifies foreground experiment from its own Activity record");
        string fourVersions = Snapshot(
            Record("com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Old1/com.unity3d.player.UnityPlayerActivity", "STOPPED", "false", "old1", 11),
            Record(ExperimentComponent, "RESUMED", "true"),
            Record("com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Old2/com.unity3d.player.UnityPlayerActivity", "STOPPED", "false", "old2", 12),
            Record("com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Old3/com.unity3d.player.UnityPlayerActivity", "STOPPED", "false", "old3", 13));
        Check(QuestSystemEyeCalibrationAdb.FindForegroundExperiment(fourVersions).Component == ExperimentComponent,
            "four installed versions are selected by actual foreground only");
        string relative = QuestSystemEyeCalibrationAdb.ExperimentPackagePrefix + "/.MainActivity";
        Check(QuestSystemEyeCalibrationAdb.FindForegroundExperiment(Snapshot(Record(relative, "RESUMED", "true"))).Component ==
            QuestSystemEyeCalibrationAdb.ExperimentPackagePrefix + "/" + QuestSystemEyeCalibrationAdb.ExperimentPackagePrefix + ".MainActivity",
            "normalizes relative Activity class and accepts exact package prefix boundary");

        foreach (string invalidCapture in new[]
        {
            HomeForeground(),
            Snapshot(Record(ExperimentComponent, "PAUSED", "true")),
            Snapshot(Record(ExperimentComponent, "RESUMED", "false")),
            Snapshot(Record(QuestSystemEyeCalibrationAdb.ExperimentPackagePrefix + "Fake/.MainActivity", "RESUMED", "true")),
            Snapshot(Record(ExperimentComponent, "RESUMED", "true"), Record(QuestSystemEyeCalibrationAdb.ExperimentPackagePrefix + ".Other/.MainActivity", "RESUMED", "true", "other", 2)),
            Snapshot(Record(ExperimentComponent, "RESUMED", "true"), Record("com.example.other/.MainActivity", "RESUMED", "true", "other", 2)),
            Snapshot(Record(ExperimentComponent, "RESUMED", "true").Replace("app=ProcessRecord{exp1 1234:experiment/u0a100}", "app=null")),
            "ACTIVITY MANAGER ACTIVITIES (dumpsys activity activities)\n  mResumedActivity: ActivityRecord{exp1 u0 " + ExperimentComponent + " t1}\n",
            "unrecognized snapshot"
        })
        {
            var fake = new FakeRunner();
            fake.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
            fake.Add(Model("PRO123"), Ok("Quest Pro\n"));
            fake.Add(DumpArguments(), Ok(invalidCapture));
            if (invalidCapture == "unrecognized snapshot")
                fake.Add(ActivityTopArguments, Ok(ActivityTopWithoutCalibration()));
            var failure = await Backend(fake).StartAsync();
            Check(!failure.Success && failure.ReturnComponent == null, "unsafe/ambiguous/background experiment refuses calibration before am start");
            fake.Complete();
        }

        var success = new FakeRunner();
        var successBackend = await StartedBackend(success);
        success.Add(DumpArguments(), Ok(HomeForeground()));
        success.Add(RestoreArguments(), Ok("Status: ok\n"));
        success.Add(DumpArguments(), Ok(HomeForeground()));
        success.Add(DumpArguments(), Ok(ExperimentForeground()));
        var restored = await successBackend.RestoreExperimentAsync("PRO123", ExperimentComponent);
        Check(restored.Success && restored.ReturnComponent == ExperimentComponent, "restore only succeeds after captured component is resumed and visible");
        success.Complete();

        var passive = new FakeRunner();
        var passiveBackend = await StartedBackend(passive);
        passive.Add(DumpArguments(), Ok(HomeForeground()));
        Check(!(await passiveBackend.ProbeExperimentReturnAsync("PRO123", ExperimentComponent, CancellationToken.None)).Success,
            "passive recheck leaves a background experiment in place");
        string menu = Snapshot(Record(ExperimentComponent, "RESUMED", "true"),
            Record(QuestSystemEyeCalibrationAdb.SystemMenuActivity, "RESUMED", "true", "menu", 2));
        passive.Add(DumpArguments(), Ok(menu));
        passive.Add(CalibrationInputArguments, Ok(SystemMenuInputDump()));
        Check(!(await passiveBackend.ProbeExperimentReturnAsync("PRO123", ExperimentComponent, CancellationToken.None)).Success,
            "visible Quest pause menu cannot unlock recording even when Android lists Unity as resumed");
        passive.Add(DumpArguments(), Ok(ExperimentForeground()));
        Check((await passiveBackend.ProbeExperimentReturnAsync("PRO123", ExperimentComponent, CancellationToken.None)).Success,
            "passive recheck confirms the actual captured experiment after its menu closes");
        passive.Complete();

        var menuDismissed = new FakeRunner();
        var menuDismissedBackend = await StartedBackend(menuDismissed);
        menuDismissed.Add(DumpArguments(), Ok(Snapshot(
            Record(ExperimentComponent, "RESUMED", "true"),
            Record(QuestSystemEyeCalibrationAdb.SystemMenuActivity, "RESUMED", "true", "menu", 2))));
        menuDismissed.Add(CalibrationInputArguments, Ok(SystemMenuInputDump()));
        var menuDismissedResult = await menuDismissedBackend.RestoreExperimentAsync("PRO123", ExperimentComponent);
        Check(!menuDismissedResult.Success && menuDismissedResult.Message.Contains("不可聚焦") &&
            menuDismissedResult.Message.Contains("Resume"),
            "foreground Quest XR system menu is reported as private and never receives a false coordinate click");
        menuDismissed.Complete();

        var staleMenu = new FakeRunner();
        var staleMenuBackend = await StartedBackend(staleMenu);
        staleMenu.Add(DumpArguments(), Ok(Snapshot(
            Record(ExperimentComponent, "RESUMED", "true"),
            Record(QuestSystemEyeCalibrationAdb.SystemMenuActivity, "RESUMED", "true", "menu", 2))));
        staleMenu.Add(CalibrationInputArguments, Ok(ControlBarOnlyInputDump()));
        var staleMenuResult = await staleMenuBackend.RestoreExperimentAsync("PRO123", ExperimentComponent);
        Check(staleMenuResult.Success,
            "stale FocusPlaceholderActivity is ignored once the full XR pause panel has disappeared");
        staleMenu.Complete();

        var menuDismissedWhileSleeping = new FakeRunner();
        var menuDismissedWhileSleepingBackend = await StartedBackend(menuDismissedWhileSleeping);
        menuDismissedWhileSleeping.Add(DumpArguments(), Ok(Snapshot(
            Record(ExperimentComponent, "RESUMED", "true"),
            Record(QuestSystemEyeCalibrationAdb.SystemMenuActivity, "RESUMED", "true", "menu", 2))));
        menuDismissedWhileSleeping.Add(CalibrationInputArguments, Ok(SystemMenuInputDump()));
        var menuDismissedWhileSleepingResult = await menuDismissedWhileSleepingBackend.RestoreExperimentAsync(
            "PRO123", ExperimentComponent);
        Check(!menuDismissedWhileSleepingResult.Success &&
            menuDismissedWhileSleepingResult.Message.Contains("普通 ADB 无法执行 Resume"),
            "menu recovery keeps the calibration guard when the XR panel cannot accept shell input");
        menuDismissedWhileSleeping.Complete();

        var transition = new FakeRunner();
        var transitionBackend = await StartedBackend(transition);
        transition.Add(DumpArguments(), Ok(HomeForeground()));
        transition.Add(RestoreArguments(), Ok("Status: ok\n"));
        transition.Add(DumpArguments(), Ok(HomeForeground().Replace("state=RESUMED", "state=STOPPED").Replace("mVisible=true", "mVisible=false")));
        transition.Add(DumpArguments(), Ok(ExperimentForeground()));
        Check((await transitionBackend.RestoreExperimentAsync("PRO123", ExperimentComponent)).Success,
            "post-launch known Activity transition continues polling without another start command");
        transition.Complete();

        var switchedDuringRestore = new FakeRunner();
        var switchedBackend = await StartedBackend(switchedDuringRestore);
        switchedDuringRestore.Add(DumpArguments(), Ok(HomeForeground()));
        switchedDuringRestore.Add(RestoreArguments(), Ok("Status: ok\n"));
        switchedDuringRestore.Add(DumpArguments(), Ok(HomeForeground() + Record("com.example.other/.MainActivity", "RESUMED", "true", "other", 3)));
        Check(!(await switchedBackend.RestoreExperimentAsync("PRO123", ExperimentComponent)).Success,
            "post-launch unexpected foreground app fails immediately without stealing it back");
        switchedDuringRestore.Complete();

        var lostDuringRestore = new FakeRunner();
        var lostBackend = await StartedBackend(lostDuringRestore);
        lostDuringRestore.Add(DumpArguments(), Ok(HomeForeground()));
        lostDuringRestore.Add(RestoreArguments(), Ok("Status: ok\n"));
        lostDuringRestore.Add(DumpArguments(), Ok(Snapshot(Record("com.oculus.shellenv/.ShellEnvActivity", "RESUMED", "true", "shell", 2))));
        Check(!(await lostBackend.RestoreExperimentAsync("PRO123", ExperimentComponent)).Success,
            "post-launch disappearance of original Activity fails immediately");
        lostDuringRestore.Complete();

        var already = new FakeRunner();
        var alreadyBackend = await StartedBackend(already);
        already.Add(DumpArguments(), Ok(ExperimentForeground()));
        Check((await alreadyBackend.RestoreExperimentAsync("PRO123", ExperimentComponent)).Success, "already foreground is idempotent and issues no start command");
        already.Complete();

        var manual = new FakeRunner();
        var manualBackend = await StartedBackend(manual);
        manual.Add(DumpArguments(), Ok(Snapshot(Record(ExperimentComponent, "RESUMED", "true", "rebuilt", 9))));
        var manualResult = await manualBackend.RestoreExperimentAsync("PRO123", ExperimentComponent);
        Check(manualResult.Success && manualResult.Message.Contains("重建"), "manual reopening of same component permits release with rebuilt-state notice and no command");
        manual.Complete();

        foreach (string blockedSnapshot in new[]
        {
            HomeForeground() + Record("com.oculus.guidebook/.CalibrationNuxActivity", "RESUMED", "true", "calib", 10),
            HomeForeground() + Record("com.oculus.guidebook/.CalibrationNuxActivity", "PAUSED", null, "calib", 10),
            HomeForeground() + Record("com.example.other/.MainActivity", "RESUMED", "true", "other", 20),
            HomeForeground() + Record("com.oculus.store/.StoreActivity", "RESUMED", "true", "store", 20),
            HomeForeground() + Record("com.example.other/.MainActivity", "INITIALIZING", null, "other", 20),
            Snapshot(Record("com.oculus.shellenv/.ShellEnvActivity", "RESUMED", "true", "shell", 2)),
            HomeForeground().Replace("ActivityRecord{exp1", "ActivityRecord{rebuilt"),
            HomeForeground().Replace("app=ProcessRecord{exp1 1234:experiment/u0a100}", "app=null"),
            HomeForeground().Replace("state=RESUMED", "state=STOPPED").Replace("mVisible=true", "mVisible=false"),
            "invalid snapshot"
        })
        {
            var blocked = new FakeRunner();
            var blockedBackend = await StartedBackend(blocked);
            blocked.Add(DumpArguments(), Ok(blockedSnapshot));
            var result = await blockedBackend.RestoreExperimentAsync("PRO123", ExperimentComponent);
            Check(!result.Success && result.ReturnComponent == ExperimentComponent, "unsafe restore state keeps recovery pending and issues no start command");
            blocked.Complete();
        }

        foreach (var commandFailure in new[]
        {
            Ok("Error: Activity could not be started\n"),
            Ok("Status: timeout\n"),
            new QuestSystemEyeCalibrationAdb.AdbProcessResult { TimedOut = true }
        })
        {
            var failed = new FakeRunner();
            var failedBackend = await StartedBackend(failed);
            failed.Add(DumpArguments(), Ok(HomeForeground()));
            failed.Add(RestoreArguments(), commandFailure);
            Check(!(await failedBackend.RestoreExperimentAsync("PRO123", ExperimentComponent)).Success, "failed restore command never claims success");
            failed.Complete();
        }

        var noForeground = new FakeRunner();
        var noForegroundBackend = await StartedBackend(noForeground);
        noForeground.Add(DumpArguments(), Ok(HomeForeground()));
        noForeground.Add(RestoreArguments(), Ok("Status: ok\n"));
        for (int i = 0; i < 5; i++) noForeground.Add(DumpArguments(), Ok(HomeForeground()));
        Check(!(await noForegroundBackend.RestoreExperimentAsync("PRO123", ExperimentComponent)).Success,
            "Status ok without actual foreground does not succeed or automatically reissue start");
        noForeground.Complete();

        var invalidArguments = new FakeRunner();
        var argumentBackend = await StartedBackend(invalidArguments);
        Check(!(await argumentBackend.RestoreExperimentAsync("OTHER123", ExperimentComponent)).Success, "different serial cannot receive restore");
        Check(!(await argumentBackend.RestoreExperimentAsync("PRO123", QuestSystemEyeCalibrationAdb.ExperimentPackagePrefix + ".Other/.MainActivity")).Success,
            "different installed experiment version cannot receive restore");
        Check(!(await argumentBackend.RestoreExperimentAsync("PRO123", "bad;component")).Success, "invalid component rejected before process");
        invalidArguments.Complete();
        var noCapture = new FakeRunner();
        Check(!(await Backend(noCapture).RestoreExperimentAsync("PRO123", ExperimentComponent)).Success, "new backend cannot restore an uncaptured target");
        noCapture.Complete();
    }

    private static async Task<QuestSystemEyeCalibrationAdb> StartedBackend(FakeRunner fake)
    {
        fake.Add(new[] { "devices", "-l" }, Ok("List of devices attached\nPRO123 device\n"));
        fake.Add(Model("PRO123"), Ok("Quest Pro\n"));
        fake.Add(DumpArguments(), Ok(ExperimentForeground()));
        fake.Add(LaunchArguments, Ok("Status: ok\n"));
        var backend = Backend(fake);
        Check((await backend.StartAsync()).Success, "fixture captures the original experiment and starts calibration");
        return backend;
    }

    private static string[] DumpArguments() => new[] { "-s", "PRO123", "shell", "dumpsys", "activity", "activities" };
    private static string CalibrationInputDump() =>
        "  FocusedWindows:\n" +
        "    displayId=0, name='FocusPlaceholderActivity'\n" +
        "      0: name='e0715fe ActivityRecordInputSink com.oculus.guidebook/.CalibrationNuxActivity', id=6809, displayId=363,\n" +
        "         paused=false, focusable=false, visible=false,\n" +
        "      1: name='a65062a com.oculus.guidebook/com.oculus.guidebook.CalibrationNuxActivity', id=6805, displayId=363,\n" +
        "         paused=false, focusable=true, visible=true, frame=[0,0][1000,625], hasToken=true,\n" +
        "         touchableRegion=[0,0][1000,625]\n";
    private static string SystemMenuInputDump() =>
        "  Display: 99\n" +
        "    Windows:\n" +
        "      0: name='a4a8e55 com.oculus.android_panel_app.AndroidPanelLayer-com.oculus.systemux-#main', id=2049, displayId=99, portalToDisplayId=-1, paused=false, focusable=false, hasWallpaper=false, visible=true, alpha=1.00, flags=NOT_TOUCH_MODAL | LAYOUT_IN_SCREEN, type=2030, frame=[0,0][1280,800], globalScale=1.000000, applicationInfo.name=, applicationInfo.token=<null>, touchableRegion=[-1280,-800][2560,1600], inputFeatures=0x0, ownerPid=4388, ownerUid=10034\n" +
        "  Display: 5\n" +
        "    Windows:\n" +
        "      0: name='f425cf9 com.oculus.android_panel_app.AndroidPanelLayer-com.oculus.systemux-#main', id=172, displayId=5, focusable=false, visible=true, frame=[0,0][1083,80], touchableRegion=[0,0][1083,80]\n";
    private static string ControlBarOnlyInputDump() =>
        "  Display: 5\n" +
        "    Windows:\n" +
        "      0: name='f425cf9 com.oculus.android_panel_app.AndroidPanelLayer-com.oculus.systemux-#main', id=172, displayId=5, focusable=false, visible=true, frame=[0,0][1083,80], touchableRegion=[0,0][1083,80]\n";
    private static string ExistingCalibrationForeground(string experimentState, string experimentVisible) =>
        Snapshot(Record(ExperimentComponent, experimentState, experimentVisible),
            Record("com.oculus.guidebook/.CalibrationNuxActivity", "RESUMED", "true", "calib", 2));
    private static string CalibrationActivityTopWithStart() =>
        "  ACTIVITY com.oculus.guidebook/.CalibrationNuxActivity 22bf15f pid=11963\n" +
        "    mResumed=true mStopped=false\n" +
        "      X.0Ct{5a84c24 V.E...... ......ID 250,373-435,423 #162}\n";
    private static string CalibrationActivityTopWithoutStart() =>
        "  ACTIVITY com.oculus.guidebook/.CalibrationNuxActivity 22bf15f pid=11963\n" +
        "    mResumed=true mStopped=false\n" +
        "      X.0Ct{53476ea V.E...... ......ID 30,178-460,448 #166}\n";
    private static string ActivityTopWithoutCalibration() =>
        "  ACTIVITY com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Experimental/com.unity3d.player.UnityPlayerActivity 22bf15f pid=11963\n" +
        "    mResumed=true mStopped=false\n";
    private static string CalibrationUiWithConfirm() =>
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy>" +
        "<node class=\"android.view.View\" resource-id=\"journey:calibration-nux$root-container\"" +
        " text=\"Calibration was successful\" enabled=\"true\" clickable=\"false\" bounds=\"[0,0][1000,625]\">" +
        "<node class=\"android.widget.Button\" resource-id=\"journey:calibration-nux$exit-confirmation:exit-button\"" +
        " content-desc=\"Confirm\" text=\"\" enabled=\"true\" clickable=\"true\" bounds=\"[250,373][435,423]\"/></node></hierarchy>";
    private static async Task FailedCalibrationChecks()
    {
        string failure = CalibrationUiWithConfirm().Replace("Calibration was successful", "Eye tracking calibration failed");
        string chineseFailure = CalibrationUiWithConfirm().Replace("Calibration was successful", "眼动校准失败，请重试");
        string ambiguousExit = CalibrationUiWithConfirm().Replace("Calibration was successful", "");
        foreach (string xml in new[] { failure, chineseFailure })
        {
            Check(QuestSystemEyeCalibrationAdb.HasCalibrationFailureMarker(xml),
                "recognizes an explicit failed calibration");
            Check(QuestSystemEyeCalibrationAdb.ParseCalibrationConfirmTarget(xml) == null,
                "a failed page with a recognizable exit control cannot auto-confirm");
        }
        foreach (string xml in new[] { CalibrationUiWithConfirm(), CalibrationUiWithoutConfirm(), CalibrationUiWithGenericDone() })
            Check(!QuestSystemEyeCalibrationAdb.HasCalibrationFailureMarker(xml),
                "progress, success and an unlabeled outcome must not be reported as failure");

        var runner = new FakeRunner();
        var backend = Backend(runner);
        void QueueResultPage(string xml)
        {
            runner.Add(CalibrationInputArguments, Ok(CalibrationInputDump()));
            QueueXml(xml);
        }
        void QueueXml(string xml)
        {
            runner.Add(CalibrationUiDumpArguments, Ok("UI hierchary dumped to: /sdcard/mosaic_calibration_ui.xml"));
            runner.Add(CalibrationUiReadArguments, Ok(xml));
            runner.Add(CalibrationUiRemoveArguments, Ok(""));
        }
        QueueResultPage(failure);
        var rejected = await backend.TryConfirmAsync("PRO123");
        Check(rejected.CalibrationFailureDetected && !rejected.ConfirmationConfirmed,
            "explicit failure reaches the operator without an auto-click");
        QueueResultPage(ambiguousExit);
        var uncertain = await backend.TryConfirmAsync("PRO123");
        Check(!uncertain.ConfirmationConfirmed, "a later unlabeled exit cannot convert the failed attempt into success");
        QueueResultPage(CalibrationUiWithConfirm());
        runner.Add(AutoStartTapArguments, Ok(""));
        QueueXml(CalibrationUiWithoutConfirm());
        var recovered = await backend.TryConfirmAsync("PRO123");
        Check(recovered.ConfirmationConfirmed && !recovered.CalibrationFailureDetected,
            "an explicitly successful retry can auto-confirm normally");
        QueueResultPage(CalibrationUiWithConfirm());
        runner.Add(AutoStartTapArguments, Ok(""));
        QueueXml(chineseFailure);
        var failedAfterTap = await backend.TryConfirmAsync("PRO123");
        Check(failedAfterTap.CalibrationFailureDetected && !failedAfterTap.ConfirmationConfirmed,
            "a failed post-tap outcome cannot be recorded as confirmed");
        runner.Complete();
    }

    private static string CalibrationUiWithGenericDone() =>
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy>" +
        "<node class=\"android.widget.Button\" resource-id=\"guidebook:calibration-nux$mirroring:button$done1\"" +
        " content-desc=\"Done\" text=\"\" enabled=\"true\" clickable=\"true\" bounds=\"[250,373][435,423]\"/></hierarchy>";
    private static string CalibrationUiWithoutConfirm() =>
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy>" +
        "<node class=\"android.view.View\" resource-id=\"journey:calibration-nux$root-container\"" +
        " text=\"Calibration progress\" enabled=\"true\" clickable=\"false\" bounds=\"[0,0][1000,625]\"/></hierarchy>";
    private static string CalibrationUiWithSuccessDone() =>
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy>" +
        "<node class=\"android.view.View\" text=\"If the object follows where your eyes are looking, calibration was successful.\"" +
        " enabled=\"true\" clickable=\"false\" bounds=\"[0,0][1000,625]\">" +
        "<node class=\"android.widget.Button\" resource-id=\"guidebook:calibration-nux$button$done1\"" +
        " content-desc=\"Done\" text=\"\" enabled=\"true\" clickable=\"true\" bounds=\"[250,373][435,423]\"/></node></hierarchy>";
    private static string CalibrationUiWithCompleteDone() =>
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy>" +
        "<node class=\"android.view.View\" text=\"Calibration is complete\"" +
        " enabled=\"true\" clickable=\"false\" bounds=\"[0,0][1000,625]\">" +
        "<node class=\"android.widget.Button\" resource-id=\"guidebook:calibration-nux$mirroring:button$done1\"" +
        " content-desc=\"Done\" text=\"\" enabled=\"true\" clickable=\"true\" bounds=\"[285,393][485,443]\"/></node></hierarchy>";
    private static string[] RestoreArguments() => new[] { "-s", "PRO123", "shell", "am", "start", "-W",
        "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER", "-n", ExperimentComponent, "-f", "0x10000000" };
    private static string ExperimentForeground() => Snapshot(Record(ExperimentComponent, "RESUMED", "true"));
    private static string HomeForeground() => Snapshot(Record(ExperimentComponent, "STOPPED", "false"),
        Record("com.oculus.shellenv/.ShellEnvActivity", "RESUMED", "true", "shell", 2));
    private static string Snapshot(params string[] records) => "ACTIVITY MANAGER ACTIVITIES (dumpsys activity activities)\n" + string.Join("", records);
    private static string Record(string component, string state, string visible, string recordId = "exp1", int taskId = 1)
    {
        return "      * Hist  #0: ActivityRecord{" + recordId + " u0 " + component + " t" + taskId + "}\n" +
            "        app=ProcessRecord{" + recordId + " 1234:experiment/u0a100}\n" +
            "        rootOfTask=true task=Task{abc visible=true}\n" +
            "        state=" + state + " finishing=false\n" +
            (visible == null ? "" : "        mVisible=" + visible + "\n");
    }

    private static async Task DiscoveryChecks()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "quest-adb-discovery-" + Guid.NewGuid().ToString("N"));
        string adb = Path.Combine(tempRoot, "Tools", "scrcpy", "scrcpy-win64-v4.1", "adb.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(adb));
        File.WriteAllText(adb, "fixture; never executed");
        try
        {
            var discovery = new FakeRunner { ExpectedExecutable = adb };
            discovery.Add(new[] { "devices", "-l" }, Ok("List of devices attached\n"));
            var backend = new QuestSystemEyeCalibrationAdb(new[] { tempRoot }, null, 5000, discovery.Run);
            Check(!(await backend.StartAsync()).Success, "bundled scrcpy adb discovered (empty fake list fails safely)");
            discovery.Complete();
            var explicitMissing = new QuestSystemEyeCalibrationAdb(new[] { tempRoot }, Path.Combine(tempRoot, "missing.exe"), 5000, new FakeRunner().Run);
            Check((await explicitMissing.StartAsync()).Message.Contains("指定"), "invalid explicit executable fails instead of silently switching");
        }
        finally
        {
            File.Delete(adb);
            Directory.Delete(Path.GetDirectoryName(adb));
            Directory.Delete(Path.Combine(tempRoot, "Tools", "scrcpy"));
            Directory.Delete(Path.Combine(tempRoot, "Tools"));
            Directory.Delete(tempRoot);
        }
    }

    private static bool ProcessIsAlive(int pid)
    {
        try { using (Process process = Process.GetProcessById(pid)) return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static void Visibility(string source, bool success, bool visible, string label)
    {
        var parsed = QuestSystemEyeCalibrationAdb.ParseVisibility(source);
        Check(parsed.Success == success && parsed.IsVisible == visible, label);
    }

    private static string Activity(string details)
    {
        return "ACTIVITY MANAGER ACTIVITIES (dumpsys activity activities)\n" +
            "  Display #0 (activities from top to bottom):\n" +
            "    * Task{abc visible=true}\n" +
            "        * Hist #0: ActivityRecord{abc u0 com.oculus.guidebook/.CalibrationNuxActivity t1}\n          " + details;
    }

    private static async Task RejectedListing(string listing, string expected)
    {
        var runner = new FakeRunner();
        runner.Add(new[] { "devices", "-l" }, Ok(listing));
        var result = await Backend(runner).StartAsync();
        Check(!result.Success && result.Message.Contains(expected), "rejected device list: " + expected);
        runner.Complete();
    }

    private static QuestSystemEyeCalibrationAdb Backend(FakeRunner runner)
    {
        return new QuestSystemEyeCalibrationAdb(Array.Empty<string>(), Executable, 5000, runner.Run);
    }

    private static string[] Model(string serial) => new[] { "-s", serial, "shell", "getprop", "ro.product.model" };
    private static QuestSystemEyeCalibrationAdb.AdbProcessResult Ok(string output) =>
        new QuestSystemEyeCalibrationAdb.AdbProcessResult { StandardOutput = output };

    private static async Task ExpectCanceled(Func<Task> action)
    {
        try { await action(); throw new InvalidOperationException("Expected OperationCanceledException."); }
        catch (OperationCanceledException) { assertions++; }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + message);
        assertions++;
    }

    private sealed class FakeRunner
    {
        private readonly Queue<Tuple<string[], QuestSystemEyeCalibrationAdb.AdbProcessResult>> expected =
            new Queue<Tuple<string[], QuestSystemEyeCalibrationAdb.AdbProcessResult>>();
        private string mismatch;
        internal string ExpectedExecutable;
        internal void Add(string[] args, QuestSystemEyeCalibrationAdb.AdbProcessResult result) =>
            expected.Enqueue(Tuple.Create(args, result));
        internal Task<QuestSystemEyeCalibrationAdb.AdbProcessResult> Run(string executable, string[] args, int timeout, CancellationToken token)
        {
            if (expected.Count == 0) mismatch = "unexpected command: " + string.Join(" ", args);
            Check(expected.Count > 0, "unexpected command: " + string.Join(" ", args));
            var next = expected.Dequeue();
            if (!next.Item1.SequenceEqual(args)) mismatch = "incorrect arguments: " + string.Join(" ", args);
            Check(next.Item1.SequenceEqual(args), "exact command arguments: " + string.Join(" ", args));
            if (ExpectedExecutable != null) Check(executable == ExpectedExecutable, "resolved executable path");
            token.ThrowIfCancellationRequested();
            return Task.FromResult(next.Item2);
        }
        internal void Complete()
        {
            Check(mismatch == null, mismatch ?? "no unexpected ADB calls");
            Check(expected.Count == 0, "all expected ADB calls consumed");
        }
    }
}
