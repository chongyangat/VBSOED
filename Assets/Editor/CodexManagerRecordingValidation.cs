#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityGameFramework.Runtime;
using Object = UnityEngine.Object;

namespace Codex.Editor
{
    /// <summary>Real ManagerMainForm -> SchemeSys -> file writers, with no network or participant data.</summary>
    public static class CodexManagerRecordingValidation
    {
        [MenuItem("Tools/Codex/Validate Manager Recording")]
        public static void Validate()
        {
#if MANAGER_SERVER
            Require(!EditorApplication.isPlaying, "Run this isolated fixture outside Play Mode.");
            Require(GameModule.Event == null, "An existing framework session is initialized; leave it untouched.");
            Require(!Static<bool>(Find("Mirror.NetworkServer"), "active") && !Static<bool>(Find("Mirror.NetworkClient"), "active"),
                "An existing Mirror session must not be touched.");
            Type formType = Find("GameLogic.ManagerMainForm"), schemeType = Find("GameLogic.SchemeSys");
            Type monitorType = Find("GameMain.NetworkPerformanceMonitor"), productType = Find("GameLogic.ProductMovementRecorder");
            Require(Object.FindObjectsOfType(formType).Length == 0 && Object.FindObjectsOfType(productType).Length == 0 &&
                Object.FindObjectsOfType(monitorType).Length == 0, "Existing form/recorder/monitor would contaminate this fixture.");
            FieldInfo schemeSingleton = schemeType.BaseType.GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
            Require(schemeSingleton.GetValue(null) == null, "Existing SchemeSys must not be changed.");
            Type mainType = Find("GameLogic.MainLogicSystem");
            FieldInfo mainSingleton = mainType.BaseType.GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
            object oldMain = mainSingleton.GetValue(null);
            FieldInfo productSingleton = productType.GetField("m_Instance", BindingFlags.Static | BindingFlags.NonPublic);
            object oldProduct = productSingleton.GetValue(null);
            string output = Path.GetFullPath("Build/ManagerRecordingValidation/" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ"));
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "SYNTHETIC-NOT-HUMAN.txt"),
                "Isolated software regression. Synthetic pose/performance rows, no Quest/eye/motion participant samples. No network is started.\n");
            var report = new StringBuilder();
            bool hadSavePath = PlayerPrefs.HasKey("LastSavedPath");
            string oldSavePath = PlayerPrefs.GetString("LastSavedPath", "");
            FieldInfo logHelperField = typeof(GameFramework.GameFrameworkLog).GetField("s_LogHelper", BindingFlags.Static | BindingFlags.NonPublic);
            object oldLogHelper = logHelperField.GetValue(null);
            GameObject eventObject = null, formObject = null, gazeObject = null, monitorObject = null;
            Component form = null, gaze = null, monitor = null;
            object scheme = null;
            bool formOpened = false, gazeSubscribed = false;
            var wrapMap = (IDictionary)typeof(EventMgr).GetField("m_EventEntryMap", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(GameEvent.EventMgr);
            const string schemeInterface = "GameLogic.IActorLogicEvent_Scheme";
            Require(!wrapMap.Contains(schemeInterface), "Existing scheme event binding must not be changed.");
            try
            {
                GameFramework.GameFrameworkLog.SetLogHelper(new FixtureLogHelper());
                eventObject = new GameObject("[Synthetic] Event Bus");
                EventComponent events = eventObject.AddComponent<EventComponent>();
                Set(events, "m_EventManager", Activator.CreateInstance(Find("GameFramework.Event.EventManager"), true));
                typeof(GameModule).GetProperty("Event").SetValue(null, events);
                object wrapper = Activator.CreateInstance(Find("GameLogic.IActorLogicEvent_Scheme_Gen"), GameEvent.EventMgr.Dispatcher);
                GameEvent.EventMgr.RegWrapInterface(schemeInterface, wrapper);
                scheme = schemeType.BaseType.GetProperty("Instance").GetValue(null);
                Invoke(scheme, "OnInit");
                gazeObject = new GameObject("[Synthetic] Eye Writer");
                gaze = gazeObject.AddComponent(Find("GameLogic.GazeDataSaver"));
                Invoke(gaze, "OnEnable"); gazeSubscribed = true;
                // Supply the real existing recorder. Its lazy runtime factory
                // calls DontDestroyOnLoad, which is correctly forbidden in Edit Mode.
                var productObject = new GameObject("[Synthetic] Product Writer");
                productSingleton.SetValue(null, productObject.AddComponent(productType));
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/AssetRaw/UI/Server/ManagerMainForm.prefab");
                Require(prefab != null, "Production ManagerMainForm prefab is missing.");
                formObject = Object.Instantiate(prefab);
                formObject.name = "[Synthetic] Actual ManagerMainForm";
                form = formObject.GetComponent(formType);
                Invoke(form, "OnInit", (object)null);
                Invoke(form, "OnOpen", (object)null); formOpened = true;
                Toggle record = Field<Toggle>(form, "m_RecordToggle");
                Toggle performance = Field<Toggle>(form, "m_PerformanceMonitorToggle");
                TextMeshProUGUI path = Field<TextMeshProUGUI>(form, "m_SavedPathText");
                TextMeshProUGUI timer = Field<TextMeshProUGUI>(form, "m_RecordTime");
                path.text = Path.Combine(output, "NoPerformanceHardware");
                performance.isOn = true;

                // Inject an optional panel failure; the production Record binding must remain usable.
                Invoke(form, "InitializeOperatorPanel", "synthetic unavailable optional panel",
                    (Action)(() => throw new InvalidOperationException("Synthetic optional panel failure")));
                Require(Field<TextMeshProUGUI>(form, "m_RecordingStatus").text.Contains("unavailable"),
                    "Optional panel failure must be visible to the operator.");
                record.isOn = true; // Invoke the real listener registered by OnOpen, not the private callback directly.
                Require(Field<bool>(form, "m_FormalRecordingActive"), "Performance unavailable must not abort formal recording. " +
                    DescribeRecording(form));
                Require(record.isOn && Field<GameObject>(form, "m_StopRecordText").activeSelf,
                    "Successful start must show Stop Recording.");
                string first = Field<string>(form, "m_CurrentSchemeFolderPath");
                AssertFiles(first, false);
                Require((bool)gaze.GetType().GetProperty("IsRecording").GetValue(gaze), "Real eye CSV writer must be active.");
                Invoke(form, "OnUpdate", 0f, 1.25f);
                Require(timer.text == "00:00:01", "Recording timer must advance with real elapsed time even when simulation time is zero.");
                WriteSyntheticPose(Field<object>(form, "m_QuestPoseRecorder"));
                record.isOn = false;
                Require(!Field<bool>(form, "m_FormalRecordingActive") && !(bool)gaze.GetType().GetProperty("IsRecording").GetValue(gaze),
                    "Stop must close formal and eye recording.");
                Require(File.ReadAllLines(Directory.GetFiles(first, "QuestPose_*.csv").Single()).Length == 2,
                    "Stop must drain the synthetic pose row.");
                report.AppendLine("PASS real OnOpen/Toggle -> SchemeSys -> eye/product/layout/Quest/hand files; unavailable Performance and panel failure do not disable Record; timer and Stop/flush verified.");

                monitorObject = new GameObject("[Synthetic] Performance Writer");
                monitor = monitorObject.AddComponent(monitorType);
                // No Awake/Start network lifecycle: inject this fixture-owned monitor into the production form.
                Set(form, "m_PerformanceMonitor", monitor);
                Set(form, "m_PerformanceMonitorInitialized", true);
                path.text = Path.Combine(output, "PerformanceWithoutCsv");
                record.isOn = true;
                Require(Field<bool>(form, "m_FormalRecordingActive") &&
                    (bool)monitorType.GetProperty("IsEnabled").GetValue(monitor),
                    "The Performance toggle must still enable live monitoring.");
                string monitoredSession = Field<string>(form, "m_CurrentSchemeFolderPath");
                AssertFiles(monitoredSession, false);
                Require(!(bool)monitorType.GetProperty("IsRecording").GetValue(monitor) &&
                    !Field<bool>(form, "m_PerformanceRecordingPending"),
                    "The default session must not open or retry the diagnostic CSV writer.");
                record.isOn = false;
                AssertFiles(monitoredSession, false);
                report.AppendLine("PASS Performance enabled with default settings starts and stops formal recording without a NetworkPerformance CSV.");

                Set(form, "m_WriteNetworkPerformanceCsv", true);
                path.text = Path.Combine(output, "PerformanceWithoutClockSync");
                Require(!Static<bool>(Find("GameMain.UDPClockSync"), "IsMeasurementReady"), "Fixture requires an unsynchronized clock.");
                record.isOn = true;
                Require(Field<bool>(form, "m_FormalRecordingActive"), "Performance-enabled Record must start.");
                string second = Field<string>(form, "m_CurrentSchemeFolderPath");
                AssertFiles(second, true);
                Require((bool)monitorType.GetProperty("IsRecording").GetValue(monitor), "Performance CSV must open before clock sync is ready.");
                Type rowType = monitorType.GetNestedType("PerformanceData");
                object row = Activator.CreateInstance(rowType);
                Set(row, "sampleTimestamp", "SYNTHETIC"); Set(row, "link", "EyeTracking→PC");
                Set(row, "latency", -1f); Set(row, "frameArrivalDelay", -1f);
                Set(row, "syncValid", false); Set(row, "syncState", "No samples");
                Set(row, "measurementType", "Synthetic unsynchronized delay");
                Invoke(monitor, "WriteToRecordingFile", row);
                record.isOn = false;
                string[] perfLines = File.ReadAllLines(Directory.GetFiles(second, "NetworkPerformance_*.csv").Single());
                Require(perfLines.Length == 2 && perfLines[1].Contains(",false,No samples,"),
                    "Unready measurements must retain explicit invalid sync fields and Stop must drain their row.");
                Require(first != second, "Restart must create a separate session.");
                report.AppendLine("PASS Performance opens with session while clock is unready; unchanged CSV sync-valid fields mark the synthetic row invalid; Stop drains it; Restart uses a fresh folder.");

                string invalidRoot = Path.Combine(output, "not-a-directory.txt");
                File.WriteAllText(invalidRoot, "Synthetic path failure");
                path.text = invalidRoot;
                record.isOn = true;
                Require(!record.isOn && !Field<bool>(form, "m_FormalRecordingActive"), "Invalid save path must not leave Record active.");
                Require(Field<TextMeshProUGUI>(form, "m_RecordingStatus").text.Contains("Cannot use"),
                    "Rejected recording must have visible path failure feedback.");
                report.AppendLine("PASS invalid recording root produces visible feedback and leaves toggle/timer inactive; no participant data or network session was used.");

                int folderEvent = (int)Find("GameLogic.IActorLogicEvent_Scheme_Event").GetField("OnSchemeFolderCreated").GetValue(null);
                // The bundled dispatcher defers listener removal until a normal
                // dispatch finishes. Make this a transient fault so the retry can
                // finish normally and drain that deferred removal after a throw.
                bool failNextStart = true;
                Action<string> failAfterWriters = _ =>
                {
                    if (!failNextStart) return;
                    failNextStart = false;
                    throw new IOException("Synthetic failure after session writers open");
                };
                GameEvent.AddEventListener<string>(folderEvent, failAfterWriters);
                try
                {
                    path.text = Path.Combine(output, "PartialStartFailure");
                    record.isOn = true;
                    Require(!record.isOn && !Field<bool>(form, "m_FormalRecordingActive"), "Partial start failure must roll back Record UI.");
                    Require(!(bool)monitorType.GetProperty("IsRecording").GetValue(monitor) &&
                        !(bool)productType.GetProperty("IsRecording").GetValue(productSingleton.GetValue(null)) &&
                        !(bool)Field<object>(form, "m_QuestPoseRecorder").GetType().GetProperty("IsRecording").GetValue(Field<object>(form, "m_QuestPoseRecorder")),
                        "Partial failure must close every writer already opened by the form.");
                    Require(Field<TextMeshProUGUI>(form, "m_RecordingStatus").text.Contains("Recording failed"),
                        "Partial failure must remain visible.");
                }
                finally { GameEvent.RemoveEventListener<string>(folderEvent, failAfterWriters); }
                path.text = Path.Combine(output, "RecoveryAfterFailure");
                record.isOn = true;
                Require(Field<bool>(form, "m_FormalRecordingActive"), "A clean retry after failed initialization must succeed. " + DescribeRecording(form));
                AssertFiles(Field<string>(form, "m_CurrentSchemeFolderPath"), true);
                record.isOn = false;
                report.AppendLine("PASS injected exception after writer creation rolls back toggle/timer and closes writers; a later clean Record starts and stops successfully.");

                Invoke(gaze, "OnDisable"); gazeSubscribed = false;
                path.text = Path.Combine(output, "EyeWriterUnavailable");
                record.isOn = true;
                Require(!record.isOn && !Field<bool>(form, "m_FormalRecordingActive"),
                    "An unavailable eye writer must not report a successfully started experiment.");
                Require(Field<TextMeshProUGUI>(form, "m_RecordingStatus").text.Contains("eye-data writer"),
                    "Eye writer failure must be visible to the operator.");
                Require(!(bool)monitorType.GetProperty("IsRecording").GetValue(monitor) &&
                    !(bool)productType.GetProperty("IsRecording").GetValue(productSingleton.GetValue(null)),
                    "Eye startup failure must close the optional/per-product streams already opened.");
                Invoke(gaze, "OnEnable"); gazeSubscribed = true;
                report.AppendLine("PASS missing eye-writer subscription cannot leave a false active recording; visible reason and writer rollback verified.");
                File.WriteAllText(Path.Combine(output, "validation.txt"), report.ToString());
                Debug.Log("[ManagerRecordingValidation] " + report + "Output: " + output);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(output, "validation.txt"), report + "FAIL: " + error);
                throw;
            }
            finally
            {
                if (form != null && formOpened) Invoke(form, "OnClose", true, null);
                if (gaze != null && gazeSubscribed) Invoke(gaze, "OnDisable");
                if (scheme != null) Invoke(scheme, "OnUnInit");
                if (formObject != null) Object.DestroyImmediate(formObject);
                if (gazeObject != null) Object.DestroyImmediate(gazeObject);
                if (monitor != null && (bool)monitorType.GetProperty("IsRecording").GetValue(monitor)) Invoke(monitor, "StopRecording");
                if (monitorObject != null) Object.DestroyImmediate(monitorObject);
                var product = productSingleton.GetValue(null) as Component;
                if (product != null && !ReferenceEquals(product, oldProduct)) Object.DestroyImmediate(product.gameObject);
                productSingleton.SetValue(null, oldProduct);
                mainSingleton.SetValue(null, oldMain);
                wrapMap.Remove(schemeInterface);
                typeof(GameModule).GetProperty("Event").SetValue(null, null);
                if (eventObject != null) Object.DestroyImmediate(eventObject);
                if (hadSavePath) PlayerPrefs.SetString("LastSavedPath", oldSavePath); else PlayerPrefs.DeleteKey("LastSavedPath");
                PlayerPrefs.Save();
                logHelperField.SetValue(null, oldLogHelper);
            }
#else
            throw new InvalidOperationException("Manager recording validation requires MANAGER_SERVER.");
#endif
        }

