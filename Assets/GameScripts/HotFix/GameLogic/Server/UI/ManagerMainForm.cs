﻿using UnityGameFramework.Runtime;
using UnityEngine.UI;
using UnityEngine;
using TMPro;
using System;
using GameMain;
using Crosstales.FB;
using Mirror;

namespace GameLogic
{
    /// <summary>
    /// 管理主界面
    /// </summary>
    public class ManagerMainForm : UIFormLogic
    {
        #region 界面通用

        [Header("Common")]
        [Tooltip("返回按钮")]
        [SerializeField]
        private Button m_ReturnLastButton;

        [Tooltip("用户名")]
        [SerializeField]
        private TextMeshProUGUI m_UserName;

        private void OnReturnLastInSS()
        {
            // 停止试验
            GameEvent.EventMgr.GetInterface<IActorLogicEvent>().OnStopTrial();
        }

        private void OnStopTrial()
        {
            if (TryGetComponent<UIForm>(out var uiForm))
            {
                // 关闭自身
                GameModule.UI.CloseUIForm(uiForm);
            }
        }

        #endregion

        #region 采集

        [Header("Collection")]

        [Tooltip("界面根对象")]
        [SerializeField]
        private GameObject m_CollectUIRoot;

        [Tooltip("采集按钮")]
        [SerializeField]
        private Button m_CollectButton;

        private void OnEnterCollectMode()
        {
            // 输出日志
            Log.Warning("采集开发中");
        }

        #region 选择保存路径

        [Header("Save Path")]
        [Tooltip("选择保存路径按钮")]
        [SerializeField]
        private Button m_SelectSavePathButton;

        /// <summary>
        /// 保存路径的PlayerPrefs键
        /// </summary>
        private const string SAVED_PATH_KEY = "LastSavedPath";

        /// <summary>
        /// Placeholder shown until the user selects a save folder.
        /// </summary>
        private const string SAVE_PATH_PLACEHOLDER = "Select a save folder";

        /// <summary>
        /// 当前方案文件夹路径（由SchemeSys创建时广播）
        /// </summary>
        private string m_CurrentSchemeFolderPath = string.Empty;

        /// <summary>
        /// 选择保存路径
        /// </summary>
        private void OnSelectSavePath()
        {
            string path = FileBrowser.Instance.OpenSingleFolder("Select Save Folder", m_SavedPathText.text);
            // 输出日志
            Log.Info("选择保存路径：" + path);

            if (!string.IsNullOrEmpty(path))
            {
                m_SavedPathText.text = path;
                // 保存路径到PlayerPrefs
                PlayerPrefs.SetString(SAVED_PATH_KEY, path);
                PlayerPrefs.Save();
                // Keep the performance option visible at all times, and only
                // unlock the recording control after a valid path is selected.
                m_RecordFunRoot.SetActive(true);
                m_RecordToggle.interactable = true;
            }
        }

        #endregion

        #region 录制

        [Header("Record")]
        [Tooltip("录制区根对象")]
        [SerializeField]
        private GameObject m_RecordFunRoot;

        [Tooltip("录制按钮")]
        [SerializeField]
        private Toggle m_RecordToggle;

        [Tooltip("开始录制按钮文本")]
        [SerializeField]
        private GameObject m_StartRecordText;

        [Tooltip("停止录制按钮文本")]
        [SerializeField]
        private GameObject m_StopRecordText;

        [Tooltip("保存路径")]
        [SerializeField]
        private TextMeshProUGUI m_SavedPathText;

        [Tooltip("录制时间")]
        [SerializeField]
        private TextMeshProUGUI m_RecordTime;

        [Header("Performance Monitor")]
        [Tooltip("性能监控Toggle")]
        [SerializeField]
        private Toggle m_PerformanceMonitorToggle;

        [Tooltip("性能监控器实例")]
        private NetworkPerformanceMonitor m_PerformanceMonitor;

        [Tooltip("是否已初始化性能监控")]
        private bool m_PerformanceMonitorInitialized = false;
        
        [Tooltip("商品运动数据录制器实例")]
        private ProductMovementRecorder m_ProductMovementRecorder;

        [Tooltip("是否已初始化商品运动数据录制器")]
        private bool m_ProductMovementRecorderInitialized = false;

