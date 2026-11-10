#if MANAGER_SERVER && UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GameMain;
using MetaQuestProEyeGazeUDP;
using Mirror;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace GameLogic
{
    public partial class ManagerMainForm
    {
        private static bool s_RecordingPlayerSelfTest;
        private const string DiagnosticProduct = "MOSAIC-SYNTHETIC-PRODUCT";

        // Uses the shipping Launcher scene, event subscriptions, bundled UI and writers.
        // Run in a dedicated player with --mosaic-recording-self-test <new-directory>.
        internal static async void RunRecordingPlayerSelfTestIfRequested(Action enterSupermarket)
        {
            string[] args = Environment.GetCommandLineArgs();
            int flag = Array.IndexOf(args, "--mosaic-recording-self-test");
            if (flag < 0 || s_RecordingPlayerSelfTest) return;
            s_RecordingPlayerSelfTest = true;
            bool passed = false;
            string reportPath = null;
            var report = new StringBuilder();
            try
            {
                Check(flag + 1 < args.Length && Path.IsPathRooted(args[flag + 1]),
                    "Supply an absolute path to a new diagnostics directory.");
                string root = Path.GetFullPath(args[flag + 1]);
                Check(!Directory.Exists(root) && !File.Exists(root), "Diagnostics path already exists: " + root);
                Directory.CreateDirectory(root);
                reportPath = Path.Combine(root, "validation.txt");
                report.AppendLine("Windows manager player " + Application.version + "; isolated synthetic inputs in the supermarket.");
                File.WriteAllText(reportPath, report.ToString());
                await WaitFor(() => NetworkServer.active && NetworkClient.localPlayer != null && NetworkClient.ready,
                    "local manager room player startup", 60);
                Check(!NetworkServer.connections.Keys.Any(id => id != 0), "Run without a connected participant.");
                // The manager has one local host connection. Keep remote devices out of this diagnostic session.
                NetworkServer.maxConnections = 1;
                // Invoke the existing scene-card callback with the solo host. The usual Quest-ready
                // gate belongs to setup. Scene RPC, teleport, product spawning and UI open run normally.
                enterSupermarket();
                const string formPath = "Assets/AssetRaw/UI/Server/ManagerMainForm.prefab";
                const string loadingPath = "Assets/AssetRaw/UI/Loading/LoadingForm.prefab";
                await WaitFor(() => GameModule.UI.GetUIForm(formPath) != null && MainLogicSystem.ProductLayoutAvailable &&
                    GameModule.UI.GetUIForm(loadingPath) == null, "supermarket products, manager form and loading screen close", 120);
                var form = GameModule.UI.GetUIForm(formPath).GetComponent<ManagerMainForm>();
                Check(form.m_PerformanceMonitorToggle.isOn, "The bundled Performance toggle must default to checked.");
                passed = true;
                foreach (string layout in new[] { "Original", "L1" })
                {
                    if (layout == "L1")
                    {
                        Check(MainLogicSystem.RequestStudyV4ProductLayout("F", 1, 1), MainLogicSystem.ProductLayoutStatus);
                        await WaitFor(() => !MainLogicSystem.ProductLayoutBusy, "applying F / S1 / R1", 60);
                        Check(MainLogicSystem.ProductLayoutRecordingAllowed && MainLogicSystem.ProductLayoutId == "L1" &&
                            MainLogicSystem.ActiveStudyGroup == "F" && MainLogicSystem.ActiveStudyRound == 1,
                            "L1 did not finish loading: " + MainLogicSystem.ProductLayoutStatus);
                    }
                    foreach (bool performance in new[] { true, false })
                    {
                        string name = layout + (performance ? "-PerformanceOn" : "-PerformanceOff");
                        try
                        {
                            string session = await form.VerifyPlayerRecording(Path.Combine(root, name), performance);
                            report.AppendLine("PASS " + name + " " + session);
                        }
                        catch (Exception error)
                        {
                            passed = false;
                            report.AppendLine("FAIL " + name + " " + error);
                        }
                        File.WriteAllText(reportPath, report.ToString());
                    }
                }
            }
            catch (Exception error)
            {
                passed = false;
                report.AppendLine("FAIL " + error);
            }
            try
            {
                if (reportPath != null) File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception error) { passed = false; Debug.LogException(error); }
            Debug.Log("[ManagerRecordingPlayerValidation] " + report);
            Application.Quit(passed ? 0 : 1);
        }

        private async Task<string> VerifyPlayerRecording(string saveRoot, bool performance)
        {
            await WaitFor(() => !m_HandStopPending, "previous hand writer close", 10);
            Check(!m_RecordToggle.isOn && !m_FormalRecordingActive, "Record was already active.");
            m_SavedPathText.text = saveRoot;
            var performanceLabel = m_PerformanceMonitorToggle.GetComponentInChildren<TextMeshProUGUI>();
            CheckLabel(m_PerformanceMonitorToggle, performanceLabel);
            var performanceHit = CheckPointer(m_PerformanceMonitorToggle, m_PerformanceMonitorToggle.targetGraphic.rectTransform);
            if (m_PerformanceMonitorToggle.isOn != performance) Click(performanceHit);
            Check(m_PerformanceMonitorToggle.isOn == performance, "Performance selection did not change.");
            GameObject product = null;
            try
            {
                ClickRecord(m_StartRecordText);
                Check(m_FormalRecordingActive && m_RecordToggle.isOn && m_StopRecordText.activeSelf,
                    "Record failed to start: " + m_RecordingStatus?.text);
                Check((m_PerformanceMonitor != null && m_PerformanceMonitor.IsEnabled) == performance,
                    "Live performance monitor did not follow the selection: " + m_RecordingStatus?.text);
                string session = m_CurrentSchemeFolderPath;
                Check(string.Equals(Path.GetDirectoryName(session), saveRoot, StringComparison.OrdinalIgnoreCase),
                    "The experiment did not use its isolated save root.");
                var eyes = (GazeDataSaver)UnityEngine.Object.FindObjectOfType(typeof(GazeDataSaver));
                Check(eyes != null && eyes.IsRecording, "Launcher's eye writer did not open.");

                // Supply inputs only after the form and all writers have successfully started.
                product = new GameObject(DiagnosticProduct, typeof(NetworkIdentity), typeof(Product));
                for (uint sequence = 1; sequence <= 3; sequence++)
                {
                    product.transform.position = Vector3.right * sequence;
                    GameModule.Event.FireNow(this, UpdateHMDInfoEventArgs.Create(product.transform.position,
                        Vector3.zero, questTimestampMs: 100000 + sequence, sampleSequence: sequence, sourceNetId: 987654));
                    eyes.OnRecieved(new GazeNetData { sequence = sequence, timeStamp = 987650 + sequence },
                        Vector3.right, Vector3.up, Vector3.forward);
                    await Task.Delay(350);
                }
                Check(m_ProductMovementRecorder.RecordStudyEvent("RecordingPlayerDiagnostic"), "Layout marker was rejected.");
                await WaitFor(() => m_RecordTime.text != "00:00:00", "active recording timer", 10);
                ClickRecord(m_StopRecordText);
                Check(!m_FormalRecordingActive && !m_RecordToggle.isOn && !eyes.IsRecording &&
                      !m_ProductMovementRecorder.IsRecording && !m_QuestPoseRecorder.IsRecording &&
                      (m_PerformanceMonitor == null || !m_PerformanceMonitor.IsEnabled),
                    "Stop did not close the active session.");
                await WaitFor(() => !m_HandStopPending && !m_HandRigidPoseWriter.IsRecording, "hand writer flush", 10);
                VerifyOutput(session, performance);
                return session;
            }
            finally
            {
                // Cleanup must still work when a visual obstruction was the failure under test.
                if (m_RecordToggle.isOn) m_RecordToggle.isOn = false;
                if (product != null) Destroy(product);
            }
        }

        private static void VerifyOutput(string session, bool performanceCsv)
        {
            var schemePath = Directory.GetFiles(session, "*.vbsoedtd").Single();
            var scheme = ExperimentSchemeManager.Instance.LoadScheme(schemePath);
            Check(scheme != null, "The experiment manifest could not be reopened.");
            foreach (var type in new[] { "EyesTracking", "ProductMovement", "QuestPose", "HandPalmWrist",
                                         "HandPalmWristSummary", "ProductLayoutEvents", "StudyTaskEvents" })
            {
                var file = scheme.GetDataFileByType(type);
                Check(file != null, "Manifest entry missing: " + type);
                using (var stream = File.Open(file.GetFullPath(session), FileMode.Open, FileAccess.Read, FileShare.None))
                    Check(stream.Length > 0, "Empty file: " + file.Path);
            }
            var poses = File.ReadAllLines(scheme.GetDataFileByType("QuestPose").GetFullPath(session));
            var eyes = File.ReadAllLines(scheme.GetDataFileByType("EyesTracking").GetFullPath(session));
            for (uint sequence = 1; sequence <= 3; sequence++)
            {
                Check(poses.Any(line => line.Contains(",987654," + sequence + ",")), "Missing controlled pose " + sequence);
                Check(eyes.Any(line => line.Contains("," + (987650 + sequence) + ".000,")), "Missing controlled eye row " + sequence);
            }
            Check(File.ReadAllLines(scheme.GetDataFileByType("ProductMovement").GetFullPath(session))
                .Count(line => line.Contains(DiagnosticProduct)) >= 2, "Controlled product movement did not reach the CSV.");
            Check(File.ReadAllText(scheme.GetDataFileByType("ProductLayoutEvents").GetFullPath(session))
                .Contains("RecordingPlayerDiagnostic"), "Layout writer did not drain its marker.");
            var performanceFiles = Directory.GetFiles(session, "NetworkPerformance_*.csv");
            var performanceEntry = scheme.GetDataFileByType(ExperimentSchemeDataFileCatalog.NetworkPerformanceType);
            Check(performanceFiles.Length == (performanceCsv ? 1 : 0) && (performanceEntry != null) == performanceCsv,
                "The Performance selection, session CSV and manifest entry disagree.");
            if (performanceCsv)
            {
                Check(performanceEntry.Path == Path.GetFileName(performanceFiles[0]), "Performance CSV manifest path mismatch.");
                using (var stream = File.Open(performanceFiles[0], FileMode.Open, FileAccess.Read, FileShare.None))
                    Check(stream.Length > 0, "Performance CSV was empty after Stop.");
            }
        }

        private void ClickRecord(GameObject label)
        {
            CheckPointer(m_RecordToggle, m_RecordToggle.graphic.rectTransform);
            Click(CheckLabel(m_RecordToggle, label.GetComponent<TextMeshProUGUI>()));
        }

        // TMP overflow may render visible glyphs outside the authored label rectangle.
        // Probe the centers of both rendered end glyphs as well as the center of the label.
        private static PointerEventData CheckLabel(Toggle toggle, TextMeshProUGUI label)
        {
            Canvas.ForceUpdateCanvases();
            label.ForceMeshUpdate();
            var info = label.textInfo;
            int first = 0, last = info.characterCount - 1;
            while (first <= last && !info.characterInfo[first].isVisible) first++;
            while (last >= first && !info.characterInfo[last].isVisible) last--;
            Check(first <= last, "No visible text: " + label.text);
            foreach (int index in new[] { first, last })
            {
                var glyph = info.characterInfo[index];
                Vector3 center = (glyph.bottomLeft + glyph.topRight) * .5f;
                CheckPointer(toggle, label.rectTransform, center, label.text + " glyph '" + glyph.character + "'");
            }
            return CheckPointer(toggle, label.rectTransform);
        }

        private static PointerEventData CheckPointer(Toggle toggle, RectTransform target,
            Vector3? localPoint = null, string description = null)
        {
            Check(toggle != null && toggle.isActiveAndEnabled && toggle.IsInteractable(), "Control is hidden or disabled.");
            Canvas.ForceUpdateCanvases();
            var canvas = target.GetComponentInParent<Canvas>().rootCanvas;
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var pointer = new PointerEventData(EventSystem.current)
            {
                position = RectTransformUtility.WorldToScreenPoint(camera, target.TransformPoint(localPoint ?? (Vector3)target.rect.center)),
                button = PointerEventData.InputButton.Left
            };
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(pointer, hits);
            var top = hits.Count == 0 ? null : hits[0].gameObject;
            var handler = top != null ? ExecuteEvents.GetEventHandler<IPointerClickHandler>(top) : null;
            string detail = toggle.name + "/" + (description ?? target.name) + " at " + pointer.position +
                " hit " + (top != null ? top.name : "<none>") + ", handler " + (handler != null ? handler.name : "<none>");
            Debug.Log("[ManagerRecordingPlayerValidation] " + detail);
            Check(handler == toggle.gameObject, "Control is obstructed: " + detail);
            pointer.pointerCurrentRaycast = hits[0];
            return pointer;
        }

        private static void Click(PointerEventData pointer)
        {
            var hit = pointer.pointerCurrentRaycast.gameObject;
            ExecuteEvents.ExecuteHierarchy(hit, pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.ExecuteHierarchy(hit, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.ExecuteHierarchy(hit, pointer, ExecuteEvents.pointerClickHandler);
        }

        private static async Task WaitFor(Func<bool> ready, string operation, int seconds)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + seconds;
            while (!ready())
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline) throw new TimeoutException(operation);
                await Task.Delay(100);
            }
        }

        private static void Check(bool condition, string problem)
        {
            if (!condition) throw new InvalidOperationException(problem);
        }
    }
}
#endif
