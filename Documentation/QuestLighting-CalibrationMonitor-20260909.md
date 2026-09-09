# PC 光照同步与标定第一视角监控 — 2026-09-09

## 光照原因与修复

原 `ManagerLightSettingForm` 调用 `ManagerLightController.SetIntensity`，只写 SyncVar，实际 Light 更新依赖客户端 hook。超市等实验场景在 Mirror Main 已就绪后由 GameModule 额外加载，场景里的光照 NetworkIdentity 未可靠进入 Mirror scene-object spawn 生命周期，因而不能依赖该 hook 跨端更新。

改为 `SceneLightIntensitySync` 按完整 scene.path 同步服务器权威状态；保留场景对象、Light 引用和 NetworkBehaviour 类型，不全局调用 SpawnObjects，不修改场景/烘焙/URP 资产。

- PC 立即应用，0–5 强度范围；拒绝 NaN/Infinity 和客户端写入。
- 拖动最多 10 Hz 合并为可靠 Mirror 消息，停止拖动后最后值仍会发出。
- Quest 连接/就绪/晚加载场景后请求最新快照；缺快照最多每秒重试。
- 控制器禁用时仍缓存收到的状态，重新启用应用；卸载场景清除该路径缓存。
- Quest 请求后才订阅新消息，避免新版 PC 向旧 APK 主动推送未知消息而断连。正式使用仍需 PC 与 Quest 都更新；旧 PC 不支持新 Quest 的光照快照请求。
- 超市绑定的两盏灯是 Mixed。更新其实时 intensity，不重算 lightmap；强度 0 不保证完全黑场。标定黑场不依赖灯光 intensity。

## 标定监控变化

PC 主画面在标定活跃时自动覆盖为黑场第一视角重建，面板小预览共享同一 RenderTexture；面板折叠不停止大画面监控。结束、取消或离开该实验 UI 后撤下覆盖、恢复原场景画面。普通 F8 观察偏好保留，但标定期间禁止它的旧眼点/轨迹 IMGUI 覆盖新画面。

采用同一 `EyeMotionCalibrationSample` 的 HeadRender、TrackingWorld TRS、固定目标和科学眼射线。眼/头 SDK 读取仍是相邻调用，不称为同一次物理曝光。头部世界位置按 TrackingPosition + TrackingRotation × (TrackingScale × HeadRenderPosition) 合成，旋转为 TrackingRotation × HeadRenderRotation；不使用 HeadRaw fallback、另一路 Mirror 欧拉角或平滑后的观察相机。

重新使用 Quest 说明/十字 UI，在 PC 独立的根级 world canvas 中渲染；其私有未命名空闲图层只供预览相机使用，其他相机只临时屏蔽/恢复该 bit。不会把预览对象放进原 PC overlay canvas 中导致世界尺度/渲染模式继承错误。停止时释放预览相机、RT、世界 UI，保留其它相机期间发生的无关 mask 修改。

动作阶段叠加左眼蓝、右眼橙、融合绿，先与目标平面求交再用同一头姿相机投影，不用仍存在于超市的货架 collider hit 或旧 0.1 m 偏移点。显示融合视线与目标方向的瞬时角偏差，但不做固定阈值注视分类。无效/低置信度或源过期时隐藏眼点，不静默延用有效状态。

预览明确标注为 reconstruction / not video，参考垂直 FOV 85°、16:9、1024×576；当前消息没有 Quest 逐眼 projection/IPD/timewarp，不能宣称与头盔画面逐像素一致。渲染上限约 10 Hz，仅新样本触发一次渲染，大小预览复用纹理；不增加 Quest SDK 查询、标定消息频率、CSV 列或修改四时间戳同步算法。`LastSampleReceivedRealtime` / `LastUniqueEyeReceivedRealtime` 只是 PC 预览新鲜度的本地接收边界，不写为传感器时间戳。

## 验证及部署边界

- 原采集主机回归 27/27、光照状态主机回归 14/14、标定时序/CSV/几何主机回归 20/20，通过共 61 项。
- 真实 Unity 引用的 PC/Android UDP、Runtime、GameLogic 与桥接程序集共 8 项编译通过；仅既有未使用字段/过时 API 警告。
- 真实 Mirror IL 后处理双端零错误；标定与新增光照 Request/State 的 12 个 Read/Write 方法全部生成。
- 新增 3 项 Unity 第一视角 UI 测试和原有 6 项视觉隔离测试已使用真实 Unity/NUnit 引用编译，但未在 Unity Test Runner 中执行，不当作实渲染验收。
- 本轮没有重新构建或安装 Quest APK。当前设备上此前安装的 V3 不包含新的光照同步；需重新构建 fresh bundles + APK 并更新两端后测试。
- 未改其他未提交工作、EyeTrackingResearcher、采样时钟、92 列 EyesTracking 或 146 列标定 CSV。

建议真机验收：拖动后 PC/Quest 实时灯强度一致；停止拖动末值一致；重连/重新入场景保持服务器值。标定看向十字时点应靠近十字，转头但眼盯目标时十字和眼点一起在屏幕移动；主动偏眼、闭眼/失跟踪时能看出偏移或失效。检查说明/动作切换、Cancel、断连、重复运行及退出后恢复，另量测 PC/Quest GC 与帧耗时。
