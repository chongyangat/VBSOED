using System;
using System.Collections.Generic;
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
        Task<QuestSystemEyeCalibrationResult> RestoreExperimentAsync(string serial, string returnComponent, CancellationToken cancellationToken);
    }

    // Kept separate from the legacy interface so injected backends from older
    // manager builds remain source-compatible. The production implementation
    // opts into this capability explicitly.
    public interface IQuestSystemEyeCalibrationAutoStartAdb : IQuestSystemEyeCalibrationAdb
    {
        Task<QuestSystemEyeCalibrationResult> StartAsync(CancellationToken cancellationToken, bool autoStart);
    }

    // Optional remote input controls used by the current PC operator panel. Keeping
    // this separate from the legacy interface lets older injected backends continue
    // to launch the calibration page without requiring private Quest UI automation.
    public interface IQuestSystemEyeCalibrationRemoteInputAdb : IQuestSystemEyeCalibrationAdb
    {
        Task<QuestSystemEyeCalibrationResult> SendStartAsync(string serial, CancellationToken cancellationToken);
        Task<QuestSystemEyeCalibrationResult> TryConfirmAsync(string serial, CancellationToken cancellationToken);
    }

    // A passive check must never start an activity or inject input. Older
    // backends can still provide only the explicit return operation.
    public interface IQuestSystemEyeCalibrationReturnProbe
    {
        Task<QuestSystemEyeCalibrationResult> ProbeExperimentReturnAsync(string serial, string returnComponent,
            CancellationToken cancellationToken);
    }

    public sealed class QuestSystemEyeCalibrationResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public string Serial { get; set; }
        // Captured before calibration, never guessed from the list of installed packages.
        public string ReturnComponent { get; set; }
        // An existing system page is adopted without sending another launch or Start.
        public bool CalibrationAlreadyOpen { get; set; }
        public bool CalibrationStartVisible { get; set; }
        // Automatic Start is deliberately opt-in so old integrations retain the manual flow.
        public bool AutoStartRequested { get; set; }
        // True means the ADB input process returned without a reported error; it does
        // not prove Android dispatched the input or the calibration page advanced.
        public bool AutoStartCommandSucceeded { get; set; }
        public bool AutoStartConfirmed { get; set; }
        public string AutoStartMessage { get; set; }
        public bool CalibrationFailureDetected { get; set; }
        public bool ConfirmationUiDetected { get; set; }
        public bool ConfirmationCommandSucceeded { get; set; }
        public bool ConfirmationConfirmed { get; set; }
        public string ConfirmationMessage { get; set; }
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
    public sealed class QuestSystemEyeCalibrationAdb : IQuestSystemEyeCalibrationAutoStartAdb,
        IQuestSystemEyeCalibrationRemoteInputAdb, IQuestSystemEyeCalibrationReturnProbe
    {
        internal const string CalibrationComponent = "com.oculus.guidebook/.CalibrationNuxActivity";
        internal const string ExperimentPackagePrefix = "com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User";
        // The Quest Pro system calibration card is a 1000x625 native VR panel. These
        // coordinates are the center of its Start button on the supported guidebook UI;
        // the display id is resolved at runtime because it is not the Android default display.
        internal const int CalibrationStartButtonX = 342;
        internal const int CalibrationStartButtonY = 398;
        // The pause card is rendered by SystemUX as an XR AndroidPanelLayer on a
        // dynamic virtual display. It is not the Android default display and its
        // window is deliberately NOT_FOCUSABLE, so adb input tap cannot activate
        // Resume. Keep the activity marker for diagnostics, but never guess a
        // physical display id or screen coordinate here.
        internal const string SystemMenuActivity = "com.oculus.vrshell/.FocusPlaceholderActivity";
        internal const string SystemMenuPanelMarker = "AndroidPanelLayer-com.oculus.systemux-#main";
        internal const int SystemMenuPanelWidth = 1280;
        internal const int SystemMenuPanelHeight = 800;
        private readonly string[] searchRoots;
        private readonly string explicitAdbPath;
        private readonly int processTimeoutMilliseconds;
        private readonly Func<string, string[], int, CancellationToken, Task<AdbProcessResult>> run;
        private string resolvedAdbPath;
        // After an explicit failure, a generic exit button can dismiss the failure
        // page. Resume automatic confirmation only on a later positive result page.
        private bool requireSuccessMarkerAfterFailure;
        private readonly object captureGate = new object();
        private CapturedExperiment capturedExperiment;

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

        public Task<QuestSystemEyeCalibrationResult> StartAsync(CancellationToken cancellationToken = default)
        {
            return StartAsync(cancellationToken, false);
        }

        public async Task<QuestSystemEyeCalibrationResult> StartAsync(CancellationToken cancellationToken, bool autoStart)
        {
            requireSuccessMarkerAfterFailure = false;
            string serial = null;
            string returnComponent = null;
            bool autoStartCommandSucceeded = false;
            bool autoStartConfirmed = false;
            string autoStartMessage = autoStart ? "尚未发送自动开始操作。" : null;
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
                string beforeCalibration = await ReadActivitiesAsync(adb, serial, cancellationToken).ConfigureAwait(false);
                QuestSystemEyeCalibrationVisibilityResult existingCalibration = ParseVisibility(beforeCalibration);
                bool? calibrationTopVisible = null;
                if (!existingCalibration.Success)
                    calibrationTopVisible = await IsCalibrationActivityTopAsync(adb, serial, cancellationToken).ConfigureAwait(false);
                if (!existingCalibration.Success && !calibrationTopVisible.HasValue)
                {
                    // Some Quest builds omit mResumed/mStopped from activity top while
                    // the private VR panel is already accepting input. The input window
                    // is an independent, stronger foreground signal for that case.
                    CalibrationInputTarget inputTarget = await FindCalibrationInputTargetAsync(adb, serial,
                        cancellationToken).ConfigureAwait(false);
                    if (inputTarget != null)
                        calibrationTopVisible = true;
                }
                if (!existingCalibration.Success && !calibrationTopVisible.HasValue)
                    throw new InvalidOperationException("系统校准页面状态尚不明确，请保持头显唤醒后重试：" + existingCalibration.Message);
                bool calibrationAlreadyOpen = calibrationTopVisible == true ||
                    (calibrationTopVisible != false && existingCalibration.Success && existingCalibration.IsVisible);
                bool ignoreStaleCalibration = !calibrationAlreadyOpen &&
                    (calibrationTopVisible == false || (existingCalibration.Success && !existingCalibration.IsVisible));
                ActivitySnapshot experiment = FindForegroundExperiment(beforeCalibration, calibrationAlreadyOpen,
                    ignoreStaleCalibration);
                if (calibrationAlreadyOpen)
                {
                    // Quest can keep its Unity experiment visible behind the system panel.
                    // Re-enter after a PC restart/recompile by observing the existing page;
                    // launching it again would reset the participant's current progress.
                    bool? startVisible = await IsCalibrationStartVisibleAsync(adb, serial, cancellationToken).ConfigureAwait(false);
                    if (!startVisible.HasValue)
                        throw new InvalidOperationException("Quest 系统眼动校准页已打开，但暂时无法读取页面状态。请保持头显唤醒后重试。");
                    lock (captureGate)
                        capturedExperiment = new CapturedExperiment { Serial = serial, Activity = experiment };
                    return new QuestSystemEyeCalibrationResult
                    {
                        Success = true, Serial = serial, ReturnComponent = experiment.Component,
                        CalibrationAlreadyOpen = true, CalibrationStartVisible = startVisible.Value,
                        Message = startVisible.Value
                            ? "已接续 Quest 上的系统眼动校准页，等待 PC Start。"
                            : "已接续 Quest 上的系统眼动校准流程，将继续检查完成确认并返回实验应用。"
                    };
                }
                returnComponent = experiment.Component;
                lock (captureGate)
                    capturedExperiment = new CapturedExperiment { Serial = serial, Activity = experiment };
                AdbProcessResult launch = await run(adb, new[] { "-s", serial, "shell", "am", "start", "-W", "-n",
                    CalibrationComponent, "--es", "uri", "/calibration_nux/EYE" }, processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
                RequireCommandSuccess(launch, "启动系统眼动校准");
                if (!Regex.IsMatch(launch.StandardOutput, @"(?im)^\s*Status:\s*ok\s*$"))
                    throw new InvalidOperationException("ADB 未确认校准页面启动：" + Diagnostic(launch));
                if (autoStart)
                {
                    // CalibrationNuxActivity is rendered on a private VR display. An
                    // unqualified input keyevent goes to the shell focus and does not reach
                    // this panel, so resolve its input display before sending one tap.
                    await Task.Delay(700, cancellationToken).ConfigureAwait(false);
                    AutoStartAttempt attempt = await SendAutoStartAsync(adb, serial, cancellationToken).ConfigureAwait(false);
                    autoStartCommandSucceeded = attempt.CommandSucceeded;
                    autoStartConfirmed = attempt.Confirmed;
                    autoStartMessage = attempt.Message;
                }
                string message = "已在 Quest Pro 启动系统眼动校准。";
                if (autoStart)
                {
                    message += autoStartCommandSucceeded
                        ? " 已发送开始操作，但无法从 ADB 确认校准页面是否已接受。"
                        : " 自动发送开始操作未成功，请在头显中手动点击 Start。";
                }
                else message += " 请受试者按头显提示完成。";
                message += "启动成功不代表校准已完成。";
                return new QuestSystemEyeCalibrationResult
                {
                    Success = true, Serial = serial, ReturnComponent = returnComponent,
                    Message = message,
                    AutoStartRequested = autoStart,
                    AutoStartCommandSucceeded = autoStartCommandSucceeded,
                    AutoStartConfirmed = autoStartConfirmed,
                    AutoStartMessage = autoStartMessage
                };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                return new QuestSystemEyeCalibrationResult {
                    Success = false, Serial = serial, ReturnComponent = returnComponent, Message = error.Message,
                    AutoStartRequested = autoStart,
                    AutoStartCommandSucceeded = autoStartCommandSucceeded,
                    AutoStartConfirmed = autoStartConfirmed,
                    AutoStartMessage = autoStartMessage
                };
            }
        }

        public async Task<QuestSystemEyeCalibrationResult> SendStartAsync(string serial,
            CancellationToken cancellationToken = default)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateSerial(serial);
                string adb = ResolveAdbPath();
                AutoStartAttempt attempt = await SendAutoStartAsync(adb, serial, cancellationToken).ConfigureAwait(false);
                return new QuestSystemEyeCalibrationResult
                {
                    Success = attempt.CommandSucceeded && attempt.Confirmed,
                    Serial = serial,
                    AutoStartRequested = true,
                    AutoStartCommandSucceeded = attempt.CommandSucceeded,
                    AutoStartConfirmed = attempt.Confirmed,
                    AutoStartMessage = attempt.Message,
                    Message = attempt.Message
                };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                return new QuestSystemEyeCalibrationResult
                {
                    Success = false, Serial = serial, AutoStartRequested = true,
                    AutoStartMessage = error.Message, Message = error.Message
                };
            }
        }

        public async Task<QuestSystemEyeCalibrationResult> TryConfirmAsync(string serial,
            CancellationToken cancellationToken = default)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateSerial(serial);
                string adb = ResolveAdbPath();
                CalibrationInputTarget inputTarget = await FindCalibrationInputTargetAsync(adb, serial, cancellationToken).ConfigureAwait(false);
                if (inputTarget == null)
                    return ConfirmationResult(serial, false, false, false,
                        "未找到校准页的 VR 输入显示屏，暂不发送确认操作。");

                CalibrationConfirmObservation observation = await FindCalibrationConfirmTargetAsync(adb, serial,
                    cancellationToken).ConfigureAwait(false);
                if (observation.FailureText != null)
                    return ObserveCalibrationFailure(serial, observation.FailureText, false);
                if (!observation.Readable || observation.Target == null ||
                    (requireSuccessMarkerAfterFailure && !observation.SuccessMarker))
                    return ConfirmationResult(serial, false, false, false,
                        observation.Readable
                            ? "尚未识别到唯一可点击的校准完成确认按钮，暂不发送输入。"
                            : "无法读取校准页的可访问节点，暂不发送确认输入。");

                string displayId = inputTarget.DisplayId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string[] tapArguments = { "-s", serial, "shell", "input", "touchscreen", "-d", displayId,
                    "tap", observation.Target.CenterX.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    observation.Target.CenterY.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                AdbProcessResult tap = await run(adb, tapArguments, processTimeoutMilliseconds,
                    cancellationToken).ConfigureAwait(false);
                if (!IsCommandSuccessful(tap))
                    return ConfirmationResult(serial, true, false, false,
                        "已识别完成确认按钮，但发送确认触摸失败：" + Diagnostic(tap));

                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                CalibrationConfirmObservation remaining = await FindCalibrationConfirmTargetAsync(adb, serial,
                    cancellationToken).ConfigureAwait(false);
                if (remaining.FailureText != null)
                    return ObserveCalibrationFailure(serial, remaining.FailureText, true);
                bool confirmed = remaining.Readable && remaining.Target == null;
                return ConfirmationResult(serial, true, true, confirmed,
                    confirmed
                        ? "已向校准完成确认按钮发送一次定向触摸，并观察到确认按钮已消失。"
                        : remaining.Readable
                            ? "已发送校准完成确认触摸，但暂未观察到确认按钮消失。请保持头显唤醒。"
                            : "已发送校准完成确认触摸，但无法读取后续页面状态。请保持头显唤醒。 ");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                return ConfirmationResult(serial, false, false, false, error.Message);
            }
        }

        private QuestSystemEyeCalibrationResult ObserveCalibrationFailure(string serial, string detail, bool sentInput)
        {
            requireSuccessMarkerAfterFailure = true;
            return new QuestSystemEyeCalibrationResult
            {
                Serial = serial,
                CalibrationFailureDetected = true,
                ConfirmationCommandSucceeded = sentInput,
                ConfirmationMessage = "Quest 眼动校准失败（" + detail + "）。请由实验人员决定重试或退出。"
            };
        }

        private async Task<CalibrationConfirmObservation> FindCalibrationConfirmTargetAsync(string adb,
            string serial, CancellationToken cancellationToken)
        {
            string xml = await ReadUiAutomatorXmlAsync(adb, serial, cancellationToken).ConfigureAwait(false);
            string failure = ReadCalibrationFailureText(xml);
            bool successMarker = failure == null && HasCalibrationCompletionMarker(xml);
            return new CalibrationConfirmObservation
            {
                Readable = !string.IsNullOrWhiteSpace(xml),
                FailureText = failure,
                SuccessMarker = successMarker,
                Target = failure != null ? null : ParseCalibrationConfirmTarget(xml, successMarker)
            };
        }

        private async Task<string> ReadUiAutomatorXmlAsync(string adb, string serial,
            CancellationToken cancellationToken)
        {
            string remotePath = "/sdcard/mosaic_calibration_ui.xml";
            AdbProcessResult dump = await run(adb, new[] { "-s", serial, "shell", "uiautomator", "dump",
                "--compressed", remotePath }, processTimeoutMilliseconds,
                cancellationToken).ConfigureAwait(false);
            if (!IsCommandSuccessful(dump)) return null;
            AdbProcessResult read = await run(adb, new[] { "-s", serial, "shell", "cat", remotePath },
                processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
            await run(adb, new[] { "-s", serial, "shell", "rm", "-f", remotePath },
                processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
            return IsCommandSuccessful(read) ? read.StandardOutput : null;
        }

        // Match an explicit calibration outcome. Retry controls alone also appear
        // on the successful mirroring page. Only inspect actual UI attributes.
        internal static bool HasCalibrationFailureMarker(string xml) => ReadCalibrationFailureText(xml) != null;

        private static string ReadCalibrationFailureText(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return null;
            const string failure =
                @"\bcalibration[\s:_-]*(?:(?:was|is|has)[\s:_-]+)?(?:failed|failure|unsuccessful)\b|" +
                @"\bcalibration\s+(?:was\s+not\s+successful|did\s+not\s+(?:succeed|complete)|could\s+not\s+be\s+completed)\b|" +
                @"\b(?:unable\s+to|failed\s+to|could(?:\s+not|n['’]t))\s+(?:calibrate\b|complete\s+(?:the\s+|eye[- ]tracking\s+)*calibration\b)|" +
                @"(?:校准|校準|校正)[^""<>。；;]{0,10}(?:失败|失敗|未成功|不成功|未通过|未通過|未能完成)|" +
                @"(?:无法|無法|未能)(?:完成)?(?:眼动追踪|眼動追蹤|眼动|眼動)?(?:校准|校準|校正)";
            Match match = Regex.Match(xml, @"\b(?:text|content-desc|resource-id)=""(?<detail>[^""]*(?:" + failure + @")[^""]*)""",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) return null;
            string detail = System.Net.WebUtility.HtmlDecode(match.Groups["detail"].Value).Replace('\r', ' ').Replace('\n', ' ').Trim();
            return detail.Length <= 160 ? detail : detail.Substring(0, 160);
        }

        private static bool HasCalibrationCompletionMarker(string xml) =>
            !string.IsNullOrEmpty(xml) && Regex.IsMatch(xml,
                @"calibration\s+(?:was\s+successful|is\s+complete|complete)|calibrationSuccess|校准[^""<]{0,12}(?:成功|完成)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static CalibrationConfirmTarget ParseCalibrationConfirmTarget(string xml) =>
            HasCalibrationFailureMarker(xml) ? null : ParseCalibrationConfirmTarget(xml, HasCalibrationCompletionMarker(xml));

        private static CalibrationConfirmTarget ParseCalibrationConfirmTarget(string xml, bool hasSuccessMarker)
        {
            if (string.IsNullOrWhiteSpace(xml)) return null;
            var matches = new List<CalibrationConfirmTarget>();
            string[] lines = Regex.Split(xml, "(?=<node\\b)");
            foreach (string line in lines)
            {
                if (!Regex.IsMatch(line, "\\b(?:enabled=\"true\"|clickable=\"true\")") ||
                    !Regex.IsMatch(line, "\\benabled=\"true\"") || !Regex.IsMatch(line, "\\bclickable=\"true\""))
                    continue;
                // The supported Guidebook builds expose either the stable
                // exit-confirmation resource id or a guidebook Done button on a
                // page whose text says that calibration is complete.  Require
                // that completion marker for the generic control: setup and
                // mirroring pages also contain enabled/clickable Done buttons.
                bool isExitConfirmation = Regex.IsMatch(line,
                    "(?:resource-id|content-desc)=\"journey:calibration-nux\\$exit-confirmation:exit-button\"",
                    RegexOptions.IgnoreCase);
                string resourceId = ReadNodeAttribute(line, "resource-id");
                string contentDescription = ReadNodeAttribute(line, "content-desc");
                string text = ReadNodeAttribute(line, "text");
                bool isGuidebookDone = Regex.IsMatch(resourceId + " " + contentDescription + " " + text,
                    "(?:guidebook|button)[^\"]*(?:done|完成|continue|继续|confirm|确认)|(?:done|完成|continue|继续|confirm|确认)",
                    RegexOptions.IgnoreCase);
                bool isSuccessButton = hasSuccessMarker && isGuidebookDone;
                bool isConfirm = isExitConfirmation || isSuccessButton;
                if (!isConfirm || Regex.IsMatch(line,
                    "(?:resource-id|content-desc)=\"[^\"]*(?:cancel|retry|redo|skip)[^\"]*\"",
                    RegexOptions.IgnoreCase)) continue;
                Match bounds = Regex.Match(line, "bounds=\"\\[(?<x1>\\d+),(?<y1>\\d+)\\]\\[(?<x2>\\d+),(?<y2>\\d+)\\]\"");
                if (!bounds.Success) continue;
                int x1, y1, x2, y2;
                if (!int.TryParse(bounds.Groups["x1"].Value, out x1) || !int.TryParse(bounds.Groups["y1"].Value, out y1) ||
                    !int.TryParse(bounds.Groups["x2"].Value, out x2) || !int.TryParse(bounds.Groups["y2"].Value, out y2) ||
                    x2 <= x1 || y2 <= y1) continue;
                matches.Add(new CalibrationConfirmTarget
                {
                    CenterX = x1 + (x2 - x1) / 2,
                    CenterY = y1 + (y2 - y1) / 2
                });
            }
            return matches.Count == 1 ? matches[0] : null;
        }

        private static string ReadNodeAttribute(string node, string attribute)
        {
            if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(attribute)) return string.Empty;
            Match match = Regex.Match(node, "\\b" + Regex.Escape(attribute) + "=\"(?<value>[^\"]*)\"",
                RegexOptions.IgnoreCase);
            return match.Success ? match.Groups["value"].Value : string.Empty;
        }

        private static QuestSystemEyeCalibrationResult ConfirmationResult(string serial, bool detected,
            bool commandSucceeded, bool confirmed, string message)
        {
            return new QuestSystemEyeCalibrationResult
            {
                Success = confirmed, Serial = serial, ConfirmationUiDetected = detected,
                ConfirmationCommandSucceeded = commandSucceeded, ConfirmationConfirmed = confirmed,
                ConfirmationMessage = message, Message = message
            };
        }

        private async Task<AutoStartAttempt> SendAutoStartAsync(string adb, string serial,
            CancellationToken cancellationToken)
        {
            CalibrationInputTarget target = await FindCalibrationInputTargetAsync(adb, serial, cancellationToken).ConfigureAwait(false);
            if (target == null)
                return new AutoStartAttempt(false, "已启动校准页，但未找到其可接收输入的 VR 显示屏；未发送未定向按键。请在头显中手动点击 Start。");

            string displayId = target.DisplayId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            bool? startBeforeInput = await IsCalibrationStartVisibleAsync(adb, serial, cancellationToken).ConfigureAwait(false);
            if (startBeforeInput != true)
                return new AutoStartAttempt(false, false,
                    startBeforeInput == false
                        ? "已打开校准页，但未观察到 Start 卡片；为避免误触后续校准步骤，未发送自动输入。请在头显中手动点击 Start。"
                        : "已打开校准页，但无法读取 Start 卡片状态；为避免误触后续校准步骤，未发送自动输入。请在头显中手动点击 Start。");

            string[] tapArguments = { "-s", serial, "shell", "input", "touchscreen", "-d", displayId,
                "tap", CalibrationStartButtonX.ToString(System.Globalization.CultureInfo.InvariantCulture),
                CalibrationStartButtonY.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            AdbProcessResult tap = await run(adb, tapArguments, processTimeoutMilliseconds,
                cancellationToken).ConfigureAwait(false);
            if (tap.TimedOut)
                return new AutoStartAttempt(false, false, "向校准页 Start 按钮发送触摸时超时，未继续发送备用按键，以避免重复输入。");

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            bool? stillOnStart = await IsCalibrationStartVisibleAsync(adb, serial, cancellationToken).ConfigureAwait(false);
            if (IsCommandSuccessful(tap))
            {
                if (stillOnStart == false)
                    return new AutoStartAttempt(true, true, "已向校准页 VR 显示屏 " + displayId + " 的 Start 按钮发送一次触摸，并观察到 Start 卡片已前进。");
                if (stillOnStart == null)
                    return new AutoStartAttempt(true, false, "已向校准页 VR 显示屏 " + displayId + " 的 Start 按钮发送一次触摸，但无法读取 Start 卡片状态。");
                // AOSP's input shell can return exit code 0 even when its injected event
                // was ignored. Only send the fallback after an observation still shows
                // the Start card, which prevents duplicate activation on a successful tap.
            }
            if (stillOnStart != true)
                return new AutoStartAttempt(false, false, "Start 触摸命令失败，且无法确认 Start 卡片仍在显示；未继续发送备用按键。");

            // Some firmware versions reject touchscreen injection on the VR display but
            // still accept a display-targeted controller-style confirmation. Fall back only
            // while the post-tap observation still shows Start; never send blindly to a
            // later calibration step.
            string[] dpadArguments = { "-s", serial, "shell", "input", "dpad", "-d", displayId,
                "keyevent", "KEYCODE_DPAD_CENTER" };
            AdbProcessResult dpad = await run(adb, dpadArguments, processTimeoutMilliseconds,
                cancellationToken).ConfigureAwait(false);
            if (IsCommandSuccessful(dpad))
            {
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                bool? afterDpadStart = await IsCalibrationStartVisibleAsync(adb, serial, cancellationToken).ConfigureAwait(false);
                return new AutoStartAttempt(true, afterDpadStart == false,
                    "触摸命令未使 Start 卡片前进，已向校准页 VR 显示屏 " + displayId +
                    " 发送一次定向 DPAD_CENTER；" + (afterDpadStart == false ? "已观察到 Start 卡片已前进。" : "页面是否接受尚未确认。"));
            }
            return new AutoStartAttempt(false, false, "自动 Start 触摸失败：" + Diagnostic(tap) + "；备用定向按键也失败：" + Diagnostic(dpad));
        }

        private async Task<bool?> IsCalibrationStartVisibleAsync(string adb, string serial,
            CancellationToken cancellationToken)
        {
            AdbProcessResult top = await run(adb, new[] { "-s", serial, "shell", "dumpsys", "activity", "top" },
                processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
            if (!IsCommandSuccessful(top)) return null;
            Match activity = Regex.Match(top.StandardOutput,
                @"(?ms)^[ \t]*ACTIVITY[ \t]+com\.oculus\.guidebook/(?:\.CalibrationNuxActivity|com\.oculus\.guidebook\.CalibrationNuxActivity)\b(?<body>.*?)(?=^[ \t]*ACTIVITY[ \t]+|\z)");
            if (!activity.Success) return false;
            string body = activity.Groups["body"].Value;
            if (!Regex.IsMatch(body, @"\bmResumed=true\b") || Regex.IsMatch(body, @"\bmStopped=true\b")) return false;
            return Regex.IsMatch(body, @"\b250,373-435,423\b");
        }

        private async Task<bool?> IsCalibrationActivityTopAsync(string adb, string serial,
            CancellationToken cancellationToken)
        {
            AdbProcessResult top = await run(adb, new[] { "-s", serial, "shell", "dumpsys", "activity", "top" },
                processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
            if (!IsCommandSuccessful(top)) return null;
            Match activity = Regex.Match(top.StandardOutput,
                @"(?ms)^\s*ACTIVITY\s+com\.oculus\.guidebook/(?:\.CalibrationNuxActivity|com\.oculus\.guidebook\.CalibrationNuxActivity)\b(?<body>.*?)(?=^\s*ACTIVITY\s+|\z)");
            if (!activity.Success) return false;
            string body = activity.Groups["body"].Value;
            if (Regex.IsMatch(body, @"\bmStopped=true\b|\bmResumed=false\b")) return false;
            if (Regex.IsMatch(body, @"\bmResumed=true\b")) return true;
            return null;
        }

        private async Task<CalibrationInputTarget> FindCalibrationInputTargetAsync(string adb, string serial,
            CancellationToken cancellationToken)
        {
            // The calibration Activity is a normal Android Activity backed by a private
            // Quest input display. It can take several frames to register its input
            // channel after am start; do not send an event to the default display while
            // waiting, because the Quest shell owns that focus.
            for (int attempt = 0; attempt < 16; attempt++)
            {
                AdbProcessResult input = await run(adb, new[] { "-s", serial, "shell", "dumpsys", "input" },
                    processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
                if (IsCommandSuccessful(input))
                {
                    CalibrationInputTarget target = ParseCalibrationInputTarget(input.StandardOutput);
                    if (target != null) return target;
                }
                if (attempt < 15) await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
            return null;
        }

        private static bool IsCommandSuccessful(AdbProcessResult result)
        {
            if (result == null || result.TimedOut || result.ExitCode != 0) return false;
            return !Regex.IsMatch(result.StandardOutput + "\n" + result.StandardError,
                @"(?im)^\s*(?:Error(?:\s+type\s+\d+)?:|adb:\s*(?:error:|device\b)|input:\s*|SecurityException|java\.lang\.SecurityException|Permission Denial:|Exception occurred)");
        }

        internal static CalibrationInputTarget ParseCalibrationInputTarget(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            CalibrationInputTarget target = null;
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (!Regex.IsMatch(line, @"^\s*\d+: name='[A-Za-z0-9]+ com\.oculus\.guidebook/com\.oculus\.guidebook\.CalibrationNuxActivity',")) continue;
                var block = new StringBuilder(line);
                for (int j = i + 1; j < lines.Length && j <= i + 8; j++)
                {
                    if (lines[j].Trim().Length != 0 && CountIndentation(lines[j]) <= CountIndentation(line)) break;
                    block.Append('\n').Append(lines[j]);
                }
                string details = block.ToString();
                Match display = Regex.Match(details, @"\bdisplayId=(?<id>\d+)\b");
                if (!display.Success || !Regex.IsMatch(details, @"\bfocusable=true\b") ||
                    !Regex.IsMatch(details, @"\bvisible=true\b") || Regex.IsMatch(details, @"\b(?:visible=false|paused=true)\b") ||
                    !Regex.IsMatch(details, @"\bframe=\[0,0\]\[1000,625\]") ||
                    !Regex.IsMatch(details, @"\btouchableRegion=\[0,0\]\[1000,625\]") ||
                    !details.Contains("hasToken=true") || details.Contains("NO_INPUT_CHANNEL")) continue;
                int displayId;
                if (!int.TryParse(display.Groups["id"].Value, out displayId) || displayId <= 0) continue;
                if (target != null) return null; // Never guess between multiple calibration panels.
                target = new CalibrationInputTarget
                {
                    DisplayId = displayId
                };
            }
            return target;
        }

        private sealed class AutoStartAttempt
        {
            internal readonly bool CommandSucceeded;
            internal readonly bool Confirmed;
            internal readonly string Message;

            internal AutoStartAttempt(bool commandSucceeded, string message)
                : this(commandSucceeded, false, message)
            {
            }

            internal AutoStartAttempt(bool commandSucceeded, bool confirmed, string message)
            {
                CommandSucceeded = commandSucceeded;
                Confirmed = confirmed;
                Message = message;
            }
        }

        internal sealed class CalibrationConfirmTarget
        {
            internal int CenterX;
            internal int CenterY;
        }

        private sealed class CalibrationConfirmObservation
        {
            internal bool Readable, SuccessMarker;
            internal string FailureText;
            internal CalibrationConfirmTarget Target;
        }

        internal sealed class CalibrationInputTarget
        {
            internal int DisplayId;
        }

        public Task<QuestSystemEyeCalibrationResult> RestoreExperimentAsync(string serial, string returnComponent,
            CancellationToken cancellationToken = default) =>
            CheckExperimentReturnAsync(serial, returnComponent, true, cancellationToken);

        public Task<QuestSystemEyeCalibrationResult> ProbeExperimentReturnAsync(string serial, string returnComponent,
            CancellationToken cancellationToken) =>
            CheckExperimentReturnAsync(serial, returnComponent, false, cancellationToken);

        private async Task<QuestSystemEyeCalibrationResult> CheckExperimentReturnAsync(string serial, string returnComponent,
            bool allowLaunch, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateSerial(serial);
                string component = NormalizeComponent(returnComponent);
                if (!IsExperimentComponent(component))
                    throw new InvalidOperationException("返回目标不是受支持的 VBSOED 实验应用，未发送启动命令。");
                CapturedExperiment capture;
                lock (captureGate) capture = capturedExperiment;
                if (capture == null || capture.Serial != serial || capture.Activity.Component != component)
                    throw new InvalidOperationException("返回目标与本次校准前捕获的头显及实验应用不一致，未发送启动命令。");

                string adb = ResolveAdbPath();
                string beforeRestore = await ReadActivitiesAsync(adb, serial, cancellationToken).ConfigureAwait(false);
                bool originalInstance;
                if (CheckRestoreState(beforeRestore, capture, false, out originalInstance))
                {
                    string menuMessage = await CheckSystemMenuDismissedAsync(adb, serial, beforeRestore,
                        cancellationToken).ConfigureAwait(false);
                    return Restored(serial, component, !originalInstance, menuMessage);
                }

                if (!allowLaunch)
                    throw new InvalidOperationException("原实验应用尚未回到头显前台。请返回实验，或在 PC 点击“重试返回”。");

                // The project's UnityPlayerActivity uses singleTask. NEW_TASK returns to its
                // existing task. Never RESET_TASK_IF_NEEDED, CLEAR_TOP, CLEAR_TASK or -S.
                AdbProcessResult launch = await run(adb, new[] { "-s", serial, "shell", "am", "start", "-W",
                    "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER",
                    "-n", component, "-f", "0x10000000" }, processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
                RequireCommandSuccess(launch, "返回实验应用");
                if (!Regex.IsMatch(launch.StandardOutput, @"(?im)^\s*Status:\s*ok\s*$"))
                    throw new InvalidOperationException("ADB 未确认返回实验应用：" + Diagnostic(launch));

                // A successful intent delivery is not proof the experiment became visible.
                // Poll the same instance; never retry start automatically inside this method.
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    if (attempt > 0) await Task.Delay(400, cancellationToken).ConfigureAwait(false);
                    string afterRestore = await ReadActivitiesAsync(adb, serial, cancellationToken).ConfigureAwait(false);
                    if (CheckRestoreState(afterRestore, capture, true, out originalInstance))
                    {
                        string menuMessage = await CheckSystemMenuDismissedAsync(adb, serial, afterRestore,
                            cancellationToken).ConfigureAwait(false);
                        return Restored(serial, component, !originalInstance, menuMessage);
                    }
                }
                throw new InvalidOperationException("已发送返回请求，但尚未确认原实验页面回到前台。请保持头显唤醒后重试返回。");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                return new QuestSystemEyeCalibrationResult
                {
                    Success = false, Serial = serial, ReturnComponent = returnComponent, Message = error.Message
                };
            }
        }

        private async Task<string> ReadActivitiesAsync(string adb, string serial, CancellationToken cancellationToken)
        {
            AdbProcessResult snapshot = await run(adb, new[] { "-s", serial, "shell", "dumpsys", "activity", "activities" },
                processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
            RequireCommandSuccess(snapshot, "读取头显前台应用");
            return snapshot.StandardOutput;
        }

        private async Task<string> CheckSystemMenuDismissedAsync(string adb, string serial, string activitySnapshot,
            CancellationToken cancellationToken)
        {
            if (!HasVisibleSystemMenu(activitySnapshot)) return null;

            // The system card is a private XR overlay. Reading dumpsys input gives
            // us a useful diagnostic (and guards against confusing the 1083x80
            // control bar with the 1280x800 card), but the shell cannot dispatch
            // an input event to this NOT_FOCUSABLE display. Sending a guessed tap
            // here would return exit code 0 while leaving the card untouched.
            string inputSnapshot = await ReadInputAsync(adb, serial, cancellationToken).ConfigureAwait(false);
            SystemMenuInputTarget panel = ParseSystemMenuInputTarget(inputSnapshot);
            // FocusPlaceholderActivity can remain in the Activity history for a
            // short time after the participant has already selected Resume. In
            // that case the XR panel is gone and the captured experiment can be
            // verified normally on the next restore attempt.
            if (panel == null && !ContainsFullSystemMenuPanel(inputSnapshot))
                return null;
            string display = panel == null ? "未知" : panel.DisplayId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            throw new InvalidOperationException(
                "检测到 Quest XR 系统暂停菜单（虚拟显示屏 " + display + "），但该面板是不可聚焦的 Meta 私有系统窗口；普通 ADB 无法执行 Resume，已停止发送坐标点击。请在头显中点一次 Resume 后，再点击 PC 的“重试返回”。");
        }

        private static bool ContainsFullSystemMenuPanel(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            foreach (string line in text.Split('\n'))
            {
                if (line.Contains(SystemMenuPanelMarker, StringComparison.Ordinal) &&
                    line.Contains("frame=[0,0][1280,800]", StringComparison.Ordinal) &&
                    Regex.IsMatch(line, @"\bvisible=true\b", RegexOptions.IgnoreCase))
                    return true;
            }
            return false;
        }

        private async Task<string> ReadInputAsync(string adb, string serial, CancellationToken cancellationToken)
        {
            AdbProcessResult snapshot = await run(adb, new[] { "-s", serial, "shell", "dumpsys", "input" },
                processTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);
            RequireCommandSuccess(snapshot, "读取 Quest XR 系统面板");
            return snapshot.StandardOutput;
        }

        internal sealed class SystemMenuInputTarget
        {
            internal int DisplayId;
            internal int Width;
            internal int Height;
            internal bool Focusable;
            internal bool Visible;
        }

        internal static SystemMenuInputTarget ParseSystemMenuInputTarget(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            SystemMenuInputTarget target = null;
            foreach (string line in text.Split('\n'))
            {
                if (!line.Contains(SystemMenuPanelMarker, StringComparison.Ordinal)) continue;
                Match display = Regex.Match(line, @"\bdisplayId=(?<id>\d+)\b");
                Match frame = Regex.Match(line, @"\bframe=\[0,0\]\[(?<width>\d+),(?<height>\d+)\]");
                Match focusable = Regex.Match(line, @"\bfocusable=(?<value>true|false)\b");
                Match visible = Regex.Match(line, @"\bvisible=(?<value>true|false)\b");
                if (!display.Success || !frame.Success || !focusable.Success || !visible.Success) continue;
                int displayId, width, height;
                if (!int.TryParse(display.Groups["id"].Value, out displayId) || displayId <= 0 ||
                    !int.TryParse(frame.Groups["width"].Value, out width) ||
                    !int.TryParse(frame.Groups["height"].Value, out height) ||
                    width != SystemMenuPanelWidth || height != SystemMenuPanelHeight ||
                    !string.Equals(visible.Groups["value"].Value, "true", StringComparison.OrdinalIgnoreCase)) continue;
                if (target != null) return null;
                target = new SystemMenuInputTarget {
                    DisplayId = displayId,
                    Width = width,
                    Height = height,
                    Focusable = string.Equals(focusable.Groups["value"].Value, "true", StringComparison.OrdinalIgnoreCase),
                    Visible = true
                };
            }
            return target;
        }

        private static bool HasVisibleSystemMenu(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            try
            {
                string component = NormalizeComponent(SystemMenuActivity);
                return ReadActivityRecords(text).Any(activity => activity.Component == component &&
                    activity.IsResumedVisible);
            }
            catch (InvalidOperationException)
            {
                // An unparseable snapshot must never cause an unsolicited tap.
                return false;
            }
        }

        private static QuestSystemEyeCalibrationResult Restored(string serial, string component, bool recreated,
            string menuMessage = null)
        {
            string message = recreated
                ? "已确认所选实验应用在头显前台，但原 Activity 已重建，请检查实验状态。"
                : "已确认校准前的实验应用回到头显前台。校准是否成功仍以头显提示为准。";
            if (!string.IsNullOrEmpty(menuMessage)) message += " " + menuMessage;
            return new QuestSystemEyeCalibrationResult
            {
                Success = true, Serial = serial, ReturnComponent = component,
                Message = message
            };
        }

        internal static ActivitySnapshot FindForegroundExperiment(string text, bool allowCalibrationPage = false,
            bool ignoreStaleCalibrationPage = false)
        {
            List<ActivitySnapshot> activities = ReadActivityRecords(text);
            string calibrationComponent = NormalizeComponent(CalibrationComponent);
            if (allowCalibrationPage)
            {
                List<ActivitySnapshot> panels = activities.Where(a => a.Component == calibrationComponent &&
                    !a.Finishing && a.Visible != false).ToList();
                if (panels.Count != 1 || panels[0].Visible == false || !panels[0].HasProcess ||
                    panels[0].TaskId <= 0 || (panels[0].State != "RESUMED" && panels[0].State != "PAUSED" && panels[0].State != "PAUSING"))
                    throw new InvalidOperationException("无法确认唯一的活动系统眼动校准页，请保持头显唤醒后重试。");
            }
            List<ActivitySnapshot> candidates = activities.Where(a => IsExperimentComponent(a.Component) &&
                (a.IsResumedVisible || (allowCalibrationPage && a.Visible != false &&
                    (a.State == "PAUSED" || a.State == "PAUSING")))).ToList();
            if (candidates.Count != 1)
                throw new InvalidOperationException(allowCalibrationPage
                    ? "Quest 系统眼动校准页已打开，但无法确定唯一可见的 VBSOED 返回目标。请先结束当前校准并打开本轮实验应用后重试。"
                    : "无法确定唯一的前台 VBSOED 实验应用。请先在 Quest Pro 中打开想返回的实验版本，再开始系统眼动校准。");
            ActivitySnapshot target = candidates[0];
            if (!target.HasProcess || target.TaskId <= 0 || target.Finishing)
                throw new InvalidOperationException("前台实验 Activity 尚未就绪。请先打开并保持实验页面可见，再开始校准。");
            EnsureOnlySafeForeground(activities, target.Component, allowCalibrationPage: allowCalibrationPage,
                ignoreStaleCalibrationPage: ignoreStaleCalibrationPage);
            return target;
        }

        // Returns true only when the selected component is resumed and visible. The out
        // parameter distinguishes the captured instance from one the user has reopened.
        // Returns false for a safe system home/shell from which it may be brought forward.
        private static bool CheckRestoreState(string text, CapturedExperiment capture, bool allowTransition, out bool originalInstance)
        {
            originalInstance = false;
            QuestSystemEyeCalibrationVisibilityResult calibration = ParseVisibility(text);
            if (!calibration.Success || calibration.IsVisible)
                throw new InvalidOperationException("系统眼动校准页面仍显示或状态未知，尚不能返回实验应用。");
            List<ActivitySnapshot> activities = ReadActivityRecords(text);
            EnsureOnlySafeForeground(activities, capture.Activity.Component, allowTransition);
            List<ActivitySnapshot> foregroundTargets = activities.Where(a => a.Component == capture.Activity.Component && a.IsResumedVisible).ToList();
            if (foregroundTargets.Count > 1)
                throw new InvalidOperationException("所选实验应用存在多个前台 Activity 实例，尚不能确认返回状态。");
            if (foregroundTargets.Count == 1 && foregroundTargets[0].HasProcess)
            {
                ActivitySnapshot foreground = foregroundTargets[0];
                originalInstance = foreground.RecordId == capture.Activity.RecordId && foreground.TaskId == capture.Activity.TaskId;
                return true;
            }
            ActivitySnapshot target = activities.SingleOrDefault(a => a.Component == capture.Activity.Component &&
                a.RecordId == capture.Activity.RecordId && a.TaskId == capture.Activity.TaskId);
            if (target == null || !target.HasProcess || target.Finishing ||
                target.State == "DESTROYED" || target.State == "DESTROYING")
                throw new InvalidOperationException("校准前的实验 Activity 已结束或发生重建，为保护实验状态未重新启动应用。请在头显中重新打开实验。");
            return false;
        }

        private static void EnsureOnlySafeForeground(List<ActivitySnapshot> activities, string targetComponent,
            bool allowTransition = false, bool allowCalibrationPage = false, bool ignoreStaleCalibrationPage = false)
        {
            foreach (ActivitySnapshot activity in activities)
            {
                if (activity.Finishing || activity.State == "STOPPED" || activity.State == "DESTROYED" || activity.Visible == false) continue;
                if (activity.Component == targetComponent || IsSystemHomeOrShell(activity.Component)) continue;
                if (allowCalibrationPage && activity.Component == NormalizeComponent(CalibrationComponent)) continue;
                if (ignoreStaleCalibrationPage && activity.Component == NormalizeComponent(CalibrationComponent)) continue;
                throw new InvalidOperationException("头显当前有其他应用或无法确认的页面在前台（" + activity.Component + "）。请先回到系统主页后重试；不会抢占该应用。");
            }
            bool hasSafeForeground = activities.Any(a => a.IsResumedVisible && (a.Component == targetComponent ||
                IsSystemHomeOrShell(a.Component) || (allowCalibrationPage && a.Component == NormalizeComponent(CalibrationComponent))));
            if (allowCalibrationPage)
                hasSafeForeground |= activities.Any(a => a.Component == targetComponent && a.HasProcess &&
                    a.Visible != false && (a.State == "PAUSED" || a.State == "PAUSING"));
            if (!allowTransition && !hasSafeForeground)
                throw new InvalidOperationException("尚未确认头显已唤醒并显示系统主页或原实验页面。请保持头显唤醒后重试。");
        }

        private static bool IsSystemHomeOrShell(string component)
        {
            string package = component.Substring(0, component.IndexOf('/'));
            return package == "com.oculus.vrshell" || package == "com.oculus.shellenv" || package == "com.oculus.home";
        }

        private static bool IsExperimentComponent(string component)
        {
            int slash = component.IndexOf('/');
            if (slash < 0) return false;
            string package = component.Substring(0, slash);
            return package == ExperimentPackagePrefix || package.StartsWith(ExperimentPackagePrefix + ".", StringComparison.Ordinal);
        }

        private static string NormalizeComponent(string component)
        {
            Match match = Regex.Match(component ?? "", @"\A(?<package>[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)+)/(?<activity>\.?[A-Za-z_][A-Za-z0-9_$]*(?:\.[A-Za-z_][A-Za-z0-9_$]*)*)\z");
            if (!match.Success) throw new InvalidOperationException("Android Activity component 无效，未发送启动命令。");
            string package = match.Groups["package"].Value;
            string activity = match.Groups["activity"].Value;
            return package + "/" + (activity.StartsWith(".", StringComparison.Ordinal) ? package + activity : activity);
        }

        internal static List<ActivitySnapshot> ReadActivityRecords(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || !text.Contains("ACTIVITY MANAGER ACTIVITIES"))
                throw new InvalidOperationException("无法识别头显 Activity 状态，未发送应用切换命令。");
            var records = new List<ActivitySnapshot>();
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (!IsActivityHeader(lines[i])) continue;
                Match header = Regex.Match(lines[i], @"ActivityRecord\{(?<id>[A-Za-z0-9]+)\s+u\d+\s+(?<component>[^\s}]+)\s+t(?<task>-?\d+)\b");
                if (!header.Success) throw new InvalidOperationException("无法识别头显 Activity 记录，未发送应用切换命令。");
                int indentation = CountIndentation(lines[i]);
                var block = new StringBuilder();
                for (int j = i + 1; j < lines.Length; j++)
                {
                    if (lines[j].Trim().Length > 0 && CountIndentation(lines[j]) <= indentation) break;
                    block.AppendLine(lines[j]);
                }
                string details = block.ToString();
                Match state = Regex.Match(details, @"\bstate=([A-Z_]+)\b");
                var record = new ActivitySnapshot
                {
                    Component = NormalizeComponent(header.Groups["component"].Value),
                    RecordId = header.Groups["id"].Value,
                    TaskId = int.Parse(header.Groups["task"].Value, System.Globalization.CultureInfo.InvariantCulture),
                    State = state.Success ? state.Groups[1].Value : "",
                    Finishing = Regex.IsMatch(details, @"\bfinishing=true\b"),
                    HasProcess = Regex.IsMatch(details, @"\bapp=ProcessRecord\{")
                };
                bool visible = Regex.IsMatch(details, @"\b(?:mVisible|nowVisible)=true\b|(?m)^\s*visible=true\b");
                bool invisible = Regex.IsMatch(details, @"\b(?:mVisible|nowVisible)=false\b|(?m)^\s*visible=false\b") && !visible;
                if (record.Finishing || record.State == "STOPPED" || record.State == "DESTROYED") record.Visible = false;
                else if (record.State == "INITIALIZING") record.Visible = null;
                else if (visible) record.Visible = true;
                else if (invisible) record.Visible = false;
                else if (record.State == "RESUMED" || (Regex.IsMatch(details, @"\bhasVisible=true\b") &&
                    (record.State == "PAUSED" || record.State == "PAUSING"))) record.Visible = true;
                records.Add(record);
            }
            return records;
        }

        internal sealed class ActivitySnapshot
        {
            internal string Component;
            internal string RecordId;
            internal int TaskId;
            internal string State;
            internal bool? Visible;
            internal bool Finishing;
            internal bool HasProcess;
            internal bool IsResumedVisible => State == "RESUMED" && Visible == true && !Finishing;
        }

        private sealed class CapturedExperiment
        {
            internal string Serial;
            internal ActivitySnapshot Activity;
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

        // Shared Windows CRT quoting; arguments go directly to the child, never cmd.exe.
        internal static string QuoteArgument(string argument) => DesktopChildProcess.QuoteArgument(argument);

        internal static async Task<AdbProcessResult> RunProcessAsync(string executable, string[] arguments,
            int timeoutMilliseconds, CancellationToken cancellationToken)
        {
            DesktopProcessResult result = await DesktopChildProcess.RunAsync(executable, arguments,
                timeoutMilliseconds, cancellationToken).ConfigureAwait(false);
            return new AdbProcessResult {
                ExitCode = result.ExitCode, TimedOut = result.TimedOut,
                StandardOutput = result.StandardOutput, StandardError = result.StandardError
            };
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
