using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Cysharp.Threading.Tasks;
using GameMain;
using Mirror;
using UnityEngine;
using UnityGameFramework.Runtime;
using Object = UnityEngine.Object;

namespace GameLogic
{
    public sealed partial class MainLogicSystem
    {
        // Uses the existing reliable player RPC/Command channel: no new AOT wire types.
        private const string LayoutChannel = "FixedProductLayoutV1";
        public const string StudyProtocolId = "MOSAIC-VR-SEARCH-HAND-V4";
        private const string StudyId = StudyProtocolId;
        private int m_LayoutGeneration;
        private string m_LayoutStatus = "Original layout. Select V4 F/G, start configuration and round, then Load.";
        private ProductLayoutInteractionGuard m_LayoutInteractionGuard;
        private bool m_ResearchProductLayoutActive;
        private bool m_ShoppingRoundReady = true;
        public static bool ResearchProductLayoutActive => Instance != null && Instance.m_ResearchProductLayoutActive;
        public static bool ShoppingRoundInputAllowed => !ProductLayoutBusy
            && (Instance == null || Instance.m_ShoppingRoundReady);

        [Serializable]
        private sealed class LayoutControl
        {
            public int version = 1;
            public int scene;
            public string token;
            public string phase;
            public string hash;
            public int count;
            public bool ok;
            public string reason;
            // Version 3 proves the layout-bound shopping catalog BEFORE respawn.
            // Old builds ignore/reject prepare without changing live stock.
            public string layoutId;
            public int shoppingCatalogVersion;
            public string shoppingDefinitionHash;
            public string studyId;
            public string group;
            public int startConfig;
            public int roundIndex;
            public string shoppingListId;
            public string shoppingListHash;
            public bool resetShoppingRound;
            public bool researchMode;
            public bool roundInvalidated;
            public bool previousLayoutIntact;
        }

        private struct SpawnProof
        {
            public int Id;
            public uint NetId;
            public Vector3 Position;
            public Quaternion Rotation;
        }

        private static string HashSpawns(IEnumerable<SpawnProof> proofs)
        {
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
                    foreach (var proof in proofs.OrderBy(p => p.Id))
                    {
                        writer.Write(proof.Id); writer.Write(proof.NetId);
                        writer.Write(proof.Position.x); writer.Write(proof.Position.y); writer.Write(proof.Position.z);
                        writer.Write(proof.Rotation.x); writer.Write(proof.Rotation.y);
                        writer.Write(proof.Rotation.z); writer.Write(proof.Rotation.w);
                    }
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", "").ToLowerInvariant();
            }
        }

        private void SendLayoutControl(LayoutControl control, ECallState call)
        {
#if MANAGER_SERVER
            if (control.phase == "prepare" || control.phase == "verify")
                EyeHitColliderTransport.OfferBeforeLayoutRelease();
#endif
            GameModule.Event.Fire(NetSyncStateWillChangeEventArgs.EventId,
                NetSyncStateWillChangeEventArgs.Create(LayoutChannel, control.phase, call, true, control));
        }

        private static string GetLayoutBusinessBlocker(bool allowStudyRoundTransition = false)
        {
            // A layout change replaces product identities. Basket/register state
            // belongs to the current shopping task and cannot retain those refs.
            // This runs only for an explicit prepare, never on the frame loop.
            foreach (var basket in Object.FindObjectsOfType<VBSOED.ShoppingBasket>(true))
                if (basket.GetScannedProductCount() != 0)
                {
                    if (!allowStudyRoundTransition)
                        return "Empty the shopping basket and clear scanned items, or start a new trial before changing layouts.";
                    Log.Warning("[FixedLayout] V4 round transition will clear the legacy shopping basket after the product interaction guard succeeds.");
                }
            foreach (var register in Object.FindObjectsOfType<CashRegister>(true))
                if (register.GetTotalAmount() != 0)
                {
                    if (!allowStudyRoundTransition)
                        return "Clear scanned items at checkout, or start a new trial before changing layouts.";
                    Log.Warning("[FixedLayout] V4 round transition will clear the legacy checkout state after the product interaction guard succeeds.");
                }
            return null;
        }