        private void OnStartStopRecord(bool isOn)
        {
            // 开始录制
            if (isOn)
            {
                // 检查路径
                if (string.IsNullOrEmpty(m_SavedPathText.text))
                {
                    // 输出日志
                    Log.Error("请填写录制保存地址。");
                    m_RecordToggle.isOn = false;
                    return;
                }
                // 重置时间
                ResetRecordData();

                // 如果性能监控Toggle勾选，则启动性能监控
                if (m_PerformanceMonitorToggle != null && m_PerformanceMonitorToggle.isOn)
                {
                    StartPerformanceMonitor();
                }
                
                // 启动商品运动数据录制
                StartProductMovementRecorder();
            }
            else
            {
                // 停止性能监控并导出数据
                StopPerformanceMonitorAndExport();
                // 停止商品运动数据录制
                StopProductMovementRecorderAndExport();
            }

            //
            m_StartRecordText.SetActive(!isOn);
            m_StopRecordText.SetActive(isOn);

            // 发送事件
            var schemeEvent = GameEvent.EventMgr.GetInterface<IActorLogicEvent_Scheme>();
            if (isOn)
            {
                schemeEvent.SaveStart(m_SavedPathText.text);
            }
            else
            {
                schemeEvent.SaveComplete(m_SavedPathText.text);
            }
        }

        /// <summary>
        /// 初始化性能监控
        /// </summary>
        private void InitializePerformanceMonitor()
        {
            if (m_PerformanceMonitorInitialized) return;

            // 获取NetworkManager实例
            NetworkManager networkManager = NetworkManager.singleton;
            if (networkManager == null)
            {
                Log.Warning("NetworkManager not found, performance monitor initialization skipped.");
                return;
            }

            // 使用集成助手设置性能监控
#if UNITY_EDITOR
            m_PerformanceMonitor = NetworkPerformanceIntegration.SetupNetworkPerformanceMonitor(networkManager);
#else
            m_PerformanceMonitor = NetworkPerformanceIntegration.SetupNetworkPerformanceMonitor(networkManager, false);
#endif
            m_PerformanceMonitorInitialized = true;
            Log.Info("Performance monitor initialized.");
        }

        /// <summary>
        /// 启动性能监控
        /// </summary>
        private void StartPerformanceMonitor()
        {
            // 确保性能监控已初始化
            if (!m_PerformanceMonitorInitialized)
            {
                InitializePerformanceMonitor();
            }

            // 启用性能监控
            if (m_PerformanceMonitor != null)
            {
                m_PerformanceMonitor.IsEnabled = true;
                m_PerformanceMonitor.ResetStatistics();
                Log.Info("Performance monitor started.");
            }
        }
        
        /// <summary>
        /// 初始化商品运动数据录制器
        /// </summary>
        private void InitializeProductMovementRecorder()
        {
            if (m_ProductMovementRecorderInitialized) return;
            
            // 检查是否已存在
            m_ProductMovementRecorder = ProductMovementRecorder.Instance;
            m_ProductMovementRecorderInitialized = true;
            Log.Info("Product movement recorder initialized.");
        }

        /// <summary>
        /// 启动商品运动数据录制
        /// </summary>
        private void StartProductMovementRecorder()
        {
            // 确保已初始化
            if (!m_ProductMovementRecorderInitialized)
            {
                InitializeProductMovementRecorder();
            }
        }

