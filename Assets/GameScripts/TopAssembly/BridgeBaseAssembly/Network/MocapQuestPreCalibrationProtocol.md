# Quest–Nokov 空间对齐预校正 Protocol

版本：1.0
适用模块：`MocapQuestSpatialAlignment`、`MocapQuestPreCalibrationProtocol`

## 1. 目的

在正式实验前估计“头显上的 Nokov 刚体坐标系 → 受试者双眼中心”的固定外参，并保存为 Quest 本地标定文件。运行时对齐模块利用该外参，把 Quest SLAM 中的头和手映射到 Nokov/Unity 实验世界。

预校正与运行时对齐完全分离：执行 Protocol 时，对齐模块会关闭；候选结果必须由实验人员明确接受后才覆盖保存。接受后默认只进入 `MonitorOnly`，不会立即移动 VR 场景。

## 2. 硬件和软件前提

- Quest Pro 外壳固定安装 Nokov 刚体标记簇，实验期间不得移动标记簇。
- Nokov 中建立对应刚体，并记录其整数 `RigidBodyId`。
- Quest 与动捕服务网络连通，`StreamingClient` 能持续收到该刚体。
- `MotionCapAvatar/avatar_001` 已启用，Humanoid Animator、左右眼骨骼可用。
- 受试者已正确穿戴动捕设备和 Quest Pro。
- 标定区域无明显遮挡，并在地面标出固定站立点和正前方向。

## 3. 角色分工

实验人员：

1. 检查网络、动捕质量、刚体 ID 和标记簇牢固程度。
2. 通过 Proxima/运行时 Inspector 操作 Protocol 的 Begin、Confirm 和 Accept。
3. 审核位置与旋转 RMS，不合格时重新执行。
4. 接受后先在 `MonitorOnly` 检查残差，再选择对齐方式。

受试者：

1. 双脚站在标定点，身体自然直立。
2. 头部保持自然姿态，目视标记的正前方。
3. 听到实验人员提示后保持静止，直到采集结束。

## 4. 标准操作步骤

1. 在 `MocapQuestSpatialAlignment` 上调用 `SetRigidBodyId(id)`；刚体 ID 会保存到 PlayerPrefs。
2. 在 `MocapQuestPreCalibrationProtocol` 上执行 `BeginProtocol()`。
3. 等待状态进入 `WaitingForParticipantReady`。若一直停留在 `WaitingForReferences`，根据 `LastFailureReason` 检查动捕刚体、数字人和眼骨骼。
4. 引导受试者站上标定点、自然直立并目视正前方。
5. 实验人员执行 `ConfirmParticipantReady()`。
6. Protocol 自动等待姿态稳定，随后默认采集 3 秒。采集期间发生移动会丢弃本轮样本并重新等待稳定。
7. 状态进入 `WaitingForOperatorAcceptance` 后，检查：
   - `CandidatePositionRms ≤ 0.015 m`
   - `CandidateRotationRms ≤ 2°`
   - 样本数不少于 60
8. 指标合格且过程无异常，执行 `AcceptCandidate()`；否则执行 `RejectCandidate()` 并重新开始。
9. 接受后标定文件保存在：
   `Application.persistentDataPath/MocapQuestAlignment/calibration.json`
10. 默认进入 `MonitorOnly`。让受试者缓慢转头、移动双手，检查 `LastPositionResidual` 和 `LastYawResidual`。

## 5. 运行时对齐模式

- `MonitorOnly`：只计算残差，不修改 Quest Rig；用于基线采集和算法调试。
- `SnapOnceOnEnable`：获得第一组有效数据时对齐一次，之后只监测。
- `Continuous`：在死区外执行低通、限速的持续校正；较大误差默认阻止自动应用。
- `ApplySingleCorrection()`：由实验人员明确请求一次强制校正，可处理初始大偏差或 Quest 重新定位。
- `DisableAlignment()`：停止算法更新；是否恢复启用前根位姿由 `Restore Original Root Pose When Disabled` 决定。

正式实验进入场景后，电脑管理端左下角会显示折叠的 `Mocap Controls` 标题条。鼠标移入标题条后向上展开控制项，鼠标离开完整面板后自动折叠：

- `Start Alignment`：按当前所选模式启用 Quest 对齐模块。
- `Pause`：暂停算法更新并保留当前对齐根位姿。
- `Align Once`：请求 Quest 明确执行一次校正。
- `Mode`：依次切换 `Monitor Only`、`Snap Once` 和 `Continuous`。
- 状态行：显示 Quest 实际启停状态、运行状态、位置残差、偏航残差和标定有效性。若 Mirror 链路中断，状态会在 3 秒后显示超时。
- `PC Avatar: ON/OFF`：仅切换电脑端数字人的 Renderer，不停止本地动捕骨骼和相机跟随目标。
- `Quest Avatar: ON/OFF`：通过专用 Mirror 消息直接切换已就绪 Quest 端数字人的 Renderer，并等待 Quest 回传实际状态；该链路不依赖场景中的本地玩家对象，重连后也会重新注册。

OFF 不会禁用 `avatar_001`、Animator、Hips、Center 或 Nokov 数据，只使用 `Renderer.forceRenderingOff` 控制画面。明确点击 ON 时会恢复 `avatar_001` 和 `ddmo_*` 渲染层级的 Active 状态以及 Renderer；普通状态轮询不会在大厅场景中擅自激活数字人。该面板通过 Mirror 双向确认 Quest 的实际状态，不采用仅修改电脑端按钮外观的乐观状态。预校正 Protocol 的 Begin、Confirm 和 Accept 仍是独立流程，不会由 `Start Alignment` 自动触发。

## 6. 安全和失败处理

- 标记簇丢失、样本过期或姿态无效时，模块冻结最后位姿，不外推。
- 持续模式下，默认超过 0.25 m 或 15° 的修正不会自动执行，必须由实验人员请求单次校正。
- 对齐只修改 `QuestAlignmentRoot` 的平移和水平偏航，不写入 TrackingSpace，也不累积俯仰/翻滚。
- 每次修改 QuestAlignmentRoot 后会通知 `OVRTrackingResetKeeper` 接受新的参考位姿，防止两个补偿器互相抵消。
- 标记簇在头显上的安装位置改变后，旧标定立即失效，必须重新执行 Protocol。
- 若只有快速运动时错位而静止时正常，应优先检查时间同步和数据延迟，而不是放宽空间校正速度。

## 7. 建议调试顺序

1. `AlignmentEnabled=false`：记录未配准基线。
2. 执行预校正并接受结果。
3. `MonitorOnly`：记录残差，不影响场景。
4. `SnapOnceOnEnable`：验证单次配准。
5. `Continuous`：从较小最大校正速度开始验证长期漂移。
6. 对比各模式下静止 10 分钟、转身、走到场地四角和 Quest 重新定位后的残差。

## 8. 结果记录

每次标定文件包含：刚体 ID、外参位置和旋转、样本数、位置 RMS、旋转 RMS、UTC 时间和方法版本。正式实验应将该 JSON 与本次实验日志一同归档，便于复现实验条件。