        private bool HandleProductLayoutMessage(NetSyncStateChangedEventArgs args)
        {
            if (args.StateName != LayoutChannel) return false;
            try
            {
                var message = JsonUtility.FromJson<LayoutControl>(args.UserData as string ?? "");
                if (message == null || (message.version != 1 && message.version != 2
                    && message.version != ResearchShoppingRoundRules.ProtocolVersion
                    && message.version != ResearchStudyV4Rules.ProtocolVersion) || string.IsNullOrEmpty(message.token)
                    || message.scene != m_CurSelSceneId || !m_IsTrialStarted) return true;
#if MANAGER_SERVER
                if (m_LayoutRequest != null && message.version == m_LayoutRequest.version && message.token == m_LayoutRequest.token
                    && ((message.version != ResearchShoppingRoundRules.ProtocolVersion
                         && message.version != ResearchStudyV4Rules.ProtocolVersion)
                        || (message.layoutId == m_LayoutRequest.layoutId
                            && message.shoppingCatalogVersion == m_LayoutRequest.shoppingCatalogVersion
                            && message.shoppingDefinitionHash == m_LayoutRequest.shoppingDefinitionHash
                            && message.shoppingListHash == m_LayoutRequest.shoppingListHash
                            && message.studyId == m_LayoutRequest.studyId
                            && message.group == m_LayoutRequest.group
                            && message.startConfig == m_LayoutRequest.startConfig
                            && message.roundIndex == m_LayoutRequest.roundIndex)))
                {
                    if ((m_LayoutRequest.phase == "prepare" && message.phase == "ready")
                        || (m_LayoutRequest.phase == "verify" && message.phase == "applied")
                        || (m_LayoutRequest.phase == "tasks" && message.phase == "tasksReady"))
                        m_LayoutReply = message;
                    else if (m_LayoutReply == null && message.phase == m_LayoutRequest.phase + "Pending"
                        && !string.IsNullOrEmpty(message.reason))
                    {
                        m_LayoutProgress = message.reason;
                        m_LayoutStatus = m_LayoutRequest.layoutId + ": " + message.reason;
                    }
                }
#else
                HandleQuestLayoutControl(message);
#endif
            }
            catch (Exception exception) { Log.Warning("[FixedLayout] Invalid control: " + exception.Message); }
            return true;
        }

#if MANAGER_SERVER
        private LayoutControl m_LayoutRequest;
        private LayoutControl m_LayoutReply;
        private string m_LayoutProgress;
        private string m_LayoutDifficulty = "";
        private string m_LayoutId = "ORIGINAL";
        private string m_LayoutHash = "";
        private string m_LayoutSyncStatus = "unknown";
        private int m_LayoutVersion = 1;
        private bool m_PendingStudyV4;
        private string m_PendingStudyGroup = "";
        private int m_PendingStudyStartConfig;
        private int m_PendingStudyRound;
        // Metadata for the layout that is currently being performed.  Keeping
        // this separate from the pending selection lets low-frequency task
        // settlement rows inherit the exact round/start/group that was
        // verified before the scene was released.
        private string m_ActiveStudyGroup = "";
        private int m_ActiveStudyStartConfig;
        private int m_ActiveStudyRound;
        public static string ProductLayoutStatus => Instance?.m_LayoutStatus ?? "No active experiment.";
        public static string ActiveStudyGroup => Instance?.m_ActiveStudyGroup ?? "";
        public static int ActiveStudyStartConfig => Instance?.m_ActiveStudyStartConfig ?? 0;
        public static int ActiveStudyRound => Instance?.m_ActiveStudyRound ?? 0;
        // This is the layout that has actually completed the PC/Quest apply
        // handshake.  The Config panel keeps its selection separately, so a
        // user can tell whether changing F/G, Start, or Round has only changed
        // the pending selection or has already been loaded into the scene.
        public static string ProductLayoutId => Instance?.m_LayoutId ?? "ORIGINAL";
        public static bool ProductLayoutBusy => Instance != null && Instance.m_ProductLayoutResetInProgress;
        public static bool ProductLayoutRecordingAllowed => !ProductLayoutBusy
            && (Instance == null || Instance.m_LayoutSyncStatus != "failed");
        public static bool ProductLayoutAvailable => Instance != null && Instance.m_IsTrialStarted
            && Instance.IsProductSpawnList() && Instance.m_SpawnedNetObjsList.Count > 0;
        public static bool RequestOriginalProductLayout() =>
            Instance != null && Instance.TryLoadFixedLayout("", 0, true);
        public static bool RequestResearchProductLayout(string materialSet, int round) =>
            Instance != null && Instance.TryLoadFixedLayout(materialSet, round, false);
        public static bool RequestStudyV4ProductLayout(string group, int startConfig, int round) =>
            Instance != null && Instance.TryLoadStudyV4Layout(group, startConfig, round);
        public static bool RequestCurrentProductLayoutRestore()
        {
            if (Instance == null) return false;
            if (Instance.m_LayoutId == "ORIGINAL") return RequestOriginalProductLayout();
            if (Instance.m_PendingStudyV4 || ResearchStudyV4Rules.IsKnownLayout(Instance.m_LayoutId))
            {
                string group = string.IsNullOrEmpty(Instance.m_ActiveStudyGroup)
                    ? (string.IsNullOrEmpty(Instance.m_PendingStudyGroup) ? "F" : Instance.m_PendingStudyGroup)
                    : Instance.m_ActiveStudyGroup;
                int startConfig = Instance.m_ActiveStudyStartConfig > 0
                    ? Instance.m_ActiveStudyStartConfig
                    : (Instance.m_PendingStudyStartConfig < 1 ? 1 : Instance.m_PendingStudyStartConfig);
                int round = Instance.m_ActiveStudyRound > 0
                    ? Instance.m_ActiveStudyRound
                    : (Instance.m_PendingStudyRound < 1 ? 1 : Instance.m_PendingStudyRound);
                return RequestStudyV4ProductLayout(group, startConfig, round);
            }
            string id = Instance.m_LayoutId;
            if (!Instance.m_ResearchProductLayoutActive || id.Length != 2
                || id[0] < 'A' || id[0] > 'C' || id[1] < '1' || id[1] > '0' + FixedProductLayoutCatalog.ResearchRoundsPerMaterial) return false;
            return RequestResearchProductLayout(id.Substring(0, 1), id[1] - '0');
        }
        public static bool RequestProductLayoutReset() => RequestCurrentProductLayoutRestore();

        private bool TryLoadStudyV4Layout(string group, int startConfig, int round)
        {
            if (!ProductLayoutAvailable || ProductLayoutBusy || !NetworkServer.active)
                return RejectLayout("No active supermarket, or a layout is already loading.");
            if (m_CurSelScene.Path != "Assets/AssetRaw/Scenes/Supermarket/SupermarketForZBLib2.unity")
                return RejectLayout("V4 fixed layouts are validated only for SupermarketForZBLib2.");
            group = ResearchStudyV4Rules.NormalizeGroup(group);
            if (string.IsNullOrEmpty(group) || startConfig < 1 || startConfig > ResearchStudyV4Rules.StartConfigCount
                || round < 1 || round > ResearchStudyV4Rules.RoundCount)
                return RejectLayout("Choose group F/G, start configuration 1-4 and round 1-4.");
            // The authored ORIGINAL five-item warm-up can leave a stale basket
            // or checkout reference after its result screen. A V4 load is an
            // explicit new-round boundary, so the interaction guard remains the
            // authority for actively held products while stale checkout state is
            // cleared by the atomic layout transaction below.
            string blocker = GetLayoutBusinessBlocker(allowStudyRoundTransition: true);
            if (blocker != null) return RejectLayout(blocker);
            var configs = GetSpawnObjsForScene(m_CurSelScene.ObjsSpawnListId);
            if (!FixedProductLayoutCatalog.TryBuildStudyV4(group, startConfig, round, configs,
                out FixedProductLayoutCatalog.Snapshot snapshot, out string error))
                return RejectLayout(error);
            if (m_SpawnedNetObjsList.Count != configs.Count || m_SpawnedNetObjsList.Any(
                item => item.m_Prefab == null || item.m_Instance == null
                    || item.m_Instance.GetComponent<NetworkIdentity>() == null))
                return RejectLayout("Products are not fully loaded. Wait for scene entry to finish.");
            var remotes = NetworkServer.connections.Values.Where(c => c != null && c != NetworkServer.localConnection).ToList();
            if (remotes.Count > 1 || remotes.Any(c => !c.isAuthenticated || !c.isReady || c.identity == null))
                return RejectLayout("Wait for exactly one ready Quest (or use PC-only preview).");
            m_PendingStudyV4 = true;
            m_PendingStudyGroup = group;
            m_PendingStudyStartConfig = startConfig;
            m_PendingStudyRound = round;
            m_ProductLayoutResetInProgress = true;
            m_LayoutStatus = "Preparing " + snapshot.LayoutId + " (V4); waiting for Quest.";
            LoadFixedLayoutAsync(snapshot, false, remotes.FirstOrDefault(), m_LayoutGeneration,
                true, true).Forget();
            return true;
        }

