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
        if (VisionSimulationManager.Instance != null) Invoke(VisionSimulationManager.Instance, "OnDestroy");
        NetworkServer.Reset(); Time.realtimeSinceStartupAsDouble = 0; UDPClockSync.Ready = true;
        EyeMotionCalibrationManager.Instance = null; EyeTrackingValidationManager.Instance = null;
        quest = new NetworkConnectionToClient { connectionId = 1, isReady = true };
        NetworkServer.connections.Add(1, quest);
        var manager = new VisionSimulationManager();
        Invoke(manager, "Awake");
        // Mirrors ASUNetworkRoomManager.OnStartServer, before any optional Apply.
        VisionSimulationManager.RegisterNetworkHandler();
        return manager;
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
        NetworkServer.Reset();
        int unrelatedMessages = 0;
        NetworkServer.ReplaceHandler<VisionSimulationControl>((_, __) => unrelatedMessages++);
        VisionSimulationManager.RegisterNetworkHandler();
        var preApplyQuest = new NetworkConnectionToClient { connectionId = 1, isReady = true };
        var startupStatus = new VisionSimulationStatus { Version = VisionSimulationProtocol.Version, Accepted = true };
        NetworkServer.Deliver(preApplyQuest, startupStatus);
        NetworkServer.Deliver(preApplyQuest, new VisionSimulationControl());
        Check(VisionSimulationManager.Instance == null && preApplyQuest.Sent.Count == 0 && unrelatedMessages == 1,
            "Server startup consumes unsolicited status without creating a manager or affecting another handler");
        NetworkServer.Reset(); // Mirror Shutdown clears all handlers; next server start reinstalls the safe receiver.
        Check(!NetworkServer.HasHandler<VisionSimulationStatus>(), "Shutdown model clears status handler");
        VisionSimulationManager.RegisterNetworkHandler();
        NetworkServer.Deliver(preApplyQuest, startupStatus);
        Check(NetworkServer.HasHandler<VisionSimulationStatus>() && VisionSimulationManager.Instance == null,
            "Restart receives status before Apply even while no optional manager exists");
        var manager = Setup(out var quest);
        NetworkServer.Deliver(quest, startupStatus);
        Check(!manager.HasStatus && !manager.IsPending && !manager.IsActive && manager.OutputPath == "",
            "Unsolicited pre-Apply status cannot activate control or create an experiment log");
        var profile = Blur();
        Check(manager.Apply(profile, root), "Apply sends valid reviewed profile");
        var apply = Last(quest); string folder = manager.OutputPath;
        Check(manager.IsPending && !manager.IsActive, "Pending is not actual activation");
        Check(apply.Command == VisionSimulationCommand.Apply && apply.Revision == 1 && apply.Session != 0, "First monotonic command");
        Check(apply.Version == 2 && apply.ProfileJson.Contains("\"PerformancePolicy\":\"ManualContinuous\""),
            "Apply explicitly transmits current manual policy");
        profile.Left.BlurDegrees = 2.9f;
        var frozen = JsonUtility.FromJson<VisionSimulationProfile>(File.ReadAllText(Path.Combine(folder, "profile_000001.json")));
        Check(Math.Abs(frozen.Left.BlurDegrees - .7f) < .001, "UI edits cannot mutate frozen file");
        Check(frozen.Version == 2 && frozen.PerformancePolicy == "ManualContinuous", "Frozen profile retains audited performance policy");
        NetworkServer.Deliver(quest, Ack(apply));
        Check(manager.IsActive && !manager.IsPending && !manager.Status.Rendering, "No-render acknowledgement remains distinct from actual rendering");
        Check(manager.DisplayMessage.Contains("尚未显示视觉效果"), "Accepted configuration without rendered frames is explicitly reported as not displayed");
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
        Check(File.ReadAllText(Path.Combine(folder, "events.jsonl")).Contains("ManualContinuous"), "Event log contains explicit manual policy for audit");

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
        var legacy = Blur(); legacy.Version = 1;
        Check(!manager.Apply(legacy, root) && quest.Sent.Count == 0, "Legacy version cannot silently select manual mode");
        var wrongPolicy = Blur(); wrongPolicy.PerformancePolicy = "AutomaticBudget";
        Check(!manager.Apply(wrongPolicy, root) && quest.Sent.Count == 0, "Unrecognized performance policy is not sent");

        manager = Setup(out quest); var normal = VisionSimulationProtocol.CreatePreset(VisionSimulationPreset.Normal);
        Check(manager.Apply(normal, root), "Explicit Normal is still a logged control");
        NetworkServer.Deliver(quest, Ack(Last(quest), false));
        Check(!manager.IsActive && !manager.IsPending && manager.HasStatus, "Normal obtains a confirmed Off state");
        manager = Setup(out quest);
        Check(manager.Apply(Blur(), root), "Component disable setup"); apply = Last(quest);
        manager.isActiveAndEnabled = false;
        Invoke(manager, "OnDisable");
        Check(!manager.IsPending && !manager.IsActive && Last(quest).Command == VisionSimulationCommand.Stop, "Disabled component cannot retain a pending timeout");
        Check(NetworkServer.HasHandler<VisionSimulationStatus>(), "Disabling optional manager keeps a safe transport receiver");
        NetworkServer.Deliver(quest, Ack(apply));
        Check(!manager.HasStatus && !manager.IsActive, "Disabled manager discards late status without a missing-handler disconnect");
        Invoke(manager, "OnDestroy");
        NetworkServer.Deliver(quest, Ack(apply));
        Check(VisionSimulationManager.Instance == null && NetworkServer.HasHandler<VisionSimulationStatus>(),
            "Destroyed manager leaves late messages safe without retaining its instance");
        SystemCalibrationExclusion();
        Console.WriteLine("PASS " + checks + " lifecycle checks; logs: " + root);
    }

    private static void SystemCalibrationExclusion()
    {
        var manager = Setup(out var quest);
        object owner = new object();
        string blockedDirectory = Path.Combine(root, "blocked-system-calibration");
        try
        {
            Check(QuestSystemEyeCalibrationGate.TryAcquire(owner), "System calibration acquires gate");
            Check(!manager.Apply(Blur(), blockedDirectory), "System calibration refuses new vision apply");
            Check(!Directory.Exists(blockedDirectory) && quest.Sent.Count == 0 &&
                !manager.IsActive && !manager.IsPending && manager.OutputPath == "",
                "Refused apply sends no command and creates no experiment log or directory");
            Check(manager.DisplayMessage.Contains("系统眼动校准"), "Refusal identifies system calibration");
            QuestSystemEyeCalibrationGate.Release(owner);
            Check(manager.Apply(Blur(), root), "Apply remains available after system calibration releases gate");
            NetworkServer.Deliver(quest, Ack(Last(quest)));
            string output = manager.OutputPath;
            int sent = quest.Sent.Count;
            Check(QuestSystemEyeCalibrationGate.TryAcquire(owner), "Simulate occupied gate while an effect exists");
            Check(!manager.Apply(Blur(), blockedDirectory) && manager.IsActive && !manager.IsPending &&
                manager.OutputPath == output && quest.Sent.Count == sent && !Directory.Exists(blockedDirectory),
                "Rejected apply preserves an existing effect, session folder and network state");
            manager.Stop();
            Check(Last(quest).Command == VisionSimulationCommand.Stop && manager.IsPending && !manager.IsActive,
                "Immediate Stop remains usable while system calibration gate is occupied");
            NetworkServer.Deliver(quest, Ack(Last(quest), false));
            Check(!manager.IsPending && !manager.IsActive, "Stop acknowledgement still closes the old effect");
        }
        finally
        {
            QuestSystemEyeCalibrationGate.Release(owner);
            Invoke(manager, "OnDestroy");
        }
    }
}
