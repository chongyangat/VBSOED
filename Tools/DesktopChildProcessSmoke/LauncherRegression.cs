using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameMain;
using AdbResult = GameMain.QuestApplicationLauncherAdb.AdbProcessResult;

internal static class LauncherRegression
{
    private const string Header = "List of devices attached\n";
    private const string Serial = "230YC01D7L00RW";

    internal static async Task RunAsync(Action<bool, string> check, string existingExecutable)
    {
        var calls = new List<string[]>();
        var executableCalls = new List<string>();
        var backend = Make(existingExecutable, calls, (args, token) =>
        {
            if (args[0] == "devices") return Ok(Header + Serial + " device product:seacliff model:Quest_Pro\n");
            if (args.Contains("getprop")) return Ok("Meta Quest Pro\n");
            return Ok("Starting: Intent {...}\nStatus: ok\nActivity: " + QuestApplicationLauncherAdb.ExperimentComponent);
        }, executableCalls);
        var success = await backend.LaunchAsync();
        check(success.Success && success.Serial == Serial, "authorized unique Quest Pro launches");
        check(calls.Count == 3, "successful launch issues exactly devices, model, am start");
        check(calls[0].SequenceEqual(new[] { "devices", "-l" }), "device command uses explicit argv");
        check(calls[1].SequenceEqual(new[] { "-s", Serial, "shell", "getprop", "ro.product.model" }),
            "model query is scoped to the authorized serial");
        check(calls[2].SequenceEqual(new[] {
            "-s", Serial, "shell", "am", "start", "-W",
            "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER",
            "-n", QuestApplicationLauncherAdb.ExperimentComponent, "-f", "0x10000000"
        }), "launch argv preserves MAIN/LAUNCHER NEW_TASK without force-stop, clear or reset");
        check(executableCalls.All(path => path == existingExecutable), "runner receives adb executable directly without a shell wrapper");
        check(calls.All(command => !command.Any(argument => argument.Contains("\"") || argument == "/c")),
            "argv is not prequoted or passed to cmd.exe");

        calls.Clear();
        var unauthorized = await Make(existingExecutable, calls,
            (args, token) => Ok(Header + Serial + " unauthorized\n")).LaunchAsync();
        check(!unauthorized.Success && unauthorized.Message.Contains("unauthorized"), "unauthorized device is rejected with reason");
        check(calls.Count == 1 && !HasLaunch(calls), "unauthorized device gets no model or launch command");

        calls.Clear();
        var offline = await Make(existingExecutable, calls,
            (args, token) => Ok(Header + Serial + " offline\n")).LaunchAsync();
        check(!offline.Success && !HasLaunch(calls), "offline device never receives launch command");

        calls.Clear();
        var multiple = await Make(existingExecutable, calls, (args, token) =>
            args[0] == "devices" ? Ok(Header + "QUEST1 device\nQUEST2 device\n") : Ok("Quest Pro\n")).LaunchAsync();
        check(!multiple.Success && multiple.Message.Contains("多个 Quest Pro"), "multiple authorized Quest Pros require disambiguation");
        check(calls.Count == 3 && !HasLaunch(calls), "multiple-device rejection occurs after model checks without launch");

        calls.Clear();
        var nonQuest = await Make(existingExecutable, calls, (args, token) =>
            args[0] == "devices" ? Ok(Header + "PHONE1 device\n") : Ok("Pixel 9\n")).LaunchAsync();
        check(!nonQuest.Success && nonQuest.Message.Contains("没有 Quest Pro"), "non-Quest device is rejected");
        check(!HasLaunch(calls), "non-Quest receives no activity launch");

        calls.Clear();
        var empty = await Make(existingExecutable, calls, (args, token) => Ok(Header)).LaunchAsync();
        check(!empty.Success && calls.Count == 1 && !HasLaunch(calls), "empty device list never launches");

        calls.Clear();
        var failedList = await Make(existingExecutable, calls,
            (args, token) => Task.FromResult(new AdbResult { ExitCode = 17, StandardError = "adb: error: injected failure" })).LaunchAsync();
        check(!failedList.Success && failedList.Message.Contains("injected failure"), "nonzero adb exit preserves diagnostic");
        check(calls.Count == 1 && !HasLaunch(calls), "failed device query stops the launch chain");

        calls.Clear();
        var timeout = await Make(existingExecutable, calls,
            (args, token) => Task.FromResult(new AdbResult { TimedOut = true, ExitCode = -1 })).LaunchAsync();
        check(!timeout.Success && timeout.Message.Contains("超时") && !HasLaunch(calls), "timed-out query never launches");

        calls.Clear();
        var badSerial = await Make(existingExecutable, calls,
            (args, token) => Ok(Header + "QUEST;bad device\n")).LaunchAsync();
        check(!badSerial.Success && calls.Count == 1 && !HasLaunch(calls), "serial with shell metacharacter is rejected before shell command");

        calls.Clear();
        var rejectedLaunch = await Make(existingExecutable, calls, (args, token) =>
        {
            if (args[0] == "devices") return Ok(Header + Serial + " device\n");
            if (args.Contains("getprop")) return Ok("Quest Pro\n");
            return Ok("Error type 3\nError: Activity class does not exist.\n");
        }).LaunchAsync();
        check(!rejectedLaunch.Success && rejectedLaunch.Message.Contains("Activity class"),
            "adb zero exit with Android activity error is not reported as success");

        calls.Clear();
        var missingAck = await Make(existingExecutable, calls, (args, token) =>
        {
            if (args[0] == "devices") return Ok(Header + Serial + " device\n");
            if (args.Contains("getprop")) return Ok("Quest Pro\n");
            return Ok("Starting: Intent {...}\n");
        }).LaunchAsync();
        check(!missingAck.Success && missingAck.Message.Contains("未确认"), "launch requires an explicit Status: ok acknowledgement");

        calls.Clear();
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            var cancelledBackend = Make(existingExecutable, calls, (args, token) => Ok(Header));
            try
            {
                await cancelledBackend.LaunchAsync(cancellation.Token);
                throw new Exception("Pre-cancelled launcher did not propagate cancellation.");
            }
            catch (OperationCanceledException)
            {
                check(calls.Count == 0, "pre-cancelled launcher issues no adb command");
            }
        }

