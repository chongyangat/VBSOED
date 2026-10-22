using System;
using System.Globalization;
using System.Collections.Concurrent;
using System.IO;
using GameMain;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
#if MANAGER_SERVER
using Crosstales.FB;
#endif

namespace GameLogic
{
    /// <summary>Optional PC controls; parameters stay local until the operator explicitly applies them.</summary>
    public sealed class ManagerVisionSimulationPanel : MonoBehaviour
    {
        public bool IsExpanded
        {
            get
            {
#if MANAGER_SERVER
                return m_Open && m_Expanded;
#else
                return false;
#endif
            }
        }

        public void Collapse()
        {
#if MANAGER_SERVER
            if (m_Window != null) Expand(false);
#endif
        }

#if MANAGER_SERVER
        private GameObject m_Launcher, m_Window;
        private RectTransform m_WindowRect, m_LauncherRect;
        private TMP_FontAsset m_Font;
        private TMP_InputField m_Name, m_MaxAge;
        private TextMeshProUGUI m_Status, m_CompactStatus, m_FollowLabel, m_QualityLabel;
        private Button m_Apply;
        private Button m_Import, m_Export;
        private EyeFields m_Left, m_Right;
        private Func<string> m_ResolveDirectory;
        private VisionSimulationProfile m_Profile = VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.Normal);
        private bool m_Open, m_Expanded;
        private float m_NextRefresh;
        private string m_Message = "", m_LastJsonDirectory = "";
        private readonly ConcurrentQueue<Action> m_FileResults = new ConcurrentQueue<Action>();
        private bool m_FileDialogOpen;
        private int m_OpenGeneration;
        private static readonly string[] NumericNames = { "区域半径 (2–45°)", "边缘过渡 (0.5–20°)",
            "水平偏心 (±30°)", "垂直偏心 (±30°)", "模糊 (0–3°)", "低频对比损失 (0–1)",
            "中频对比损失 (0–1)", "高频对比损失 (0–1)", "视野填补 (0–1)", "图像扭曲 (±3°)" };

        private sealed class EyeFields
        {
            public TMP_InputField[] Values = new TMP_InputField[10];
            public TextMeshProUGUI EnabledLabel, RegionLabel;
        }
#endif

        public void Open(TMP_FontAsset font, Func<string> resolveDirectory)
        {
#if MANAGER_SERVER
            m_Font = font; m_ResolveDirectory = resolveDirectory;
            ++m_OpenGeneration;
            if (m_Window == null) Build();
            // Reopening a trial never restores a previously enabled condition.
            m_Profile = VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.Normal);
            Populate();
            m_Open = true; m_Expanded = false; m_Message = "";
            m_Launcher.SetActive(true); m_Window.SetActive(false);
            Refresh();
#endif
        }

        public void Close()
        {
#if MANAGER_SERVER
            if (m_Open) VisionSimulationManager.Instance?.Stop("采集界面已关闭。");
            ++m_OpenGeneration; m_FileDialogOpen = false;
            while (m_FileResults.TryDequeue(out _)) { }
            m_Open = m_Expanded = false; m_ResolveDirectory = null;
            if (m_Launcher != null) m_Launcher.SetActive(false);
            if (m_Window != null) m_Window.SetActive(false);
#endif
        }