        private bool TryLoadFixedLayout(string materialSet, int round, bool original)
        {
            if (!ProductLayoutAvailable || ProductLayoutBusy || !NetworkServer.active)
                return RejectLayout("No active supermarket, or a layout is already loading.");
            if (!original && m_CurSelScene.Path != "Assets/AssetRaw/Scenes/Supermarket/SupermarketForZBLib2.unity")
                return RejectLayout("Fixed layouts are validated only for SupermarketForZBLib2. Use Restore Original here.");
            // Leaving research mode also ends that round; never retain references
            // to the replaced products in a basket/register or completed task.
            bool research = !original;
            bool resetShoppingRound = research || m_ResearchProductLayoutActive;
            string businessBlocker = resetShoppingRound ? ValidateResearchShoppingTasks() : GetLayoutBusinessBlocker();
            if (businessBlocker != null) return RejectLayout(businessBlocker);
            var configs = GetSpawnObjsForScene(m_CurSelScene.ObjsSpawnListId);
            FixedProductLayoutCatalog.Snapshot snapshot;
            string error;
            bool valid = original
                ? FixedProductLayoutCatalog.TryBuildOriginal(configs, out snapshot, out error,
                    m_CurSelScene.Path == "Assets/AssetRaw/Scenes/Supermarket/SupermarketForZBLib2.unity")
                : FixedProductLayoutCatalog.TryBuildResearch(materialSet, round, configs, out snapshot, out error);
            if (!valid) return RejectLayout(error);
            if (m_SpawnedNetObjsList.Count != configs.Count || m_SpawnedNetObjsList.Any(
                item => item.m_Prefab == null || item.m_Instance == null
                    || item.m_Instance.GetComponent<NetworkIdentity>() == null))
                return RejectLayout("Products are not fully loaded. Wait for scene entry to finish.");
            var remotes = NetworkServer.connections.Values.Where(c => c != null && c != NetworkServer.localConnection).ToList();
            if (remotes.Count > 1 || remotes.Any(c => !c.isAuthenticated || !c.isReady || c.identity == null))
                return RejectLayout("Wait for exactly one ready Quest (or use PC-only preview).");
            m_ProductLayoutResetInProgress = true;
            m_LayoutStatus = "Preparing " + snapshot.LayoutId + "; waiting for Quest.";
            LoadFixedLayoutAsync(snapshot, original, remotes.FirstOrDefault(), m_LayoutGeneration,
                research, resetShoppingRound).Forget();
            return true;
        }

        private bool RejectLayout(string reason)
        {
            m_LayoutStatus = "Not applied: " + reason;
            Log.Warning("[FixedLayout] " + m_LayoutStatus);
            return false;
        }

        private async UniTask<bool> WaitForLayoutReply(string phase, int generation, NetworkConnectionToClient remote)
        {
            m_LayoutProgress = null;
            float startedAt = Time.realtimeSinceStartup;
            float resendAt = 0f;
            // A silent peer gets the normal 8 s timeout. Allow a bounded longer wait
            // only when that same peer/token reports an actual pending checkpoint.
            while (generation == m_LayoutGeneration && m_IsTrialStarted &&
                Time.realtimeSinceStartup - startedAt < (m_LayoutProgress == null ? 8f : 24f))
            {
                if (remote == null || !NetworkServer.connections.TryGetValue(remote.connectionId, out var live)
                    || live != remote || !live.isReady) return false;
                if (m_LayoutReply != null && m_LayoutReply.phase == phase) return m_LayoutReply.ok;
                if (Time.realtimeSinceStartup >= resendAt)
                {
                    SendLayoutControl(m_LayoutRequest, ECallState.CLIENT_RPC);
                    resendAt = Time.realtimeSinceStartup + 0.75f;
                }
                await UniTask.Delay(100, ignoreTimeScale: true);
            }
            return false;
        }

