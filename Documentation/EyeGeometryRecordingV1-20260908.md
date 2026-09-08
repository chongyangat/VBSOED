# EyesTracking 科研几何字段 v1（2026-09-08）

## 本次改变与兼容边界

基线为 `79a9ceb8`。这次不是再次替换第三方注视算法，而是在同一个
`EyesTracking_*.csv` 后面追加可独立解释的 SDK 视线与场景交点。

- CSV 从 **36 列扩展为 92 列**。前 36 列的名称、顺序和旧含义不变。
- 原“额中／左眼／右眼 x,y,z”仍为旧交互代码的显示偏移点，**不是新科研交点**。
  为兼容原 DLL，旧 `GetGazePoint`、点显示、旧 UDP 字段及分析事件保持不变。
- 新字段统一以 `EyeGeometry` 开头；科研几何不读取旧显示点，也不执行 `0.1f` 偏移。
- `GazeTracking_*`、native DLL/包装器、四时间戳算法、Mirror、QuestPose、动捕驱动、
  IP 和 XR 设置不改。研究端当前仍按旧列分析；它不会自动采用新科研字段。
- 旧 APK 接到新 PC：仍能保存旧数据，但 `EyeGeometryDecodeStatus=Missing`，
  新几何数值为空，不伪造原点或命中。新 APK 接旧 PC：旧 JSON 读者忽略扩展，不能保存新字段。
- 已有实验文件不改写。若复用一个旧 36 列文件路径，启动录制会明确报错，要求使用新路径；
  不允许在旧表头下混入 92 列数据。相同新表头的完整文件可继续追加。

## 采样及几何

1. 普通帧复用 `GazeDataSender.UpdateGazePosition` 已有的单次
   `OVRPlugin.GetEyeGazesState(Step.Render, -1)` 返回值。SDK 返回后立即读 OVR 时间和
   Quest 本地单调 Unix 时间，再做世界变换和物理检测。
2. 旧回调没有发生的帧（例如全部旧射线 miss）由 `LateUpdate` 补采。
   每 Unity 帧最多构造一次新科研快照，不在 BeforeRender 再采一次。
   普通路径在 OVRCameraRig.Update 之后执行；补采路径在所有 Update 之后执行。
3. Launcher 显式绑定 Quest 的 OVRCameraRig；不查找 `Camera.main`，不使用 PC 观察相机。
   SDK `Pose.ToOVRPose()` 做左右手坐标转换，之后用该 rig 的 TrackingSpace 变换到 Unity 世界。
4. 左、右各保存 SDK 眼位姿产生的世界射线原点和单位方向。
   不再将眼前 1 单位的 `View` 当作科研射线起点，不共用旧融合方向。
5. 仅在左右 SDK 眼状态均有效、姿态有限且可转换时构造融合射线：
   原点为左右原点均值，方向为左右单位方向之和的归一化。
   不以另一只眼、头朝向或旧结果静默补齐无效眼。
6. 为降低开销，仅对融合科研射线做 **一次**额外 Raycast。左右独立射线保留，但本版
   不声称记录左右独立科研命中点。左右任一 confidence 低于配置阈值时不进行该次检测。
   低 confidence 的有效 SDK 射线本身仍保留，供以后使用不同阈值分析。
7. 当前科研检测配置：mask=20177，maxDistance=1000 world units，minimumConfidence=0.5，
   `QueryTriggerInteraction.Ignore`。不改变旧交互检测的 trigger 策略；新旧命中可能不同。
8. 命中时保存 `RaycastHit.point`、distance 和 collider instance ID。
   命中位置不做显示前移、屏幕投影或三位小数的网络量化。
   无命中或未执行检测时，命中坐标／距离／ID 留空。

这里的“SDK 视线”是 SDK 处理后的 Step.Render 输出，不是眼相机原始图像、
也不是已经证明未经预测的物理眼姿态。Collider 命中是基于场景的目标估计，不是直接测量注视深度。