#if MANAGER_SERVER
        private void OnDisable() { Close(); }
        private void OnDestroy() { Close(); }

        private void Update()
        {
            while (m_FileResults.TryDequeue(out var result)) result();
            // A collapsed configuration must still expose live confirmation and a usable Stop.
            if (!m_Open || Time.unscaledTime < m_NextRefresh) return;
            m_NextRefresh = Time.unscaledTime + .25f;
            Refresh();
        }

        private void Expand(bool expanded)
        {
            m_Expanded = expanded;
            m_Window.SetActive(expanded);
            m_Launcher.SetActive(!expanded && m_Open);
            ManagerOperatorPanelFocus.BringToFront(expanded ? m_Window : m_Launcher);
            Refresh();
        }

        private void Build()
        {
            m_Launcher = NewObject(transform, "VisionSimulationLauncher", typeof(Image));
            m_Launcher.GetComponent<Image>().color = new Color(.012f, .035f, .065f, .95f);
            m_LauncherRect = (RectTransform)m_Launcher.transform;
            m_LauncherRect.anchorMin = m_LauncherRect.anchorMax = m_LauncherRect.pivot = new Vector2(1, 0);
            m_LauncherRect.anchoredPosition = new Vector2(-34, 144);
            m_LauncherRect.sizeDelta = new Vector2(560, 114);
            MakeButton(m_Launcher.transform, "Configure", "视觉模拟 · 配置", new Vector2(8, 66),
                new Vector2(266, 40), () => Expand(true));
            MakeButton(m_Launcher.transform, "Stop", "立即关闭视觉模拟", new Vector2(286, 66),
                new Vector2(266, 40), Stop, new Color(.65f, .12f, .08f));
            m_CompactStatus = Text(m_Launcher.transform, "Status", "", 8, 4, 544, 60, 17);
            m_CompactStatus.overflowMode = TextOverflowModes.Ellipsis;

            m_Window = NewObject(transform, "VisionSimulationConfiguration", typeof(Image));
            m_WindowRect = (RectTransform)m_Window.transform;
            m_WindowRect.anchorMin = m_WindowRect.anchorMax = m_WindowRect.pivot = new Vector2(.5f, .5f);
            m_WindowRect.sizeDelta = new Vector2(1120, 850);
            m_Window.GetComponent<Image>().color = new Color(.012f, .035f, .065f, .99f);
            Text(m_Window.transform, "Title", "视觉模拟 · 手动持续叠加", 22, 801, 750, 36, 26);
            MakeButton(m_Window.transform, "Close", "收起面板（保持效果）", new Vector2(850, 801), new Vector2(248, 36), () => Expand(false));
            Text(m_Window.transform, "Notice", "仅为眼病外观示意。应用即叠加；低性能只告警，不自动降档/停用。标定和失联保护保留；不适请立即关闭。",
                22, 769, 1076, 28, 18).color = new Color(1, .82f, .45f);
            string[] presets = { "正常视野", "弥漫模糊", "中心缺损", "周边缺损", "中心形变" };
            for (int i = 0; i < presets.Length; i++)
            {
                int selected = i;
                MakeButton(m_Window.transform, "Preset" + i, presets[i], new Vector2(22 + i * 218, 724),
                    new Vector2(204, 36), () => { m_Profile = VisionSimulationProtocol.CreatePreset((VisionSimulationPreset)selected); Populate(); m_Message = "预设已载入编辑区，点击应用后发送。"; });
            }
            Text(m_Window.transform, "NameLabel", "配置名称", 22, 677, 106, 34, 20);
            m_Name = MakeInput(m_Window.transform, "ProfileName", new Vector2(134, 677), new Vector2(470, 34), false);
            m_Import = MakeButton(m_Window.transform, "Import", "导入 JSON", new Vector2(638, 677), new Vector2(218, 34), Import);
            m_Export = MakeButton(m_Window.transform, "Export", "导出 JSON", new Vector2(880, 677), new Vector2(218, 34), Export);
            m_FollowLabel = MakeButton(m_Window.transform, "Follow", "", new Vector2(22, 632), new Vector2(300, 34), () =>
            { m_Profile.FollowGaze = !m_Profile.FollowGaze; PopulateLabels(); }).GetComponentInChildren<TextMeshProUGUI>();
            m_QualityLabel = MakeButton(m_Window.transform, "Quality", "", new Vector2(340, 632), new Vector2(320, 34), () =>
            { m_Profile.Quality = m_Profile.Quality == VisionSimulationQuality.Economy ? VisionSimulationQuality.Balanced : VisionSimulationQuality.Economy; PopulateLabels(); }).GetComponentInChildren<TextMeshProUGUI>();
            Text(m_Window.transform, "AgeLabel", "眼动过期阈值 (50–200 ms)", 685, 632, 315, 34, 19);
            m_MaxAge = MakeInput(m_Window.transform, "MaxGazeAge", new Vector2(1000, 632), new Vector2(98, 34));
            m_Left = BuildEye(22, true); m_Right = BuildEye(579, false);
            Text(m_Window.transform, "EditHint", "所选档位固定，无性能基线等待；编辑不会实时发送。填补与扭曲仅支持中心/周边区域，全视野时会清零。",
                22, 165, 1076, 25, 17).color = new Color(.62f, .81f, .88f);
            m_Status = Text(m_Window.transform, "Status", "", 22, 51, 1076, 110, 17);
            m_Status.overflowMode = TextOverflowModes.Ellipsis;
            m_Apply = MakeButton(m_Window.transform, "Apply", "应用并持续叠加", new Vector2(22, 10), new Vector2(528, 36), Apply);
            MakeButton(m_Window.transform, "Stop", "立即关闭视觉模拟", new Vector2(570, 10), new Vector2(528, 36),
                Stop, new Color(.65f, .12f, .08f));
            ManagerOperatorPanelFocus.Bind(m_Launcher);
            ManagerOperatorPanelFocus.Bind(m_Window);
        }

        private EyeFields BuildEye(float x, bool left)
        {
            var fields = new EyeFields();
            Text(m_Window.transform, left ? "LeftTitle" : "RightTitle", left ? "左眼" : "右眼", x, 586, 100, 32, 23);
            fields.EnabledLabel = MakeButton(m_Window.transform, left ? "LeftEnabled" : "RightEnabled", "", new Vector2(x + 110, 586),
                new Vector2(175, 32), () => { var eye = left ? m_Profile.Left : m_Profile.Right; eye.Enabled = !eye.Enabled; PopulateLabels(); }).GetComponentInChildren<TextMeshProUGUI>();
            fields.RegionLabel = MakeButton(m_Window.transform, left ? "LeftRegion" : "RightRegion", "", new Vector2(x + 303, 586),
                new Vector2(216, 32), () => { var eye = left ? m_Profile.Left : m_Profile.Right;
                    eye.Region = (VisionSimulationRegion)(((int)eye.Region + 1) % 3);
                    if (eye.Region == VisionSimulationRegion.FullField)
                    {
                        eye.FillStrength = eye.WarpDegrees = 0;
                        fields.Values[8].SetTextWithoutNotify("0"); fields.Values[9].SetTextWithoutNotify("0");
                        m_Message = (left ? "左眼" : "右眼") + "改为全视野：填补与扭曲已清零，尚未应用。";
                    }
                    PopulateLabels(); }).GetComponentInChildren<TextMeshProUGUI>();
            for (int i = 0; i < fields.Values.Length; ++i)
            {
                float y = 544 - i * 39;
                Text(m_Window.transform, (left ? "Left" : "Right") + "Label" + i, NumericNames[i], x, y, 375, 32, 20);
                fields.Values[i] = MakeInput(m_Window.transform, (left ? "Left" : "Right") + "Value" + i,
                    new Vector2(x + 385, y), new Vector2(134, 32));
            }
            return fields;
        }

        private void Populate()
        {
            m_Name.SetTextWithoutNotify(m_Profile.Name);
            m_MaxAge.SetTextWithoutNotify(m_Profile.MaxGazeAgeMs.ToString("0.###", CultureInfo.InvariantCulture));
            PopulateEye(m_Left, m_Profile.Left); PopulateEye(m_Right, m_Profile.Right); PopulateLabels();
        }

        private static void PopulateEye(EyeFields fields, VisionSimulationEye eye)
        {
            float[] values = { eye.RadiusDegrees, eye.FeatherDegrees, eye.CenterYawDegrees, eye.CenterPitchDegrees,
                eye.BlurDegrees, eye.LowFrequencyLoss, eye.MidFrequencyLoss, eye.HighFrequencyLoss, eye.FillStrength, eye.WarpDegrees };
            for (int i = 0; i < values.Length; ++i) fields.Values[i].SetTextWithoutNotify(values[i].ToString("0.###", CultureInfo.InvariantCulture));
        }

        private void PopulateLabels()
        {
            SetText(m_FollowLabel, m_Profile.FollowGaze ? "区域中心：跟随眼动" : "区域中心：固定视野角度");
            SetText(m_QualityLabel, m_Profile.Quality == VisionSimulationQuality.Economy ? "固定档位：Economy" : "固定档位：Balanced");
            SetText(m_Left.EnabledLabel, m_Profile.Left.Enabled ? "左眼效果：开" : "左眼效果：关");
            SetText(m_Right.EnabledLabel, m_Profile.Right.Enabled ? "右眼效果：开" : "右眼效果：关");
            SetText(m_Left.RegionLabel, "区域：" + Region(m_Profile.Left.Region));
            SetText(m_Right.RegionLabel, "区域：" + Region(m_Profile.Right.Region));
        }

        private static string Region(VisionSimulationRegion region)
        { return region == VisionSimulationRegion.FullField ? "全视野" : region == VisionSimulationRegion.Central ? "中心" : "周边"; }

        private bool ReadProfile(out VisionSimulationProfile profile)
        {
            profile = VisionSimulationProtocol.Clone(m_Profile);
            profile.Name = m_Name.text.Trim();
            if (!Number(m_MaxAge.text, out profile.MaxGazeAgeMs) || !ReadEye(m_Left, profile.Left) || !ReadEye(m_Right, profile.Right))
            { m_Message = "参数必须为有限数字，请检查左右眼输入。"; return false; }
            // Selecting Normal sets all strengths to zero; Apply then requests a confirmed Off configuration.
            profile.Enabled = profile.Left.HasEffect || profile.Right.HasEffect;
            if (!VisionSimulationProtocol.TryValidate(profile, out string reason)) { m_Message = reason; return false; }
            return true;
        }

        private static bool ReadEye(EyeFields fields, VisionSimulationEye eye)
        {
            var v = new float[10];
            for (int i = 0; i < v.Length; ++i) if (!Number(fields.Values[i].text, out v[i])) return false;
            eye.RadiusDegrees = v[0]; eye.FeatherDegrees = v[1]; eye.CenterYawDegrees = v[2]; eye.CenterPitchDegrees = v[3];
            eye.BlurDegrees = v[4]; eye.LowFrequencyLoss = v[5]; eye.MidFrequencyLoss = v[6]; eye.HighFrequencyLoss = v[7];
            eye.FillStrength = v[8]; eye.WarpDegrees = v[9]; return true;
        }

        private static bool Number(string text, out float value)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private void Apply()
        {
            if (QuestSystemEyeCalibrationGate.IsBusy)
            {
                m_Message = "请先完成并退出系统眼动校准。";
                Refresh();
                return;
            }
            try
            {
                if (!ReadProfile(out var profile)) { Refresh(); return; }
                string directory = m_ResolveDirectory?.Invoke();
                var manager = VisionSimulationManager.EnsureInstance();
                m_Message = manager.Apply(profile, directory) ? "" : manager.DisplayMessage;
                m_Profile = profile;
            }
            catch (Exception e) { m_Message = "无法应用：" + e.Message; }
            Refresh();
        }

        private void Stop()
        {
            VisionSimulationManager.Instance?.Stop();
            m_Message = "";
            Refresh();
        }

        private void Import()
        {
            if (m_FileDialogOpen) return;
            try
            {
                m_FileDialogOpen = true;
                int generation = m_OpenGeneration;
                // Native asynchronous dialogs keep PC recording/network/heartbeat updates running.
                // The callback may run off-thread; all Unity objects are touched on Update only.
                FileBrowser.Instance.OpenFilesAsync(paths => m_FileResults.Enqueue(() =>
                {
                    if (generation != m_OpenGeneration || !m_Open) return;
                    m_FileDialogOpen = false;
                    string path = paths != null && paths.Length > 0 ? paths[0] : null;
                    if (!string.IsNullOrEmpty(path)) ImportPath(path);
                    Refresh();
                }), "导入视觉模拟配置", JsonDirectory(), "", false, "json");
            }
            catch (Exception e) { m_FileDialogOpen = false; m_Message = "无法导入：" + e.Message; }
            Refresh();
        }

        private void ImportPath(string path)
        {
            try
            {
                if (new FileInfo(path).Length > VisionSimulationProtocol.MaximumJsonLength * 4)
                { m_Message = "配置文件过大。"; return; }
                if (!VisionSimulationProtocol.TryParse(File.ReadAllText(path), out var imported, out string reason))
                { m_Message = reason; return; }
                m_Profile = imported; m_LastJsonDirectory = Path.GetDirectoryName(path); Populate();
                m_Message = "配置已导入编辑区；未自动启用，请检查后点击应用。";
            }
            catch (Exception e) { m_Message = "无法导入：" + e.Message; }
        }

        private void Export()
        {
            if (m_FileDialogOpen) return;
            try
            {
                if (!ReadProfile(out var profile)) { Refresh(); return; }
                string json = JsonUtility.ToJson(profile, true);
                int generation = m_OpenGeneration;
                m_FileDialogOpen = true;
                FileBrowser.Instance.SaveFileAsync(path => m_FileResults.Enqueue(() =>
                {
                    if (generation != m_OpenGeneration || !m_Open) return;
                    m_FileDialogOpen = false;
                    if (!string.IsNullOrEmpty(path))
                    {
                        try
                        {
                            File.WriteAllText(path, json, new System.Text.UTF8Encoding(false));
                            m_LastJsonDirectory = Path.GetDirectoryName(path); m_Message = "配置已导出；Quest状态未改变。";
                        }
                        catch (Exception e) { m_Message = "无法导出：" + e.Message; }
                    }
                    Refresh();
                }), "导出视觉模拟配置", JsonDirectory(), "vision-profile.json", "json");
            }
            catch (Exception e) { m_FileDialogOpen = false; m_Message = "无法导出：" + e.Message; }
            Refresh();
        }

        private string JsonDirectory()
        { return Directory.Exists(m_LastJsonDirectory) ? m_LastJsonDirectory : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); }

        private void Refresh()
        {
            if (m_WindowRect == null) return;
            var parent = transform as RectTransform;
            float width = parent != null && parent.rect.width > 0 ? parent.rect.width : 1920;
            float height = parent != null && parent.rect.height > 0 ? parent.rect.height : 1080;
            m_WindowRect.localScale = Vector3.one * Mathf.Min(1, Mathf.Max(.1f, (width - 40) / 1120), Mathf.Max(.1f, (height - 50) / 850));
            m_LauncherRect.localScale = Vector3.one * Mathf.Min(1, Mathf.Max(.1f, (width - 68) / 560));
            var manager = VisionSimulationManager.Instance;
            bool blocked = QuestSystemEyeCalibrationGate.IsBusy ||
                (EyeMotionCalibrationManager.Instance != null && EyeMotionCalibrationManager.Instance.IsRunning) ||
                (EyeTrackingValidationManager.Instance != null && EyeTrackingValidationManager.Instance.IsRunning);
            m_Apply.interactable = !blocked && (manager == null || !manager.IsPending);
            m_Import.interactable = m_Export.interactable = !m_FileDialogOpen;
            string text = manager != null ? manager.DisplayMessage : "尚未应用。选择预设或编辑双眼参数，再点击应用。";
            string compact = manager != null && manager.IsPending ? "等待 Quest 确认；请求状态不代表实际显示。" : "尚无 Quest 显示回执。";
            Color statusColor = Color.white;
            if (manager != null && manager.HasStatus)
            {
                VisionSimulationStatus s = manager.Status;
                double statusAgeMs = UDPClockSync.GetLocalUnixTimeMsD() - manager.LastStatusPcUnixMs;
                bool fresh = statusAgeMs >= 0 && statusAgeMs < VisionSimulationProtocol.HeartbeatTimeoutSeconds * 1000;
                string confirmation = manager.IsPending ? "上次确认（等待新回执）：" : manager.IsActive && fresh ? "Quest确认：" : "最后确认（非实时）：";
                string state = s.Rendering ? "正在渲染" : s.Suspended ? "已暂停" : s.Enabled ? "已启用，等待有效渲染" : "已关闭";
                VisionSimulationPerformanceWarning warning = VisionSimulationBudgetGuard.ClassifyWarning(s.Fps, s.GpuFrameMs);
                string performance = warning == VisionSimulationPerformanceWarning.Severe ? "严重性能告警：建议立即关闭" :
                    warning == VisionSimulationPerformanceWarning.High ? "性能告警：请评估是否关闭" :
                    s.Fps <= 0 || float.IsNaN(s.Fps) || float.IsInfinity(s.Fps) ? "帧率不可用，请观察受试者状态" : "未达性能告警阈值";
                if (warning != VisionSimulationPerformanceWarning.None)
                    statusColor = warning == VisionSimulationPerformanceWarning.Severe ? new Color(1, .35f, .25f) : new Color(1, .8f, .3f);
                text += "\n" + confirmation + state
                    + " · FPS " + Metric(s.Fps, "0.0") + " · GPU " + Metric(s.GpuFrameMs, "0.00") + " ms"
                    + " · 左眼 " + (s.LeftRendering ? "渲染" : "旁路") + " · 右眼 " + (s.RightRendering ? "渲染" : "旁路")
                    + "\n" + performance + "（不自动降档/停用） · " + s.EffectiveQuality
                    + " · 绘制 " + s.RenderPassCount + " 次/眼 · 输出 " + s.RenderWidth + " × " + s.RenderHeight;
                string compactConfirmation = manager.IsPending ? "旧回执（待新确认）：" : manager.IsActive && fresh ? "Quest：" : "历史（非实时）：";
                string compactWarning = warning == VisionSimulationPerformanceWarning.Severe ? "严重告警 · 请关闭" :
                    warning == VisionSimulationPerformanceWarning.High ? "性能告警 · 请留意" : "不自动降档/停用";
                compact = compactConfirmation + state + " · 左" + (s.LeftRendering ? "渲染" : "旁路") + "/右" + (s.RightRendering ? "渲染" : "旁路")
                    + "\nFPS " + Metric(s.Fps, "0.0") + " · GPU " + Metric(s.GpuFrameMs, "0.00") + " ms · " + compactWarning;
            }
            if (blocked) text += "\n标定/13点评估进行中：禁止应用视觉模拟。";
            // Operator input/import errors must remain visible even when a long Quest diagnostic is truncated.
            if (!string.IsNullOrEmpty(m_Message)) text = "操作提示：" + m_Message + "\n" + text;
            SetText(m_Status, text);
            SetText(m_CompactStatus, compact);
            m_Status.color = m_CompactStatus.color = statusColor;
        }

        private static string Metric(float value, string format)
        { return value > 0 && !float.IsNaN(value) && !float.IsInfinity(value) ? value.ToString(format, CultureInfo.InvariantCulture) : "不可用"; }

        private GameObject NewObject(Transform parent, string name, params Type[] types)
        {
            var child = new GameObject(name, typeof(RectTransform));
            child.layer = gameObject.layer; child.transform.SetParent(parent, false);
            foreach (Type type in types) child.AddComponent(type);
            return child;
        }

        private TMP_InputField MakeInput(Transform parent, string name, Vector2 position, Vector2 size, bool numeric = true)
        {
            var child = NewObject(parent, name, typeof(Image), typeof(TMP_InputField));
            Rect((RectTransform)child.transform, position, size);
            var background = child.GetComponent<Image>(); background.color = new Color(.035f, .11f, .17f);
            var viewport = NewObject(child.transform, "Viewport", typeof(RectMask2D));
            Rect((RectTransform)viewport.transform, new Vector2(6, 2), size - new Vector2(12, 4));
            var label = Text(viewport.transform, "Value", "", 0, 0, size.x - 12, size.y - 4, 20);
            label.enableWordWrapping = false;
            var input = child.GetComponent<TMP_InputField>();
            input.targetGraphic = background; input.textViewport = (RectTransform)viewport.transform; input.textComponent = label;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.characterLimit = numeric ? 12 : 80;
            input.contentType = numeric ? TMP_InputField.ContentType.DecimalNumber : TMP_InputField.ContentType.Standard;
            input.caretColor = Color.white; input.customCaretColor = true;
            return input;
        }

        private Button MakeButton(Transform parent, string name, string label, Vector2 position, Vector2 size, Action action, Color? color = null)
        {
            var child = NewObject(parent, name, typeof(Image), typeof(Button));
            Rect((RectTransform)child.transform, position, size);
            var graphic = child.GetComponent<Image>(); graphic.color = color ?? new Color(.055f, .27f, .36f);
            var button = child.GetComponent<Button>(); button.targetGraphic = graphic;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() => action());
            Text(child.transform, "Text", label, 4, 1, size.x - 8, size.y - 2, 20).alignment = TextAlignmentOptions.Center;
            return button;
        }

        private TextMeshProUGUI Text(Transform parent, string name, string text, float x, float y, float w, float h, float fontSize)
        {
            var child = NewObject(parent, name, typeof(TextMeshProUGUI));
            Rect((RectTransform)child.transform, new Vector2(x, y), new Vector2(w, h));
            var label = child.GetComponent<TextMeshProUGUI>();
            if (m_Font != null) label.font = m_Font;
            label.text = text; label.fontSize = fontSize; label.color = Color.white;
            label.alignment = TextAlignmentOptions.MidlineLeft; label.raycastTarget = false;
            return label;
        }

        private static void Rect(RectTransform rect, Vector2 position, Vector2 size)
        { rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero; rect.anchoredPosition = position; rect.sizeDelta = size; }
        private static void SetText(TMP_Text label, string text) { if (label != null && label.text != text) label.text = text; }
#endif
    }
}