        private static void AssertFiles(string folder, bool performance)
        {
            foreach (string pattern in new[] { "*.vbsoedtd", "EyesTracking*.csv", "ProductMovement_*.csv", "QuestPose_*.csv", "HandPalmWrist_*.csv" })
                Require(Directory.GetFiles(folder, pattern).Length == 1, "Expected one actual session artifact: " + pattern);
            Require(Directory.GetFiles(folder, "*Layout*.jsonl").Length == 1, "Layout event stream must be opened with the session.");
            Require(Directory.GetFiles(folder, "NetworkPerformance_*.csv").Length == (performance ? 1 : 0), "Unexpected Performance CSV state.");
        }

        private static string DescribeRecording(object form)
        {
            var status = Field<TextMeshProUGUI>(form, "m_RecordingStatus");
            return "status=" + (status != null ? status.text : "<missing>") +
                "; toggle=" + Field<Toggle>(form, "m_RecordToggle").isOn +
                "; timer=" + Field<TextMeshProUGUI>(form, "m_RecordTime").text +
                "; folder=" + Field<string>(form, "m_CurrentSchemeFolderPath");
        }

        private sealed class FixtureLogHelper : GameFramework.GameFrameworkLog.ILogHelper
        {
            public void Log(GameFramework.GameFrameworkLogLevel level, object message) =>
                Debug.Log("[ManagerRecordingFixture " + level + "] " + message);
        }

        private static void WriteSyntheticPose(object recorder)
        {
            MethodInfo method = recorder.GetType().GetMethod("RecordPose");
            object[] args = method.GetParameters().Select(p => p.IsOptional ? Type.Missing : Activator.CreateInstance(p.ParameterType)).ToArray();
            args[0] = 123u; args[1] = 1u; args[2] = 123456d;
            args[3] = new Vector3(1, 2, 3); args[4] = Vector3.zero;
            args[5] = new Vector3(1, 2, 3); args[6] = Vector3.zero;
            Require((bool)method.Invoke(recorder, args), "Synthetic pose must be accepted by actual writer.");
        }

        private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(target);
        private static void Set(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(target, value);
        private static T Static<T>(Type type, string name)
        {
            PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            return (T)(property != null ? property.GetValue(null) : type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).GetValue(null));
        }
        private static object Invoke(object target, string name, params object[] args)
        {
            MethodInfo method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null) throw new MissingMethodException(target.GetType().FullName, name);
            try { return method.Invoke(target, args); }
            catch (TargetInvocationException error) { throw error.InnerException ?? error; }
        }
        private static Type Find(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null) ?? throw new TypeLoadException(name);
        private static void Require(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    }
}
#endif