        calls.Clear();
        using (var cancellation = new CancellationTokenSource())
        {
            var cancelledBackend = Make(existingExecutable, calls, (args, token) =>
            {
                if (args[0] == "devices") return Ok(Header + Serial + " device\n");
                cancellation.Cancel();
                return Task.FromCanceled<AdbResult>(token);
            });
            try
            {
                await cancelledBackend.LaunchAsync(cancellation.Token);
                throw new Exception("Mid-query cancellation did not propagate.");
            }
            catch (OperationCanceledException)
            {
                check(calls.Count == 2 && !HasLaunch(calls), "cancellation during model query prevents activity launch");
            }
        }
    }

    private static QuestApplicationLauncherAdb Make(string path, List<string[]> calls,
        Func<string[], CancellationToken, Task<AdbResult>> reply, List<string> executableCalls = null)
    {
        return new QuestApplicationLauncherAdb(Array.Empty<string>(), path, 1000,
            (executable, arguments, timeout, cancellation) =>
            {
                cancellation.ThrowIfCancellationRequested();
                calls.Add(arguments.ToArray());
                executableCalls?.Add(executable);
                return reply(arguments, cancellation);
            });
    }

    private static Task<AdbResult> Ok(string output) => Task.FromResult(new AdbResult { ExitCode = 0, StandardOutput = output });
    private static bool HasLaunch(IEnumerable<string[]> calls) => calls.Any(args => args.Contains("am"));
}