        private async UniTask LoadFixedLayoutAsync(FixedProductLayoutCatalog.Snapshot snapshot,
            bool original, NetworkConnectionToClient remote, int generation, bool research, bool resetShoppingRound)
        {
            GameObject staging = null;
            bool commitStarted = false;
            bool applied = false;
            bool completed = false;
            var spawnProofs = remote == null ? null : new List<SpawnProof>(m_SpawnedNetObjsList.Count);
            try
            {
                m_LayoutInteractionGuard = new ProductLayoutInteractionGuard();
                foreach (var source in m_SpawnedNetObjsList)
                    if (!m_LayoutInteractionGuard.TryAdd(source.m_Instance))
                    {
                        RejectLayout("Release all products before loading or restarting a round.");
                        return;
                    }
                // Build and validate every replacement BEFORE unspawning live stock.
                staging = new GameObject("FixedLayoutStaging");
                staging.SetActive(false);
                var replacements = new List<NetworkSpawnObj>();
                foreach (var source in m_SpawnedNetObjsList.OrderBy(item => item.id))
                {
                    var pose = snapshot.Placements[source.id];
                    var clone = Instantiate(source.id, source.m_Prefab, source.m_Config,
                        pose.Position, Quaternion.Euler(pose.Rotation), staging.transform);
                    clone.SetActive(true); // inactive parent keeps physics and OnEnable dormant
                    if (clone.GetComponent<NetworkIdentity>() == null
                        || clone.GetComponentsInChildren<Product>(true).Length != 1)
                        throw new InvalidOperationException("Product prefab has no unique network Product: " + source.id);
                    replacements.Add(new NetworkSpawnObj { id = source.id, m_Config = source.m_Config,
                        m_Prefab = source.m_Prefab, m_IsLoadAsAssetOnly = true, m_Instance = clone });
                }
                bool studyV4 = resetShoppingRound && m_PendingStudyV4;
                List<TaskVo> studyTasks = studyV4 ? ResearchStudyV4Rules.CreateForRound(m_PendingStudyRound) : null;
                string definitionHash = resetShoppingRound
                    ? (studyV4 ? ResearchStudyV4Rules.ComputeDefinitionHash(studyTasks)
                        : ResearchShoppingRoundRules.ComputeDefinitionHash(
                            ResearchShoppingRoundRules.CreateForLayout(snapshot.LayoutId, m_TasksListObj.GetComponent<TaskList>().m_TaskList)))
                    : "";
                m_LayoutRequest = new LayoutControl { scene = m_CurSelSceneId, token = Guid.NewGuid().ToString("N"),
                    version = resetShoppingRound ? (studyV4 ? ResearchStudyV4Rules.ProtocolVersion : ResearchShoppingRoundRules.ProtocolVersion) : 1,
                    layoutId = snapshot.LayoutId,
                    shoppingCatalogVersion = resetShoppingRound ? (studyV4 ? ResearchStudyV4Rules.CatalogVersion : ResearchShoppingRoundRules.CatalogVersion) : 0,
                    shoppingDefinitionHash = definitionHash,
                    studyId = studyV4 ? StudyId : "",
                    group = studyV4 ? m_PendingStudyGroup : "",
                    startConfig = studyV4 ? m_PendingStudyStartConfig : 0,
                    roundIndex = studyV4 ? m_PendingStudyRound : 0,
                    shoppingListId = studyV4 ? (StudyId + "-" + snapshot.LayoutId) : "",
                    shoppingListHash = definitionHash,
                    phase = "prepare", hash = snapshot.LayoutHash, count = replacements.Count,
                    resetShoppingRound = resetShoppingRound, researchMode = research };
                m_LayoutReply = null;
                if (remote != null && !await WaitForLayoutReply("ready", generation, remote))
                {
                    if (generation == m_LayoutGeneration)
                        RejectLayout(m_LayoutReply?.reason ?? m_LayoutProgress ?? "Quest did not confirm. Update/reconnect Quest; original layout retained.");
                    return;
                }
                if (generation != m_LayoutGeneration || !m_IsTrialStarted) return;
                // Preparing can wait several seconds. Recheck local task state
                // immediately before modifying any network object.
                string businessBlocker = resetShoppingRound ? ValidateResearchShoppingTasks() : GetLayoutBusinessBlocker();
                if (studyV4 && businessBlocker == null)
                    businessBlocker = GetLayoutBusinessBlocker(allowStudyRoundTransition: true);
                if (businessBlocker != null) { RejectLayout(businessBlocker); return; }
                ProductMovementRecorder.Instance.BeginLayoutReset();
                m_LayoutSyncStatus = remote != null ? "pending" : "pc-only";
                if (resetShoppingRound)
                {
                    m_ShoppingRoundReady = false;
                    m_TasksListObj.GetComponent<TaskList>().SetResearchRoundToken("");
                    m_LayoutRequest.roundInvalidated = true;
                }
                commitStarted = true;
                if (!TryCommitProductLayout(snapshot, replacements, original, spawnProofs)) return;
                applied = true;
                m_ResearchProductLayoutActive = research;
                if (resetShoppingRound) ClearShoppingRoundReferences();
                ProductMovementRecorder.Instance.EndLayoutReset(true);
                if (remote != null)
                {
                    m_LayoutStatus = snapshot.LayoutId + " loaded on PC; verifying Quest spawns.";
                    m_LayoutRequest.phase = "verify";
                    m_LayoutRequest.hash = HashSpawns(spawnProofs);
                    m_LayoutReply = null;
                    if (!await WaitForLayoutReply("applied", generation, remote))
                    {
                        if (generation == m_LayoutGeneration)
                        {
                            SetProductLayoutSyncStatus("failed");
                            m_LayoutStatus = "PC applied " + snapshot.LayoutId + "; Quest NOT confirmed. "
                                + (m_LayoutReply?.reason ?? m_LayoutProgress ?? "No verify reply. Check the Quest connection before searching.");
                        }
                        return;
                    }
                }
                if (generation == m_LayoutGeneration && resetShoppingRound)
                {
                    ResetResearchShoppingTasks();
                    if (remote != null)
                    {
                        // Mirror SyncList updates may be flushed AFTER an RPC.
                        // Do not release the guard until Quest sees all five new
                        // task states, rather than merely receiving a reset RPC.
                        m_LayoutStatus = snapshot.LayoutId + " positions verified; waiting for Quest shopping list.";
                        m_LayoutRequest.phase = "tasks";
                        m_LayoutRequest.hash = studyV4
                            ? ResearchStudyV4Rules.ComputeFullHash(m_TasksListObj.GetComponent<TaskList>().m_TaskList)
                            : ResearchShoppingRoundRules.ComputeFullHash(m_TasksListObj.GetComponent<TaskList>().m_TaskList);
                        m_LayoutReply = null;
                        if (!await WaitForLayoutReply("tasksReady", generation, remote))
                        {
                            if (generation == m_LayoutGeneration)
                            {
                                SetProductLayoutSyncStatus("failed");
                                m_LayoutStatus = "Layout applied, but Quest shopping list NOT confirmed. " +
                                    (m_LayoutReply?.reason ?? m_LayoutProgress ?? "Reconnect and load the round again before recording.");
                            }
                            return;
                        }
                    }
                }
                if (generation == m_LayoutGeneration)
                {
                    if (remote != null) SetProductLayoutSyncStatus("verified");
                    completed = true;
                    m_ShoppingRoundReady = true;
                    m_LayoutStatus = snapshot.LayoutId + (remote != null
                        ? " applied and verified on PC + Quest." : " applied on PC only (no Quest connected).");
                }
            }
            catch (Exception exception)
            {
                if (generation == m_LayoutGeneration)
                {
                    SetProductLayoutSyncStatus("failed");
                    m_LayoutStatus = "Layout failed: " + exception.Message;
                }
                Log.Error("[FixedLayout] " + exception);
            }
            finally
            {
                if (staging != null) Object.Destroy(staging);
                if (generation == m_LayoutGeneration)
                {
                    if (remote != null && m_LayoutRequest != null && NetworkServer.active)
                    {
                        m_LayoutRequest.phase = "release";
                        m_LayoutRequest.ok = completed;
                        m_LayoutRequest.previousLayoutIntact = !commitStarted;
                        SendLayoutControl(m_LayoutRequest, ECallState.CLIENT_RPC);
                    }
                    bool completedStudyV4 = completed && resetShoppingRound && m_PendingStudyV4;
                    string completedStudyGroup = m_PendingStudyGroup;
                    int completedStudyStart = m_PendingStudyStartConfig;
                    int completedStudyRound = m_PendingStudyRound;
                    if (completedStudyV4)
                    {
                        m_ActiveStudyGroup = completedStudyGroup;
                        m_ActiveStudyStartConfig = completedStudyStart;
                        m_ActiveStudyRound = completedStudyRound;
                    }
                    m_LayoutRequest = null; m_LayoutReply = null;
                    m_PendingStudyV4 = false;
                    m_LayoutInteractionGuard?.Dispose();
                    m_LayoutInteractionGuard = null;
                    ProductMovementRecorder.Instance.EndLayoutReset(applied);
                    m_ProductLayoutResetInProgress = false;
                    if (completed)
                    {
                        ProductMovementRecorder.Instance.RecordShoppingListSnapshot();
                        if (completedStudyV4)
                        {
                            string listHash = ResearchStudyV4Rules.ComputeDefinitionHash(
                                m_TasksListObj.GetComponent<TaskList>().m_TaskList);
                            ProductMovementRecorder.Instance.RecordStudyEvent(
                                "RoundPrepared", roundIndex: completedStudyRound,
                                studyId: StudyId, group: completedStudyGroup,
                                startConfig: completedStudyStart,
                                shoppingListId: StudyId + "-" + snapshot.LayoutId,
                                shoppingListHash: listHash,
                                reason: "layout_and_tasks_verified");
                            ProductMovementRecorder.Instance.RecordStudyEvent(
                                "SceneRevealed", roundIndex: completedStudyRound,
                                studyId: StudyId, group: completedStudyGroup,
                                startConfig: completedStudyStart,
                                reason: "interaction_released");
                        }
                        if (resetShoppingRound) NotifyShoppingRoundReset();
                    }
                }
            }
        }

