using System;
using System.Collections.Generic;
using GameLogic;
using UnityEngine;

internal static partial class Program
{
    private static void CalibrationHookCopiesEachScientificFrameIncludingInvalid()
    {
        Time.frameCount = 850;
        var sender = ScientificSender(new Transform());
        InstallEyes(Vector3.zero, Quaternion.identity, new Vector3(0.06f, 0f, 0f), Quaternion.identity, 0.9f, 0.9f);
        Physics.TestRaycast = Miss;
        var samples = new List<EyeGeometrySample>();
        Action<GazeDataSender, EyeGeometrySample, OVRCameraRig> handler = (source, sample, rig) =>
        {
            Check(ReferenceEquals(sender, source), "Hook identifies the actual SDK reader");
            Check(ReferenceEquals(sender.ScientificRig, rig), "Hook carries the exact bound rig");
            samples.Add(sample);
        };
        GazeDataSender.ScientificSampleCaptured += handler;
        try
        {
            sender.UpdateGazePosition(null, null, null);
            Invoke(sender, "LateUpdate");
            Equal(1, samples.Count, "Update and LateUpdate cannot emit the same scientific frame twice");
            Equal(1, OVRPlugin.EyeStateCalls, "Optional hook does not introduce an eye SDK read");
            var first = samples[0];
            Time.frameCount++;
            Invoke(sender, "LateUpdate");
            Equal(2, samples.Count, "No-hit fallback also reaches calibration");
            Equal((byte)1, samples[1].Phase, "Fallback phase retained in hook");
            Time.frameCount++;
            OVRPlugin.TestEyeState = (OVRPlugin.Step step, int frame, ref OVRPlugin.EyeGazesState state) => false;
            Invoke(sender, "LateUpdate");
            Equal(3, samples.Count, "Failed SDK read remains a calibration observation");
            Check(!samples[2].Has(EyeGeometryFlags.SdkRead), "Failure does not fabricate valid eyes");
            Equal(first.Sequence + 2, samples[2].Sequence, "Application sequence remains contiguous");
            Equal(850, first.Frame, "Saved hook sample is not overwritten by later frames");
        }
        finally { GazeDataSender.ScientificSampleCaptured -= handler; }
        Time.frameCount++;
        Invoke(sender, "LateUpdate");
        Equal(3, samples.Count, "Unsubscribe leaves no stale callback");
    }
}
