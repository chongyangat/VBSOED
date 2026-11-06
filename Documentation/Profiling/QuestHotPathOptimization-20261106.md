# Quest 热路径优化第一版（2026-11-06）

## 目的与边界

以 `d9cf42ca` 为代码基线，减少眼动发送、动捕状态更新和网络性能统计的重复工作。保持商品位置、碰撞与拾取、布局同步、八项任务的成功/失败推进、原始数据字段与采样频率。保留 Quest 原 SDK 解码、现有 GC 政策、MultiPass 双眼模式、画质与视觉模拟参数。

本轮优化前的真机日志位于忽略目录 `Build/QuestPerformanceAudit-20261106/`。11:05:44–11:06:44 的 61 个秒级样本中，应用平均 54.03 FPS，目标 72 Hz，App GPU 平均 16.36 ms，GPU 利用率平均 97.9%。当时存在动捕连接失败日志，不能把它当作完整动捕负载基准。该数据表明 GPU 压力已存在，不能根据本轮 CPU/分配微测推算 Quest FPS 提升。

## 实现

### 眼动数据包编码

- 使用现有 `CsvFormatting` 格式化器代替逐字段插值、浮点装箱和临时字符串；保持 float 的 F3、double 的 R、文化设置约定、字段顺序与缺失值规则。
- `EyeGeometryCodec` 新增调用者提供字符数组的 Base64 编码接口，仍使用同一 170 字节几何布局；原字符串接口保留。
- 发送线程独占并复用 Base64、JSON 字符和 UTF-8 缓冲。UDP 新增显式有效长度的同步发送重载，只发送当前包内容，避免长包后短包夹带缓冲尾部。
- 原字符串和完整 byte[] 发送接口保留。时钟同步发送使用自己的数组，不与眼动缓冲混用。
- SDK 读取、锁内快照、发送时间戳捕获位置、sequence、线程与发送间隔保持不变。调试日志开启时仍可能分配日志字符串。

### 动捕状态与骨骼

- 删除骨骼循环中创建后立即被 `TryGetValue(..., out ...)` 覆盖的 `NokovPose`。
- 有标签/无标签 Marker 使用独立状态池，按单帧不同 ID 数量的峰值保留容量；每帧仍清空当前字典，缺失 ID 不会残留，重复 ID 的行为保持一致。
- 复用状态前重置全部字段；公开快照接口继续逐对象复制，因此此前取得的快照不会被后续帧改写。
- Android 无标签 Marker 的三坐标临时数组改为实例内复用。原 `Marshal.Copy`、指针布局、坐标转换与 SDK 共享锁保持不变。

### 精确滑动窗口统计

- 随环形历史维护 latency 和 frame-arrival-delay 两个有序列表，在样本入窗/出窗时更新，替代每个包到达后的全窗扫描与排序。
- 保持 `latency > 0`、`arrival >= 0`、NaN 排除、Infinity 处理及中位数/P95/P99 原有浮点公式；统计仍按每个数据包计算和记录。
- 最终记录替换与 reset 同步维护缓存；增加每链路锁保护缓存及对应历史写入。
- 没有移动 SDK 回调的锁或采样时刻。此次减少的是锁内重复计算，并非把所有监控器并发逻辑重写；既有其他历史查询/上报路径不在本轮范围内。

## 已核验但保留的渲染复制

`VisionSimulationRendererFeature.ConfigureInput(Color)` 会让 URP 14.0.12 生成未被效果 Shader 使用的 `_CameraOpaqueTexture`，效果又自行复制相机颜色。然而同一请求还负责保证中间颜色目标存在。当前 URP 没有公开的逐 pass `requiresIntermediateTexture` 开关；普通 Quest Base camera 在 HDR 关闭、renderScale=1 时不能保证另有可采样中间目标。

本轮保留此渲染路径，未直接删除颜色请求、改全局 Intermediate=Always、用反射改 renderer 或切换双目模式。普遍消除该复制需要专门的 renderer 及相机生命周期处理，并单独验证双眼、校准和启停效果；本次不能宣称已消除这项 GPU 开销。