        private void SetProductLayoutSyncStatus(string status)
        {
            m_LayoutSyncStatus = status;
            ProductMovementRecorder.Instance.UpdateLayoutSyncStatus(m_ProductLayoutRevision, status);
        }

        private static bool IsLiveServerProduct(GameObject instance)
        {
            if (instance == null) return false;
            var identity = instance.GetComponent<NetworkIdentity>();
            return identity != null && identity.netId != 0 && identity.isServer
                && NetworkServer.spawned.TryGetValue(identity.netId, out var registered)
                && registered == identity;
        }

        private static void SpawnAndVerifyProduct(NetworkSpawnObj item)
        {
            if (item.m_Instance == null)
                throw new InvalidOperationException("Product instance is missing: " + item.id);
            item.m_Instance.SetActive(true);
            if (!IsLiveServerProduct(item.m_Instance)) NetworkServer.Spawn(item.m_Instance);
            // Mirror Spawn is void and can log an error then return. Never treat
            // such a refusal as a successful layout, especially in PC-only mode.
            if (!IsLiveServerProduct(item.m_Instance))
                throw new InvalidOperationException("Network spawn failed for product " + item.id);
        }

        private bool TryCommitProductLayout(FixedProductLayoutCatalog.Snapshot snapshot,
            List<NetworkSpawnObj> replacements, bool original, List<SpawnProof> spawnProofs)
        {
            var previous = m_SpawnedNetObjsList;
            var previousPlacements = m_ActiveProductPlacements;
            int previousRevision = m_ProductLayoutRevision;
            string previousDifficulty = m_LayoutDifficulty;
            string previousId = m_LayoutId;
            string previousHash = m_LayoutHash;
            int previousVersion = m_LayoutVersion;
            try
            {
                // One main-thread batch with no await/physics step. UnSpawn keeps
                // the actual old instances available until the commit succeeds.
                foreach (var item in previous)
                {
                    item.m_Instance.SetActive(false);
                    NetworkServer.UnSpawn(item.m_Instance);
                    if (IsLiveServerProduct(item.m_Instance))
                        throw new InvalidOperationException("Could not unspawn product " + item.id);
                }
                m_SpawnedNetObjsList = replacements;
                foreach (var item in replacements)
                {
                    item.m_Instance.transform.SetParent(null, true);
                    SpawnAndVerifyProduct(item);
                    // Mirror sends local pose synchronously during Spawn. Snapshot it
                    // now, before guarding other objects or synchronizing physics.
                    spawnProofs?.Add(new SpawnProof { Id = item.id,
                        NetId = item.m_Instance.GetComponent<NetworkIdentity>().netId,
                        Position = item.m_Instance.transform.localPosition,
                        Rotation = item.m_Instance.transform.localRotation });
                    if (m_LayoutInteractionGuard != null && !m_LayoutInteractionGuard.TryAdd(item.m_Instance, true))
                        throw new InvalidOperationException("Could not guard new product " + item.id);
                }
                Physics.SyncTransforms();
                m_ActiveProductPlacements = snapshot.Placements.ToDictionary(pair => pair.Key,
                    pair => new SpawnPlacement { Position = pair.Value.Position, Rotation = pair.Value.Rotation });
                ++m_ProductLayoutRevision;
                m_LayoutDifficulty = snapshot.Difficulty;
                m_LayoutId = snapshot.LayoutId;
                m_LayoutHash = snapshot.LayoutHash;
                m_LayoutVersion = snapshot.LayoutVersion;
                RecordProductLayoutEvent(original ? "OriginalLayoutRestored" : "FixedLayoutLoaded", 0);
            }
            catch (Exception exception)
            {
                SetProductLayoutSyncStatus("failed");
                var recoveryErrors = new List<string>();
                // Continue cleanup/restoration after an individual failure so a
                // single bad object cannot abandon all remaining shelf stock.
                foreach (var item in replacements)
                {
                    try
                    {
                        if (item.m_Instance == null) continue;
                        item.m_Instance.SetActive(false);
                        if (IsLiveServerProduct(item.m_Instance)) NetworkServer.Destroy(item.m_Instance);
                        else Object.Destroy(item.m_Instance);
                    }
                    catch (Exception cleanupError) { recoveryErrors.Add("cleanup " + item.id + ": " + cleanupError.Message); }
                }
                m_SpawnedNetObjsList = previous;
                m_ActiveProductPlacements = previousPlacements;
                m_LayoutDifficulty = previousDifficulty;
                m_LayoutId = previousId;
                m_LayoutHash = previousHash;
                m_LayoutVersion = previousVersion;
                foreach (var item in previous)
                {
                    try { SpawnAndVerifyProduct(item); }
                    catch (Exception restoreError) { recoveryErrors.Add("restore " + item.id + ": " + restoreError.Message); }
                }
                Physics.SyncTransforms();
                // Preserve condition metadata, but a respawn/rollback is a new
                // replay boundary. The recorder captures actual restored poses.
                m_ProductLayoutRevision = Math.Max(m_ProductLayoutRevision, previousRevision) + 1;
                try { RecordProductLayoutEvent("LayoutApplyRolledBack", 0); }
                catch (Exception recordError) { recoveryErrors.Add("rollback record: " + recordError.Message); }
                m_LayoutStatus = recoveryErrors.Count == 0
                    ? "Layout failed; previous PC layout restored. Quest restoration NOT confirmed. Reconnect/start a new trial. " + exception.Message
                    : "Layout failed AND recovery is incomplete. Stop this trial. " + string.Join("; ", recoveryErrors);
                Log.Error("[FixedLayout] " + m_LayoutStatus + "\n" + exception);
                return false;
            }

            // They have already been unspawned. Destroying server-only backups
            // now must not send a second network destroy for the old identities.
            foreach (var item in previous) Object.Destroy(item.m_Instance);
            return true;
        }
#else
        private LayoutControl m_QuestLayoutRequest;
        private string m_QuestRoundAppliedToken;
        private string m_QuestStudyReleasedToken;
        private string m_QuestMappedToken;
        private string m_QuestVerifiedHash;
        private int m_QuestSpawnGeneration, m_QuestVerifiedGeneration;
        private List<SpawnProof> m_QuestVerifiedProducts;
        private LayoutControl m_QuestVerifyWaitingForMap;
        private float m_FirstCompleteMismatch = -1f;
        private LayoutControl m_QuestReleaseWaitingForMap;

