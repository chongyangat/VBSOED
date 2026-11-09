using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;
using System.Linq;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    /// <summary>
    /// 商品运动数据录制器
    /// 参考 NetworkPerformanceMonitor.Recording.cs 的异步线程保存模式
    /// </summary>
    public partial class ProductMovementRecorder : MonoBehaviour
    {
        #region 单例

        /// <summary>
        /// 单例实例
        /// </summary>
        private static ProductMovementRecorder m_Instance = null;

        /// <summary>
        /// 单例实例
        /// </summary>
        public static ProductMovementRecorder Instance
        {
            get
            {
                if (m_Instance == null)
                {
                    m_Instance = FindObjectOfType<ProductMovementRecorder>();
                }
                // 如果找不到就生成一个
                if (m_Instance == null)
                {
                    m_Instance = new GameObject("ProductMovementRecorder").AddComponent<ProductMovementRecorder>();
                    DontDestroyOnLoad(m_Instance.gameObject);
                }
                return m_Instance;
            }
        }

        /// <summary>
        /// Returns the recorder already present in the scene without creating a
        /// new persistent object. Task completion logging uses this to avoid
        /// starting a recorder as a side effect of a progress callback.
        /// </summary>
        public static ProductMovementRecorder ExistingInstance => m_Instance;



        #endregion

        #region 录制状态

        /// <summary>
        /// 是否正在录制
        /// </summary>
        private bool _isRecording = false;

        /// <summary>
        /// 当前录制的文件路径
        /// </summary>
        private string _recordingFilePath = string.Empty;

        /// <summary>
        /// 与商品运动 CSV 配对的低频布局事件文件。布局只在初始进入和一键重置完成时
        /// 写入，不参与 Quest 端逐帧同步。
        /// </summary>
        private string _layoutEventFilePath = string.Empty;
        private StreamWriter _layoutEventWriter = null;
        private readonly object _layoutEventLock = new object();
        private long _layoutEventSequence;
        private string _layoutEventSessionId = string.Empty;

        // Semantic settlement markers are kept in their own CSV.  The existing
        // product-motion CSV is a pose stream and must remain replay-compatible.
        private string _studyTaskEventFilePath = string.Empty;
        private StreamWriter _studyTaskEventWriter = null;
        private long _studyTaskEventSequence;
        // Latest layout metadata is kept even when no formal recording is active. This
        // lets a Stop/Start cycle begin from the actual current randomized layout.
        private LayoutEventSnapshot _latestLayoutSnapshot;
        private bool _hasRecordedInitialLayout;
        private bool _layoutResetInProgress;

        /// <summary>
        /// 记录当前写入的记录序号
        /// </summary>
        private int _recordingIndex = 0;

        #endregion

        #region 商品状态跟踪

        /// <summary>
        /// 商品状态字典
        /// </summary>
        private readonly Dictionary<Product, ProductState> _productStates = new Dictionary<Product, ProductState>();
        private readonly object _productsLock = new object();

        #endregion

        #region 配置参数

        [Header("录制配置")]
        [Tooltip("采样间隔（秒）")]
        [SerializeField] private float _sampleInterval = 0.05f; // 默认20fps

        [Tooltip("位置变化阈值（单位），变化超过此值才记录")]
        [SerializeField] private float _positionThreshold = 0.01f;

        [Tooltip("旋转变化阈值（度），变化超过此值才记录")]
        [SerializeField] private float _rotationThreshold = 1f;

        /// <summary>
        /// 上次采样时间
        /// </summary>
        private float _lastSampleTime = 0f;

        #endregion

        #region 写入线程

        /// <summary>
        /// 写入线程
        /// </summary>
        private Thread _recordingThread = null;

        /// <summary>
        /// 线程安全队列
        /// </summary>
        private readonly Queue<RecordingWorkItem> _recordingQueue = new Queue<RecordingWorkItem>();
        private readonly object _queueLock = new object();

        /// <summary>
        /// 线程控制
        /// </summary>
        private volatile bool _recordingThreadRunning = false;
        private readonly AutoResetEvent _recordingEvent = new AutoResetEvent(false);

        /// <summary>
        /// 录制文件的StreamWriter
        /// </summary>
        private StreamWriter _recordingWriter = null;

        #endregion

        #region 公共属性

        /// <summary>
        /// 是否正在录制
        /// </summary>
        public bool IsRecording => _isRecording;

        /// <summary>
        /// 本次采集使用的布局事件文件。未开始正式录制时为空。
        /// </summary>
        public string LayoutEventFilePath => _layoutEventFilePath;

        /// <summary>
        /// 本次采集使用的任务结算事件 CSV。正式录制尚未开始时为空。
        /// </summary>
        public string StudyTaskEventFilePath => _studyTaskEventFilePath;

        /// <summary>
        /// 一个商品在布局快照中的静态位姿。
        /// </summary>
        public readonly struct LayoutPlacement
        {
            public readonly int ProductId;
            public readonly string ProductName;
            public readonly Vector3 Position;
            public readonly Vector3 Rotation;

            public LayoutPlacement(int productId, string productName, Vector3 position, Vector3 rotation)
            {
                ProductId = productId;
                ProductName = productName;
                Position = position;
                Rotation = rotation;
            }
        }

        #endregion

        #region Unity生命周期

        private void Update()
        {
            if (!_isRecording || _layoutResetInProgress) return;
            if (Time.time - _lastSampleTime < _sampleInterval) return;

            _lastSampleTime = Time.time;

            lock (_productsLock)
            {
                // 遍历所有注册商品的状态
                foreach (var kvp in _productStates.ToList())
                {
                    var state = kvp.Value;
                    var product = kvp.Key;

                    if (product == null || !product.gameObject.activeInHierarchy)
                    {
                        // 清理已销毁或不活跃的商品
                        _productStates.Remove(product);
                        continue;
                    }

                    // 检查是否超过阈值
                    if (state.ExceedsThreshold(_positionThreshold, _rotationThreshold))
                    {
                        var data = CaptureProductData(product);
                        EnqueueData(data);
                        state.UpdateState();
                    }
                }
            }
        }

        private void OnDestroy()
        {
            // 确保录制线程和资源被正确清理
            if (_isRecording)
            {
                StopRecording();
            }
            // 释放事件资源
            _recordingEvent?.Dispose();
        }

        #endregion

        #region 公共方法

        /// <summary>
        /// 开始录制
        /// </summary>
        /// <param name="filePath">CSV文件保存路径</param>
        /// <returns>是否成功开始录制</returns>
        public bool StartRecording(string filePath)
        {
            if (_isRecording)
            {
                Log.Warning("[ProductMovementRecorder] 已经在录制中");
                return false;
            }

            if (string.IsNullOrEmpty(filePath))
            {
                Log.Error("[ProductMovementRecorder] 文件路径不能为空");
                return false;
            }

            try
            {
                // A recorder instance survives scene/session changes. Never allow
                // unwritten rows from a previous file to enter the new session.
                lock (_queueLock)
                {
                    _recordingQueue.Clear();
                }

                // 确保目录存在
                string directoryPath = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directoryPath) && !Directory.Exists(directoryPath))
                {
                    Directory.CreateDirectory(directoryPath);
                }

                // 打开文件流，准备追加写入
                _recordingWriter = new StreamWriter(filePath, false, Encoding.UTF8);
                _recordingWriter.AutoFlush = true;

                // 写入CSV表头
                _recordingWriter.WriteLine(ProductMovementData.GetCsvHeader());

                OpenLayoutEventWriter(filePath);
                OpenStudyTaskEventWriter(filePath);

                _recordingFilePath = filePath;
                _isRecording = true;
                _recordingIndex = 0;
                _hasRecordedInitialLayout = false;

                // 启动写入线程
                StartRecordingThread();

                // ProductMovement is an event stream, so replay needs one complete
                // initial snapshot for every recording session. Capture the current
                // transforms, not the configuration or a stale pre-reset snapshot.
                DateTimeOffset initialTime = DateTimeOffset.Now;
                List<LayoutPlacement> initialPlacements = CaptureInitialProductSnapshot(initialTime);
                if (initialPlacements.Count > 0)
                {
                    LayoutEventSnapshot initialSnapshot = BuildSnapshotForCurrentSession(
                        "LayoutInitialized", initialPlacements);
                    WriteLayoutEvent(initialSnapshot, initialTime);
                    _hasRecordedInitialLayout = true;
                }
                // A recording may start in the middle of a round. Store the actual
                // complete list, including unfinished tasks and current progress.
                RecordShoppingListSnapshot();
                _lastSampleTime = Time.time;

                Log.Info($"[ProductMovementRecorder] 开始录制: {filePath}");
                return true;
            }
            catch (Exception e)
            {
                Log.Error($"[ProductMovementRecorder] 开始录制失败: {e.Message}");
                StopRecordingInternal();
                return false;
            }
        }

        /// <summary>
        /// 停止录制
        /// </summary>
        /// <returns>录制的文件路径</returns>
        public string StopRecording()
        {
            if (!_isRecording)
            {
                Debug.LogWarning("[ProductMovementRecorder] 没有在录制中");
                return string.Empty;
            }

            string filePath = _recordingFilePath;
            StopRecordingInternal();

            Debug.Log($"[ProductMovementRecorder] 停止录制: {filePath}");
            return filePath;
        }

        /// <summary>
        /// 注册要录制的商品
        /// </summary>
        public void RegisterProduct(Product product)
        {
            if (product == null) return;

            lock (_productsLock)
            {
                if (!_productStates.ContainsKey(product))
                {
                    _productStates[product] = new ProductState(product);
                    Log.Info($"[ProductMovementRecorder] 注册商品: {product.gameObject.name}");
                }
            }
        }

        /// <summary>
        /// 注销商品录制
        /// </summary>
        public void UnregisterProduct(Product product)
        {
            if (product == null) return;

            lock (_productsLock)
            {
                _productStates.Remove(product);
                Log.Info($"[ProductMovementRecorder] 注销商品: {product.gameObject.name}");
            }
        }

        /// <summary>
        /// 写入一个完整布局快照。它是低频 sidecar 事件，不会增加 Quest 网络或逐帧
        /// 采样开销。正式录制尚未开始时只缓存最近一次布局元信息，待文件打开后
        /// 使用当前实际商品位姿建立新的初始基线。
        /// </summary>
        public void RecordLayoutApplied(
            string eventType,
            int sceneId,
            string scenePath,
            int layoutRevision,
            int seed,
            IEnumerable<LayoutPlacement> placements,
            string difficulty = "", string layoutId = "", int layoutVersion = 0, string layoutHash = "",
            string syncStatus = "unknown")
        {
            if (string.IsNullOrEmpty(eventType) || placements == null)
            {
                return;
            }

            var snapshot = new LayoutEventSnapshot(
                eventType,
                sceneId,
                scenePath,
                layoutRevision,
                seed,
                placements.ToList(), difficulty, layoutId, layoutVersion, layoutHash, syncStatus);

            _latestLayoutSnapshot = snapshot;

            if (!_isRecording)
            {
                // A scene can finish spawning, or be randomized, before the operator
                // presses Record. Keep the latest metadata; StartRecording will read
                // actual live Product transforms and create a fresh baseline.
                return;
            }

            // If recording started before the network spawn completed, the initial
            // Product set may have been empty. Complete that initial baseline now.
            if (string.Equals(eventType, "LayoutInitialized", StringComparison.Ordinal))
            {
                if (_hasRecordedInitialLayout)
                {
                    return;
                }

                DateTimeOffset initialTime = DateTimeOffset.Now;
                List<LayoutPlacement> initialPlacements = CaptureInitialProductSnapshot(initialTime);
                if (initialPlacements.Count > 0)
                {
                    WriteLayoutEvent(BuildSnapshotForCurrentSession(eventType, initialPlacements), initialTime);
                    _hasRecordedInitialLayout = true;
                    RecordShoppingListSnapshot();
                }
                return;
            }

            // A successful reset is a hard replay boundary. Capture a full live pose
            // baseline for CSV and sidecar with exactly one PC timestamp.
            DateTimeOffset resetTime = DateTimeOffset.Now;
            List<LayoutPlacement> resetPlacements = CaptureInitialProductSnapshot(resetTime);
            if (resetPlacements.Count > 0)
            {
                WriteLayoutEvent(BuildSnapshotForCurrentSession(eventType, resetPlacements), resetTime);
            }
        }

        /// <summary>
        /// Appends a confirmation/failure annotation for an existing layout,
        /// without moving products or creating another trajectory boundary.
        /// Stale acknowledgements cannot overwrite a newer layout revision.
        /// </summary>
        public void UpdateLayoutSyncStatus(int revision, string status)
        {
            if (status != "verified" && status != "failed") return;
            LayoutEventSnapshot current = _latestLayoutSnapshot;
            if (current == null || current.LayoutRevision != revision || current.SyncStatus == status) return;
            _latestLayoutSnapshot = new LayoutEventSnapshot(current.EventType, current.SceneId,
                current.ScenePath, current.LayoutRevision, current.Seed, current.Placements,
                current.Difficulty, current.LayoutId, current.LayoutVersion, current.LayoutHash, status);
            if (!_isRecording) return;
            WriteLayoutEvent(new LayoutEventSnapshot("LayoutSyncStatus", current.SceneId,
                current.ScenePath, current.LayoutRevision, current.Seed, new List<LayoutPlacement>(),
                current.Difficulty, current.LayoutId, current.LayoutVersion, current.LayoutHash, status),
                DateTimeOffset.Now);
            RecordStudyEvent(status == "verified" ? "ResetVerified" : "LayoutSyncFailed",
                success: status == "verified", reason: status);
        }

        /// <summary>
        /// Records one successful research shopping task and, when the final
        /// task in the active protocol is reached, the completed batch. These are low-frequency
        /// annotations in the existing JSONL sidecar; they do not add Quest
        /// traffic or per-frame sampling. The authoritative task update is
        /// emitted only by the PC/server TaskSystem, so PC and Quest cannot
        /// duplicate the same success event.
        /// </summary>
        public bool RecordResearchTaskCompleted(TaskVo task, int completedTaskCount,
            int totalTaskCount, bool roundCompleted)
        {
            if (!_isRecording || _layoutEventWriter == null || task.target <= 0)
                return false;

            LayoutEventSnapshot metadata = _latestLayoutSnapshot;
            DateTimeOffset eventTime = DateTimeOffset.Now;
            string eventType = roundCompleted ? "ShoppingRoundCompleted" : "ShoppingTaskCompleted";
            lock (_layoutEventLock)
            {
                if (_layoutEventWriter == null)
                    return false;

                var json = new StringBuilder(512);
                json.Append('{');
                AppendJsonNumber(json, "schemaVersion", 1);
                AppendJsonNumber(json, "eventSequence", ++_layoutEventSequence);
                AppendJsonString(json, "sessionId", _layoutEventSessionId);
                AppendJsonString(json, "eventType", eventType);
                AppendJsonNumber(json, "sceneId", metadata != null ? metadata.SceneId : 0);
                AppendJsonString(json, "scenePath", metadata != null ? metadata.ScenePath : string.Empty);
                AppendJsonNumber(json, "layoutRevision", metadata != null ? metadata.LayoutRevision : 0);
                AppendJsonNumber(json, "seed", metadata != null ? metadata.Seed : 0);
                AppendJsonString(json, "difficulty", metadata != null ? metadata.Difficulty : string.Empty);
                AppendJsonString(json, "layoutId", metadata != null ? metadata.LayoutId : string.Empty);
                AppendJsonNumber(json, "layoutVersion", metadata != null ? metadata.LayoutVersion : 0);
                AppendJsonString(json, "layoutHash", metadata != null ? metadata.LayoutHash : string.Empty);
                AppendJsonString(json, "syncStatus", metadata != null ? metadata.SyncStatus : "unknown");
                AppendJsonNumber(json, "timePcMs", eventTime.ToUnixTimeMilliseconds());
                AppendJsonString(json, "timestamp", eventTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
                AppendJsonNumber(json, "taskId", task.id);
                AppendJsonString(json, "targetScope", task.TargetScope ?? string.Empty);
                AppendJsonNumber(json, "progress", task.progress);
                AppendJsonNumber(json, "target", task.target);
                AppendJsonBool(json, "success", true);
                AppendJsonNumber(json, "completedTaskCount", completedTaskCount);
                AppendJsonNumber(json, "totalTaskCount", totalTaskCount);
                AppendJsonBool(json, "roundCompleted", roundCompleted);
                json.Append('}');
                EnqueueLayoutEventLine(json.ToString());
            }

            Log.Info("[ResearchRound] recorded " + eventType + " task=" + task.id +
                " progress=" + task.progress + "/" + task.target +
                " completed=" + completedTaskCount + "/" + totalTaskCount);
            return true;
        }

        /// <summary>
        /// Writes one authoritative V4 task settlement marker to a dedicated CSV.
        /// This is deliberately separate from ProductMovement.csv and the existing
        /// JSONL sidecar: pose replay and legacy layout-event consumers therefore
        /// keep their original schemas.  The marker is accepted only while the
        /// formal PC recording is active (after Start Recording).
        /// </summary>
        /// <param name="roundIndex">研究轮次，从调用方协议定义的索引开始。</param>
        /// <param name="startConfig">起始配置/起点编号。</param>
        /// <param name="group">实验组标识。</param>
        /// <param name="taskSequence">本轮任务序号（例如 1 到 8）。</param>
        /// <param name="taskId">TaskVo 的稳定任务 ID。</param>
        /// <param name="expectedTargetScope">清单中期待的商品 ID 范围。</param>
        /// <param name="actualProductId">实际完成结算的商品 ID；失败时也记录误取商品。</param>
        /// <param name="success">该任务是否命中期待商品。</param>
        /// <param name="result">短结果标签，例如 success 或 failure。</param>
        /// <param name="reason">可读的结果原因。</param>
        /// <param name="timePcMs">可选的已校准 PC 时间；缺省使用当前时间。</param>
        public bool RecordResearchTaskSettlement(
            int roundIndex,
            int startConfig,
            string group,
            int taskSequence,
            int taskId,
            string expectedTargetScope,
            int actualProductId,
            bool success,
            string result,
            string reason,
            long timePcMs = 0)
        {
            return WriteSettlement(roundIndex, startConfig, group, taskSequence, taskId, expectedTargetScope,
                actualProductId, success, result, reason, timePcMs, null);
        }

        private bool WriteSettlement(int roundIndex, int startConfig, string group, int taskSequence,
            int taskId, string expectedTargetScope, int actualProductId, bool success, string result,
            string reason, long timePcMs, string[] timingFields)
        {
            if (!_isRecording || _studyTaskEventWriter == null)
                return false;

            LayoutEventSnapshot metadata = _latestLayoutSnapshot;
            DateTimeOffset now = DateTimeOffset.Now;
            if (timePcMs <= 0)
                timePcMs = now.ToUnixTimeMilliseconds();

            lock (_layoutEventLock)
            {
                if (_studyTaskEventWriter == null)
                    return false;

                long sequence = ++_studyTaskEventSequence;
                string line = string.Join(",", new[]
                {
                    timePcMs.ToString(CultureInfo.InvariantCulture),
                    CsvEscape(now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)),
                    CsvEscape(_layoutEventSessionId),
                    roundIndex.ToString(CultureInfo.InvariantCulture),
                    startConfig.ToString(CultureInfo.InvariantCulture),
                    CsvEscape(group),
                    CsvEscape(metadata != null ? metadata.LayoutId : string.Empty),
                    taskSequence.ToString(CultureInfo.InvariantCulture),
                    taskId.ToString(CultureInfo.InvariantCulture),
                    CsvEscape(expectedTargetScope),
                    actualProductId.ToString(CultureInfo.InvariantCulture),
                    success ? "1" : "0",
                    CsvEscape(result),
                    CsvEscape(reason)
                });

                EnqueueStudyTaskEventLine(line + "," + string.Join(",", timingFields ?? EmptyTrialTimingFields));
                Log.Info("[ResearchRound] recorded task settlement sequence=" + sequence
                    + ", task=" + taskId + ", success=" + success);
            }

            return true;
        }

        /// <summary>
        /// TaskVo convenience overload used by the authoritative TaskSystem
        /// callback. Keeping the low-level overload above makes the CSV writer
        /// independent from task-list storage while this overload preserves the
        /// expected-target fields without duplicating serialization logic.
        /// </summary>
        public bool RecordResearchTaskSettlement(
            TaskVo task,
            bool success,
            int roundIndex,
            int startConfig,
            string group,
            int taskSequence,
            int actualProductId,
            string result,
            string reason,
            long timePcMs = 0)
        {
            return RecordResearchTaskSettlement(
                roundIndex,
                startConfig,
                group,
                taskSequence,
                task.id,
                task.TargetScope,
                actualProductId,
                success,
                result,
                reason,
                timePcMs);
        }

        /// <summary>
        /// Writes a low-frequency study marker to the layout-event sidecar.  The
        /// marker stream is deliberately separate from the product-motion CSV:
        /// eye, head and hand streams can continue uninterrupted while the
        /// markers define round/trial boundaries for offline joining.
        /// </summary>
        public bool RecordStudyEvent(
            string eventType,
            int roundIndex = 0,
            int taskId = -1,
            int productId = -1,
            string targetScope = "",
            bool success = true,
            string reason = "",
            string studyId = "",
            string participantCode = "",
            string group = "",
            int startConfig = 0,
            string shoppingListId = "",
            string shoppingListHash = "",
            string cueQueueHash = "",
            long timePcMs = 0,
            long tCueMs = 0,
            long tReadyMs = 0,
            long t0Ms = 0,
            long tFMs = 0,
            long tOrientMs = 0,
            long tAMs = 0,
            long tHMs = 0,
            long tGMs = 0,
            long tBMs = 0)
        {
            if (string.IsNullOrEmpty(eventType) || !_isRecording || _layoutEventWriter == null)
                return false;

            LayoutEventSnapshot metadata = _latestLayoutSnapshot;
            DateTimeOffset now = DateTimeOffset.Now;
            if (timePcMs <= 0)
                timePcMs = now.ToUnixTimeMilliseconds();
            // Give the semantic marker its canonical boundary timestamp even
            // when the caller only supplies eventType. More precise Quest eye/
            // hand source times can still be supplied through the optional
            // fields when those channels provide a validated marker.
            if (eventType == "ShoppingListShown" && tCueMs <= 0) tCueMs = timePcMs;
            if (eventType == "RoundPrepared" && tReadyMs <= 0) tReadyMs = timePcMs;

            lock (_layoutEventLock)
            {
                if (_layoutEventWriter == null)
                    return false;

                var json = new StringBuilder(768);
                json.Append('{');
                AppendJsonNumber(json, "schemaVersion", 2);
                AppendJsonNumber(json, "eventSequence", ++_layoutEventSequence);
                AppendJsonString(json, "sessionId", _layoutEventSessionId);
                AppendJsonString(json, "eventType", eventType);
                AppendJsonString(json, "studyId", studyId);
                AppendJsonString(json, "participantCode", participantCode);
                AppendJsonString(json, "group", group);
                AppendJsonNumber(json, "startConfig", startConfig);
                AppendJsonNumber(json, "roundIndex", roundIndex);
                AppendJsonString(json, "layoutId", metadata != null ? metadata.LayoutId : string.Empty);
                AppendJsonNumber(json, "layoutVersion", metadata != null ? metadata.LayoutVersion : 0);
                AppendJsonString(json, "layoutHash", metadata != null ? metadata.LayoutHash : string.Empty);
                AppendJsonNumber(json, "layoutRevision", metadata != null ? metadata.LayoutRevision : 0);
                AppendJsonString(json, "shoppingListId", shoppingListId);
                AppendJsonString(json, "shoppingListHash", shoppingListHash);
                AppendJsonString(json, "cueQueueHash", cueQueueHash);
                AppendJsonNumber(json, "sceneId", metadata != null ? metadata.SceneId : 0);
                AppendJsonString(json, "scenePath", metadata != null ? metadata.ScenePath : string.Empty);
                AppendJsonNumber(json, "timePcMs", timePcMs);
                AppendJsonString(json, "timestamp", now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
                if (taskId >= 0) AppendJsonNumber(json, "taskId", taskId);
                if (productId >= 0) AppendJsonNumber(json, "productId", productId);
                AppendJsonString(json, "targetScope", targetScope);
                AppendJsonBool(json, "success", success);
                AppendJsonString(json, "reason", reason);
                AppendOptionalTime(json, "tCueMs", tCueMs);
                AppendOptionalTime(json, "tReadyMs", tReadyMs);
                AppendOptionalTime(json, "t0Ms", t0Ms);
                AppendOptionalTime(json, "tFMs", tFMs);
                AppendOptionalTime(json, "tOrientMs", tOrientMs);
                AppendOptionalTime(json, "tAMs", tAMs);
                AppendOptionalTime(json, "tHMs", tHMs);
                AppendOptionalTime(json, "tGMs", tGMs);
                AppendOptionalTime(json, "tBMs", tBMs);
                json.Append('}');
                EnqueueLayoutEventLine(json.ToString());
            }

            return true;
        }

        private static void AppendOptionalTime(StringBuilder builder, string name, long value)
        {
            if (value > 0)
                AppendJsonNumber(builder, name, value);
        }

        /// <summary>
        /// Low-frequency list boundary after layout AND task synchronization succeeds.
        /// Separate from a pose boundary: a pending/new layout must never inherit the
        /// previous round's list. Start/Restart Recording also calls this method.
        /// </summary>
        public bool RecordShoppingListSnapshot()
        {
            LayoutEventSnapshot metadata = _latestLayoutSnapshot;
            if (!_isRecording || _layoutEventWriter == null || metadata == null
                || !MainLogicSystem.ShoppingRoundInputAllowed || metadata.SyncStatus == "failed" || metadata.SyncStatus == "pending")
                return false;
            TaskList[] lists = UnityEngine.Object.FindObjectsOfType<TaskList>();
            if (lists.Length != 1) return false;
            List<TaskVo> tasks = lists[0].m_TaskList.ToList();
            bool isV4 = ResearchStudyV4Rules.IsValid(tasks);
            bool isLegacy = !isV4 && ResearchShoppingRoundRules.IsValidForLayout(metadata.LayoutId, tasks);
            if (!isV4 && !isLegacy)
                return false;
            int catalogVersion = isV4 ? ResearchStudyV4Rules.CatalogVersion : ResearchShoppingRoundRules.CatalogVersion;
            int hashVersion = isV4 ? ResearchStudyV4Rules.ProtocolVersion : ResearchShoppingRoundRules.FullHashVersion;
            string shoppingListId = isV4 ? "V4-E01-E08" : metadata.LayoutId;
            string shoppingListHash = isV4
                ? ResearchStudyV4Rules.ComputeDefinitionHash(tasks)
                : ResearchShoppingRoundRules.ComputeDefinitionHash(tasks);
            DateTimeOffset eventTime = DateTimeOffset.Now;
            lock (_layoutEventLock)
            {
                if (_layoutEventWriter == null) return false;
                var json = new StringBuilder(2048);
                json.Append('{');
                AppendJsonNumber(json, "schemaVersion", 1);
                AppendJsonNumber(json, "eventSequence", ++_layoutEventSequence);
                AppendJsonString(json, "sessionId", _layoutEventSessionId);
                AppendJsonString(json, "eventType", "ShoppingListSnapshot");
                AppendJsonNumber(json, "sceneId", metadata.SceneId);
                AppendJsonString(json, "scenePath", metadata.ScenePath);
                AppendJsonNumber(json, "layoutRevision", metadata.LayoutRevision);
                AppendJsonString(json, "layoutId", metadata.LayoutId);
                AppendJsonNumber(json, "layoutVersion", metadata.LayoutVersion);
                AppendJsonString(json, "layoutHash", metadata.LayoutHash);
                AppendJsonString(json, "syncStatus", metadata.SyncStatus);
                AppendJsonNumber(json, "timePcMs", eventTime.ToUnixTimeMilliseconds());
                AppendJsonString(json, "timestamp", eventTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
                AppendJsonNumber(json, "shoppingCatalogVersion", catalogVersion);
                AppendJsonString(json, "shoppingListId", shoppingListId);
                AppendJsonNumber(json, "shoppingHashVersion", hashVersion);
                AppendJsonString(json, "shoppingListHash", shoppingListHash);
                AppendJsonBool(json, "v4Study", isV4);
                json.Append(",\"shoppingTasks\":[");
                for (int i = 0; i < tasks.Count; ++i)
                {
                    if (i > 0) json.Append(',');
                    TaskVo task = tasks[i];
                    json.Append('{');
                    AppendJsonNumber(json, "sequence", i + 1);
                    AppendJsonNumber(json, "taskId", task.id);
                    AppendJsonNumber(json, "groupId", task.GroupId);
                    AppendJsonString(json, "name", task.name);
                    AppendJsonString(json, "targetScope", task.TargetScope);
                    AppendJsonString(json, "imageUrl", task.imageUrl);
                    AppendJsonNumber(json, "target", task.target);
                    AppendJsonNumber(json, "progress", task.progress);
                    AppendJsonNumber(json, "status", (byte)task.Status);
                    AppendJsonNumber(json, "score", task.Score);
                    json.Append('}');
                }
                json.Append("]}");
                EnqueueLayoutEventLine(json.ToString());
            }
            Log.Info("[ResearchRound] recorded full shopping list layout=" + metadata.LayoutId
                + ", revision=" + metadata.LayoutRevision + ", catalog=" + catalogVersion
                + ", protocol=" + (isV4 ? ResearchStudyV4Rules.ProtocolVersion : ResearchShoppingRoundRules.ProtocolVersion));
            return true;
        }

        /// <summary>
        /// Pauses movement sampling while the host destroys and respawns a layout.
        /// </summary>
        public void BeginLayoutReset()
        {
            _layoutResetInProgress = true;
        }

        /// <summary>
        /// Always call this from the reset finally block so an exception or trial exit
        /// cannot leave movement sampling disabled.
        /// </summary>
        public void EndLayoutReset(bool successful)
        {
            _layoutResetInProgress = false;
        }

        #endregion

        #region 后台线程逻辑

        /// <summary>
        /// 启动写入线程
        /// </summary>
        private void StartRecordingThread()
        {
            if (_recordingThread != null && _recordingThread.IsAlive)
                return;

            _recordingThreadRunning = true;
            _recordingThread = new Thread(RecordingThreadLoop)
            {
                IsBackground = true,
                Name = "ProductMovementRecordingThread"
            };
            _recordingThread.Start();
            Log.Info("[ProductMovementRecorder] 录制写入线程已启动");
        }

        /// <summary>
        /// 停止写入线程
        /// </summary>
        private void StopRecordingThread()
        {
            if (_recordingThread == null)
                return;

            _recordingThreadRunning = false;
            _recordingEvent.Set(); // 唤醒线程
            if (_recordingThread.IsAlive)
            {
                // StopRecording returns a path that callers may package immediately.
                // Do not close the writer or return until all queued rows are durable.
                _recordingThread.Join();
            }
            _recordingThread = null;
            Log.Info("[ProductMovementRecorder] 录制写入线程已停止");
        }

        /// <summary>
        /// 写入线程循环
        /// </summary>
        private void RecordingThreadLoop()
        {
            while (true)
            {
                RecordingWorkItem workItem = null;
                bool shouldExit;
                lock (_queueLock)
                {
                    if (_recordingQueue.Count > 0)
                    {
                        workItem = _recordingQueue.Dequeue();
                    }
                    shouldExit = workItem == null && !_recordingThreadRunning;
                }

                if (shouldExit)
                {
                    break;
                }
                if (workItem == null)
                {
                    _recordingEvent.WaitOne();
                    continue;
                }

                // 写入文件。即使 StopRecording 已请求退出，也先排空所有
                // 已入队行，保证最后一个商品姿态属于当前文件。
                try
                {
                    if (workItem.Kind == RecordingWorkItemKind.ProductMovement
                        && _recordingWriter != null)
                    {
                        _recordingWriter.WriteLine(workItem.Line);
                    }
                    else if (workItem.Kind == RecordingWorkItemKind.LayoutEvent
                        && _layoutEventWriter != null)
                    {
                        _layoutEventWriter.WriteLine(workItem.Line);
                    }
                    else if (workItem.Kind == RecordingWorkItemKind.StudyTaskEvent
                        && _studyTaskEventWriter != null)
                    {
                        _studyTaskEventWriter.WriteLine(workItem.Line);
                    }
                }
                catch (Exception e)
                {
                    Log.Error($"[ProductMovementRecorder] 写入录制文件失败: {e.Message}");
                }
            }
        }

        #endregion

        #region 内部方法

        /// <summary>
        /// 采集商品运动数据
        /// </summary>
        private ProductMovementData CaptureProductData(Product product)
        {
            return CaptureProductData(product, DateTimeOffset.Now);
        }

        private ProductMovementData CaptureProductData(Product product, DateTimeOffset now)
        {
            var transform = product.transform;
            return new ProductMovementData
            {
                productId = product.Id,
                productName = product.gameObject.name,
                timestamp = now.ToString(
                    "yyyy-MM-dd HH:mm:ss.fff",
                    CultureInfo.InvariantCulture),
                timePcMs = now.ToUnixTimeMilliseconds(),
                posX = transform.position.x,
                posY = transform.position.y,
                posZ = transform.position.z,
                rotX = transform.eulerAngles.x,
                rotY = transform.eulerAngles.y,
                rotZ = transform.eulerAngles.z
            };
        }

        private List<LayoutPlacement> CaptureInitialProductSnapshot(DateTimeOffset captureTime)
        {
            var placements = new List<LayoutPlacement>();
            foreach (Product product in GetActiveProducts())
            {
                if (product == null || !product.gameObject.activeInHierarchy)
                {
                    continue;
                }

                ProductState state;
                lock (_productsLock)
                {
                    if (!_productStates.TryGetValue(product, out state))
                    {
                        state = new ProductState(product);
                        _productStates[product] = state;
                    }

                    // A complete layout baseline is an accepted state, so the next
                    // regular sample starts from this pose rather than emitting a
                    // duplicate jump at the same timestamp.
                    if (_isRecording)
                    {
                        EnqueueData(CaptureProductData(product, captureTime));
                    }
                    state.UpdateState();
                }

                placements.Add(new LayoutPlacement(
                    product.Id,
                    product.gameObject.name,
                    product.transform.position,
                    product.transform.eulerAngles));
            }

            return placements;
        }

        private List<Product> GetActiveProducts()
        {
            var products = new List<Product>();
            var seen = new HashSet<Product>();
            lock (_productsLock)
            {
                foreach (Product product in _productStates.Keys.ToList())
                {
                    if (product != null && product.gameObject.activeInHierarchy && seen.Add(product))
                    {
                        products.Add(product);
                    }
                }
            }

            // On a reset Mirror may invoke Product.OnEnable immediately before this
            // method while the registration callback is still pending. Include active
            // scene products so the baseline always contains the actual spawned pose.
            foreach (Product product in UnityEngine.Object.FindObjectsOfType<Product>())
            {
                if (product != null && product.gameObject.activeInHierarchy && seen.Add(product))
                {
                    products.Add(product);
                }
            }

            products.Sort((left, right) =>
            {
                int id = left.Id.CompareTo(right.Id);
                return id != 0
                    ? id
                    : string.CompareOrdinal(left.gameObject.name, right.gameObject.name);
            });
            return products;
        }

        private void OpenLayoutEventWriter(string movementFilePath)
        {
            string directoryPath = Path.GetDirectoryName(movementFilePath);
            if (string.IsNullOrEmpty(directoryPath))
            {
                directoryPath = Application.persistentDataPath;
            }

            string movementName = Path.GetFileNameWithoutExtension(movementFilePath);
            string layoutName = movementName.StartsWith("ProductMovement_", StringComparison.OrdinalIgnoreCase)
                ? "ProductLayoutEvents_" + movementName.Substring("ProductMovement_".Length)
                : movementName + "_LayoutEvents";
            _layoutEventFilePath = Path.Combine(directoryPath, layoutName + ".jsonl");
            _layoutEventSessionId = Guid.NewGuid().ToString("N");
            _layoutEventSequence = 0;
            _layoutEventWriter = new StreamWriter(_layoutEventFilePath, false, new UTF8Encoding(false))
            {
                AutoFlush = true
            };
        }

        private void OpenStudyTaskEventWriter(string movementFilePath)
        {
            string directoryPath = Path.GetDirectoryName(movementFilePath);
            if (string.IsNullOrEmpty(directoryPath))
            {
                directoryPath = Application.persistentDataPath;
            }

            string movementName = Path.GetFileNameWithoutExtension(movementFilePath);
            string taskEventName = movementName.StartsWith("ProductMovement_", StringComparison.OrdinalIgnoreCase)
                ? "StudyTaskEvents_" + movementName.Substring("ProductMovement_".Length)
                : movementName + "_StudyTaskEvents";
            _studyTaskEventFilePath = Path.Combine(directoryPath, taskEventName + ".csv");
            _studyTaskEventSequence = 0;
            _studyTaskEventWriter = new StreamWriter(_studyTaskEventFilePath, false, new UTF8Encoding(false))
            {
                AutoFlush = true
            };
            _studyTaskEventWriter.WriteLine(
                "timePcMs,timestamp,sessionId,roundIndex,startConfig,group,layoutId,taskSequence,taskId,expectedTargetScope,actualProductId,success,result,reason,"
                + TrialTimingHeader);
        }

        private LayoutEventSnapshot BuildSnapshotForCurrentSession(
            string eventType,
            List<LayoutPlacement> placements)
        {
            LayoutEventSnapshot metadata = _latestLayoutSnapshot;
            return new LayoutEventSnapshot(
                eventType,
                metadata != null ? metadata.SceneId : 0,
                metadata != null ? metadata.ScenePath : string.Empty,
                metadata != null ? metadata.LayoutRevision : 0,
                metadata != null ? metadata.Seed : 0,
                placements, metadata?.Difficulty ?? "", metadata?.LayoutId ?? "",
                metadata?.LayoutVersion ?? 0, metadata?.LayoutHash ?? "", metadata?.SyncStatus ?? "unknown");
        }

        private void WriteLayoutEvent(LayoutEventSnapshot snapshot, DateTimeOffset eventTime)
        {
            lock (_layoutEventLock)
            {
                if (_layoutEventWriter == null)
                {
                    return;
                }

                try
                {
                    long sequence = ++_layoutEventSequence;
                    var json = new StringBuilder(256 + snapshot.Placements.Count * 160);
                    json.Append('{');
                    AppendJsonNumber(json, "schemaVersion", 1);
                    AppendJsonNumber(json, "eventSequence", sequence);
                    AppendJsonString(json, "sessionId", _layoutEventSessionId);
                    AppendJsonString(json, "eventType", snapshot.EventType);
                    AppendJsonNumber(json, "sceneId", snapshot.SceneId);
                    AppendJsonString(json, "scenePath", snapshot.ScenePath);
                    AppendJsonNumber(json, "layoutRevision", snapshot.LayoutRevision);
                    AppendJsonNumber(json, "seed", snapshot.Seed);
                    AppendJsonString(json, "difficulty", snapshot.Difficulty);
                    AppendJsonString(json, "layoutId", snapshot.LayoutId);
                    AppendJsonNumber(json, "layoutVersion", snapshot.LayoutVersion);
                    AppendJsonString(json, "layoutHash", snapshot.LayoutHash);
                    AppendJsonString(json, "syncStatus", snapshot.SyncStatus);
                    AppendJsonNumber(json, "timePcMs", eventTime.ToUnixTimeMilliseconds());
                    AppendJsonString(json, "timestamp", eventTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
                    json.Append(",\"placements\":[");
                    for (int index = 0; index < snapshot.Placements.Count; index++)
                    {
                        if (index > 0) json.Append(',');
                        LayoutPlacement placement = snapshot.Placements[index];
                        json.Append('{');
                        AppendJsonNumber(json, "productId", placement.ProductId);
                        AppendJsonString(json, "productName", placement.ProductName);
                        json.Append(",\"position\":{");
                        AppendJsonFloat(json, "x", placement.Position.x);
                        AppendJsonFloat(json, "y", placement.Position.y);
                        AppendJsonFloat(json, "z", placement.Position.z);
                        json.Append("},\"rotation\":{");
                        AppendJsonFloat(json, "x", placement.Rotation.x);
                        AppendJsonFloat(json, "y", placement.Rotation.y);
                        AppendJsonFloat(json, "z", placement.Rotation.z);
                        json.Append("}}");
                    }
                    json.Append("]}");
                    EnqueueLayoutEventLine(json.ToString());
                }
                catch (Exception e)
                {
                    Log.Error($"[ProductMovementRecorder] 写入布局事件失败: {e.Message}");
                }
            }
        }

        private static void AppendJsonString(StringBuilder builder, string name, string value)
        {
            if (builder.Length > 0 && builder[builder.Length - 1] != '{') builder.Append(',');
            builder.Append('"').Append(EscapeJson(name)).Append("\":\"")
                .Append(EscapeJson(value ?? string.Empty)).Append('"');
        }

        private static void AppendJsonNumber(StringBuilder builder, string name, long value)
        {
            if (builder.Length > 0 && builder[builder.Length - 1] != '{') builder.Append(',');
            builder.Append('"').Append(name).Append("\":").Append(value.ToString(CultureInfo.InvariantCulture));
        }

        private static void AppendJsonFloat(StringBuilder builder, string name, float value)
        {
            if (builder.Length > 0 && builder[builder.Length - 1] != '{') builder.Append(',');
            builder.Append('"').Append(name).Append("\":").Append(value.ToString("R", CultureInfo.InvariantCulture));
        }

        private static void AppendJsonBool(StringBuilder builder, string name, bool value)
        {
            if (builder.Length > 0 && builder[builder.Length - 1] != '{') builder.Append(',');
            builder.Append('"').Append(name).Append("\":").Append(value ? "true" : "false");
        }

        private static string EscapeJson(string value)
        {
            return (value ?? string.Empty)
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t");
        }

        /// <summary>
        /// 将数据加入队列
        /// </summary>
        private void EnqueueData(ProductMovementData data)
        {
            try
            {
                _recordingIndex++;
                string line = data.ToCsvLine(_recordingIndex);

                lock (_queueLock)
                {
                    _recordingQueue.Enqueue(new RecordingWorkItem(
                        RecordingWorkItemKind.ProductMovement,
                        line));
                }
                _recordingEvent.Set(); // 唤醒写入线程
            }
            catch (Exception e)
            {
                Log.Error($"[ProductMovementRecorder] 数据入队失败: {e.Message}");
            }
        }

        private void EnqueueLayoutEventLine(string line)
        {
            try
            {
                lock (_queueLock)
                {
                    _recordingQueue.Enqueue(new RecordingWorkItem(
                        RecordingWorkItemKind.LayoutEvent,
                        line));
                }
                _recordingEvent.Set();
            }
            catch (Exception e)
            {
                Log.Error($"[ProductMovementRecorder] 布局事件入队失败: {e.Message}");
            }
        }

        private void EnqueueStudyTaskEventLine(string line)
        {
            try
            {
                lock (_queueLock)
                {
                    _recordingQueue.Enqueue(new RecordingWorkItem(
                        RecordingWorkItemKind.StudyTaskEvent,
                        line));
                }
                _recordingEvent.Set();
            }
            catch (Exception e)
            {
                Log.Error($"[ProductMovementRecorder] 任务结算事件入队失败: {e.Message}");
            }
        }

        private static string CsvEscape(string value)
        {
            string text = value ?? string.Empty;
            if (text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
            {
                return "\"" + text.Replace("\"", "\"\"") + "\"";
            }
            return text;
        }

        /// <summary>
        /// 内部停止录制（清理资源）
        /// </summary>
        private void StopRecordingInternal()
        {
            _isRecording = false;
            _trialTimings.Clear();
            _recordingFilePath = string.Empty;

            // 停止写入线程
            StopRecordingThread();

            if (_recordingWriter != null)
            {
                try
                {
                    _recordingWriter.Flush();
                    _recordingWriter.Close();
                    _recordingWriter.Dispose();
                }
                catch (Exception e)
                {
                    Log.Error($"[ProductMovementRecorder] 关闭录制文件失败: {e.Message}");
                }
                _recordingWriter = null;
            }

            lock (_layoutEventLock)
            {
                if (_layoutEventWriter != null)
                {
                    try
                    {
                        _layoutEventWriter.Flush();
                        _layoutEventWriter.Close();
                        _layoutEventWriter.Dispose();
                    }
                    catch (Exception e)
                    {
                        Log.Error($"[ProductMovementRecorder] 关闭布局事件文件失败: {e.Message}");
                    }
                    _layoutEventWriter = null;
                }

                if (_studyTaskEventWriter != null)
                {
                    try
                    {
                        _studyTaskEventWriter.Flush();
                        _studyTaskEventWriter.Close();
                        _studyTaskEventWriter.Dispose();
                    }
                    catch (Exception e)
                    {
                        Log.Error($"[ProductMovementRecorder] 关闭任务结算事件文件失败: {e.Message}");
                    }
                    _studyTaskEventWriter = null;
                }
            }
            _layoutEventFilePath = string.Empty;
            _layoutEventSessionId = string.Empty;
            _layoutEventSequence = 0;
            _studyTaskEventFilePath = string.Empty;
            _studyTaskEventSequence = 0;
        }

        private sealed class LayoutEventSnapshot
        {
            public readonly string EventType;
            public readonly int SceneId;
            public readonly string ScenePath;
            public readonly int LayoutRevision;
            public readonly int Seed;
            public readonly string Difficulty;
            public readonly string LayoutId;
            public readonly int LayoutVersion;
            public readonly string LayoutHash;
            public readonly string SyncStatus;
            public readonly List<LayoutPlacement> Placements;

            public LayoutEventSnapshot(
                string eventType,
                int sceneId,
                string scenePath,
                int layoutRevision,
                int seed,
                List<LayoutPlacement> placements, string difficulty = "", string layoutId = "",
                int layoutVersion = 0, string layoutHash = "", string syncStatus = "unknown")
            {
                EventType = eventType;
                SceneId = sceneId;
                ScenePath = scenePath;
                LayoutRevision = layoutRevision;
                Seed = seed;
                Placements = placements;
                Difficulty = difficulty ?? "";
                LayoutId = layoutId ?? "";
                LayoutVersion = layoutVersion;
                LayoutHash = layoutHash ?? "";
                SyncStatus = string.IsNullOrEmpty(syncStatus) ? "unknown" : syncStatus;
            }
        }

        private enum RecordingWorkItemKind
        {
            ProductMovement,
            LayoutEvent,
            StudyTaskEvent
        }

        private sealed class RecordingWorkItem
        {
            public readonly RecordingWorkItemKind Kind;
            public readonly string Line;

            public RecordingWorkItem(RecordingWorkItemKind kind, string line)
            {
                Kind = kind;
                Line = line;
            }
        }

        #endregion

        #region 商品状态类

        /// <summary>
        /// 商品状态跟踪
        /// </summary>
        private class ProductState
        {
            public Product product;
            public float lastPosX, lastPosY, lastPosZ;
            public float lastRotX, lastRotY, lastRotZ;
            public bool hasRecordedFirst; // 标记是否已记录过第一次

            public ProductState(Product p)
            {
                product = p;
                lastPosX = p.transform.position.x;
                lastPosY = p.transform.position.y;
                lastPosZ = p.transform.position.z;
                lastRotX = p.transform.eulerAngles.x;
                lastRotY = p.transform.eulerAngles.y;
                lastRotZ = p.transform.eulerAngles.z;
                hasRecordedFirst = false;
            }

            // 检查是否超过阈值
            public bool ExceedsThreshold(float posThreshold, float rotThreshold)
            {
                // 第一次记录总是记录
                if (!hasRecordedFirst) return true;

                var pos = product.transform.position;
                var rot = product.transform.eulerAngles;

                // 检查位置变化
                float posDelta = Mathf.Abs(pos.x - lastPosX) +
                               Mathf.Abs(pos.y - lastPosY) +
                               Mathf.Abs(pos.z - lastPosZ);

                // 检查旋转变化（处理360度环绕问题）
                float rotDelta = Mathf.Abs(Mathf.DeltaAngle(rot.x, lastRotX)) +
                               Mathf.Abs(Mathf.DeltaAngle(rot.y, lastRotY)) +
                               Mathf.Abs(Mathf.DeltaAngle(rot.z, lastRotZ));

                return posDelta > posThreshold || rotDelta > rotThreshold;
            }

            // 更新记录的状态
            public void UpdateState()
            {
                var pos = product.transform.position;
                var rot = product.transform.eulerAngles;
                lastPosX = pos.x;
                lastPosY = pos.y;
                lastPosZ = pos.z;
                lastRotX = rot.x;
                lastRotY = rot.y;
                lastRotZ = rot.z;
                hasRecordedFirst = true;
            }

            public void ResetForSession()
            {
                hasRecordedFirst = false;
            }
        }

        #endregion
    }
}
