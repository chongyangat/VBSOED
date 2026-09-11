using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace GameMain
{
    /// <summary>Participant-only black-field validation view. Never renders measured gaze feedback.</summary>
    public sealed class EyeTrackingValidationView : MonoBehaviour
    {
        private GameObject m_Instructions;
        private RectTransform m_Target;
        private TextMeshProUGUI m_Countdown;
        private bool m_Chinese;
        private int m_Seconds = -1;
        private const string ChineseGlyphs = "。不个估位保停先共准出到前动十即取右后和备头如始字它完将尚左己并开成持按换无显有未标校止段每注消点现白的目直眼秒移稳立站系线统续置自色若落视评请踪轮追适部阶需中小心圆环臂粗要盯或，：";

        public static EyeTrackingValidationView Create(Transform parent, Vector3 referencePosition,
            Quaternion referenceRotation, float distanceMeters)
        {
            if (!EyeTrackingValidationProtocol.IsSupportedDistance(distanceMeters))
                throw new ArgumentOutOfRangeException(nameof(distanceMeters));
            var root = new GameObject("13 Point Eye Tracking Validation");
            root.transform.SetParent(parent, false);
            try
            {
                var view = root.AddComponent<EyeTrackingValidationView>();
                view.Build(referencePosition, referenceRotation, distanceMeters);
                return view;
            }
            catch { root.SetActive(false); Destroy(root); throw; }
        }

        public void ShowPresentation(EyeTrackingValidationStage stage, Vector3 targetPosition,
            Quaternion targetRotation, double preparationRemaining)
        {
            bool visible = EyeTrackingValidationProtocol.IsTargetVisible(stage);
            m_Instructions.SetActive(stage == EyeTrackingValidationStage.Preparing);
            m_Target.gameObject.SetActive(visible);
            if (visible) m_Target.SetPositionAndRotation(targetPosition, targetRotation);
            if (stage != EyeTrackingValidationStage.Preparing) return;
            int seconds = (int)Math.Ceiling(Math.Max(0, preparationRemaining));
            if (seconds == m_Seconds) return;
            m_Seconds = seconds;
            m_Countdown.text = m_Chinese ? seconds + " 秒后开始  |  B / Y 取消" : "Begins in " + seconds + " s  |  B / Y to cancel";
        }

        public void Close()
        {
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        private void Build(Vector3 referencePosition, Quaternion referenceRotation, float distance)
        {
            TMP_FontAsset font = ResolveFont();
            m_Chinese = SupportsChinese(font);
            var instruction = MakeCanvas("Instructions", new Vector2(1000f, 680f));
            m_Instructions = instruction.gameObject;
            instruction.SetPositionAndRotation(referencePosition + referenceRotation * Vector3.forward * distance, referenceRotation);
            instruction.localScale = Vector3.one * (0.001f * distance);
            MakeImage(instruction, "Background", Vector2.zero, instruction.sizeDelta, Color.black);
            MakeText(instruction, "Title", m_Chinese ? "眼动追踪评估" : "13 POINT EYE TRACKING VALIDATION",
                new Vector2(0, 265), new Vector2(960, 60), 37, font);
            string instructions = m_Chinese
                ? "开始前请先完成头显系统眼动校准。\n若尚未校准，请按 B / Y 取消。\n\n站稳，保持头部不动。\n注视十字中心的白色小点，直到它换位置。\n不要盯粗臂或圆环，无需追自己的眼动落点。\n每个目标出现 5 秒。\n如有不适，立即按 B / Y 停止。"
                : "Complete the headset's system eye calibration first.\nIf not yet calibrated, press B / Y to cancel.\n\nStand still and keep your head still.\nFixate the small white CENTRAL DOT until it moves.\nDo not look at the thick arms or ring.\nEach target lasts 5 seconds.\nPress B / Y to stop if uncomfortable.";
            MakeText(instruction, "InstructionsText", instructions, new Vector2(0, 0), new Vector2(970, 425), 32, font);
            m_Countdown = MakeText(instruction, "Countdown", "", new Vector2(0, -275), new Vector2(960, 55), 32, font);

            // The whole cross spans the requested visual angle at the ORIGINAL
            // reference eye. Head translation changes actual angle and is recorded.
            float diameter = 2f * distance * Mathf.Tan(EyeTrackingValidationProtocol.TargetDiameterDegrees * Mathf.Deg2Rad * 0.5f);
            m_Target = MakeCanvas("ValidationTarget", Vector2.one * diameter);
            var fixation = new GameObject("CrossRingDot", typeof(RectTransform), typeof(CanvasRenderer),
                typeof(EyeTrackingValidationTargetGraphic));
            fixation.transform.SetParent(m_Target, false);
            var fixationRect = (RectTransform)fixation.transform;
            fixationRect.anchorMin = fixationRect.anchorMax = fixationRect.pivot = new Vector2(0.5f, 0.5f);
            fixationRect.sizeDelta = Vector2.one * diameter;
            fixation.GetComponent<EyeTrackingValidationTargetGraphic>().Configure(distance);
            m_Target.gameObject.SetActive(false);
            ShowPresentation(EyeTrackingValidationStage.Preparing, default, Quaternion.identity,
                EyeTrackingValidationProtocol.PreparationSeconds);
        }

        private RectTransform MakeCanvas(string name, Vector2 size)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(Canvas));
            child.transform.SetParent(transform, false);
            var rect = (RectTransform)child.transform;
            rect.sizeDelta = size;
            var canvas = child.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 100;
            return rect;
        }

        private static Image MakeImage(Transform parent, string name, Vector2 position, Vector2 size, Color color)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            child.transform.SetParent(parent, false);
            var rect = (RectTransform)child.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position; rect.sizeDelta = size;
            var image = child.GetComponent<Image>();
            image.color = color; image.raycastTarget = false;
            return image;
        }

        private static TextMeshProUGUI MakeText(Transform parent, string name, string text,
            Vector2 position, Vector2 size, float fontSize, TMP_FontAsset font)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            child.transform.SetParent(parent, false);
            var rect = (RectTransform)child.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position; rect.sizeDelta = size;
            var label = child.GetComponent<TextMeshProUGUI>();
            if (font != null) label.font = font;
            label.text = text; label.fontSize = fontSize; label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center; label.enableWordWrapping = true; label.raycastTarget = false;
            return label;
        }

        private static TMP_FontAsset ResolveFont()
        {
            foreach (TMP_FontAsset candidate in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (SupportsChinese(candidate)) return candidate;
                if (candidate == null || candidate.atlasPopulationMode != AtlasPopulationMode.Dynamic ||
                    candidate.sourceFontFile == null || !candidate.sourceFontFile.HasCharacter('眼')) continue;
                try { candidate.TryAddCharacters(ChineseGlyphs); }
                catch (Exception e) { Debug.LogWarning("[EyeTrackingValidation] Font warmup failed: " + e.Message); }
                if (SupportsChinese(candidate)) return candidate;
            }
            return null;
        }

        private static bool SupportsChinese(TMP_FontAsset font)
        {
            if (font == null) return false;
            foreach (char character in ChineseGlyphs) if (!font.HasCharacter(character)) return false;
            return true;
        }
    }
}
