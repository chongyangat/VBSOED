using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GameMain;

internal static class Program
{
    private static int assertions;
    private static readonly List<string> Passed = new List<string>();
    private static string fixtureExecutable;
    private static string testDirectory;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        if (args.Length > 0 && args[0] == "--child")
            return RunChild(args.Skip(1).ToArray());

        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("This regression harness requires Windows.");
            return 2;
        }

        var timer = Stopwatch.StartNew();
        testDirectory = Path.Combine(Path.GetTempPath(), "Mosaic Desktop Process Smoke", Guid.NewGuid().ToString("N"));
        var unicodeDirectory = Path.Combine(testDirectory, "带空格 中文 fixture");
        Directory.CreateDirectory(unicodeDirectory);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory))
            File.Copy(file, Path.Combine(unicodeDirectory, Path.GetFileName(file)));
        fixtureExecutable = Path.Combine(unicodeDirectory, Path.GetFileName(Environment.ProcessPath));

        try
        {
            RunTest("argument roundtrip and Unicode executable path", TestArguments);
            RunTest("large stdout and stderr without pipe deadlock", TestLargeOutput);
            RunTest("nonzero exit and UTF-8 output", TestNonzeroExit);
            RunTest("native executable-not-found error", TestMissingExecutable);
            RunTest("timeout terminates only owned child", TestTimeout);
            await RunTestAsync("cancellation terminates only owned child", TestCancellation);
            RunTest("pre-cancellation does not start child", TestPreCancellation);
            await RunTestAsync("concurrent native commands", TestConcurrentCommands);
            RunTest("unrelated inheritable handles are excluded", TestHandleIsolation);
            RunTest("grandchild-held stdout pipe has bounded drain", TestInheritedPipe);
            RunTest("explicit long-lived process lifecycle", TestLifecycle);
            RunTest("Dispose releases handles without killing live child", TestDispose);
            RunTest("native handles are released on success and failure", TestHandleLeak);
            await RunTestAsync("Quest launcher preserves device and command guards",
                () => LauncherRegression.RunAsync(Check, fixtureExecutable));

            if (args.Length == 2 && args[0] == "--adb")
                RunTest("bundled ADB devices read-only", () => TestAdb(args[1]));

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                result = "PASS",
                platform = "Windows Win32 path (UNITY_STANDALONE_WIN)",
                assertions,
                tests = Passed,
                elapsedSeconds = timer.Elapsed.TotalSeconds
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL: " + error);
            return 1;
        }
        finally
        {
            // This unique directory contains only fixture copies and marker files.
            try { Directory.Delete(testDirectory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static DesktopProcessResult Run(string[] args, int timeout = 10000)
    {
        return DesktopChildProcess.Run(fixtureExecutable,
            new[] { "--child" }.Concat(args).ToArray(), timeout, CancellationToken.None);
    }

    private static void TestArguments()
    {
        var expected = new[]
        {
            "", "plain", "with space", "中文参数", "single\"quote", "a\\\"b", "\\", "\\\\",
            "{\"id\":\"230YC01D7L00RW\"}",
            "C:\\with space\\", "tail\\\\", "a\tb", "line\nbreak", "& | > < ^ %PATH% $(literal)",
            "\"", "\"a b\"", "backslashes\\\\\"quotes\\"
        };
        var result = Run(new[] { "echo" }.Concat(expected).ToArray());
        Check(result.ExitCode == 0 && !result.TimedOut, "echo command exits successfully");
        var actual = JsonSerializer.Deserialize<string[]>(result.StandardOutput.Trim());
        Check(expected.SequenceEqual(actual), "every argument survives Windows command-line quoting");
        Check(string.IsNullOrEmpty(result.StandardError), "echo has no stderr");
    }

    private static void TestLargeOutput()
    {
        const int lines = 4096;
        var result = Run(new[] { "flood", lines.ToString() }, 15000);
        Check(result.ExitCode == 0 && !result.TimedOut, "large command exits without deadlock");
        Check(result.StandardOutput.Length == lines * 257, "full 1 MiB stdout captured");
        Check(result.StandardError.Length == lines * 257, "full 1 MiB stderr captured");
        Check(result.StandardOutput.All(c => c == 'o' || c == '\n'), "stdout remains distinct");
        Check(result.StandardError.All(c => c == 'e' || c == '\n'), "stderr remains distinct");
    }

    private static void TestNonzeroExit()
    {
        var result = Run(new[] { "exit", "37" });
        Check(result.ExitCode == 37 && !result.TimedOut, "nonzero exit code preserved");
        Check(result.StandardOutput.Contains("输出成功"), "UTF-8 stdout decoded");
        Check(result.StandardError.Contains("错误详情"), "UTF-8 stderr decoded");
    }

    private static void TestMissingExecutable()
    {
        try
        {
            DesktopChildProcess.Run(Path.Combine(testDirectory, "missing adb.exe"),
                Array.Empty<string>(), 5000, CancellationToken.None);
            throw new Exception("Missing executable unexpectedly started.");
        }
        catch (Win32Exception error)
        {
            Check(error.NativeErrorCode == 2 || error.NativeErrorCode == 3,
                "real Windows missing executable/path error code is reported");
            Check(error.NativeErrorCode != 0, "failure never reports native success");
        }
    }

    private static void TestTimeout()
    {
        var pidFile = Marker("timeout.pid");
        var timer = Stopwatch.StartNew();
        var result = Run(new[] { "sleep", "30000", pidFile }, 700);
        Check(result.TimedOut, "timeout flag returned");
        Check(timer.ElapsedMilliseconds < 5000, "timeout bounded");
        Check(File.Exists(pidFile), "timeout fixture actually started");
        Check(!IsAlive(int.Parse(File.ReadAllText(pidFile))), "timed-out owned child terminated");
    }

    private static async Task TestCancellation()
    {
        var pidFile = Marker("cancel.pid");
        using (var source = new CancellationTokenSource())
        {
            var pending = DesktopChildProcess.RunAsync(fixtureExecutable,
                new[] { "--child", "sleep", "30000", pidFile }, 20000, source.Token);
            await WaitForFile(pidFile);
            var pid = int.Parse(File.ReadAllText(pidFile));
            source.Cancel();
            var timer = Stopwatch.StartNew();
            try
            {
                await pending;
                throw new Exception("Cancellation did not propagate.");
            }
            catch (OperationCanceledException)
            {
                Check(timer.ElapsedMilliseconds < 5000, "cancel returns promptly");
                Check(!IsAlive(pid), "cancel terminates owned process");
            }
        }
    }

    private static void TestPreCancellation()
    {
        var pidFile = Marker("precancel.pid");
        using (var source = new CancellationTokenSource())
        {
            source.Cancel();
            try
            {
                DesktopChildProcess.Run(fixtureExecutable,
                    new[] { "--child", "sleep", "100", pidFile }, 5000, source.Token);
                throw new Exception("Pre-cancellation did not propagate.");
            }
            catch (OperationCanceledException)
            {
                Check(!File.Exists(pidFile), "pre-cancel prevents launch");
            }
            try
            {
                DesktopChildProcess.RunAsync(fixtureExecutable,
                    new[] { "--child", "sleep", "100", pidFile }, 5000, source.Token).GetAwaiter().GetResult();
                throw new Exception("Async pre-cancellation did not propagate.");
            }
            catch (OperationCanceledException)
            {
                Check(!File.Exists(pidFile), "async pre-cancel prevents launch");
            }
        }
    }

    private static async Task TestConcurrentCommands()
    {
        var tasks = Enumerable.Range(0, 8).Select(index => DesktopChildProcess.RunAsync(
            fixtureExecutable, new[] { "--child", "echo", "command " + index },
            10000, CancellationToken.None)).ToArray();
        var results = await Task.WhenAll(tasks);
        for (var index = 0; index < results.Length; index++)
        {
            Check(results[index].ExitCode == 0 && !results[index].TimedOut, "parallel command completes");
            var output = JsonSerializer.Deserialize<string[]>(results[index].StandardOutput.Trim());
            Check(output.Single() == "command " + index, "parallel output isolated");
        }
    }

    private static void TestInheritedPipe()
    {
        var childPidFile = Marker("grandchild.pid");
        var timer = Stopwatch.StartNew();
        var result = Run(new[] { "spawn-pipe-holder", childPidFile }, 10000);
        var elapsed = timer.ElapsedMilliseconds;
        Check(result.ExitCode == 0 && !result.TimedOut, "parent exits despite inherited pipe writer");
        Check(result.StandardOutput.Contains("holder-started"), "parent output captured");
        var pid = int.Parse(File.ReadAllText(childPidFile));
        try
        {
            Check(elapsed < 4000, "does not wait indefinitely for descendant stdout EOF");
            Check(IsAlive(pid), "runner does not kill unrelated descendant");
        }
        finally { KillFixture(pid); }
    }

    private static void TestHandleIsolation()
    {
        var security = new SecurityAttributes { Size = Marshal.SizeOf<SecurityAttributes>(), Inherit = 1 };
        var unrelatedEvent = CreateEvent(ref security, true, false, null);
        if (unrelatedEvent == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var result = Run(new[] { "try-set-event", unrelatedEvent.ToInt64().ToString() });
            Check(result.ExitCode == 0 && !result.TimedOut, "handle-isolation fixture completes");
            Check(WaitForSingleObject(unrelatedEvent, 0) == 258,
                "an explicitly inheritable parent handle is excluded from child HANDLE_LIST");
        }
        finally { CloseHandle(unrelatedEvent); }
    }

    private static void TestLifecycle()
    {
        using (var child = DesktopChildProcess.Start(fixtureExecutable,
            new[] { "--child", "sleep-exit", "180", "9" }, testDirectory))
        {
            Check(!child.WaitForExit(0), "new process initially running");
            Check(child.WaitForExit(5000), "WaitForExit observes completion");
            Check(child.HasExited && child.ExitCode == 9, "HasExited and ExitCode stable");
            Check(child.WaitForExit(0), "completed process wait is idempotent");
        }
        using (var child = DesktopChildProcess.Start(fixtureExecutable,
            new[] { "--child", "sleep-exit", "30000", "0" }))
        {
            Check(!child.CloseMainWindow(), "headless child has no visible main window to close");
            child.Kill();
            Check(child.WaitForExit(5000), "explicit kill terminates owned child");
            Check(child.HasExited, "killed child exit observable");
        }
    }

    private static void TestDispose()
    {
        var pidFile = Marker("dispose.pid");
        var child = DesktopChildProcess.Start(fixtureExecutable,
            new[] { "--child", "sleep", "30000", pidFile });
        WaitForFile(pidFile).GetAwaiter().GetResult();
        var pid = int.Parse(File.ReadAllText(pidFile));
        try
        {
            child.Dispose();
            child.Dispose();
            Check(IsAlive(pid), "Dispose closes owned handles without implicit termination");
        }
        finally { KillFixture(pid); }
    }

    private static void TestHandleLeak()
    {
        // Warm the harness/runtime before measuring Win32 handle ownership.
        for (var index = 0; index < 4; index++) Run(new[] { "echo", "warm" });
        using (var self = Process.GetCurrentProcess())
        {
            if (!GetProcessHandleCount(self.Handle, out var before)) throw new Win32Exception(Marshal.GetLastWin32Error());
            for (var index = 0; index < 24; index++)
            {
                var result = Run(new[] { "echo", "repeat" });
                Check(result.ExitCode == 0, "repeated command completes");
                try
                {
                    DesktopChildProcess.Run(Path.Combine(testDirectory, "missing.exe"),
                        Array.Empty<string>(), 1000, CancellationToken.None);
                    throw new Exception("Missing fixture unexpectedly starts.");
                }
                catch (Win32Exception) { }
            }
            if (!GetProcessHandleCount(self.Handle, out var after)) throw new Win32Exception(Marshal.GetLastWin32Error());
            // A small tolerance allows CLR/console housekeeping, far below one
            // leaked process/pipe per repeated command.
            Check(after <= before + 8, "native process, pipe and failure-path handles released");
            Console.WriteLine("Handle count: before=" + before + ", after=" + after);
        }
    }

    private static void TestAdb(string adb)
    {
        var result = DesktopChildProcess.Run(adb, new[] { "devices", "-l" }, 10000, CancellationToken.None);
        Check(!result.TimedOut && result.ExitCode == 0, "bundled adb launches using native path");
        Check(result.StandardOutput.Contains("List of devices attached"), "adb returns device-list header");
        Console.WriteLine(result.StandardOutput.Trim());
    }

    private static int RunChild(string[] args)
    {
        switch (args[0])
        {
            case "echo":
                Console.Write(JsonSerializer.Serialize(args.Skip(1).ToArray()));
                return 0;
            case "flood":
                var lines = int.Parse(args[1]);
                var stdout = Task.Run(() => WriteLines(Console.Out, 'o', lines));
                var stderr = Task.Run(() => WriteLines(Console.Error, 'e', lines));
                Task.WaitAll(stdout, stderr);
                return 0;
            case "exit":
                Console.Write("输出成功");
                Console.Error.Write("错误详情");
                return int.Parse(args[1]);
            case "sleep":
                File.WriteAllText(args[2], Environment.ProcessId.ToString());
                Thread.Sleep(int.Parse(args[1]));
                return 0;
            case "sleep-exit":
                Thread.Sleep(int.Parse(args[1]));
                return int.Parse(args[2]);
            case "spawn-pipe-holder":
                SpawnPipeHolder(args[1]);
                Console.Write("holder-started");
                return 0;
            case "try-set-event":
                Console.Write("event-set=" + SetEvent(new IntPtr(long.Parse(args[1]))));
                return 0;
            default:
                throw new ArgumentException("Unknown child fixture.");
        }
    }

    private static void WriteLines(TextWriter writer, char character, int count)
    {
        var value = new string(character, 256) + "\n";
        for (var index = 0; index < count; index++) writer.Write(value);
        writer.Flush();
    }

    private static void SpawnPipeHolder(string pidFile)
    {
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Flags = 0x100,
            Input = GetStdHandle(-10), Output = GetStdHandle(-11), Error = GetStdHandle(-12) };
        var executable = Environment.ProcessPath;
        var command = string.Join(" ", new[] { executable, "--child", "sleep-exit", "15000", "0" }
            .Select(DesktopChildProcess.QuoteArgument));
        if (!CreateProcess(executable, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero,
            true, 0x08000000, IntPtr.Zero, null, ref startup, out var process))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        File.WriteAllText(pidFile, process.ProcessId.ToString());
        CloseHandle(process.Thread);
        CloseHandle(process.Process);
    }

    private static string Marker(string name) => Path.Combine(testDirectory, name);
    private static void Check(bool condition, string description)
    {
        assertions++;
        if (!condition) throw new Exception("Assertion: " + description);
    }
    private static void RunTest(string name, Action test)
    {
        test();
        Passed.Add(name);
        Console.WriteLine("PASS " + name);
    }
    private static async Task RunTestAsync(string name, Func<Task> test)
    {
        await test();
        Passed.Add(name);
        Console.WriteLine("PASS " + name);
    }
    private static async Task WaitForFile(string file)
    {
        var timer = Stopwatch.StartNew();
        while (!File.Exists(file) || new FileInfo(file).Length == 0)
        {
            if (timer.ElapsedMilliseconds > 5000) throw new TimeoutException("Fixture did not write marker.");
            await Task.Delay(20);
        }
    }
    private static bool IsAlive(int pid)
    {
        try { using (var process = Process.GetProcessById(pid)) return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }
    private static void KillFixture(int pid)
    {
        try
        {
            using (var process = Process.GetProcessById(pid))
            {
                if (process.HasExited) return;
                // Restrict cleanup to our copied fixture executable.
                if (!string.Equals(process.MainModule.FileName, fixtureExecutable, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Refusing to terminate a non-fixture process.");
                process.Kill();
                process.WaitForExit(5000);
            }
        }
        catch (ArgumentException) { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2Size;
        public IntPtr Reserved2, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Size; public IntPtr Descriptor; public int Inherit; }
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string application, StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, int creationFlags,
        IntPtr environment, string directory, ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int identifier);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", EntryPoint = "CreateEventW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEvent(ref SecurityAttributes attributes, bool manualReset, bool initialState, string name);
    [DllImport("kernel32.dll")] private static extern bool SetEvent(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessHandleCount(IntPtr process, out uint count);
}
