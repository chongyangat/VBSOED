using System;
using System.Reflection;
using GameLogic;
using GameMain;
using Mirror;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class Program
{
    private const string Market = "Assets/AssetRaw/Scenes/Supermarket/SupermarketForZBLib2.unity";
    private static int s_Passed;
    private static object Service => typeof(SceneLightIntensitySync).GetField("s_Instance", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
    private static void Call(object target, string method) => target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, null);
    private static void Tick(double seconds) { Time.realtimeSinceStartupAsDouble = seconds; Call(Service, "Update"); }
    private static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
    private static void Reset(bool server)
    {
        if (Service != null) Call(Service, "OnDestroy");
        SceneManager.Reset();
        NetworkServer.active = server;
        NetworkServer.connections.Clear(); NetworkServer.handlers.Clear(); NetworkServer.OnDisconnectedEvent = null;
        NetworkClient.active = !server; NetworkClient.isConnected = !server; NetworkClient.ready = !server;
        NetworkClient.connection = server ? null : new NetworkConnectionToServer();
        NetworkClient.handlers.Clear(); NetworkClient.sent.Clear();
        RenderSettings.ambientIntensity = 1f;
        RenderSettings.reflectionIntensity = 1f;
        Time.realtimeSinceStartupAsDouble = 0;
        typeof(SceneLightIntensitySync).GetMethod("Bootstrap", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    }
    private static ManagerLightController Controller(string path = Market)
    {
        var controller = new ManagerLightController
        {
            gameObject = new GameObject("test") { scene = new Scene { path = path } },
            lights = new[] { new Light(), null, new Light() }
        };
        Call(controller, "OnEnable");
        return controller;
    }
    private static NetworkConnectionToClient Subscribe(string path = Market)
    {
        var connection = new NetworkConnectionToClient();
        NetworkServer.connections.Add(NetworkServer.connections.Count, connection);
        Tick(Time.realtimeSinceStartupAsDouble);
        NetworkServer.Receive(connection, new SceneLightIntensityRequest { scenePath = path });
        return connection;
    }
    private static void State(float value, string path = Market) => NetworkClient.Receive(new SceneLightIntensityState { scenePath = path, intensity = value });
    private static void Test(string name, Action test)
    {
        test(); s_Passed++; Console.WriteLine("PASS " + name);
    }
    public static void Main()
    {
        Test("PC applies without a spawned NetworkIdentity or a SyncVar hook", () =>
        {
            Reset(true); var controller = Controller(); controller.SetIntensity(3.5f);
            Check(controller.globalIntensity == 3.5f && controller.lights[0].intensity == 3.5f && controller.lights[2].intensity == 3.5f, "PC lights not applied");
            Check(RenderSettings.ambientIntensity == 3.5f && RenderSettings.reflectionIntensity == 3.5f, "PC global lighting not applied");
        });
        Test("Quest applies a received state to cached Lights", () =>
        {
            Reset(false); var controller = Controller(); Tick(0); State(2.75f);
            Check(controller.globalIntensity == 2.75f && controller.lights[0].intensity == 2.75f, "Quest state not applied");
        });
        Test("Client cannot author intensity and invalid inputs cannot corrupt state", () =>
        {
            Reset(false); var controller = Controller(); Tick(0); State(2f); controller.SetIntensity(4f);
            State(float.NaN); State(float.PositiveInfinity); State(-1f); State(6f);
            Check(controller.globalIntensity == 2f, "Client/invalid state changed lighting");
            Reset(true); controller = Controller(); controller.SetIntensity(float.NaN); controller.SetIntensity(float.NegativeInfinity);
            Check(controller.globalIntensity == 1f, "Invalid server input accepted");
            controller.SetIntensity(10); Check(controller.globalIntensity == 5, "Upper bound not clamped");
            controller.SetIntensity(-1); Check(controller.globalIntensity == 0, "Lower bound not clamped");
        });
        Test("Drag coalesces to ten Hz and reliably sends final value without another drag", () =>
        {
            Reset(true); var controller = Controller(); var connection = Subscribe(); connection.sent.Clear();
            for (int i = 1; i <= 9; i++) { controller.SetIntensity(i * 0.4f); Tick(i * 0.01); }
            Check(connection.sent.Count == 0, "Drag sent over frequency cap");
            Tick(0.11);
            Check(connection.sent.Count == 1 && Math.Abs(((SceneLightIntensityState)connection.sent[0]).intensity - 3.6f) < 0.00001f, "Final value lost");
            Tick(0.22); Check(connection.sent.Count == 1, "Unchanged state transmitted");
        });
        Test("Older or not-ready clients receive no unsolicited new message", () =>
        {
            Reset(true); var controller = Controller(); var old = new NetworkConnectionToClient(); NetworkServer.connections.Add(0, old);
            controller.SetIntensity(4); Tick(0); Check(old.sent.Count == 0, "Old APK could disconnect on unknown message");
            old.isReady = false; NetworkServer.Receive(old, new SceneLightIntensityRequest { scenePath = Market });
            Check(old.sent.Count == 0, "Not-ready request accepted");
            old.isReady = true; old.isAuthenticated = false; NetworkServer.Receive(old, new SceneLightIntensityRequest { scenePath = Market });
            Check(old.sent.Count == 0, "Unauthenticated request accepted");
        });
        Test("Late scene/connection gets current snapshot, not initial intensity", () =>
        {
            Reset(true); var controller = Controller(); controller.SetIntensity(4.25f); Tick(0);
            var connection = Subscribe();
            Check(connection.sent.Count == 1 && ((SceneLightIntensityState)connection.sent[0]).intensity == 4.25f, "Late snapshot stale");
        });
        Test("Scene path separators and scene-name fallback route the same state", () =>
        {
            Reset(true); var controller = Controller(); var connection = Subscribe("SupermarketForZBLib2");
            Check(connection.sent.Count == 1, "Scene-name request was not accepted");
            connection.sent.Clear(); controller.SetIntensity(2.5f); Tick(0.11);
            Check(connection.sent.Count == 1 && ((SceneLightIntensityState)connection.sent[0]).intensity == 2.5f, "Fallback subscriber did not receive update");
        });
        Test("Client retries missing scene snapshot only once per second", () =>
        {
            Reset(false); Controller(); Tick(0); Tick(0.1); Tick(0.9); Check(NetworkClient.sent.Count == 1, "Retry not limited");
            Tick(1); Check(NetworkClient.sent.Count == 2, "Missing snapshot not retried");
            State(3); Tick(2); Check(NetworkClient.sent.Count == 2, "Retry continued after snapshot");
        });
        Test("Reconnect and readiness changes request fresh server state", () =>
        {
            Reset(false); Controller(); Tick(0); State(2); NetworkClient.sent.Clear();
            NetworkClient.ready = false; Tick(1); NetworkClient.ready = true; Tick(2);
            Check(NetworkClient.sent.Count == 1, "Ready transition did not refresh"); State(3);
            NetworkClient.connection = new NetworkConnectionToServer(); Tick(3);
            Check(NetworkClient.sent.Count == 2, "Reconnect did not refresh");
        });
        Test("Disabled controller preserves latest received value and reapplies on enable", () =>
        {
            Reset(false); var controller = Controller(); Tick(0); State(2); Call(controller, "OnDisable"); State(4);
            Check(controller.globalIntensity == 2, "Disabled callback retained");
            Call(controller, "OnEnable"); Check(controller.globalIntensity == 4, "Disabled period state lost");
        });
        Test("Pending final server value survives closing the UI or disabling controller", () =>
        {
            Reset(true); var controller = Controller(); var connection = Subscribe(); connection.sent.Clear();
            controller.SetIntensity(0.25f); Call(controller, "OnDisable"); Tick(0.11);
            Check(connection.sent.Count == 1 && ((SceneLightIntensityState)connection.sent[0]).intensity == 0.25f, "Pending state lost on disable");
        });
        Test("State is routed by exact scene and discarded on scene unload", () =>
        {
            Reset(false); var market = Controller(); var street = Controller("Street"); Tick(0); State(2); State(4, "Other");
            Check(market.globalIntensity == 2 && street.globalIntensity == 1, "Cross-scene contamination");
            Call(market, "OnDisable"); SceneManager.Unload(Market); market = Controller();
            Check(market.globalIntensity == 1, "Previous trial lighting leaked through unload");
        });
        Test("Request handler exists before experiment scene and ignores unknown scene", () =>
        {
            Reset(true); var connection = new NetworkConnectionToClient();
            NetworkServer.Receive(connection, new SceneLightIntensityRequest { scenePath = Market });
            Check(connection.sent.Count == 0, "Unknown scene acknowledged");
            Controller(); NetworkServer.Receive(connection, new SceneLightIntensityRequest { scenePath = Market });
            Check(connection.sent.Count == 1, "Scene load did not permit retry");
        });
        Test("Server session restart reinstalls handler and requires new opt-in", () =>
        {
            Reset(true); var controller = Controller(); var old = Subscribe(); old.sent.Clear();
            NetworkServer.active = false; Tick(1); NetworkServer.handlers.Clear(); NetworkServer.OnDisconnectedEvent = null;
            NetworkServer.active = true; Tick(2); controller.SetIntensity(4); Tick(2.2);
            Check(old.sent.Count == 0, "Old subscription survived server restart");
            NetworkServer.Receive(old, new SceneLightIntensityRequest { scenePath = Market });
            Check(old.sent.Count == 1, "Server handler not reinstalled");
        });
        Test("Disconnected subscriber no longer receives changes", () =>
        {
            Reset(true); var controller = Controller(); var connection = Subscribe(); connection.sent.Clear();
            NetworkServer.OnDisconnectedEvent(connection); controller.SetIntensity(4); Tick(0.11);
            Check(connection.sent.Count == 0, "Disconnected subscriber retained");
        });
        Console.WriteLine($"{s_Passed} passed, 0 failed. Host stubs only; real Unity/Mirror compilation and headset rendering require separate validation.");
    }
}
