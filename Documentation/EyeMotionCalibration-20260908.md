# 独立眼动—头动采集任务（协议版本 2，2026-09-09 更新）

v2 替代原 46 s 流程：每段先读 10 s 居中说明，再进入纯黑背景、白色固定十字的动作阶段，共 81 s。PC 与 Quest 都需更新；v1 APK 不会执行 v2 控制请求，不能只更新 PC。原 v1 记录仍按 `schemaVersion=1` 分析。

## 用途与边界

在正式实验 Record 之前，采集固定目标注视、头部运动以及头显 NOKOV 刚体的独立短序列，供后处理估计和验证跨设备的有效相对时延。任务完成表示采集流程结束，不表示已经求出校正值、达到某个毫秒精度或完成眼动仪自身的空间校准。

本次未修改四时间戳同步算法、EyesTracking/GazeTracking/QuestPose/手势的既有 CSV 格式，也不调用或改变 NativeFixationDataModule。本任务没有自动回写时间偏移，没有把生理眼动反应延迟解释为设备时钟偏差。

## 操作 protocol

1. 使用包含本功能的 PC 代码和 Quest APK。只连接一台 Quest；进入实验场景，等待原有时钟同步 READY。先完成 Quest 系统眼动校准、佩戴调整和必要的空间重置。
2. 在 NOKOV 中确认头显上固定的刚体正在被追踪，记下其 **Rigid Body ID**。不要用数字人的 Hips 或人体骨架 ID 代替头显刚体 ID。若本次确实没有 NOKOV，可明确填 `-1` 仅采集眼动/HMD；这种文件不能用于 HMD–NOKOV 配对。
3. 在 PC 当前 Collect 界面选择原有保存路径，展开右下角 **Eye / Motion Calibration**，填写刚体 ID，点击 **Start (81 s)**。展开栏目不是启动任务；不需要点击正式 Start Recording，二者互斥。没有头显 NOKOV 刚体时，明确选择仅采眼动/HMD（ID `-1`），不要沿用未经确认的默认 ID `0`。
4. Quest 临时切换为全黑背景，先显示居中说明与倒计时。说明消失后才出现白十字。整个目标面板仍在初始头部前方约 1.5 个 Unity 世界单位，所有阶段保持同一世界位姿，不随头部移动。按 1 Unity 单位 = 1 m 的正常场景尺度使用；受试者保持站位，不抓取物品。虚拟货架、人物、手及其它 UI 暂不渲染；现实空间仍需由操作者确保安全。
5. 说明阶段可以阅读字幕，不要求眼睛固定；进入动作阶段再保持注视白十字。转动要舒适、小幅、自然，不追求速度。每段说明持续 10 s，动作自动开始，无需受试者按键。复用已加载的项目中文字体，所需动态字形在倒计时开始前一次性预热；无法提供全部汉字时回退为大字英文，避免缺字方框，不在采样过程中生成字体图集。

| 起始相对时间 | 阶段 | 操作 |
| --- | --- | --- |
| 0–10 s | Preparing | 阅读静止注视说明 |
| 10–15 s | Baseline | 头部静止、持续注视白十字 |
| 15–25 s | YawInstruction | 阅读左右转头说明 |
| 25–37 s | Yaw | 小幅左右转头，夹杂停顿、改变节奏 |
| 37–47 s | PitchInstruction | 阅读上下点头说明 |
| 47–59 s | Pitch | 小幅上下点头，夹杂停顿、改变节奏 |
| 59–69 s | ValidationInstruction | 阅读换节奏验证说明 |
| 69–81 s | Validation | 用不同节奏重复转头/点头，留作独立验证片段 |

6. 不舒服随时停止：PC 点击 **Cancel**；有控制器时也可按 Quest B/Y。结束后 PC 显示结果与文件路径。确认不是 Failed/Cancelled，再根据研究端质量检查决定是否重做，然后开始正式 Record。
7. 每次更换受试者/重新佩戴、改变跟踪原点或设备链路后重新采集。长实验可在结束后再做一次，用于评估漂移；不会覆盖前一次文件。

任务期间仅临时暂停 `MocapQuestSpatialAlignment` 的校正循环，不调用会恢复旧坐标的 `DisableAlignment()`；完成或取消后恢复组件之前的 enabled 状态。不会停掉动捕驱动数字人、改全局 timeScale 或重置正式任务。