        /// <summary>
        /// 停止性能监控并结束录制
        /// </summary>
        private void StopPerformanceMonitorAndExport()
        {
            if (m_PerformanceMonitor == null) return;

            // 禁用性能监控
            m_PerformanceMonitor.IsEnabled = false;
            
            // 停止实时录制
            if (m_PerformanceMonitor.IsRecording)
            {
                string filePath = m_PerformanceMonitor.StopRecording();
                Log.Info($"Performance monitor stopped, recording saved to: {filePath}");
            }
            else
            {
                // 如果没有正在录制，回退到普通导出
                string exportFolderPath = string.IsNullOrEmpty(m_CurrentSchemeFolderPath) 
                    ? m_SavedPathText.text 
                    : m_CurrentSchemeFolderPath;

                string csvPath = System.IO.Path.Combine(exportFolderPath,
                    $"NetworkPerformance_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                m_PerformanceMonitor.ExportToCsv(csvPath);

                Log.Info($"Performance monitor stopped, data exported to: {csvPath}");
            }
        }
        
        /// <summary>
        /// 停止商品运动数据录制并导出
        /// </summary>
        private void StopProductMovementRecorderAndExport()
        {
            if (m_ProductMovementRecorder == null) return;
            
            // 停止实时录制
            if (m_ProductMovementRecorder.IsRecording)
            {
                string filePath = m_ProductMovementRecorder.StopRecording();
                Log.Info($"Product movement recorder stopped, recording saved to: {filePath}");
            }
            else
            {
                // 如果没有正在录制，也需要处理
                Log.Info("Product movement recorder was not recording.");
            }
        }

        /// <summary>
        /// 处理方案文件夹创建事件
        /// </summary>
        /// <param name="folderPath">方案文件夹完整路径</param>
        private void OnSchemeFolderCreated(string folderPath)
        {
            m_CurrentSchemeFolderPath = folderPath;
            Log.Info($"ManagerMainForm: 方案文件夹已创建: {folderPath}");
            
            // 实时录制开始录制到方案文件夹
            if (m_PerformanceMonitor != null && m_PerformanceMonitor.IsEnabled)
            {
                string csvPath = System.IO.Path.Combine(folderPath,
                    $"NetworkPerformance_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                m_PerformanceMonitor.StartRecording(csvPath);
                Log.Info($"ManagerMainForm: 开始性能监控实时录制: {csvPath}");
            }
            
            // 商品运动数据录制开始录制到方案文件夹
            // 确保已初始化
            if (!m_ProductMovementRecorderInitialized)
            {
                InitializeProductMovementRecorder();
            }
            
            if (m_ProductMovementRecorder != null)
            {
                string csvPath = System.IO.Path.Combine(folderPath,
                    $"ProductMovement_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                m_ProductMovementRecorder.StartRecording(csvPath);
                Log.Info($"ManagerMainForm: 开始商品运动数据录制: {csvPath}");
            }
        }

        private void ResetRecordData()
        {
            m_RecordTime.text = "00:00:00";
            m_RecordedTimeSec = 0f;
        }

        /// <summary>
        /// 加载上一次保存的路径
        /// </summary>
        private void LoadLastSavedPath()
        {
            if (PlayerPrefs.HasKey(SAVED_PATH_KEY))
            {
                string lastPath = PlayerPrefs.GetString(SAVED_PATH_KEY);
                m_SavedPathText.text = lastPath;
                Log.Info("加载上次保存路径：" + lastPath);
            }
            else
            {
                m_SavedPathText.text = SAVE_PATH_PLACEHOLDER;
            }
        }

        private void ResetRecordUI()
        {
            ResetRecordData();
            bool hasSavePath = !string.IsNullOrEmpty(m_SavedPathText.text)
                               && !m_SavedPathText.text.Equals(SAVE_PATH_PLACEHOLDER);

            // The performance-monitor option is independent of the save-path
            // picker, so the operation area must remain visible. Recording is
            // disabled until the user chooses a folder.
            m_RecordFunRoot.SetActive(true);
            m_RecordToggle.interactable = hasSavePath;

            if (!hasSavePath)
            {
                m_RecordToggle.SetIsOnWithoutNotify(false);
                Log.Warning("请填写录制保存地址。");
            }
        }

        /// <summary>
        /// 录制时间
        /// </summary>
        private float m_RecordedTimeSec = 0f;

        /// <summary>
        /// 录制时间开始计时
        /// </summary>
        private void OnRecordTimingUpdate()
        {
            // 每帧更新1秒
            m_RecordedTimeSec += Time.deltaTime;
            // 格式化时间
            m_RecordTime.text = TimeSpan.FromSeconds(m_RecordedTimeSec).ToString(@"hh\:mm\:ss");
        }

        #endregion

        #endregion

        #region 生命周期

        protected override void OnOpen(object userData)
        {
            base.OnOpen(userData);
#if MANAGER_SERVER
            // 设置用户名
            m_UserName.text = AppData.UserName;
#endif
            // 添加监听
            m_CollectButton.onClick.AddListener(OnEnterCollectMode);
            m_ReturnLastButton.onClick.AddListener(OnReturnLastInSS);
            m_RecordToggle.onValueChanged.AddListener(OnStartStopRecord);
            m_SelectSavePathButton.onClick.AddListener(OnSelectSavePath);
            GameEvent.AddEventListener(IActorLogicEvent_Event.OnStopTrial, OnStopTrial);
            GameEvent.AddEventListener<string>(IActorLogicEvent_Scheme_Event.OnSchemeFolderCreated, OnSchemeFolderCreated);

            // 加载上一次保存的路径
            LoadLastSavedPath();
            // 重置录制UI状态
            ResetRecordUI();
        }

        public override void OnClose(bool isShutdown, object userData)
        {
            base.OnClose(isShutdown, userData);
            // 移除监听
            m_CollectButton.onClick.RemoveListener(OnEnterCollectMode);
            m_ReturnLastButton.onClick.RemoveListener(OnReturnLastInSS);
            m_RecordToggle.onValueChanged.RemoveListener(OnStartStopRecord);
            m_SelectSavePathButton.onClick.RemoveListener(OnSelectSavePath);
            GameEvent.RemoveEventListener(IActorLogicEvent_Event.OnStopTrial, OnStopTrial);
            GameEvent.RemoveEventListener<string>(IActorLogicEvent_Scheme_Event.OnSchemeFolderCreated, OnSchemeFolderCreated);
        }

        public override void OnUpdate(float elapseSeconds, float realElapseSeconds)
        {
            if (m_RecordToggle.isOn)
            {
                OnRecordTimingUpdate();
            }
        }

        #endregion
    }
}