## 字段字典（完整顺序见 EyeGeometryCodec.CsvHeader）

所有新增名称均唯一；以下简写均省略公共前缀 `EyeGeometry`。

| 组 | 字段 | 定义 |
|---|---|---|
| 协议 | SchemaVersion / DecodeStatus | 1 / Valid；旧包为 Missing，错误版本或损坏块明确标记；无几何时数值空 |
| 网络 | PacketSequence | 旧 UDP 数据包序号，不是采样序号 |
| 采样 | SessionId / SampleSequence | Sender 启用时生成的应用会话标识与每次构造快照的 uint 序号；不是设备传感器帧 ID |
| 接收 | SampleStatus | New、Repeat、OutOfOrder；接收端不靠坐标相同来去重，不删除任何已接受包 |
| 阶段 | UnityFrame / SamplingPhase | 构造快照的 Unity frame；Update 或 LateUpdate |
| 读取 | ReadQuestUnixMs / ReadPcUnixMs | SDK 调用返回后 Quest 软件读取时刻；后者用接收时同步快照映射到 PC 时钟域 |
| 读取 | ReadOvrSeconds | SDK 调用返回后立即读取的 OVR 单调时钟（比 Quest 时钟读取略早） |
| 表达 | PoseOvrSeconds | 同一次 SDK 返回的 EyeGazesState.Time；姿态表达时刻，不保证物理曝光时刻 |
| 表达 | PoseQuestUnixMs / PosePcUnixMs | OVR 表达时刻映射到 Quest、PC 时钟域的估算 |
| 相对时刻 | PoseMinusReadMs | (PoseOvrSeconds − ReadOvrSeconds) × 1000；正值表示表达时刻在读取之后 |
| 时间状态 | TimingValid | 读取与表达时间正有限；不是眼跟踪有效性，也不是同步精度认证 |
| SDK／空间 | SdkReadSuccess / WorldTransformValid | SDK 返回成功／显式 TrackingSpace 变换可用；缺 rig 不假设单位变换 |
| 左／右 | LeftSdkValid / LeftConfidence、RightSdkValid / RightConfidence | SDK 各眼有效性及 confidence（0–1），与是否命中无关 |
| 检测配置 | MinimumHitConfidence / RaycastLayerMask / RaycastMaxDistanceWorldUnits | 当次使用的检测阈值与范围；trigger 策略由 schema v1 固定为 Ignore |
| 尺度 | ScaleX / ScaleY / ScaleZ | 当次 TrackingSpace.lossyScale；用于发现运行时尺度变化，不等于物理尺度校准 |
| 左／右／融合射线 | *RayValid、*OriginX/Y/Z、*DirectionX/Y/Z | Unity 世界坐标中的原点与归一化方向；无效时向量空，不填零冒充有效样本 |
| 科研命中 | CombinedRaycastAttempted / CombinedHitValid | 区分未检测（例如低 confidence）和检测后 miss |
| 科研交点 | CombinedHitX/Y/Z | 未偏移的场景 collider 世界交点 |
| 科研距离 | CombinedHitDistanceWorldUnits | 从新融合眼原点到 collider 交点的射线距离 |
| 命中对象 | CombinedHitColliderInstanceId | 本次 Unity 运行内的 collider 标识；不是跨运行稳定的 AOI ID |

空间位置和距离以 **Unity world units** 表达。当前场景默认 scale=1 支持通常的米制解释，
但应结合真实场景和运行时缩放验证。方向无单位。所有新空间值以 float32 原位值传输，
CSV 用足以 round-trip float32 的有效数字写出，不代表设备具有同等测量精度。

时间映射保持原时钟算法不变：

```text
PoseQuestUnixMs = ReadQuestUnixMs + (PoseOvrSeconds - ReadOvrSeconds) * 1000
ReadPcUnixMs   = ReadQuestUnixMs - ClockDiff
PosePcUnixMs   = PoseQuestUnixMs - ClockDiff
```