        private static bool QuestMapReady => !EyeHitColliderTransport.RequiresSnapshotAcknowledgement ||
            EyeHitColliderTransport.IsCurrentSnapshotAcknowledged(EyeHitColliderRegistry.SessionId,
                EyeHitColliderRegistry.SceneLoadEpoch);
        private bool m_QuestMappingUncertain;
        private bool m_QuestCanRestorePreviousMapping;
        // A rejected prepare can resume the existing round. Keep its identity
        // while the input gate is temporarily held, until the stock is replaced.
        internal static string QuestStudyReleasedToken => HasInstance && Instance.m_ShoppingRoundReady
            ? Instance.m_QuestStudyReleasedToken : null;
        private float m_QuestLayoutDeadline;
        private readonly Dictionary<uint, SpawnProof> m_LayoutSpawnProofs = new Dictionary<uint, SpawnProof>();
        public static string ProductLayoutStatus => "Layouts are controlled by the PC.";
        public static string ProductLayoutId => "REMOTE";
        public static bool ProductLayoutBusy => Instance != null && Instance.m_QuestLayoutRequest != null;
        public static bool ProductLayoutRecordingAllowed => true;
        public static bool ProductLayoutAvailable => false;
        public static bool RequestOriginalProductLayout() => false;
        public static bool RequestProductLayoutReset() => false;
        public static bool RequestResearchProductLayout(string materialSet, int round) => false;
        public static bool RequestStudyV4ProductLayout(string group, int startConfig, int round) => false;
        public static bool RequestCurrentProductLayoutRestore() => false;

        private void RegisterLayoutSpawn(SpawnMessage message, GameObject instance)
        {
            ++m_QuestSpawnGeneration;
            m_LayoutSpawnProofs[message.netId] = new SpawnProof {
                NetId = message.netId, Position = message.position, Rotation = message.rotation };
            if (m_LayoutInteractionGuard != null) m_LayoutInteractionGuard.TryAdd(instance, true);
            if (m_QuestLayoutRequest != null && m_QuestLayoutRequest.resetShoppingRound)
                m_ShoppingRoundReady = false;
        }

        private void HandleQuestLayoutControl(LayoutControl request)
        {
            if (request.phase != "prepare" && m_QuestLayoutRequest != null
                && request.token == m_QuestLayoutRequest.token
                && (request.version != m_QuestLayoutRequest.version
                    || request.layoutId != m_QuestLayoutRequest.layoutId
                    || request.shoppingCatalogVersion != m_QuestLayoutRequest.shoppingCatalogVersion
                    || request.shoppingDefinitionHash != m_QuestLayoutRequest.shoppingDefinitionHash
                    || request.shoppingListHash != m_QuestLayoutRequest.shoppingListHash
                    || request.studyId != m_QuestLayoutRequest.studyId
                    || request.group != m_QuestLayoutRequest.group
                    || request.startConfig != m_QuestLayoutRequest.startConfig
                    || request.roundIndex != m_QuestLayoutRequest.roundIndex)) return;
            if (request.phase == "release")
            {
                if (m_QuestLayoutRequest?.token == request.token)
                {
                    if (request.ok)
                    {
                        // Matched PCs reach release only after the geometry verification below.
                        // Keep an explicit epoch on older layout controllers that skip verify.
                        if (m_QuestMappedToken != request.token)
                        {
                            EyeHitColliderRegistry.ApplyLayout(request.layoutId);
                            m_QuestMappedToken = request.token;
                        }
                        // The eye sender can restart between applied/tasksReady and release.
                        // In that case wait for the new session's own table before displaying a cue.
                        if (!QuestMapReady)
                        {
                            m_QuestReleaseWaitingForMap = request;
                            return;
                        }
                        m_QuestMappingUncertain = false;
                    }
                    else if (request.previousLayoutIntact && m_QuestCanRestorePreviousMapping)
                    {
                        EyeHitColliderRegistry.CancelLayoutTransition();
                        m_QuestMappingUncertain = false;
                    }
                    else EyeHitColliderRegistry.BeginLayoutTransition();
                    // A partial commit or timed-out transaction stays unbound until
                    // another verified release. Never attribute those samples to the old shelf.
                    bool notifyRound = request.ok && m_QuestRoundAppliedToken == request.token;
                    if ((request.version == ResearchShoppingRoundRules.ProtocolVersion
                        || request.version == ResearchStudyV4Rules.ProtocolVersion) && request.roundInvalidated)
                        m_ShoppingRoundReady = request.ok;
                    if (m_QuestRoundAppliedToken == request.token)
                        m_ShoppingRoundReady = request.ok;
                    if (notifyRound || request.roundInvalidated)
                        m_QuestStudyReleasedToken = notifyRound && request.version == ResearchStudyV4Rules.ProtocolVersion
                            ? request.token : null;
                    ReleaseQuestLayoutGuard();
                    // A restored legacy form must see the final input gate,
                    // otherwise its buttons can stay disabled after Busy ends.
                    if (notifyRound) NotifyShoppingRoundReset();
                }
                return;
            }
            if (request.phase == "prepare")
            {
                if (request.resetShoppingRound)
                {
                    string catalogError = ValidateQuestShoppingPrepare(request);
                    if (catalogError != null)
                    {
                        ReplyLayout(request, "ready", false, catalogError);
                        return;
                    }
                }
                if (m_QuestLayoutRequest?.token == request.token)
                {
                    m_QuestLayoutDeadline = Time.realtimeSinceStartup + 12f;
                    ReplyLayout(request, "ready", true, "");
                    return;
                }
                ReleaseQuestLayoutGuard();
                string businessBlocker = (request.version == ResearchShoppingRoundRules.ProtocolVersion
                    || request.version == ResearchStudyV4Rules.ProtocolVersion) && request.resetShoppingRound
                    ? null : GetLayoutBusinessBlocker();
                if (businessBlocker != null)
                {
                    ReplyLayout(request, "ready", false, businessBlocker);
                    return;
                }
                var roots = NetworkClient.spawned.Values.Where(identity => identity != null
                    && identity.gameObject.activeInHierarchy && identity.GetComponentInChildren<Product>() != null).ToList();
                if (roots.Count != request.count || request.count <= 0)
                {
                    ReplyLayout(request, "preparePending", false,
                        $"Waiting for Quest stock before reset ({roots.Count}/{request.count} active products).");
                    return;
                }
                bool ready = true;
                m_LayoutInteractionGuard = new ProductLayoutInteractionGuard();
                foreach (var identity in roots)
                    if (!m_LayoutInteractionGuard.TryAdd(identity.gameObject)) ready = false;
                if (!ready)
                {
                    ReleaseQuestLayoutGuard();
                    ReplyLayout(request, "ready", false, "Release all products and wait for scene loading.");
                    return;
                }
                m_QuestMappedToken = null;
                m_QuestCanRestorePreviousMapping = !m_QuestMappingUncertain;
                m_QuestMappingUncertain = true;
                EyeHitColliderRegistry.BeginLayoutTransition();
                m_QuestLayoutRequest = request;
                m_QuestLayoutDeadline = Time.realtimeSinceStartup + 12f;
                ReplyLayout(request, "ready", true, "");
            }
            else if (request.phase == "verify" && m_QuestLayoutRequest?.token == request.token)
            {
                m_QuestLayoutDeadline = Time.realtimeSinceStartup + 12f;
                if (request.count != m_QuestLayoutRequest.count)
                {
                    ReplyLayout(request, "applied", false, "Verification count differs from the prepared layout.");
                    return;
                }
                if (m_QuestMappedToken != request.token)
                {
                    if (!VerifyQuestSpawnProofs(request)) return;
                    if ((request.version == ResearchShoppingRoundRules.ProtocolVersion
                        || request.version == ResearchStudyV4Rules.ProtocolVersion) && request.resetShoppingRound)
                    {
                        ClearShoppingRoundReferences();
                        m_ResearchProductLayoutActive = request.researchMode;
                        m_ShoppingRoundReady = false;
                        m_QuestRoundAppliedToken = request.token;
                    }
                    EyeHitColliderRegistry.ApplyLayout(request.layoutId);
                    m_QuestMappedToken = request.token;
                    m_QuestVerifiedHash = request.hash;
                    m_QuestVerifiedGeneration = m_QuestSpawnGeneration;
                }
                if (m_QuestVerifiedHash != request.hash)
                {
                    ReplyLayout(request, "applied", false, "Spawn proof changed within an already verified transaction.");
                    return;
                }
                if (QuestMapReady) ReplyVerifiedQuestLayout(request);
                else
                {
                    m_QuestVerifyWaitingForMap = request;
                    string reason = EyeHitColliderRegistry.SessionId == 0
                        ? "Waiting for the Quest eye source. Resume the experiment in the headset."
                        : $"Quest positions verified; waiting for PC to save eye collider snapshot (epoch {EyeHitColliderRegistry.SceneLoadEpoch}).";
                    ReplyLayout(request, "verifyPending", false, reason);
                }
            }
            else if (request.phase == "tasks" && (request.version == ResearchShoppingRoundRules.ProtocolVersion
                || request.version == ResearchStudyV4Rules.ProtocolVersion)
                && m_QuestLayoutRequest?.token == request.token && m_QuestRoundAppliedToken == request.token)
            {
                m_QuestLayoutDeadline = Time.realtimeSinceStartup + 12f;
                var lists = NetworkClient.spawned.Values.Where(identity => identity != null)
                    .Select(identity => identity.GetComponent<TaskList>()).Where(list => list != null).ToList();
                // No negative ACK for a still-pending SyncList: the PC retries
                // until synchronization completes or its deadline expires.
                bool validList = request.version == ResearchStudyV4Rules.ProtocolVersion
                    ? ResearchStudyV4Rules.IsValid(lists.Count == 1 ? lists[0].m_TaskList : null)
                    : (lists.Count == 1 && ResearchShoppingRoundRules.IsValidForLayout(request.layoutId, lists[0].m_TaskList));
                string definitionHash = lists.Count == 1
                    ? (request.version == ResearchStudyV4Rules.ProtocolVersion
                        ? ResearchStudyV4Rules.ComputeDefinitionHash(lists[0].m_TaskList)
                        : ResearchShoppingRoundRules.ComputeDefinitionHash(lists[0].m_TaskList)) : string.Empty;
                string fullHash = lists.Count == 1
                    ? (request.version == ResearchStudyV4Rules.ProtocolVersion
                        ? ResearchStudyV4Rules.ComputeFullHash(lists[0].m_TaskList)
                        : ResearchShoppingRoundRules.ComputeFullHash(lists[0].m_TaskList)) : string.Empty;
                if (validList && definitionHash == request.shoppingDefinitionHash
                    && (request.version != ResearchStudyV4Rules.ProtocolVersion || lists[0].ResearchRoundToken == request.token)
                    && fullHash == request.hash)
                    ReplyLayout(request, "tasksReady", true, "");
                else
                    ReplyLayout(request, "tasksPending", false, "Waiting for the Quest shopping list and this round's token to synchronize.");
            }
        }

