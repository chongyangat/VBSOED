using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using GameLogic;
using GameMain;
using Mirror;
using UnityEngine;
using UnityEngine.UI;

internal static class Program
{
    private static int checks;
    private sealed class TestLoginForm : LoginForm
    {
        public void Open() => OnOpen(null);
        public void Tick() => OnUpdate(.016f, .016f);
        public void Close() => OnClose(false, null);
    }
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        checks++;
    }
    private static TestLoginForm Setup()
    {
        GameEvent.Reset(); Input.KeyReadCount = 0;
        NetworkClient.isConnected = NetworkClient.ready = false;
        NetworkClient.isLoadingScene = false;
        NetworkClient.localPlayer = null;
        ASUNetworkRoomManager.singleton = null;
        Utils.ActiveScene = null;
        var form = new TestLoginForm { LoginButton = new Button(), WaitButton = new Button() };
        form.Open();
        return form;
    }
    private static NetworkRoomPlayer Connect()
    {
        ASUNetworkRoomManager.singleton = new ASUNetworkRoomManager();
        Utils.ActiveScene = ASUNetworkRoomManager.singleton.RoomScene;
        NetworkClient.isConnected = NetworkClient.ready = true;
        var player = new NetworkRoomPlayer();
        NetworkClient.localPlayer = new NetworkIdentity { RoomPlayer = player };
        return player;
    }
    private static void EnterRoom() => GameEvent.Raise(IActorLogicEvent_Event.OnEnteredRoomScene);
    private static void Disconnect() => GameEvent.Raise(IActorLogicEvent_Event.OnClientDisconnected);
    private static int Requests => GameEvent.EventMgr.Login.Requests.Count;
    private static void CheckWaiting(TestLoginForm form, string context)
    {
        Check(!form.LoginButton.gameObject.activeSelf && form.WaitButton.gameObject.activeSelf,
            context + ": Start is hidden and Waiting stays visible.");
        Check(!form.LoginButton.interactable && !form.WaitButton.interactable,
            context + ": neither displayed nor legacy button requires participant interaction.");
        Check(form.LoginButton.onClick.ListenerCount == 0 && form.WaitButton.onClick.ListenerCount == 0,
            context + ": no click handler can manually start or acknowledge entry.");
    }
    private static void Main()
    {
        var form = Setup(); CheckWaiting(form, "Open");
        Check(GameEvent.ListenerCount(IActorLogicEvent_Event.OnEnteredRoomScene) == 1
            && GameEvent.ListenerCount(IActorLogicEvent_Event.OnClientDisconnected) == 1,
            "Open subscribes once to the existing room/disconnect lifecycle.");
        form.LoginButton.onClick.Invoke(); form.WaitButton.onClick.Invoke(); form.Tick();
        Check(Requests == 0, "UI clicks and offline frames cannot request ready.");
        var player = Connect(); form.Tick();
        Check(Requests == 0, "Connected and spawned does not bypass the entered-room event.");

        NetworkClient.isConnected = false; EnterRoom(); form.Tick();
        Check(Requests == 0, "Entered room still waits for an actual connection.");
        NetworkClient.isConnected = true; NetworkClient.ready = false; form.Tick();
        Check(Requests == 0, "Connected client waits until Mirror client is ready.");
        NetworkClient.ready = true; NetworkClient.isLoadingScene = true; form.Tick();
        Check(Requests == 0, "Scene transition does not send a stale room-player ready command.");
        NetworkClient.isLoadingScene = false; var manager = ASUNetworkRoomManager.singleton;
        ASUNetworkRoomManager.singleton = null; form.Tick();
        Check(Requests == 0, "Missing room manager delays the request.");
        ASUNetworkRoomManager.singleton = manager; Utils.ActiveScene = "Assets/Scenes/Main.unity"; form.Tick();
        Check(Requests == 0, "Gameplay or stale scene must not send a room-ready command.");
        Utils.ActiveScene = manager.RoomScene; NetworkClient.localPlayer = null; form.Tick();
        Check(Requests == 0, "Entered-room-before-player-spawn is retried safely.");
        NetworkClient.localPlayer = new NetworkIdentity(); form.Tick();
        Check(Requests == 0, "A local identity without a room-player component is not enough.");
        NetworkClient.localPlayer.RoomPlayer = player; player.isLocalPlayer = false; form.Tick();
        Check(Requests == 0, "Remote room-player clone is rejected.");
        player.isLocalPlayer = true; player.isOwned = false; form.Tick();
        Check(Requests == 0, "Unowned local clone is rejected.");
        player.isOwned = true; form.Tick();
        Check(Requests == 1 && GameEvent.EventMgr.Login.Requests.Single()
            && player.ReadyCommands.Count == 1 && player.ReadyCommands.Single(),
            "First eligible frame sends true once through the existing ready event/handler.");
        Check(!player.readyToBegin, "Harness leaves ready acknowledgment pending to test one-shot behavior.");
        for (int i = 0; i < 600; i++) form.Tick();
        Check(Requests == 1 && player.ReadyCommands.Count == 1,
            "Frames while awaiting acknowledgment never flood duplicate ready commands.");
        EnterRoom(); form.Tick();
        Check(Requests == 1, "Duplicate entered-room notification in one lifecycle does not resend.");
        CheckWaiting(form, "Ready requested");
        Check(Input.KeyReadCount == 0, "DEBUG_LOGIN_FORM cannot restore the old Q/manual-entry path.");

        NetworkClient.isConnected = false; Disconnect(); form.Tick();
        Check(Requests == 1, "Disconnect does not send a ready command."); CheckWaiting(form, "Disconnected");
        player = Connect(); form.Tick();
        Check(Requests == 1, "Reconnect must receive its new entered-room lifecycle event.");
        EnterRoom(); form.Tick();
        Check(Requests == 2 && player.ReadyCommands.Count == 1, "New connection may request ready once again.");
        form.Close(); CheckWaiting(form, "Closed");
        Check(GameEvent.ListenerCount(IActorLogicEvent_Event.OnEnteredRoomScene) == 0
            && GameEvent.ListenerCount(IActorLogicEvent_Event.OnClientDisconnected) == 0,
            "Close removes both event subscriptions.");
        EnterRoom(); Disconnect(); form.Tick();
        Check(Requests == 2, "Closed form cannot resume queued or event-triggered readiness.");
        form.Open(); player.readyToBegin = false; EnterRoom(); form.Tick();
        Check(Requests == 3 && player.ReadyCommands.Count == 2,
            "Returning from a trial/reopening room resets the one-shot lifecycle.");
        form.Close();

        form = Setup(); player = Connect(); player.readyToBegin = true; EnterRoom(); form.Tick();
        Check(Requests == 0 && player.ReadyCommands.Count == 0,
            "Already-ready player is accepted without sending a redundant command.");
        player.readyToBegin = false; form.Tick();
        Check(Requests == 0, "Already-ready observation consumes this form's one-shot request.");
        form.Close();

        form = Setup(); EnterRoom(); form.Close(); player = Connect(); form.Tick();
        Check(Requests == 0, "Closing before delayed spawn cancels its pending ready attempt.");
        form.Open();
        GameEvent.EventMgr.Login.BeforeReadyHandler = form.Tick;
        EnterRoom(); form.Tick();
        Check(Requests == 1 && player.ReadyCommands.Count == 1,
            "One-shot marker is set before event dispatch, preventing reentrant sends.");
        form.Close();

        VerifyAssetsAndPcReadiness();
        Console.WriteLine($"RoomEntrySmoke: {checks} checks passed (DEBUG_LOGIN_FORM=" +
#if DEBUG_LOGIN_FORM
            "true)."
#else
            "false)."
#endif
        );
        Console.WriteLine("Actual LoginForm linked; Unity callbacks and Mirror event delivery are host substitutes, not device/transport verification.");
    }

    private static void VerifyAssetsAndPcReadiness()
    {
        string root = Directory.GetCurrentDirectory();
        while (!File.Exists(Path.Combine(root, "Assets", "AssetRaw", "UI", "Client", "LoginForm.prefab")))
            root = Directory.GetParent(root)?.FullName ?? throw new InvalidOperationException("Run from the VBSOED repository.");
        string prefabPath = Path.Combine(root, "Assets/AssetRaw/UI/Client/LoginForm.prefab");
        string[] lines = File.ReadAllLines(prefabPath);
        Check(lines.Any(line => line.Trim() == "m_text: Waiting to start"), "Prefab displays the exact passive Waiting to start label.");
        string safetyLine = lines.Single(line => line.Contains("m_text: \"When simulating"));
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(safetyLine.Trim())));
        Check(hash == "D57A179B85EEEEB4EBDE717036491A4F19AEA641E67D4A4448143239791024C5",
            "Safety notice text is byte-for-byte unchanged from before this entry-flow change.");
        Check(lines.Any(line => line.Trim() == "m_text: Simulation Safety Notice"), "Safety notice heading is preserved.");

        string manager = File.ReadAllText(Path.Combine(root, "Assets/GameScripts/HotFix/GameLogic/Server/UI/ManagerSetupForm.cs"));
        int start = manager.IndexOf("protected override void OnOpen", StringComparison.Ordinal);
        int end = manager.IndexOf("public override void OnClose", start, StringComparison.Ordinal);
        string open = manager.Substring(start, end - start);
        int subscribe = open.IndexOf("GameEvent.AddEventListener<bool>(IActorLogicEvent_Event.OnAllUserReadyChanged", StringComparison.Ordinal);
        int snapshot = open.IndexOf("allPlayersReady", StringComparison.Ordinal);
        Check(subscribe >= 0 && snapshot > subscribe,
            "PC OnOpen subscribes first, then seeds controls from existing allPlayersReady (late-open race).");
        Check(open.Contains("ASUNetworkRoomManager.singleton")
            && open.Contains("OnUserReadyChange(roomManager != null && roomManager.allPlayersReady)")
            && manager.Contains("SetSceneSelectEnable(isReady);"),
            "PC initial ready snapshot updates existing scene controls without inventing a scene-start path.");
        string login = File.ReadAllText(Path.Combine(root, "Assets/GameScripts/HotFix/GameLogic/Client/UI/LoginForm.cs"));
        Check(!login.Contains("OnStartTrial(") && !login.Contains("ServerChangeScene(") && !login.Contains("ClientChangeScene("),
            "Quest login contains no automatic trial/scene-start call; PC retains scene selection authority.");
    }
}