## 验证

所有宿主测试均为合成数据，不能替代头显上的采集完整性、交互或帧率测试。

| 检查 | 结果与口径 |
|---|---|
| `Tools/LegacyEyeCaptureSmoke` | 31 项通过；80 个完整包逐字节对照旧格式，四种文化、无效/缺失/极值、170 字节独立参考编码、UTF-8 扩缩容和三种并发 UDP 发送路径 |
| `Tools/QuestCpuHotPathSmoke` | 739,285 个断言通过；窗口回绕、替换、重置、边界值、多链路、Marker 生命周期与快照独立性 |
| `Tools/StudyBasketAttemptSmoke` | 9 项通过；正确/错误商品共用自动结算路径、过期任务与重复提交拒绝 |
| `Tools/ProductDisplayPhysicsSmoke` | 11 项通过；布局与网络初始化门控、双手选择与原 SDK 物理锁生命周期 |
| `Tools/VisionSimulationQuestSmoke` | 通过；视觉模拟配置、目标相机和启停/失活生命周期 |

宿主预热测试：4096 次眼动发送循环为 64 B 固定开销；10,000 次窗口更新/统计和 1,280,000 次 Marker 租用为 0 B。它们只描述 .NET 9 宿主中的被测路径，不代表 Unity Mono/IL2CPP 全链路分配，也不证明 Quest 提升到 72 FPS。具体微测耗时受主机负载影响，日志保存在 `Build/QuestOptimization-20261106/`。

Unity 2022.3.62f3 的 Windows 原生脚本编译通过，生产任务队列验证通过四轮共 32 次混合成功/失败尝试，确认 SyncList 原子更新、实际 SKU 元数据、旧 token/重复/已用商品拒绝及显式重启行为保持。Android ARM64/IL2CPP 完整构建通过；构建日志确认 OpenXR MultiPass。

## 构建与部署

构建入口沿用 `Codex.Editor.CodexQuestBuildTools.BuildAndroidPlayerWithFreshBundles`，在原工程生成 HybridCLR DLL、YooAsset 内置资源和 ARM64/IL2CPP APK。原 APK 备份为 `Build/QuestOptimization-20261106/previous-VBSOED-Quest-Pro.apk`；构建前已备份 107 个设置/用户输入文件，构建后逐项核查。

- APK：`Build/Android/VBSOED-Quest-Pro.apk`，974,927,007 字节。
- SHA-256：`bad49902922908a01110bc98c970c0159d6d2cb941700189652c72aecf3801c7`。
- 包名：`com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest.NoAvatar`，沿用 versionCode 130。
- 内置资源版本：`2026-11-06-690`。APK 内 727 个 package 文件与当前 StreamingAssets 构建输出逐个 SHA-256 一致。
- `lib/arm64-v8a/libil2cpp.so` 存在，boot.config 未引入增量 GC 配置。
- 详细日志与校验清单：`Build/QuestOptimization-20261106/`。本次没有重新生成 Windows EXE，眼动传输协议保持兼容。
- 已于 2026-11-06 11:39:48 覆盖安装到 Quest Pro，ADB 返回 Success；设备端 base.apk SHA-256 与上述 APK 完全一致。未卸载或清除应用数据。
- 工程已恢复 StandaloneWindows64，Unity 正常退出；恢复构建自动改写的 OpenXR 引用后，107 个受保护输入文件全部与构建前哈希一致，包括用户原有未提交内容。
- 没有进行新 APK 的佩戴、超市场景和完整动捕负载 FPS 对照；不能声称已达到稳定 72 FPS。本版应在相同布局、视角、视觉模拟、动捕连接与录制状态下复测，并同时核对原始采样数与序号缺口。

## 回退

本次以一个独立 Git 提交交付，可使用 `git revert <本次提交>` 撤销优化。用户原有字体、XR 及 HybridCLR meta 改动不属于本次提交。APK/日志/合成测试输出保存在忽略的 Build 目录，不加入 Git。