原有空间预校正 protocol 正在执行时拒绝启动。任务中不要执行空间重置、场景切换或手工移动 rig。跟踪坐标变换变化、失焦、暂停、眼动应用采样停顿超过 2 s、NOKOV 选定刚体开头 8 s 无 tracked 样本或已到达帧流中断 3 s、连接故障等会中止并保留部分文件。正在播放的世界内容并未全局暂停，所以应在正式行为任务开始之前执行。

## PC 与 Quest 展示

Quest 说明阶段显示居中字幕与倒计时；动作阶段只显示全黑背景和固定白十字，隐藏字幕、阶段文字、进度条和眼动状态，不显示移动眼动落点，避免阅读/追逐反馈干扰。PC 继续显示同一阶段、进度、质量与输出路径。

2026-09-09 后续修改：PC 标定主画面及面板小预览改为共享一个头显第一视角重建画面。只用同一个标定 Sample 的 HeadRender、TrackingWorld TRS、目标和科研眼射线，复用 Quest 的说明/十字视图；转头时十字在屏幕中的位置会随视角移动，不再是正对目标的固定平面示意。眼点通过科学射线与固定目标平面求交，再由同一样本的相机投影：左眼蓝、右眼橙、融合绿。不使用货架/墙的物理 hit 或旧显示偏移点。眼点只给 PC 操作员看，不发回 Quest。说明阶段不显示眼点。

PC 同时显示融合视线与目标方向的角偏差，不自动判定注视成功，也不是设备精度测量。失效、低置信度、无新眼源、无新头姿/消息时隐藏相应实时画面或标记；源新鲜度在完整消息接收频率记录，避免 10 Hz 预览恰好抽到 repeated 样本而误判停滞。结束/取消/关闭面板所属实验 UI 后恢复原 PC 主画面，F8 的原观察开关不变；标定期间不绘制旧 F8 UDP 眼点，避免混叠。

黑场仅修改本次 Quest 渲染状态：临时隔离任务图层、黑色相机背景、关闭非任务 UI/相机和已有透视/叠加层显示，暂时停用该相机的 URP 后处理。结束、取消、失败或启动异常时恢复进入前的状态。不卸载超市/街道场景、不移动 rig、不清空场景对象、不改时钟或姿态数据、不停止动捕及网络。

PC 画面是 **头部中心位姿重建，不是 Quest 视频镜像**。现有 Sample 没有逐眼投影矩阵/FOV/IPD/compositor timewarp，当前使用明确标注的参考垂直 FOV 85°、16:9、1024×576；不保证逐像素或光学一致。预览和渲染上限约 10 Hz，原状态包约 5 Hz；不能把看到落点更新的时刻或 PC 收包年龄当作物理采集时间/端到端时延。面板收起时主画面仍继续监控，短视口可滚动查看小预览与输出路径。

## 文件和完整性

文件为当前保存根目录下：

```text
Calibration_日期_时间_毫秒_随机后缀/EyeMotionCalibration.csv
```

每次运行独立建目录，文件以 CreateNew 打开，绝不覆盖旧标定。它是独立任务输出，不自动追加到正式实验 `.vbsoedtd` 文件目录索引；研究端如需使用应显式选择这份 CSV。

CSV 为 UTF-8、固定 146 列、区域设置无关的小数格式。v2 将已有 `schemaVersion` 标为 `2`，不添加列，不修改四时间戳映射或 Mirror 消息字段布局。说明与动作阶段均保留原始样本，Eye/Status 行通过 `stage` 区分；Nokov 行独立记录时间而不填阶段，需要离线映射到同一时间轴后划分。后续时延拟合只选动作阶段，不能把阅读说明的眼动混入。`statusValidEyeCount` 只累计动作阶段的有效、非重复双眼样本（仍不是严格质量门槛）。使用 `rowType` 分流，不适用的字段留空：

- `Session`：协议版本与会话开始。
- `Status`：任务状态、阶段、计数、原因；可有 PC 本地产生的状态行。
- `Eye`：一次 Quest **应用层**眼动读取的快照，加上紧随其后读取的 HMD 两套位姿、时钟质量、固定目标与 trackingSpace 变换。
- `Nokov`：所选刚体的一帧 SDK 原始数据，独立记录，不用每个眼动帧的“最近一帧”代替完整动捕流。不能按 CSV 相邻行推断两个设备同时采集。
- `End`：停止原因、acceptedCount、writtenBeforeRow、droppedCount。

