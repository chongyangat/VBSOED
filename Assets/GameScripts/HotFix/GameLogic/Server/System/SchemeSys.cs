using System;
using System.IO;
using GameBase;
using GameMain;
using UnityGameFramework.Runtime;

namespace GameLogic
{
    /// <summary>
    /// 试验方案读取系统
    /// 负责读取并处理试验方案文件
    /// </summary>
    public class SchemeSys : BaseLogicSys<SchemeSys>
    {
        public const string ReplaySceneId = "Supermarket_RealMatch";
        public const string ReplaySceneContentHash =
            "C24DF82BB0FADD37C20765B3EF56B9391978641EA212E477237704813E8CA435";
        public const string ReplayCoordinateFrameVersion =
            "MOSAIC.UnityWorld.QuestTracking.v1";

        private string m_CurrentSchemeFolderPath = string.Empty;
        private readonly ExperimentRecordingDirectory m_RecordingDirectory = new ExperimentRecordingDirectory();

        /// <summary>
        /// Reserve the next trial's directory without starting any formal writer
        /// or creating a .vbsoedtd manifest. Calibration has its own lifecycle
        /// and may overlap Record; its child folder stays with this trial's CSV files.
        /// </summary>
        public string PrepareCalibrationRecordingDirectory(string saveRoot) =>
            m_RecordingDirectory.PrepareCalibration(saveRoot);

        public void ClearPendingCalibrationDirectory() =>
            m_RecordingDirectory.ClearPendingCalibration();

        public void SelectRecordingSaveRoot(string saveRoot) =>
            m_RecordingDirectory.SelectSaveRoot(saveRoot);

        public bool CanBeginRecording(string saveRoot, string runningCalibrationDirectory, out string reason) =>
            m_RecordingDirectory.CanBeginRecording(saveRoot, runningCalibrationDirectory, out reason);

        #region 保存

        /// <summary>
        /// 处理开始保存试验方案文件事件
        /// </summary>
        /// <param name="savePath">试验方案文件保存路径</param>
        private void OnSaveStartSchemeFile(string savePath)
        {
            Log.Info("SchemeSys: 开始保存试验方案文件: {0}", savePath);
            // Consume a directory reserved by pre-trial calibration, or allocate
            // a fresh unique directory when this trial has no calibration.
            var folderPath = m_RecordingDirectory.BeginRecording(savePath);
            var folderName = new DirectoryInfo(folderPath).Name;

            m_CurrentSchemeFolderPath = folderPath;

            // 广播方案文件夹创建完成事件，供其他模块使用
            GameEvent.EventMgr.GetInterface<IActorLogicEvent_Scheme>().OnSchemeFolderCreated(folderPath);

            // 准备好保存路径
            var eyeTrackingFileFullPath = folderPath + "\\" + string.Format(GameMain.Constant.File.EyesTrackingFile, folderName);

            // 让眼动数据开始记录并保存
            GameModule.Event.FireNow(GazeSavedEventArgs.EventId, GazeSavedEventArgs.Create(true, eyeTrackingFileFullPath));
            // GazeTracking is derived offline by the research application. The
            // legacy metrics module remains available but is not registered here.

            // 构建试验方案文件
            BuildSchemeFile(folderPath, folderName);
        }
        
        /// <summary>
        /// 处理停止保存试验方案文件事件
        /// </summary>
        /// <param name="savePath">试验方案文件保存路径</param>
        private void OnSaveCompleteSchemeFile(string savePath)
        {
            Log.Info("SchemeSys: 停止保存试验方案文件: {0}", savePath);
            // 让眼动数据停止记录并保存
            GameModule.Event.FireNow(GazeSavedEventArgs.EventId, GazeSavedEventArgs.Create(false, savePath));

            // Eyes stop synchronously closes its writer. Product and
            // Quest have already been stopped by ManagerMainForm. Reconcile the
            // scheme from actual files instead of advertising predicted names.
            if (!string.IsNullOrEmpty(m_CurrentSchemeFolderPath))
            {
                RefreshSchemeDataFiles(m_CurrentSchemeFolderPath);
            }
        }