        // The initial Mirror spawn batch may not yet have run every Product SyncVar /
        // OnStartClient. An incomplete observation is not a terminal layout rejection.
        private bool VerifyQuestSpawnProofs(LayoutControl request)
        {
            var proofs = new List<SpawnProof>(request.count);
            int active = 0;
            string mismatch = null;
            foreach (var identity in NetworkClient.spawned.Values)
            {
                if (identity == null || !identity.gameObject.activeInHierarchy) continue;
                var product = identity.GetComponentInChildren<Product>();
                if (product == null) continue;
                ++active;
                if (product.Id <= 0 || !m_LayoutSpawnProofs.TryGetValue(identity.netId, out var proof)) continue;
                proof.Id = product.Id;
                proofs.Add(proof);
                if (mismatch == null && (Vector3.Distance(identity.transform.localPosition, proof.Position) > 0.001f
                    || Quaternion.Angle(identity.transform.localRotation, proof.Rotation) > 0.1f))
                    mismatch = $"Quest product {product.Id} differs from its spawn pose.";
            }
            if (active != request.count || proofs.Count != request.count)
            {
                m_FirstCompleteMismatch = -1f;
                ReplyLayout(request, "verifyPending", false,
                    $"Waiting for Quest spawns: {active} active, {proofs.Count}/{request.count} identified.");
                return false;
            }
            if (mismatch == null && HashSpawns(proofs) != request.hash)
                mismatch = "Quest spawn product IDs, network IDs or poses differ from PC.";
            if (mismatch != null)
            {
                if (m_FirstCompleteMismatch < 0f) m_FirstCompleteMismatch = Time.realtimeSinceStartup;
                bool persistent = Time.realtimeSinceStartup - m_FirstCompleteMismatch >= 2f;
                ReplyLayout(request, persistent ? "applied" : "verifyPending", false, mismatch);
                return false;
            }
            m_QuestVerifiedProducts = proofs;
            return true;
        }

        private void ReplyVerifiedQuestLayout(LayoutControl request)
        {
            m_QuestVerifyWaitingForMap = null;
            // Initial positions were already proven at the transaction boundary.
            // Recheck ownership/membership, not the accumulating post-spawn motion.
            bool sameStock = m_QuestVerifiedGeneration == m_QuestSpawnGeneration &&
                m_QuestVerifiedProducts != null && m_QuestVerifiedProducts.TrueForAll(
                    p => m_LayoutSpawnProofs.ContainsKey(p.NetId));
            ReplyLayout(request, "applied", sameStock,
                sameStock ? "" : "Quest stock was replaced while saving its verified collider snapshot.");
        }

