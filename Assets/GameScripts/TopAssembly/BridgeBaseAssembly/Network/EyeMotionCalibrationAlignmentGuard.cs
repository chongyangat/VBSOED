using GameMain;
using UnityEngine;
using VBSOED;

/// <summary>Assembly-CSharp adapter. Freeze the correction loop, never move the rig to disable it.</summary>
public sealed class EyeMotionCalibrationAlignmentGuard : MonoBehaviour
{
    private MocapQuestSpatialAlignment[] m_Alignments;
    private bool[] m_PreviousEnabled;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
#if !MANAGER_SERVER
        var host = new GameObject("[Quest] Eye Motion Calibration Alignment Guard");
        DontDestroyOnLoad(host);
        host.AddComponent<EyeMotionCalibrationAlignmentGuard>();
#endif
    }

    private void OnEnable()
    {
        QuestEyeMotionCalibration.PreflightCheck += CheckStart;
        QuestEyeMotionCalibration.RunningChanged += OnRunningChanged;
        QuestEyeTrackingValidation.PreflightCheck += CheckStart;
        QuestEyeTrackingValidation.RunningChanged += OnRunningChanged;
    }

    private string CheckStart()
    {
        foreach (var protocol in FindObjectsOfType<MocapQuestPreCalibrationProtocol>())
        {
            var state = protocol.State;
            if (state != MocapQuestPreCalibrationProtocol.ProtocolState.Idle &&
                state != MocapQuestPreCalibrationProtocol.ProtocolState.Completed &&
                state != MocapQuestPreCalibrationProtocol.ProtocolState.Failed &&
                state != MocapQuestPreCalibrationProtocol.ProtocolState.Cancelled)
                return "Finish/cancel the existing spatial pre-calibration first.";
        }
        return null;
    }

    private void OnRunningChanged(bool running)
    {
        if (!running) { Restore(); return; }
        m_Alignments = FindObjectsOfType<MocapQuestSpatialAlignment>(true);
        m_PreviousEnabled = new bool[m_Alignments.Length];
        for (int i = 0; i < m_Alignments.Length; i++)
        {
            m_PreviousEnabled[i] = m_Alignments[i].enabled;
            // DisableAlignment can restore an old transform. Disabling only this
            // component pauses LateUpdate without changing calibration or origin.
            m_Alignments[i].enabled = false;
        }
    }

    private void Restore()
    {
        if (m_Alignments == null) return;
        for (int i = 0; i < m_Alignments.Length; i++)
            if (m_Alignments[i] != null) m_Alignments[i].enabled = m_PreviousEnabled[i];
        m_Alignments = null; m_PreviousEnabled = null;
    }

    private void OnDisable()
    {
        QuestEyeMotionCalibration.PreflightCheck -= CheckStart;
        QuestEyeMotionCalibration.RunningChanged -= OnRunningChanged;
        QuestEyeTrackingValidation.PreflightCheck -= CheckStart;
        QuestEyeTrackingValidation.RunningChanged -= OnRunningChanged;
        Restore();
    }
}
