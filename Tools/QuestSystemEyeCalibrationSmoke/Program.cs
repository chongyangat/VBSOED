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
    private static readonly string[] LaunchArguments =
    {
        "-s", "PRO123", "shell", "am", "start", "-W", "-n",
        "com.oculus.guidebook/.CalibrationNuxActivity", "--es", "uri", "/calibration_nux/EYE"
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
        happy.Add(LaunchArguments, Ok("Starting: Intent { cmp=com.oculus.guidebook/.CalibrationNuxActivity }\nStatus: ok\nComplete\n"));
        QuestSystemEyeCalibrationResult started = await Backend(happy).StartAsync();
        Check(started.Success && started.Serial == "PRO123", "single authorized Quest Pro launches");
        Check(started.Message.Contains("不代表"), "launch success never claims calibration completion");
        happy.Complete();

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
            failing.Add(LaunchArguments, badLaunch);
            QuestSystemEyeCalibrationResult failure = await Backend(failing).StartAsync();
            Check(!failure.Success && failure.Serial == "PRO123", "failed launch retains serial for read-only recovery query");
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
        internal string ExpectedExecutable;
        internal void Add(string[] args, QuestSystemEyeCalibrationAdb.AdbProcessResult result) =>
            expected.Enqueue(Tuple.Create(args, result));
        internal Task<QuestSystemEyeCalibrationAdb.AdbProcessResult> Run(string executable, string[] args, int timeout, CancellationToken token)
        {
            Check(expected.Count > 0, "unexpected command: " + string.Join(" ", args));
            var next = expected.Dequeue();
            Check(next.Item1.SequenceEqual(args), "exact command arguments: " + string.Join(" ", args));
            if (ExpectedExecutable != null) Check(executable == ExpectedExecutable, "resolved executable path");
            token.ThrowIfCancellationRequested();
            return Task.FromResult(next.Item2);
        }
        internal void Complete() => Check(expected.Count == 0, "all expected ADB calls consumed");
    }
}
