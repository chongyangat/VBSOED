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
    public interface IQuestSystemEyeCalibrationAdb
    {
        Task<QuestSystemEyeCalibrationResult> StartAsync(CancellationToken cancellationToken);
        Task<QuestSystemEyeCalibrationVisibilityResult> QueryVisibilityAsync(string serial, CancellationToken cancellationToken);
    }

    public sealed class QuestSystemEyeCalibrationResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public string Serial { get; set; }
    }

    public sealed class QuestSystemEyeCalibrationVisibilityResult
    {
        // A failed query is unknown, never evidence that calibration has finished.
        public bool Success { get; set; }
        public bool IsVisible { get; set; }
        public string Message { get; set; }
        public string Serial { get; set; }
    }

    /// <summary>
    /// PC-only ADB bridge, deliberately independent of Unity, recording and networking.
    /// Starting the system activity does not prove that the participant completed calibration.
    /// </summary>
    public sealed class QuestSystemEyeCalibrationAdb : IQuestSystemEyeCalibrationAdb
    {
        internal const string CalibrationComponent = "com.oculus.guidebook/.CalibrationNuxActivity";
        private readonly string[] searchRoots;
        private readonly string explicitAdbPath;
        private readonly int processTimeoutMilliseconds;
        private readonly Func<string, string[], int, CancellationToken, Task<AdbProcessResult>> run;
        private string resolvedAdbPath;

        public QuestSystemEyeCalibrationAdb(IEnumerable<string> searchRoots,
            string explicitAdbPath = null, int processTimeoutMilliseconds = 15000)
            : this(searchRoots, explicitAdbPath, processTimeoutMilliseconds, RunProcessAsync)
        {
        }

        internal QuestSystemEyeCalibrationAdb(IEnumerable<string> searchRoots, string explicitAdbPath,
            int processTimeoutMilliseconds,
            Func<string, string[], int, CancellationToken, Task<AdbProcessResult>> run)
        {
            if (processTimeoutMilliseconds < 1)
                throw new ArgumentOutOfRangeException(nameof(processTimeoutMilliseconds));
            this.searchRoots = (searchRoots ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            this.explicitAdbPath = explicitAdbPath;
            this.processTimeoutMilliseconds = processTimeoutMilliseconds;
            this.run = run ?? throw new ArgumentNullException(nameof(run));
        }

        public async Task<QuestSystemEyeCalibrationResult> StartAsync(CancellationToken cancellationToken = default)
        {
            string serial = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                string adb = ResolveAdbPath();
                AdbProcessResult listing = await run(adb, new[] { "devices", "-l" }, processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
                RequireCommandSuccess(listing, "读取 ADB 设备列表");
                List<AdbDevice> devices = ParseDevices(listing.StandardOutput);
                if (devices.Count == 0)
                    throw new InvalidOperationException("未检测到 ADB 设备。请连接 Quest Pro、唤醒头显，并允许 USB 调试。");
                List<AdbDevice> unavailable = devices.Where(d => d.State != "device").ToList();
                if (unavailable.Count != 0)
                    throw new InvalidOperationException("ADB 设备尚未就绪：" + string.Join("、", unavailable.Select(d => d.Serial + " (" + d.State + ")")) +
                        "。unauthorized 请在头显中允许 USB 调试；offline 请检查连接。为避免选错设备，本次未启动校准。");

                var questPros = new List<string>();
                foreach (AdbDevice device in devices)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ValidateSerial(device.Serial);
                    AdbProcessResult model = await run(adb, new[] { "-s", device.Serial, "shell", "getprop", "ro.product.model" }, processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
                    RequireCommandSuccess(model, "识别设备 " + device.Serial);
                    string normalizedModel = Regex.Replace(model.StandardOutput.Trim(), "[ _-]", "");
                    if (string.Equals(normalizedModel, "QuestPro", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(normalizedModel, "MetaQuestPro", StringComparison.OrdinalIgnoreCase))
                    {
                        questPros.Add(device.Serial);
                    }
                }
                if (questPros.Count == 0)
                    throw new InvalidOperationException("已连接的授权设备中没有 Quest Pro。本功能只启动 Quest Pro 的系统眼动校准。");
                if (questPros.Count != 1)
                    throw new InvalidOperationException("检测到多个 Quest Pro：" + string.Join("、", questPros) + "。请只保留目标 Quest Pro 的一个 ADB 连接后重试。");

                serial = questPros[0];
                AdbProcessResult launch = await run(adb, new[] { "-s", serial, "shell", "am", "start", "-W", "-n",
                    CalibrationComponent, "--es", "uri", "/calibration_nux/EYE" }, processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
                RequireCommandSuccess(launch, "启动系统眼动校准");
                if (!Regex.IsMatch(launch.StandardOutput, @"(?im)^\s*Status:\s*ok\s*$"))
                    throw new InvalidOperationException("ADB 未确认校准页面启动：" + Diagnostic(launch));
                return new QuestSystemEyeCalibrationResult
                {
                    Success = true, Serial = serial,
                    Message = "已在 Quest Pro 启动系统眼动校准，请受试者按头显提示完成。启动成功不代表校准已完成。"
                };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                return new QuestSystemEyeCalibrationResult { Success = false, Serial = serial, Message = error.Message };
            }
        }

        public async Task<QuestSystemEyeCalibrationVisibilityResult> QueryVisibilityAsync(string serial,
            CancellationToken cancellationToken = default)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateSerial(serial);
                AdbProcessResult snapshot = await run(ResolveAdbPath(),
                    new[] { "-s", serial, "shell", "dumpsys", "activity", "activities" },
                    processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
                RequireCommandSuccess(snapshot, "查询头显校准页面");
                QuestSystemEyeCalibrationVisibilityResult result = ParseVisibility(snapshot.StandardOutput);
                result.Serial = serial;
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                return new QuestSystemEyeCalibrationVisibilityResult { Success = false, Serial = serial, Message = error.Message };
            }
        }

        private string ResolveAdbPath()
        {
            if (resolvedAdbPath != null && File.Exists(resolvedAdbPath)) return resolvedAdbPath;
            if (!string.IsNullOrWhiteSpace(explicitAdbPath))
            {
                if (!File.Exists(explicitAdbPath)) throw new FileNotFoundException("指定的 ADB 可执行文件不存在：" + explicitAdbPath);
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
                if (!string.IsNullOrWhiteSpace(sdk)) candidates.Add(Path.Combine(sdk, "platform-tools", "adb.exe"));
            }
            string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localData)) candidates.Add(Path.Combine(localData, "Android", "Sdk", "platform-tools", "adb.exe"));
            foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                string directory = entry.Trim().Trim('"');
                if (directory.Length != 0) candidates.Add(Path.Combine(directory, "adb.exe"));
            }
            foreach (string candidate in candidates)
                if (File.Exists(candidate)) return resolvedAdbPath = Path.GetFullPath(candidate);
            throw new FileNotFoundException("未找到 adb.exe。请配置 ADB 路径，或安装 Android SDK Platform-Tools；项目内 Tools/scrcpy/scrcpy-win64-v4.1/adb.exe 也可使用。");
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
                if (trimmed.StartsWith("List of devices attached", StringComparison.Ordinal)) { inList = true; continue; }
                if (!inList || trimmed.Length == 0 || trimmed.StartsWith("*", StringComparison.Ordinal)) continue;
                string[] columns = Regex.Split(trimmed, @"\s+");
                if (columns.Length < 2) throw new InvalidOperationException("ADB 设备列表包含无法识别的条目。");
                devices.Add(new AdbDevice { Serial = columns[0], State = columns[1] });
            }
            return devices;
        }

        internal static QuestSystemEyeCalibrationVisibilityResult ParseVisibility(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || !text.Contains("ACTIVITY MANAGER ACTIVITIES"))
                return VisibilityUnknown("无法识别头显 Activity 状态，尚不能确认校准页面是否关闭。");

            string[] lines = text.Split('\n');
            bool unknownTarget = false;
            for (int i = 0; i < lines.Length; i++)
            {
                // Only inspect a real ActivityRecord section; intents, task history and process
                // records can retain the component after it has stopped or become invisible.
                if (!IsActivityHeader(lines[i]) || !ContainsCalibrationComponent(lines[i])) continue;
                int indentation = CountIndentation(lines[i]);
                var block = new StringBuilder();
                for (int j = i + 1; j < lines.Length; j++)
                {
                    if (lines[j].Trim().Length > 0 && CountIndentation(lines[j]) <= indentation) break;
                    block.AppendLine(lines[j]);
                }
                string details = block.ToString();
                Match state = Regex.Match(details, @"\bstate=([A-Z_]+)\b");
                if (Regex.IsMatch(details, @"\bfinishing=true\b") ||
                    (state.Success && Regex.IsMatch(state.Groups[1].Value, @"^(STOPPED|DESTROYED)$"))) continue;
                if (state.Success && state.Groups[1].Value == "INITIALIZING")
                {
                    unknownTarget = true;
                    continue;
                }
                // rootOfTask can say visible=true even when this Activity is hidden.
                bool hasActualVisibility = Regex.IsMatch(details, @"\b(?:mVisible|nowVisible)=true\b|(?m)^\s*visible=true\b");
                bool explicitlyInvisible = Regex.IsMatch(details, @"\b(?:mVisible|nowVisible)=false\b|(?m)^\s*visible=false\b") && !hasActualVisibility;
                bool visibleWindowWithoutActivityFlags = !explicitlyInvisible &&
                    Regex.IsMatch(details, @"\bhasVisible=true\b") && state.Success &&
                    Regex.IsMatch(state.Groups[1].Value, @"^(RESUMED|PAUSED|PAUSING)$");
                if (hasActualVisibility || visibleWindowWithoutActivityFlags ||
                    (!explicitlyInvisible && state.Success && state.Groups[1].Value == "RESUMED"))
                    return new QuestSystemEyeCalibrationVisibilityResult { Success = true, IsVisible = true, Message = "头显系统眼动校准页面仍在显示。" };
                if (!explicitlyInvisible) unknownTarget = true;
            }
            if (unknownTarget) return VisibilityUnknown("已找到校准 Activity，但系统未提供可识别的可见状态；请确认头显页面。");
            return new QuestSystemEyeCalibrationVisibilityResult
            {
                Success = true, IsVisible = false,
                Message = "系统眼动校准页面已不在显示；校准结果以头显中的提示为准。"
            };
        }

        private static bool IsActivityHeader(string line)
        {
            return Regex.IsMatch(line, @"^\s*\*\s+(?:Hist\s+#\d+:\s*)?ActivityRecord\{");
        }

        private static bool ContainsCalibrationComponent(string line)
        {
            return Regex.IsMatch(line, @"\bcom\.oculus\.guidebook/(?:com\.oculus\.guidebook)?\.CalibrationNuxActivity(?:\s|\})");
        }

        private static int CountIndentation(string line)
        {
            int count = 0;
            while (count < line.Length && char.IsWhiteSpace(line[count])) count++;
            return count;
        }

        private static QuestSystemEyeCalibrationVisibilityResult VisibilityUnknown(string message)
        {
            return new QuestSystemEyeCalibrationVisibilityResult { Success = false, Message = message };
        }

        private static void ValidateSerial(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial) || !Regex.IsMatch(serial, @"\A[A-Za-z0-9._:\-]+\z"))
                throw new InvalidOperationException("ADB 设备序列号无效，未发送命令。");
        }

        private static void RequireCommandSuccess(AdbProcessResult result, string action)
        {
            if (result.TimedOut) throw new TimeoutException(action + "超时。请检查 Quest Pro 是否连接并已唤醒。");
            if (result.ExitCode != 0 || Regex.IsMatch(result.StandardOutput + "\n" + result.StandardError,
                @"(?im)^\s*(?:Error(?:\s+type\s+\d+)?:|adb:\s*(?:error:|device\b)|SecurityException|java\.lang\.SecurityException|Permission Denial:|Exception occurred)"))
                throw new InvalidOperationException(action + "失败：" + Diagnostic(result));
        }

        private static string Diagnostic(AdbProcessResult result)
        {
            string detail = (result.StandardError + "\n" + result.StandardOutput).Trim();
            return detail.Length == 0 ? "exit code " + result.ExitCode : detail.Substring(0, Math.Min(detail.Length, 1200));
        }

        // ProcessStartInfo.ArgumentList is unavailable in some Unity .NET profiles. These
        // arguments use Windows CRT quoting and are passed directly to adb, never cmd.exe.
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

        internal static Task<AdbProcessResult> RunProcessAsync(string executable, string[] arguments,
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
                process.StartInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    Arguments = string.Join(" ", arguments.Select(QuoteArgument)),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                process.OutputDataReceived += (sender, data) =>
                {
                    if (data.Data == null) outputClosed.TrySetResult(true);
                    else lock (output) output.AppendLine(data.Data);
                };
                process.ErrorDataReceived += (sender, data) =>
                {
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
                    // Bound pipe draining as well: adb may have started its separate server.
                    Task.WaitAll(new Task[] { outputClosed.Task, errorClosed.Task }, 1000);
                    string stdout;
                    string stderr;
                    lock (output) stdout = output.ToString();
                    lock (error) stderr = error.ToString();
                    return new AdbProcessResult
                    {
                        ExitCode = process.HasExited ? process.ExitCode : -1,
                        TimedOut = timedOut, StandardOutput = stdout, StandardError = stderr
                    };
                }
                finally
                {
                    // Never stop the global ADB server, other ADB clients or the Android app.
                    if (started) KillOwnedProcess(process);
                }
            }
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
