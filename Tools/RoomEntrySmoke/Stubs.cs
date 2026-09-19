// Deterministic host substitutes. These are not Unity lifecycle or Mirror transport tests.
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public sealed class GameObject
    {
        public bool activeSelf = true;
        public void SetActive(bool value) => activeSelf = value;
    }
    public enum KeyCode { Q }
    public static class Input
    {
        public static int KeyReadCount;
        public static bool GetKeyUp(KeyCode key) { KeyReadCount++; return true; }
    }
}

namespace UnityEngine.UI
{
    public sealed class Button
    {
        public UnityEngine.GameObject gameObject = new UnityEngine.GameObject();
        public bool enabled = true;
        public bool interactable = true;
        public readonly ClickEvent onClick = new ClickEvent();
        public sealed class ClickEvent
        {
            private event Action handlers;
            public int ListenerCount => handlers?.GetInvocationList().Length ?? 0;
            public void AddListener(Action handler) => handlers += handler;
            public void RemoveListener(Action handler) => handlers -= handler;
            public void Invoke() => handlers?.Invoke();
        }
    }
}

namespace UnityGameFramework.Runtime
{
    public class UIFormLogic
    {
        protected virtual void OnOpen(object userData) { }
        public virtual void OnUpdate(float elapsed, float realElapsed) { }
        public virtual void OnClose(bool shutdown, object userData) { }
    }
}

namespace Mirror
{
    public sealed class NetworkIdentity
    {
        public NetworkRoomPlayer RoomPlayer;
        public T GetComponent<T>() where T : class => RoomPlayer as T;
    }
    public sealed class NetworkRoomPlayer
    {
        public bool isLocalPlayer = true, isOwned = true, readyToBegin;
        public readonly List<bool> ReadyCommands = new List<bool>();
        public void CmdChangeReadyState(bool ready) => ReadyCommands.Add(ready);
    }
    public static class NetworkClient
    {
        public static bool isConnected, ready, isLoadingScene;
        public static NetworkIdentity localPlayer;
    }
    public static class Utils
    {
        public static string ActiveScene;
        public static bool IsSceneActive(string scene) => ActiveScene == scene;
    }
}

namespace GameMain
{
    public sealed class ASUNetworkRoomManager
    {
        public static ASUNetworkRoomManager singleton;
        public string RoomScene = "Assets/Scenes/RoomOnline.unity";
    }
}

namespace GameLogic
{
    public interface ILoginUI { void OnUserReadyChange(bool ready); }
    public static class IActorLogicEvent_Event
    {
        public const int OnEnteredRoomScene = 1;
        public const int OnClientDisconnected = 2;
    }
    public static class GameEvent
    {
        public static readonly Dispatcher EventMgr = new Dispatcher();
        private static readonly Dictionary<int, Action> handlers = new Dictionary<int, Action>();
        public static void AddEventListener(int id, Action listener)
        {
            handlers.TryGetValue(id, out Action current);
            handlers[id] = current + listener;
        }
        public static void RemoveEventListener(int id, Action listener)
        {
            handlers.TryGetValue(id, out Action current);
            handlers[id] = current - listener;
        }
        public static void Raise(int id)
        {
            if (handlers.TryGetValue(id, out Action callback)) callback?.Invoke();
        }
        public static int ListenerCount(int id) => handlers.TryGetValue(id, out Action callback)
            ? callback?.GetInvocationList().Length ?? 0 : 0;
        public static void Reset() { handlers.Clear(); EventMgr.Login.Reset(); }
    }
    public sealed class Dispatcher
    {
        public readonly LoginHandler Login = new LoginHandler();
        public T GetInterface<T>() where T : class => Login as T
            ?? throw new InvalidOperationException("Room entry must only send the existing ILoginUI ready event.");
    }
    public sealed class LoginHandler : ILoginUI
    {
        public readonly List<bool> Requests = new List<bool>();
        public Action BeforeReadyHandler;
        public void OnUserReadyChange(bool ready)
        {
            Requests.Add(ready);
            BeforeReadyHandler?.Invoke();
            // Models the unchanged MainLogicSystem owned-room-player ready handler.
            // There is intentionally no scene-start action and no synchronous ready acknowledgment.
            var player = Mirror.NetworkClient.localPlayer?.GetComponent<Mirror.NetworkRoomPlayer>();
            if (player != null && player.isLocalPlayer && player.isOwned)
                player.CmdChangeReadyState(ready);
        }
        public void Reset() { Requests.Clear(); BeforeReadyHandler = null; }
    }
}