正常完成时 PC 验证可靠通道收到的 Eye 数量等于 Quest 发出的 SampleCount。分析仍应检查 End/终态、序列连续性、有效率、SDK 时间重复、丢包/掉帧、各阶段覆盖、raw HMD 是否存在及运动激励是否足够。**有 End 行也不能忽略随后 Flush/Close 失败在 PC 状态/Unity 日志中的报告。** 被强制终止、写盘故障或停止等待超时的文件不可当作完整数据。

`EyeGeometryPacketSequence=0` 在这里表示不适用原有 UDP 包序号；应用采样序号另有保留。重复 SDK 表达时间的应用读取不删除，由 `EyeSourceRepeated` 标出。应用每帧读取一次不保证获得 SDK 内部每一次相机曝光。

## 时间戳语义（不可混用）

| 列/组 | 含义 |
| --- | --- |
| `EyeGeometryReadQuestUnixMs` | 原有主线程 GetEyeGazesState 返回后记录的 Quest 本地 Unix **读取时间**，不是曝光时间 |
| `EyeGeometryReadOvrSeconds` | 与上述读取相邻读取的 OVR 单调时基秒值 |
| `EyeGeometryPoseOvrSeconds` | `GetEyeGazesState(Step.Render).Time` 原值：SDK 位姿**表达时刻**；不能仅凭它断言原始眼动采集/曝光时刻 |
| `EyeGeometryPoseQuestUnixMs` / `...PcUnixMs` | 用已有 codec 将 SDK 表达时刻映射至 Quest/PC 时间轴；不是新增的硬件采集时间戳 |
| `HeadReadQuestUnixMs` / `HeadReadOvrSeconds` | 紧随该次眼动快照，读取 Immediate 与 Render 两套 HMD pose **之后**的共同读取边界；两次查询非原子采样 |
| `HeadRawSampleTimeOvrSeconds` | `GetNodePoseStateImmediate(EyeCenter).Time` 原值。`Raw`/`Sample` 是这一 API 分支的字段标签，不构成传感器曝光时间或绝对 non-prediction 的硬件保证；SDK 封装没有提供额外保证 |
| `HeadRenderExpressedTimeOvrSeconds` | `GetNodePoseStateRaw(EyeCenter, Step.Render).Time`：Render 分支表达时间。方法名含 Raw 不表示 non-predicted |
| `Head*QuestUnixEstimateMs` / `Head*PcUnixEstimateMs` | SDK 时间按这次 OVR/Unix 读取对映射的**估计时间**；不是独立的原始时钟测量 |
| `HeadReadMinusEyeReadMs` | HMD 与眼动两个应用读取边界的间隔，不能视为传感器延迟 |
| `HeadRawSampleAgeMs` / `HeadRenderMinusReadMs` | SDK 返回时间与读取边界之差；保留符号，不强制解释为真实硬件年龄/预测范围 |
| `ClockDiffVrMinusPcMs` | 完全复用原四时间戳同步结果，PC = Quest − ClockDiff |
| `SyncRttMs` / `SyncAgeMs` / `SyncUncertaintyMs` | 原同步模块提供的链路/估计质量，不是眼动端到端误差的测量结果 |
| `pcReceiveUnixMs` | Eye 行为 PC Mirror batch 回调读取时间，同一 batch 两行可相同；Status 为 PC 处理时间；Nokov 行为本桥接入口时间 |
| `NokovSdkFrameGroupUnixMs` | NOKOV SDK 定义的 FrameGroup Unix ms，保留 SDK 时基，不假设它已经与本 PC 时钟完全一致 |
| `NokovPcCallbackUnixMs` | 本桥接订阅者进入 SDK 回调时的 PC 时间，可能晚于其它订阅者执行；不是 socket 到达或曝光时刻 |
| `NokovSdkCaptureToSendLatencyRaw` | SDK FLatency 原值；当前 SDK XML 未明确单位，禁止自行当毫秒减去 |

Head Immediate 不支持/返回默认无效 pose 时，`HeadRawValid=false`、raw 数值列留空；不拿 Render 冒充 Raw。时钟同步不 Ready 时 PC 映射列留空，原始读取和 SDK 时间保留。Unity frame 与眼动采样 phase 沿用 `EyeGeometryUnityFrame` / `EyeGeometrySamplingPhase`，0 为原有 Update 命中路径，1 为 LateUpdate 无命中/无效兜底路径。

## 空间与后处理要求

