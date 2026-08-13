using System.Collections;
using UnityEngine;
public class VoiceRecorder : MonoBehaviour
{
    string device;

    /// <summary>
    /// 当前录制的音频片段
    /// </summary>
    public AudioClip RecordedClip { get; private set; }

    #region 控制

    public void StartRecording()
    {
        // 如果正在录制，则停止录制
        if (Microphone.IsRecording(null))
        {
            Microphone.End(device);
        }
        int maxRecordingTime = 60; // 最大录制时长
        int samplingRate = 44100; // 采样率（Hz）
        if (Microphone.devices.Length > 0)
        {
            device = Microphone.devices[0];
            RecordedClip = Microphone.Start(device, true, maxRecordingTime, samplingRate);
        }
        else
        {
            Debug.LogError("No microphone device found");
        }
    }

    public void StartRecordingWithPermission()
    {
        StartCoroutine(StartRecordingWithPermissionInner());
    }

    public void StopRecording()
    {
        // 开始录制
        Microphone.End(device);
    }

    #endregion

    #region U3D



    #endregion

    private IEnumerator StartRecordingWithPermissionInner()
    {
        if (!Microphone.IsRecording(null))
        {
            if (Microphone.devices.Length == 0)
            {
                Debug.LogError("No microphone detected!");
                yield break;
            }
            // 请求麦克风权限
            yield return Application.RequestUserAuthorization(UserAuthorization.Microphone);
            if (Application.HasUserAuthorization(UserAuthorization.Microphone))
            {
                // 进行录制操作
                StartRecording();
            }
            else
            {
                Debug.LogError("Microphone access denied!");
            }
        }
    }
}