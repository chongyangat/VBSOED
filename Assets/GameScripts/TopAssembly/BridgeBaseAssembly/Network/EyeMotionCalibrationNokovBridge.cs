using System;
using System.Threading;
using GameMain;
using Nokov.SDK;
using UnityEngine;

namespace VBSOED
{
    /// <summary>
    /// Assembly-CSharp bridge: consumes callback-scoped application frames without
    /// changing StreamingClient's latest-state path. Never retains borrowed buffers.
    /// </summary>
    public sealed class EyeMotionCalibrationNokovBridge : MonoBehaviour
    {
#if MANAGER_SERVER
        private sealed class Conversion
        {
            public readonly bool Valid;
            public readonly byte UpAxis;
            public readonly byte LengthUnit;
            public Conversion(bool valid, byte upAxis = 0, byte lengthUnit = 0)
            { Valid = valid; UpAxis = upAxis; LengthUnit = lengthUnit; }
        }
        private static EyeMotionCalibrationNokovBridge s_Instance;
        private Conversion m_Conversion = new Conversion(false);
        private bool m_WasRecording;
        private float m_NextResolveTime;
        private string m_CallbackError;
        private bool m_ErrorReported;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (s_Instance != null) return;
            s_Instance = FindObjectOfType<EyeMotionCalibrationNokovBridge>(true);
            if (s_Instance != null) return;
            var host = new GameObject("[PC] Eye Motion Calibration NOKOV Bridge");
            DontDestroyOnLoad(host);
            s_Instance = host.AddComponent<EyeMotionCalibrationNokovBridge>();
        }

        private void OnEnable() => NokovSDKClient.NativeFrameReceived += OnNativeFrame;
        private void OnDisable()
        {
            NokovSDKClient.NativeFrameReceived -= OnNativeFrame;
            Volatile.Write(ref m_Conversion, new Conversion(false));
        }
        private void OnDestroy() { if (s_Instance == this) s_Instance = null; }

        private void Update()
        {
            bool recording = EyeMotionCalibrationNokovCapture.HasSubscribers;
            if (recording && (!m_WasRecording || Time.unscaledTime >= m_NextResolveTime))
            {
                m_NextResolveTime = Time.unscaledTime + 1f;
                // Native events are global and provide no reliable source client
                // identity. Convert only when exactly one active client config is
                // available; otherwise raw SDK coordinates remain fully recorded.
                StreamingClient onlyClient = null;
                int activeCount = 0;
                foreach (StreamingClient client in FindObjectsOfType<StreamingClient>(true))
                {
                    if (!client.isActiveAndEnabled) continue;
                    onlyClient = client;
                    activeCount++;
                }
                bool valid = activeCount == 1 && (byte)onlyClient.UpAxis <= 1 && (byte)onlyClient.LenthUnit <= 2;
                Volatile.Write(ref m_Conversion, valid
                    ? new Conversion(true, (byte)onlyClient.UpAxis, (byte)onlyClient.LenthUnit)
                    : new Conversion(false));
            }
            else if (!recording && m_WasRecording) Volatile.Write(ref m_Conversion, new Conversion(false));
            if (!recording) m_ErrorReported = false;
            string error = Interlocked.Exchange(ref m_CallbackError, null);
            if (error != null && !m_ErrorReported)
            {
                m_ErrorReported = true;
                Debug.LogWarning("EyeMotionCalibration NOKOV callback failed; native frames may be missing: " + error);
            }
            m_WasRecording = recording;
        }

        private void OnNativeFrame(object sender, NokovSDKClient.NativeFrameReceivedEventArgs args)
        {
            // Most application time costs only this branch. No native marshaling
            // or queue work occurs outside an independent calibration session.
            var publish = EyeMotionCalibrationNokovCapture.SnapshotSubscribers();
            if (publish == null) return;
            try
            {
                double received = UDPClockSync.GetLocalUnixTimeMsD();
#if UNITY_ANDROID && !UNITY_EDITOR
                var frame = args.MarshaledFrame;
#else
                var frame = args.ApplicationFrame;
#endif
                Conversion conversion = Volatile.Read(ref m_Conversion);
                if (frame.RigidBodies == null) return;
                int count = Math.Min(frame.RigidBodyCount, frame.RigidBodies.Length);
                for (int i = 0; i < count; i++)
                {
                    var body = frame.RigidBodies[i];
                    var sample = new EyeMotionCalibrationNokovSample
                    {
                        RigidBodyId = body.Id,
                        Frame = frame.FrameNumber,
                        Tracked = (body.Params & 1) != 0,
                        // SDK XML defines Timestamp as FrameGroup Unix ms and
                        // FLatency as host capture-to-send delta (units unspecified).
                        SdkTimestamp = frame.Timestamp,
                        SdkLatency = frame.FLatency,
                        PcCallbackUnixMs = received,
                        SdkPosition = new Vector3(body.X, body.Y, body.Z),
                        SdkRotation = new Quaternion(body.QX, body.QY, body.QZ, body.QW),
                        ConvertedValid = conversion.Valid && Finite(body.X) && Finite(body.Y) && Finite(body.Z)
                            && Finite(body.QX) && Finite(body.QY) && Finite(body.QZ) && Finite(body.QW),
                        UpAxis = conversion.UpAxis,
                        LengthUnit = conversion.LengthUnit
                    };
                    if (sample.ConvertedValid)
                    {
                        // Numeric equivalent of StreamingClient conversion; no
                        // Unity object/component is accessed on this native thread.
                        float divisor = conversion.LengthUnit == 0 ? 1000f : conversion.LengthUnit == 1 ? 100f : 1f;
                        sample.UnityPosition = conversion.UpAxis == 0
                            ? new Vector3(-body.X / divisor, body.Y / divisor, body.Z / divisor)
                            : new Vector3(-body.Y / divisor, body.Z / divisor, body.X / divisor);
                        sample.UnityRotation = conversion.UpAxis == 0
                            ? new Quaternion(-body.QX, body.QY, body.QZ, -body.QW)
                            : new Quaternion(-body.QY, body.QZ, body.QX, -body.QW);
                    }
                    publish(sample);
                }
            }
            catch (Exception exception)
            {
                // Never let a recorder failure abort the SDK's other subscribers.
                // Surface at most one warning per recording on the Unity thread.
                Interlocked.CompareExchange(ref m_CallbackError, exception.Message, null);
            }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
#endif
    }
}