        #endregion

        #region 试验方案文件构建

        /// <summary>
        /// 构建试验方案文件
        /// </summary>
        /// <param name="folderPath">保存文件夹路径</param>
        /// <param name="folderName">文件夹名称</param>
        private void BuildSchemeFile(string folderPath, string folderName)
        {
            try
            {
                // 创建试验方案数据对象
                ExperimentSchemeData schemeData = ExperimentSchemeManager.Instance.CreateScheme(folderName, "眼动追踪试验数据采集");
                schemeData.Version = "1.1";
                schemeData.SceneId = ReplaySceneId;
                schemeData.SceneContentHash = ReplaySceneContentHash;
                schemeData.CoordinateFrameVersion = ReplayCoordinateFrameVersion;

                // OnSchemeFolderCreated is dispatched synchronously before this
                // method, so all successfully-started recorders have already
                // created their files. Only add artifacts that really exist.
                ExperimentSchemeDataFileCatalog.ReconcileExisting(
                    schemeData,
                    folderPath);

                // 构建试验方案文件路径
                string schemeFilePath = Path.Combine(folderPath, folderName + "." + GameBase.Constant.File.TrialDataFileExtension);

                // 保存试验方案文件
                bool saveSuccess = ExperimentSchemeManager.Instance.SaveScheme(schemeFilePath, schemeData);
                if (saveSuccess)
                {
                    Log.Info("SchemeSys: 成功创建试验方案文件: {0}", schemeFilePath);
                }
                else
                {
                    Log.Error("SchemeSys: 创建试验方案文件失败: {0}", schemeFilePath);
                }
            }
            catch (Exception ex)
            {
                Log.Error("SchemeSys: 构建试验方案文件异常: {0}", ex.Message);
            }
        }

        /// <summary>
        /// Updates an existing session manifest from artifacts currently present
        /// on disk. HandPalmWrist summary generation calls this after its async
        /// writer has fully drained and closed.
        /// </summary>
        public bool RefreshSchemeDataFiles(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) ||
                !Directory.Exists(folderPath))
            {
                Log.Warning("SchemeSys: 无法刷新方案，文件夹不存在: {0}", folderPath);
                return false;
            }

            string folderName = new DirectoryInfo(folderPath).Name;
            string schemeFilePath = Path.Combine(
                folderPath,
                folderName + "." + GameBase.Constant.File.TrialDataFileExtension);
            if (!File.Exists(schemeFilePath))
            {
                Log.Warning("SchemeSys: 无法刷新方案，方案文件不存在: {0}", schemeFilePath);
                return false;
            }

            ExperimentSchemeData schemeData =
                ExperimentSchemeManager.Instance.LoadScheme(schemeFilePath);
            if (schemeData == null)
            {
                return false;
            }

            bool changed = ExperimentSchemeDataFileCatalog.ReconcileExisting(
                schemeData,
                folderPath);
            if (!changed)
            {
                return true;
            }

            if (!ExperimentSchemeManager.Instance.SaveScheme(
                    schemeFilePath,
                    schemeData))
            {
                Log.Error("SchemeSys: 刷新试验方案文件失败: {0}", schemeFilePath);
                return false;
            }