EyeGeometry 的左右眼/合成 origin 和 direction 为 Unity 世界坐标射线，不是旧 0.1 m 显示平面点。HMD 两套 position/quaternion 为经 ToOVRPose 左右手转换后的 **tracking-space** 位姿；CSV 同时保留 TrackingWorldPosition/Rotation/Scale 与 TargetPosition/Rotation，以便离线重建关系。头动任务只允许稳定的 trackingSpace→world 变换。

NokovSdkPosition/Quat 保留 SDK 数值；NokovUnityPosition/Quat 仅重用 StreamingClient 的轴向/单位换算，不包含 NOKOV→Quest 的外参配准。`NokovConvertedValid` 表示已找到唯一有效转换配置且数值有限，不代表追踪成功或刚体姿态质量合格；还要检查 `NokovTracked` 和四元数模长。无/多活动 StreamingClient 时保留 raw，转换列留空。

建议研究端在各自时间轴上先清理无效段/重复 SDK 帧，使用适当外参比较同一头显的旋转运动，用 Yaw/Pitch 片段拟合并在 Validation 留出片段检验，再报告可重复性、残余误差和不确定度。固定目标下眼动—头动关系还含生理 VOR、眼动滤波、SDK 位姿表达/预测及虚拟目标显示因素；相关峰不能单独证明纯设备延迟，更不能拿正式注视—行为领先/滞后去强行对齐掉真实效应。

本次只实现可追溯的配对采集与人工 protocol，没有实现研究端拟合器或调整既有实验数据。是否可用来校正，要由实际数据和独立验证结果决定。

## 性能与验证边界

沿用原有眼动 SDK 查询、EyeGeometryCodec、UDPClockSync 快照以及现有 Mirror 连接。只在短任务活跃时增加两次 HMD SDK 查询/应用眼动样本与两样本一组的可靠消息；不发逐样本日志，不每帧搜索场景。NOKOV 回调只复制值，转换配置在主线程低频缓存。

CSV 格式化/写盘在独立后台线程，8192 行有界队列，250 ms 周期 Flush；停止关闭 admission 并排空，等待最多 5 s。溢出或磁盘错误显式失败，停止超时由 worker 保留文件所有权继续排空，禁止其它线程强行关流。失败退出耗时可能高于正常帧预算；尚未进行真机带宽/GC/帧率量测，不能声称零性能开销。

仓库附有生产 writer/codec/protocol linked 的主机回归测试，以及使用真实 Unity 引用的双目标编译验证方法。它们不等同于 Unity UI 实渲染、Mirror 端到端传输、SDK 真机时间语义或毫秒精度验证。发布前必须用新版 APK 完成一轮正常 81 s、Cancel、断连、无眼动权限/无 NOKOV、重置中断以及重复运行的真机验收。特别核验四段说明各 10 s、动作仅显示十字、黑场全视野遮蔽、结束/异常后原显示精确恢复。

2026-09-09 现场排查：PC `Editor.log` 四次报告 `No tracked NOKOV samples for the selected headset rigid-body ID.`，对应原有 8 s 刚体数据保护。代码没有“眼睛移动即取消”的条件。应正确配置头显刚体或明确选择 ID `-1`；不得通过取消完整性检查来把缺失 NOKOV 的记录当作三源标定数据。

2026-09-08 开发验证：PC/Android 的 UDP、Runtime、GameLogic、Assembly-CSharp 共 8 项编译通过（仍有未使用字段/旧 API 警告）；真实 Mirror IL 后处理双端均零错误，新三类消息及嵌套 Sample 的 Read/Write 方法均生成。编译和 Weaver 产物仅在 Temp，无覆盖 Library，也没有启动打包或覆盖设备。运行命令见 `Tools/EyeMotionCalibrationCompile/README.md`；旧链路含本次新增回调测试为 27/27 通过。

2026-09-09 v2 开发验证：旧眼动采集主机回归 27/27、新阶段时序与 CSV writer 主机测试 14/14 通过；使用当前代码重新进行 PC/Android 共 8 项编译及双端 Mirror IL 后处理，均通过。新增 6 项 Unity 显示隔离/阶段可见性测试已用真实 Unity/NUnit 引用编译，但尚未在 Unity Test Runner 中执行。本轮未重新构建或安装 APK，现有协议 v1 APK 不能用于验收 v2；必须同时更新 PC 代码和 Quest APK，并完成上述真机显示与恢复检查。
