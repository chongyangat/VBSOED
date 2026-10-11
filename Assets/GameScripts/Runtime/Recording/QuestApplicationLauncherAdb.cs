using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GameMain
{
    /// <summary>Result of starting the Quest experiment from the PC manager.</summary>
    public sealed class QuestApplicationLaunchResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public string Serial { get; set; }
    }

    /// <summary>
    /// PC-only ADB launcher for the Quest experiment. This is kept separate from
    /// the system eye-calibration bridge so the two workflows cannot affect each
    /// other's captured Activity state.
    /// </summary>
    public sealed class QuestApplicationLauncherAdb
    {
        internal const string ExperimentComponent =
            "com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest.NoAvatar/com.unity3d.player.UnityPlayerActivity";

        private readonly string[] searchRoots;
        private readonly string explicitAdbPath;
        private readonly int processTimeoutMilliseconds;
        private readonly Func<string, string[], int, CancellationToken, Task<AdbProcessResult>> run;
        private string resolvedAdbPath;

        public QuestApplicationLauncherAdb(IEnumerable<string> searchRoots,
            string explicitAdbPath = null, int processTimeoutMilliseconds = 15000)
            : this(searchRoots, explicitAdbPath, processTimeoutMilliseconds, RunProcessAsync)
        {
        }

        internal QuestApplicationLauncherAdb(IEnumerable<string> searchRoots, string explicitAdbPath,
            int processTimeoutMilliseconds,
            Func<string, string[], int, CancellationToken, Task<AdbProcessResult>> run)
        {
            if (processTimeoutMilliseconds < 1)
                throw new ArgumentOutOfRangeException(nameof(processTimeoutMilliseconds));
            this.searchRoots = (searchRoots ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            this.explicitAdbPath = explicitAdbPath;
            this.processTimeoutMilliseconds = processTimeoutMilliseconds;
            this.run = run ?? throw new ArgumentNullException(nameof(run));
        }

        /// <summary>Start the unique authorized Quest Pro experiment instance.</summary>
        public async Task<QuestApplicationLaunchResult> LaunchAsync(CancellationToken cancellationToken = default)
        {
            string serial = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                string adb = ResolveAdbPath();
                AdbProcessResult listing = await run(adb, new[] { "devices", "-l" },
                    processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
                RequireCommandSuccess(listing, "读取 ADB 设备列表");

                List<AdbDevice> devices = ParseDevices(listing.StandardOutput);
                if (devices.Count == 0)
                    throw new InvalidOperationException("未检测到 ADB 设备。请连接 Quest Pro、唤醒头显，并允许 USB 调试。");

                List<AdbDevice> unavailable = devices.Where(d => d.State != "device").ToList();
                if (unavailable.Count != 0)
                    throw new InvalidOperationException("ADB 设备尚未就绪：" +
                        string.Join("、", unavailable.Select(d => d.Serial + " (" + d.State + ")")) +
                        "。请在头显中允许 USB 调试，或检查 USB 连接后重试。");

                var questPros = new List<string>();
                foreach (AdbDevice device in devices)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ValidateSerial(device.Serial);
                    AdbProcessResult model = await run(adb,
                        new[] { "-s", device.Serial, "shell", "getprop", "ro.product.model" },
                        processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
                    RequireCommandSuccess(model, "识别设备 " + device.Serial);
                    string normalizedModel = Regex.Replace(model.StandardOutput.Trim(), "[ _-]", "");
                    if (string.Equals(normalizedModel, "QuestPro", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(normalizedModel, "MetaQuestPro", StringComparison.OrdinalIgnoreCase))
                        questPros.Add(device.Serial);
                }

                if (questPros.Count == 0)
                    throw new InvalidOperationException("已连接的授权设备中没有 Quest Pro。本按钮只启动 Quest Pro 实验程序。");
                if (questPros.Count != 1)
                    throw new InvalidOperationException("检测到多个 Quest Pro：" + string.Join("、", questPros) +
                        "。请只保留目标 Quest Pro 的一个 ADB 连接后重试。");

                serial = questPros[0];
                // MAIN/LAUNCHER with NEW_TASK returns to an existing Unity task when
                // possible and does not clear the participant's experiment state.
                AdbProcessResult launch = await run(adb, new[] {
                    "-s", serial, "shell", "am", "start", "-W",
                    "-a", "android.intent.action.MAIN",
                    "-c", "android.intent.category.LAUNCHER",
                    "-n", ExperimentComponent, "-f", "0x10000000"
                }, processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
                RequireCommandSuccess(launch, "启动 Quest 实验程序");
                if (!Regex.IsMatch(launch.StandardOutput, @"(?im)^\s*Status:\s*ok\s*$"))
                    throw new InvalidOperationException("ADB 未确认 Quest 实验程序启动：" + Diagnostic(launch));

                return new QuestApplicationLaunchResult {
                    Success = true,
                    Serial = serial,
                    Message = "已启动 Quest Pro 实验程序。"
                };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                return new QuestApplicationLaunchResult { Success = false, Serial = serial, Message = error.Message };
            }
        }

        private string ResolveAdbPath()
        {
            if (resolvedAdbPath != null && File.Exists(resolvedAdbPath)) return resolvedAdbPath;
            if (!string.IsNullOrWhiteSpace(explicitAdbPath))
            {
                if (!File.Exists(explicitAdbPath))
                    throw new FileNotFoundException("指定的 ADB 可执行文件不存在：" + explicitAdbPath);
                return resolvedAdbPath = Path.GetFullPath(explicitAdbPath);
            }

            var candidates = new List<string>();
            foreach (string root in searchRoots)
            {
                candidates.Add(Path.Combine(root, "adb.exe"));
                candidates.Add(Path.Combine(root, "platform-tools", "adb.exe"));
                candidates.Add(Path.Combine(root, "Tools", "scrcpy", "scrcpy-win64-v4.1", "adb.exe"));
                candidates.Add(Path.Combine(root, "AndroidPlayer", "SDK", "platform-tools", "adb.exe"));
            }
            foreach (string variable in new[] { "ANDROID_SDK_ROOT", "ANDROID_HOME" })
            {
                string sdk = Environment.GetEnvironmentVariable(variable);
                if (!string.IsNullOrWhiteSpace(sdk))
                    candidates.Add(Path.Combine(sdk, "platform-tools", "adb.exe"));
            }
            string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localData))
                candidates.Add(Path.Combine(localData, "Android", "Sdk", "platform-tools", "adb.exe"));
            foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                string directory = entry.Trim().Trim('"');
                if (directory.Length != 0) candidates.Add(Path.Combine(directory, "adb.exe"));
            }
            foreach (string candidate in candidates)
                if (File.Exists(candidate)) return resolvedAdbPath = Path.GetFullPath(candidate);
            throw new FileNotFoundException(
                "未找到 adb.exe。请安装 Android SDK Platform-Tools，或将 adb.exe 放入项目 Tools/scrcpy 目录。");
        }

        internal static List<AdbDevice> ParseDevices(string text)
        {
            if (!text.Contains("List of devices attached"))
                throw new InvalidOperationException("ADB 返回的设备列表格式无法识别。");
            var devices = new List<AdbDevice>();
            bool inList = false;
            foreach (string line in text.Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("List of devices attached", StringComparison.Ordinal))
                {
                    inList = true;
                    continue;
                }
                if (!inList || trimmed.Length == 0 || trimmed.StartsWith("*", StringComparison.Ordinal)) continue;
                string[] columns = Regex.Split(trimmed, @"\s+");
                if (columns.Length < 2)
                    throw new InvalidOperationException("ADB 设备列表包含无法识别的条目。");
                devices.Add(new AdbDevice { Serial = columns[0], State = columns[1] });
            }
            return devices;
        }

        private static void ValidateSerial(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial) || !Regex.IsMatch(serial, @"\A[A-Za-z0-9._:\-]+\z"))
                throw new InvalidOperationException("ADB 设备序列号无效，未发送启动命令。");
        }

        private static void RequireCommandSuccess(AdbProcessResult result, string action)
        {
            if (result.TimedOut)
                throw new TimeoutException(action + "超时。请检查 Quest Pro 是否连接并已唤醒。");
            if (result.ExitCode != 0 || Regex.IsMatch(result.StandardOutput + "\n" + result.StandardError,
                @"(?im)^\s*(?:Error(?:\s+type\s+\d+)?:|adb:\s*(?:error:|device\b)|SecurityException|java\.lang\.SecurityException|Permission Denial:|Exception occurred)"))
                throw new InvalidOperationException(action + "失败：" + Diagnostic(result));
        }

        private static string Diagnostic(AdbProcessResult result)
        {
            string detail = (result.StandardError + "\n" + result.StandardOutput).Trim();
            return detail.Length == 0 ? "exit code " + result.ExitCode :
                detail.Substring(0, Math.Min(detail.Length, 1200));
        }

        private static Task<AdbProcessResult> RunProcessAsync(string executable, string[] arguments,
            int timeoutMilliseconds, CancellationToken cancellationToken)
        {
            return Task.Run(() => RunProcess(executable, arguments, timeoutMilliseconds, cancellationToken), cancellationToken);
        }

        private static AdbProcessResult RunProcess(string executable, string[] arguments,
            int timeoutMilliseconds, CancellationToken cancellationToken)
        {
            var output = new StringBuilder();
            var error = new StringBuilder();
            var outputClosed = new TaskCompletionSource<bool>();
            var errorClosed = new TaskCompletionSource<bool>();
            using (var process = new Process())
            {
                process.StartInfo = new ProcessStartInfo {
                    FileName = executable,
                    Arguments = string.Join(" ", arguments.Select(QuoteArgument)),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                process.OutputDataReceived += (sender, data) => {
                    if (data.Data == null) outputClosed.TrySetResult(true);
                    else lock (output) output.AppendLine(data.Data);
                };
                process.ErrorDataReceived += (sender, data) => {
                    if (data.Data == null) errorClosed.TrySetResult(true);
                    else lock (error) error.AppendLine(data.Data);
                };
                bool started = false;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    started = process.Start();
                    if (!started) throw new InvalidOperationException("无法启动 ADB 进程。");
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    var elapsed = Stopwatch.StartNew();
                    bool timedOut = false;
                    while (!process.WaitForExit(50))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (elapsed.ElapsedMilliseconds < timeoutMilliseconds) continue;
                        timedOut = true;
                        KillOwnedProcess(process);
                        break;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    Task.WaitAll(new Task[] { outputClosed.Task, errorClosed.Task }, 1000);
                    string stdout;
                    string stderr;
                    lock (output) stdout = output.ToString();
                    lock (error) stderr = error.ToString();
                    return new AdbProcessResult {
                        ExitCode = process.HasExited ? process.ExitCode : -1,
                        TimedOut = timedOut,
                        StandardOutput = stdout,
                        StandardError = stderr
                    };
                }
                finally
                {
                    if (started) KillOwnedProcess(process);
                }
            }
        }

        internal static string QuoteArgument(string argument)
        {
            var quoted = new StringBuilder("\"");
            int slashes = 0;
            foreach (char character in argument)
            {
                if (character == '\\') { slashes++; continue; }
                if (character == '"') quoted.Append('\\', slashes * 2 + 1);
                else quoted.Append('\\', slashes);
                quoted.Append(character);
                slashes = 0;
            }
            quoted.Append('\\', slashes * 2).Append('"');
            return quoted.ToString();
        }

        private static void KillOwnedProcess(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        internal sealed class AdbDevice
        {
            internal string Serial;
            internal string State;
        }

        internal sealed class AdbProcessResult
        {
            internal int ExitCode;
            internal bool TimedOut;
            internal string StandardOutput = "";
            internal string StandardError = "";
        }
    }
}