            Log.Info(
                "SchemeSys: 已刷新试验方案文件 {0}，登记 {1} 个实际数据文件。",
                schemeFilePath,
                schemeData.GetDataFileCount());
            return true;
        }

        #endregion

        #region 生命周期

        /// <summary>
        /// 初始化眼动数据读取系统
        /// </summary>
        public override bool OnInit()
        {
            if (!base.OnInit())
                return false;

            Log.Info("SchemeSys OnInit");

            // 注册事件监听
            RegisterEvents();

            return true;
        }

        /// <summary>
        /// 取消初始化眼动数据读取系统
        /// </summary>
        public override void OnUnInit()
        {
            ClearPendingCalibrationDirectory();
            // 注销事件监听
            UnRegisterEvents();

            base.OnUnInit();
        }

        #endregion

        #region 事件处理

        /// <summary>
        /// 注册事件监听
        /// </summary>
        private void RegisterEvents()
        {
            // 注册读取试验方案文件事件
            GameEvent.AddEventListener<string>(IActorLogicEvent_Scheme_Event.OnRead, OnReadSchemeFile);
            // 注册保存试验方案文件事件
            GameEvent.AddEventListener<string>(IActorLogicEvent_Scheme_Event.OnSaveStart, OnSaveStartSchemeFile);
            // 注册停止保存试验方案文件事件
            GameEvent.AddEventListener<string>(IActorLogicEvent_Scheme_Event.OnSaveComplete, OnSaveCompleteSchemeFile);
        }

        /// <summary>
        /// 注销事件监听
        /// </summary>
        private void UnRegisterEvents()
        {
            // 注销读取试验方案文件事件
            GameEvent.RemoveEventListener<string>(IActorLogicEvent_Scheme_Event.OnRead, OnReadSchemeFile);
            // 注销保存试验方案文件事件
            GameEvent.RemoveEventListener<string>(IActorLogicEvent_Scheme_Event.OnSaveStart, OnSaveStartSchemeFile);
            // 注销停止保存试验方案文件事件
            GameEvent.RemoveEventListener<string>(IActorLogicEvent_Scheme_Event.OnSaveComplete, OnSaveCompleteSchemeFile);
        }

        /// <summary>
        /// 处理读取试验方案文件事件
        /// </summary>
        /// <param name="schemeFilePath">试验方案文件完整路径（.vbsoedtd）</param>
        public void OnReadSchemeFile(string schemeFilePath)
        {
            Log.Info("SchemeSys: 开始读取试验方案文件: {0}", schemeFilePath);

            // 使用试验方案管理器加载方案
            ExperimentSchemeData schemeData = ExperimentSchemeManager.Instance.LoadScheme(schemeFilePath);
            if (schemeData == null)
            {
                Log.Error("SchemeSys: 加载试验方案文件失败: {0}", schemeFilePath);
                return;
            }

            Log.Info("SchemeSys: 成功加载试验方案 '{0}', 包含 {1} 个数据文件",
                schemeData.ExperimentName, schemeData.GetDataFileCount());

            // 获取方案文件所在目录
            string baseDirectory = ExperimentSchemeManager.Instance.GetSchemeDirectory(schemeFilePath);

            // 优先加载 GazeTracking 类型数据文件
            DataFileInfo gazeTrackingFile = schemeData.GetDataFileByType("GazeTracking");
            if (gazeTrackingFile != null)
            {
                string gazeTrackingPath = gazeTrackingFile.GetFullPath(baseDirectory);
                if (!string.IsNullOrEmpty(gazeTrackingPath) && File.Exists(gazeTrackingPath))
                {
                    Log.Info("SchemeSys: 读取 GazeTracking 数据文件: {0}", gazeTrackingPath);
                    // 发送读取注视数据事件
                    //GameEvent.EventMgr.GetInterface<IActorLogicEvent_Gaze>().OnRead(gazeTrackingPath);
                }
                else
                {
                    Log.Warning("SchemeSys: GazeTracking 数据文件不存在: {0}", gazeTrackingPath);
                }
            }

            // 如果没有 GazeTracking，尝试加载 EyesTracking 类型数据文件
            DataFileInfo eyesTrackingFile = schemeData.GetDataFileByType("EyesTracking");
            if (eyesTrackingFile != null)
            {
                string eyesTrackingPath = eyesTrackingFile.GetFullPath(baseDirectory);
                if (!string.IsNullOrEmpty(eyesTrackingPath) && File.Exists(eyesTrackingPath))
                {
                    Log.Info("SchemeSys: 读取 EyesTracking 数据文件: {0}", eyesTrackingPath);
                    // 发送读取眼动数据事件
                    //GameEvent.EventMgr.GetInterface<IActorLogicEvent_EyesTracking>().OnRead(eyesTrackingPath);
                }
                else
                {
                    Log.Warning("SchemeSys: EyesTracking 数据文件不存在: {0}", eyesTrackingPath);
                }
            }
        }

        #endregion

    }
}
