using UnityGameFramework.Runtime;
using UnityEngine.UI;
using GameLogic;
using GameMain;
using Mirror;

public class LoginForm : UIFormLogic
{
    /// <summary>旧开始按钮引用，仅为保持预制体兼容；不再要求受试者操作。</summary>
    public Button LoginButton;

    /// <summary>安全说明下方的只读等待提示。</summary>
    public Button WaitButton;

    private bool m_RoomEntered;
    private bool m_ReadyRequested;

    private void ShowWaiting()
    {
        LoginButton.interactable = false;
        LoginButton.gameObject.SetActive(false);
        WaitButton.interactable = false;
        WaitButton.enabled = false;
        WaitButton.gameObject.SetActive(true);
    }

    private void OnEnterRoomScene()
    {
        m_RoomEntered = true;
        TryRequestReady();
    }

    private void OnClientDisconnected()
    {
        OnInitialState();
    }

    private void OnInitialState()
    {
        m_RoomEntered = false;
        m_ReadyRequested = false;
        ShowWaiting();
    }

    private void TryRequestReady()
    {
        // UI/scene loading may finish before Mirror spawns the owned room player.
        // Wait for the existing network lifecycle; never mark a gameplay scene ready here.
        if (!m_RoomEntered || m_ReadyRequested || !NetworkClient.isConnected ||
            !NetworkClient.ready || NetworkClient.isLoadingScene)
            return;

        var roomManager = ASUNetworkRoomManager.singleton;
        if (roomManager == null || !Utils.IsSceneActive(roomManager.RoomScene))
            return;

        var localIdentity = NetworkClient.localPlayer;
        var roomPlayer = localIdentity != null ? localIdentity.GetComponent<NetworkRoomPlayer>() : null;
        if (roomPlayer == null || !roomPlayer.isLocalPlayer || !roomPlayer.isOwned)
            return;

        m_ReadyRequested = true;
        if (!roomPlayer.readyToBegin)
        {
            // Reuse the former Start-button command path. Only the PC chooses/starts a trial.
            GameEvent.EventMgr.GetInterface<ILoginUI>().OnUserReadyChange(true);
        }
    }

    #region 生命周期

    protected override void OnOpen(object userData)
    {
        base.OnOpen(userData);
        OnInitialState();
        GameEvent.AddEventListener(IActorLogicEvent_Event.OnEnteredRoomScene, OnEnterRoomScene);
        GameEvent.AddEventListener(IActorLogicEvent_Event.OnClientDisconnected, OnClientDisconnected);
    }

    public override void OnUpdate(float elapseSeconds, float realElapseSeconds)
    {
        base.OnUpdate(elapseSeconds, realElapseSeconds);
        TryRequestReady();
    }

    public override void OnClose(bool isShutdown, object userData)
    {
        base.OnClose(isShutdown, userData);
        m_RoomEntered = false;
        m_ReadyRequested = false;
        GameEvent.RemoveEventListener(IActorLogicEvent_Event.OnEnteredRoomScene, OnEnterRoomScene);
        GameEvent.RemoveEventListener(IActorLogicEvent_Event.OnClientDisconnected, OnClientDisconnected);
    }

    #endregion
}
