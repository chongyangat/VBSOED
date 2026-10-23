#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace GameMain
{
    /// <summary>
    /// Opt-in verification in the actual shipping player, including IL2CPP/PInvoke.
    /// No diagnostics run during normal startup. Calibration pages are never opened.
    /// </summary>
    internal static class DesktopAdbDiagnostics
    {
        [Serializable]
        private sealed class Report
        {
            public string utc;
            public string backend;
            public string adb;
            public bool passed;
            public List<string> checks = new List<string>();
            public string devices;
            public string launchMessage;
            public string error;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static async void RunIfRequested()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (!args.Contains("--mosaic-adb-self-test")) return;
            var report = new Report { utc = DateTime.UtcNow.ToString("o") };
#if ENABLE_IL2CPP
            report.backend = "IL2CPP / CreateProcessW";
#else
            report.backend = "Mono / CreateProcessW";
#endif
            string reportPath = Path.Combine(Application.persistentDataPath, "adb-self-test.json");
            int reportIndex = Array.IndexOf(args, "--mosaic-adb-report");
            if (reportIndex >= 0 && reportIndex + 1 < args.Length) reportPath = args[reportIndex + 1];
            try
            {
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                report.adb = Path.Combine(root, "platform-tools", "adb.exe");
                if (!File.Exists(report.adb)) throw new FileNotFoundException("Bundled ADB missing", report.adb);
                await VerifyProcessLayer(report);
                // This is the production calibration command runner; no calibration
                // Activity or participant interaction is triggered by this check.
                var calibration = await QuestSystemEyeCalibrationAdb.RunProcessAsync(report.adb,
                    new[] { "devices", "-l" }, 15000, CancellationToken.None);
                Require(!calibration.TimedOut && calibration.ExitCode == 0 &&
                    calibration.StandardOutput.Contains("List of devices attached"), "Calibration ADB runner");
                report.checks.Add("Production calibration runner: devices -l");
                if (args.Contains("--mosaic-adb-launch-quest"))
                {
                    var result = await new QuestApplicationLauncherAdb(new[] { root }, report.adb).LaunchAsync();
                    report.launchMessage = result.Message;
                    Require(result.Success, "Production Quest launch: " + result.Message);
                    report.checks.Add("Production Quest launcher: device/model/am start Status ok");
                }
                report.passed = true;
            }
            catch (Exception error)
            {
                report.error = error.ToString();
                Debug.LogError("[DesktopAdbDiagnostics] " + report.error);
            }
            try
            {
                reportPath = Path.GetFullPath(reportPath);
                Directory.CreateDirectory(Path.GetDirectoryName(reportPath));
                File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
                Debug.Log("[DesktopAdbDiagnostics] " + (report.passed ? "PASS" : "FAIL") + " " + reportPath);
            }
            catch (Exception error) { report.passed = false; Debug.LogException(error); }
            Application.Quit(report.passed ? 0 : 1);
        }

        private static Task VerifyProcessLayer(Report report)
        {
            return Task.Run(() => {
                var version = DesktopChildProcess.Run(report.adb, new[] { "version" }, 15000, CancellationToken.None);
                Require(version.ExitCode == 0 && !version.TimedOut &&
                    version.StandardOutput.Contains("Android Debug Bridge"), "ADB version/stdout");
                report.checks.Add("Native process creation and stdout");
                var devices = DesktopChildProcess.Run(report.adb, new[] { "devices", "-l" }, 15000, CancellationToken.None);
                Require(devices.ExitCode == 0 && !devices.TimedOut &&
                    devices.StandardOutput.Contains("List of devices attached"), "ADB devices");
                report.devices = devices.StandardOutput;
                report.checks.Add("Bundled ADB devices -l");
                var invalid = DesktopChildProcess.Run(report.adb, new[] { "mosaic-invalid-command" }, 5000, CancellationToken.None);
                Require(invalid.ExitCode != 0 && !invalid.TimedOut && invalid.StandardError.Length > 0, "ADB stderr/nonzero exit");
                report.checks.Add("Native stderr and nonzero exit code");
                // This fabricated serial cannot address the participant's Quest.
                string[] wait = { "-s", "mosaic-diagnostic-unavailable", "wait-for-device" };
                var timeout = DesktopChildProcess.Run(report.adb, wait, 250, CancellationToken.None);
                Require(timeout.TimedOut, "Owned client timeout");
                report.checks.Add("Timeout terminates owned ADB client");
                using (var cancel = new CancellationTokenSource(250))
                {
                    bool canceled = false;
                    try { DesktopChildProcess.Run(report.adb, wait, 5000, cancel.Token); }
                    catch (OperationCanceledException) { canceled = true; }
                    Require(canceled, "Owned client cancellation");
                }
                report.checks.Add("Cancellation terminates owned ADB client");
                using (var process = DesktopChildProcess.Start(report.adb, wait))
                {
                    try
                    {
                        Require(!process.WaitForExit(100), "Long process lifecycle");
                        // Exercises the AOT reverse-PInvoke callback used by mirror close.
                        process.CloseMainWindow();
                    }
                    finally { process.Kill(); process.WaitForExit(2000); }
                    Require(process.HasExited, "Long process termination");
                }
                report.checks.Add("Headless process lifecycle and AOT EnumWindows path");
            });
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
