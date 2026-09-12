using System;
using System.IO;
using System.Linq;
using System.Reflection;
using GameMain;
using Mirror;
using UnityEngine;

internal static class Program
{
    private static int checks;
    private static string root;
    private static void Check(bool value, string message)
    { if (!value) throw new Exception(message); checks++; }
    private static void Invoke(object target, string method) => target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, null);
    private static VisionSimulationManager Setup(out NetworkConnectionToClient quest)
    {
        NetworkServer.Reset(); Time.realtimeSinceStartupAsDouble = 0; UDPClockSync.Ready = true;
        EyeMotionCalibrationManager.Instance = null; EyeTrackingValidationManager.Instance = null;
        quest = new NetworkConnectionToClient { connectionId = 1, isReady = true };
        NetworkServer.connections.Add(1, quest);
        return new VisionSimulationManager();
    }
    private static VisionSimulationControl Last(NetworkConnectionToClient quest) => (VisionSimulationControl)quest.Sent.Last();
    private static VisionSimulationStatus Ack(VisionSimulationControl control, bool enabled = true, bool rendering = false) =>
        new VisionSimulationStatus { Version = VisionSimulationProtocol.Version, Session = control.Session,
            Revision = control.Revision, Accepted = true, Enabled = enabled, Rendering = rendering,
            ProfileHash = string.IsNullOrEmpty(control.ProfileJson) ? "last-profile" :
                VisionSimulationProtocol.Hash(JsonUtility.FromJson<VisionSimulationProfile>(control.ProfileJson)), Reason = "confirmed" };
    private static void Tick(VisionSimulationManager manager, double time) { Time.realtimeSinceStartupAsDouble = time; Invoke(manager, "Update"); }
    private static VisionSimulationProfile Blur() => VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.DiffuseBlur);

    private static void Main()
    {
        root = Path.Combine(Path.GetTempPath(), "VisionSimulationManagerSmoke", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var manager = Setup(out var quest);
        var profile = Blur();
        Check(manager.Apply(profile, root), "Apply sends valid reviewed profile");
        var apply = Last(quest); string folder = manager.OutputPath;
        Check(manager.IsPending && !manager.IsActive, "Pending is not actual activation");
        Check(apply.Command == VisionSimulationCommand.Apply && apply.Revision == 1 && apply.Session != 0, "First monotonic command");
        profile.Left.BlurDegrees = 2.9f;
        var frozen = JsonUtility.FromJson<VisionSimulationProfile>(File.ReadAllText(Path.Combine(folder, "profile_000001.json")));
        Check(Math.Abs(frozen.Left.BlurDegrees - .7f) < .001, "UI edits cannot mutate frozen file");
        NetworkServer.Deliver(quest, Ack(apply));
        Check(manager.IsActive && !manager.IsPending && !manager.Status.Rendering, "Baseline/gaze suspension with no render is a valid ack");
        Tick(manager, 1.05);
        Check(Last(quest).Command == VisionSimulationCommand.Heartbeat && Last(quest).Revision == apply.Revision, "Only heartbeat while active");
        Check(quest.Sent.Count(x => ((VisionSimulationControl)x).Command == VisionSimulationCommand.Apply) == 1, "Never resend old enable configuration");
        Check(manager.Apply(Blur(), root), "Operator may apply a reviewed revision");
        var second = Last(quest);
        Check(second.Session == apply.Session && second.Revision == 2 && manager.OutputPath == folder, "Revisions share frozen session folder");
        NetworkServer.Deliver(quest, Ack(apply));
        Check(manager.IsPending, "Old ack cannot confirm a newer revision");
        NetworkServer.Deliver(quest, Ack(second, true, true));
        Check(!manager.IsPending && manager.Status.Rendering, "Current exact hash ack activates");
        manager.Stop(); var stop = Last(quest);
        Check(stop.Command == VisionSimulationCommand.Stop && stop.Revision == 3 && manager.IsPending && !manager.IsActive, "Stop uses a newer revision");
        NetworkServer.Deliver(quest, Ack(second));
        Check(manager.IsPending, "Late apply ack cannot undo Stop");
        NetworkServer.Deliver(quest, Ack(stop, false));
        Check(!manager.IsPending && !manager.IsActive && !manager.Status.Enabled, "Stop confirmed without requiring an empty-profile hash");
        Check(File.ReadAllLines(Path.Combine(folder, "events.jsonl")).Length >= 6, "Apply/actual status/stop events persisted");

        manager = Setup(out quest); Check(manager.Apply(Blur(), root), "Hash test setup"); apply = Last(quest);
        var wrongHash = Ack(apply); wrongHash.ProfileHash = "wrong"; NetworkServer.Deliver(quest, wrongHash);
        Check(!manager.IsPending && !manager.IsActive && Last(quest).Command == VisionSimulationCommand.Stop, "Wrong configuration hash fails closed");

        manager = Setup(out quest); Check(manager.Apply(Blur(), root), "Timeout setup");
        Tick(manager, 5.1);
        Check(!manager.IsPending && !manager.IsActive && Last(quest).Command == VisionSimulationCommand.Stop, "Unacknowledged apply times out");
        int count = quest.Sent.Count; Tick(manager, 12);
        Check(quest.Sent.Count == count, "Timeout stops all enable/heartbeat retries");

        manager = Setup(out quest); Check(manager.Apply(Blur(), root), "Connection setup");
        NetworkServer.Deliver(quest, Ack(Last(quest))); NetworkServer.connections[1] = new NetworkConnectionToClient { connectionId = 1, isReady = true };
        Tick(manager, 1.1);
        Check(!manager.IsActive && !manager.IsPending, "Reused connection ID is not the same Quest session");

        manager = Setup(out quest); Check(manager.Apply(Blur(), root), "Multi-client setup");
        NetworkServer.Deliver(quest, Ack(Last(quest)));
        NetworkServer.connections.Add(2, new NetworkConnectionToClient { connectionId = 2, isReady = true });
        Tick(manager, .2);
        Check(!manager.IsActive, "Multiple remote clients invalidate exclusive control");

        manager = Setup(out quest); EyeTrackingValidationManager.Instance = new EyeTrackingValidationManager { IsRunning = true };
        Check(!manager.Apply(Blur(), root) && quest.Sent.Count == 0, "13-point calibration rejects effects before sending");
        EyeTrackingValidationManager.Instance = null;
        var invalid = Blur(); invalid.Left.BlurDegrees = float.NaN;
        Check(!manager.Apply(invalid, root) && quest.Sent.Count == 0, "Non-finite parameters are not sent");

        manager = Setup(out quest); var normal = VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.Normal);
        Check(manager.Apply(normal, root), "Explicit Normal is still a logged control");
        NetworkServer.Deliver(quest, Ack(Last(quest), false));
        Check(!manager.IsActive && !manager.IsPending && manager.HasStatus, "Normal obtains a confirmed Off state");
        manager = Setup(out quest); Invoke(manager, "Awake");
        Check(manager.Apply(Blur(), root), "Component disable setup"); apply = Last(quest);
        Invoke(manager, "OnDisable");
        Check(!manager.IsPending && !manager.IsActive && Last(quest).Command == VisionSimulationCommand.Stop, "Disabled component cannot retain a pending timeout");
        NetworkServer.Deliver(quest, Ack(apply));
        Check(!manager.HasStatus && !manager.IsActive, "Disabled manager unregisters its status handler");
        Invoke(manager, "OnDestroy");
        Console.WriteLine("PASS " + checks + " lifecycle checks; logs: " + root);
    }
}