        private static string ValidateQuestShoppingPrepare(LayoutControl request)
        {
            if (request.version == ResearchStudyV4Rules.ProtocolVersion)
                return ValidateQuestStudyV4Prepare(request);
            if (request.version != ResearchShoppingRoundRules.ProtocolVersion
                || request.shoppingCatalogVersion != ResearchShoppingRoundRules.CatalogVersion
                || !ResearchShoppingRoundRules.IsKnownLayout(request.layoutId)
                || request.researchMode != (request.layoutId != "ORIGINAL"))
                return "PC/Quest shopping catalog mismatch. Update both applications before loading a layout.";
            var lists = NetworkClient.spawned.Values.Where(identity => identity != null)
                .Select(identity => identity.GetComponent<TaskList>()).Where(list => list != null).ToList();
            if (lists.Count != 1 || !ResearchShoppingRoundRules.IsValid(lists[0].m_TaskList))
                return "Quest shopping list is not ready. Wait for synchronization before loading a layout.";
            var expected = ResearchShoppingRoundRules.CreateForLayout(request.layoutId, lists[0].m_TaskList);
            if (ResearchShoppingRoundRules.ComputeDefinitionHash(expected) != request.shoppingDefinitionHash)
                return "PC/Quest target definitions or artwork differ. Update both applications; current layout retained.";
            return null;
        }

        private static string ValidateQuestStudyV4Prepare(LayoutControl request)
        {
            if (request.shoppingCatalogVersion != ResearchStudyV4Rules.CatalogVersion
                || !ResearchStudyV4Rules.IsKnownLayout(request.layoutId)
                || request.researchMode != true
                || request.studyId != StudyId
                || ResearchStudyV4Rules.NormalizeGroup(request.group).Length == 0
                || request.startConfig < 1 || request.startConfig > ResearchStudyV4Rules.StartConfigCount
                || request.roundIndex < 1 || request.roundIndex > ResearchStudyV4Rules.RoundCount
                || request.layoutId != ResearchStudyV4Rules.GetLayoutId(request.group, request.startConfig, request.roundIndex)
                || request.shoppingListId != StudyId + "-" + request.layoutId)
                return "PC/Quest V4 study metadata mismatch. Update both applications before loading a layout.";
            var lists = NetworkClient.spawned.Values.Where(identity => identity != null)
                .Select(identity => identity.GetComponent<TaskList>()).Where(list => list != null).ToList();
            if (lists.Count != 1) return "Quest V4 task list object is not ready. Wait for scene synchronization.";
            // The PC commits the new V4 list after the spawn verify phase. During
            // prepare Quest may still expose the previous list; the tasks phase
            // performs the strict eight-target/hash check before release.
            {
                string definitionHash = ResearchStudyV4Rules.ComputeDefinitionHash(ResearchStudyV4Rules.CreateForRound(request.roundIndex));
                if (definitionHash != request.shoppingDefinitionHash || definitionHash != request.shoppingListHash)
                    return "PC/Quest V4 target definitions or artwork differ. Current layout retained.";
            }
            return null;
        }

        private void ReplyLayout(LayoutControl request, string phase, bool ok, string reason)
        {
            SendLayoutControl(new LayoutControl { version = request.version, scene = request.scene, token = request.token,
                phase = phase, ok = ok, reason = reason, layoutId = request.layoutId,
                shoppingCatalogVersion = request.shoppingCatalogVersion,
                shoppingDefinitionHash = request.shoppingDefinitionHash,
                studyId = request.studyId, group = request.group,
                startConfig = request.startConfig, roundIndex = request.roundIndex,
                shoppingListId = request.shoppingListId, shoppingListHash = request.shoppingListHash }, ECallState.CMD);
        }

        private void ReleaseQuestLayoutGuard()
        {
            m_LayoutInteractionGuard?.Dispose();
            m_LayoutInteractionGuard = null;
            m_QuestLayoutRequest = null;
            m_QuestReleaseWaitingForMap = null;
            m_QuestVerifyWaitingForMap = null;
            m_QuestVerifiedProducts = null;
            m_FirstCompleteMismatch = -1f;
        }

#endif

        private void UpdateProductLayoutState()
        {
#if !MANAGER_SERVER
            if (m_QuestLayoutRequest != null && (!NetworkClient.isConnected || Time.realtimeSinceStartup > m_QuestLayoutDeadline))
            {
                EyeHitColliderRegistry.BeginLayoutTransition();
                if (m_QuestReleaseWaitingForMap != null)
                {
                    m_ShoppingRoundReady = false;
                    Log.Warning("[EyeHitColliders] Layout release expired before the new eye session's snapshot receipt.");
                }
                ReleaseQuestLayoutGuard();
            }
            else if (m_QuestVerifyWaitingForMap != null && QuestMapReady)
                ReplyVerifiedQuestLayout(m_QuestVerifyWaitingForMap);
            else if (m_QuestReleaseWaitingForMap != null && QuestMapReady)
                HandleQuestLayoutControl(m_QuestReleaseWaitingForMap);
#endif
        }

        private void ClearProductLayoutState()
        {
            ++m_LayoutGeneration;
            m_LayoutInteractionGuard?.Dispose();
            m_LayoutInteractionGuard = null;
            m_LayoutStatus = "Original layout. Select V4 F/G, start configuration and round, then Load.";
            m_ResearchProductLayoutActive = false;
            m_ShoppingRoundReady = true;
#if MANAGER_SERVER
            m_LayoutRequest = null; m_LayoutReply = null;
            m_LayoutId = "ORIGINAL"; m_LayoutDifficulty = ""; m_LayoutHash = ""; m_LayoutVersion = 1;
            m_LayoutSyncStatus = "unknown";
            m_PendingStudyV4 = false; m_PendingStudyGroup = ""; m_PendingStudyStartConfig = 0; m_PendingStudyRound = 0;
            m_ActiveStudyGroup = ""; m_ActiveStudyStartConfig = 0; m_ActiveStudyRound = 0;
#else
            m_QuestLayoutRequest = null;
            m_QuestReleaseWaitingForMap = null;
            m_QuestVerifyWaitingForMap = null;
            m_QuestVerifiedProducts = null;
            m_FirstCompleteMismatch = -1f;
            m_QuestRoundAppliedToken = null;
            m_QuestStudyReleasedToken = null;
            m_QuestMappingUncertain = true;
            EyeHitColliderRegistry.BeginLayoutTransition();
            m_LayoutSpawnProofs.Clear();
#endif
        }
    }
}