仅同步 Ready 时写 PC 映射值。ReadPc 和旧 PC“日期／时间”不是同一取时边界。
科研快照有自己的时间列；旧几何可能是较早显示点，不能拿旧第 18–26 列给新几何定时。
新字段并未把旧 CSV 头显列变成眼动共时 HMD；它仍是 PC 最新 Mirror 状态。

## 性能和传输边界

- 主线程只构造 value struct，复用 SDK 数组；正常帧复用已有 SDK 读取，增加至多 1 次科研 Raycast。
  旧三条交互 Raycast 不变。无旧回调帧会增加 1 次 SDK 查询。
- 发送线程复制值快照，在原 JSON 追加一个 `eyeGeometryV1` 字符串。
  其内容为固定 **170 字节** little-endian 二进制块的 **228 字符** Base64。
  包内附加约 247 ASCII 字节，不另开连接、不发第二个包、不提高 UDP 发送频率。
- 固定布局保留 float 位值，避免长字段名和小数文本造成包膨胀。
  编码复用 byte buffer；Base64 字符串和接收端解码仍有小额分配，不能称零 GC。
- 接收录制后解码并复制到 session queue，不在写盘线程补读 SDK/Unity 对象。
  原 8192 行队列上限、250ms flush、Stop drain、错误报告保留。
- 本版仍是“最新快照＋UDP”流，不是无损传感器 FIFO。发送慢于采样会跳过快照，发送快则重复；
  新序号及 New/Repeat/OutOfOrder 能帮助识别应用层情况，不证明硬件采样或 UDP 零丢失。
- 不应把相同 pose timestamp 或坐标相同直接解释为同一个物理曝光样本。

## 使用与验收

1. 需要部署新 PC 采集代码和新 Quest APK 才能完整得到新字段；此次代码变更不自动升级设备。
2. 在新录制文件中确认 92 列，DecodeStatus=Valid，并有递增 SampleSequence。
3. 分别检查 SDKValid、RayValid、RaycastAttempted、HitValid，不只检查 TimingValid。
4. 对已知位置 collider：验证 HitPoint 落在实际表面、distance 与新 Origin 一致；旧点允许保留显示偏移。
5. 看向无 collider 区域、闭眼／失跟踪：确认采样序号继续更新，命中为空或眼状态无效，而不是新增字段续写旧点。
6. 改变视线、转头、行走、空间重置后，验证世界射线与真实目标一致；采样阶段不等于最终 BeforeRender 显示阶段。
7. 真实空间准确度、时延、有效样本率、GC/帧耗时仍需 Quest 真机测试；宿主合成测试和 C# 编译不能替代学术验证。

测试入口：`Tools/LegacyEyeCaptureSmoke`（兼容、协议、合成采样、记录边界）；
`Tools/LegacyEyeCaptureCompile/Compile.ps1`（真实 Unity 引用的 PC/Android C# 编译，不执行 IL2CPP/APK 构建）。

### 本次自动检查结果

- 26 项宿主测试通过，包括原 16 项兼容/写盘测试及 10 项新几何、协议、无效状态和采样测试。
- 使用生产发送循环捕获的合成 JSON：普通完整包 727 UTF-8 字节，旧坐标约 ±11558 的包 765 字节，
  旧三组坐标使用 float.MaxValue 的极端包 1071 字节；en-US/de-DE 输出一致，测试均低于 1200 字节设计预算。
  这些不是设备抓包，不构成所有网络路径不分片或实际帧耗时达标的保证。
- 新旧点分离、世界变换、同一帧最多一次科学 Raycast、LateUpdate miss/invalid 补采、
  解码错误/缺字段、DTO 修改不污染入队快照、重复/乱序标记及旧表头拒绝均有合成测试。
- PC/Android 各 3 个程序集使用真实 Unity/SDK 引用编译通过；只有已有未使用字段警告。
- 未构建或安装新 APK，未进行 Quest 真机精度、时延、帧率或 GC 验收。
