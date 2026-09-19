# NetworkTransform 调试 OnGUI 分配优化（2026-09-19）

## 基线与范围

- 修改前提交：`7b1400e8846953f5deafd75a9e79deb2dce0ec9d`，已包含 SDK 帧缓冲复用优化。
- 修改前本地标签：`checkpoint/pre-ongui-gc-optimization-20260919`。
- 本次优化提交本地标签：`checkpoint/ongui-gc-optimization-20260919`。
- 本次只修改 `Assets/Mirror/Components/NetworkTransform/NetworkTransformBase.cs` 与本说明。

保留 SDK 优化；GC 设置仍为 `gcIncremental: 0`，没有混入增量 GC 实验。网络协议、同步/插值逻辑、组件启用状态、Gizmos、其他组件 OnGUI、采集字段和记录频率均未修改。已有字体、实验配置、OpenXR 配置、FunctionalVision 和 RawEyeRecordingSmoke 等工作区内容不包含在此提交或标签中。

## 为什么处理这个入口

在 `2026-09-19_15-31-41-526` 的 300 帧 / 5.321 s Profiler 中，SDK 优化后的总分配为 6.110 MiB/s；其中配对 `NetworkTransformBase.OnGUI` 的 Unity `GUIUtility.BeginGUI` 入口累计分配 22,963,200 B，占全部分配 67.36%，约 4.116 MiB/s。

这些分配发生在组件 OnGUI 方法体执行之前。仅关闭 `showOverlay`、将方法体留空或提前 return 都不能消除该入口开销。每帧配对到此方法的调用数为 416，但这不是组件实例数，一帧可以有多次 GUI 事件。所有组件的 BeginGUI 入口实测一半为 0 B、一半为 368 B，184 B 只是平均值。

同一片段仍出现 228.774 ms 的 GC.Collect。去除分配来源不保证单次回收暂停同比缩短；4.116 MiB/s 是修改前实测的候选可去除量，静态相减所得的剩余预算约 1.994 MiB/s，实际收益须由新录制验证。

数据及分析：`D:/vrcontent/MOSAIC-VR/gc_capture_audit_20260919_153141/优化后GC对照诊断.md`。

## 实现与恢复调试显示

在原有 `UNITY_EDITOR || DEVELOPMENT_BUILD` 区域内，仅给 `NetworkTransformBase.OnGUI` 方法增加 `MOSAIC_NETWORK_TRANSFORM_DEBUG_GUI` 条件编译。项目默认未定义这个符号，因此该方法不会进入默认 Editor/Development 程序集，Unity 不再为此方法调度 IMGUI。原有 `DrawGizmos` 和 `OnDrawGizmos` 仍在其原编译条件下保留。

保留 `showOverlay`、`overlayColor` 等序列化字段，避免改变现有场景/Prefab 配置。给 `showOverlay` 增加 Inspector 提示，说明启用诊断绘制需要上述符号。

确需恢复此调试界面时，在目标平台的 Scripting Define Symbols 添加 `MOSAIC_NETWORK_TRANSFORM_DEBUG_GUI`，等待重新编译，再启用 `showOverlay`。只在 Editor 或 Development 构建中生效；普通 Release 即使添加此符号，也仍受外层条件保护，不包含这个诊断入口。恢复调试显示后相应入口分配也会回来；性能对照采集时应移除此符号。

无需禁用 `NetworkTransformReliable` / `NetworkTransformUnreliable` 或刚体同步组件；禁用组件可能影响实际网络功能。它们继续继承同一个基类，只有可选调试入口是否存在发生变化。

## 验证

独立验证目录：`D:/vrcontent/MOSAIC-VR/ValidationRuns/ongui-gc-optimization-20260919`。

使用 Unity 2022.3.62f3 自带 Roslyn 编译器，对真实 Mirror.Components 的全部 56 个当前源码文件和缓存依赖进行隔离编译。Editor、Windows Development、Windows Release 各验证基线、默认优化和显式诊断符号，共 **9 组全部通过，0 错误、0 警告**。

| 条件 | 默认 OnGUI | 加诊断符号后 OnGUI | Gizmos 方法 |
|---|---|---|---|
| Editor | 不存在 | 恢复 | 保留 |
| Windows Development | 不存在 | 恢复 | 保留 |
| Windows Release | 不存在 | 仍不存在 | 与基线一致，原本不包含 |

使用 Mono.Cecil 检查成品程序集：默认 Editor/Development 相对基线仅缺少该 OnGUI；基类其余方法签名、属性及 IL 均一致，19 个字段名称/类型/属性一致。显式诊断符号恢复的 OnGUI 方法 IL 与基线一致。字段比较不含预期新增的 Tooltip 文案，不声称程序集二进制完全一致。

验证脚本为上述目录中的 `validate_ongui.py`，汇总为 `compile_summary.json`、`validation_summary.md`。使用的是 2026-08-19 生成的真实缓存编译参数及依赖，配合当前源码，并未重新生成整个工程编译图。独立输出未覆盖正在运行工程的 Library，也未启动或退出用户 Unity。该验证不包含 Mirror weaving、完整 Player/IL2CPP 打包、Play Mode、真机联网或实际 GC 分配测量；实际收益仍待新录制确认。

## 新一轮采集

1. PC 使用 Editor 时，先退出 Play，等待重新编译且 Console 无编译错误，再进入 Play。本次没有修改 GC 模式，不要求因 GC 设置重启 Editor。
2. **只测 PC Editor 时，可以继续使用原 Quest APK。** 协议和记录格式未变。PC exe 或需要运行本次改动的 Quest Player 必须分别重建部署。普通非 Development 包原本已排除此 OnGUI，不能声称还能获得同样的收益。
3. 确认目标平台没有定义 `MOSAIC_NETWORK_TRANSFORM_DEBUG_GUI`，并保持对象数量、场景、设备、采样率、录制开关、GC 模式和 Profiler 配置与上次一致。
4. 先验证追踪、网络位置/旋转、插值和实验流程正常。再重复采集 NetworkPerformance、UnityLog、手部完整性 summary 和 Profiler，建议等时 3–5 分钟，保存稳定区间与 GC 事件附近的 Profiler 片段。
5. 本次验收重点是 `NetworkTransformBase.OnGUI` 及其配对 BeginGUI 入口从采样中消失、全线程 GC.Alloc MiB/s 下降。其他功能 OnGUI 仍存在，因此不要求整个 GUI.Repaint 消失。
6. 同时比较实际 GC 样本耗时、GC 次数/分钟、主线程长帧、PC 入站链路 P99/最大延迟、接收空档和记录完整性。日志的“GC帧耗时”仍是 Update 入口间隔，不是纯回收耗时。新版本实际分配和停顿改善尚未由设备采集确认。

本轮先保持增量 GC 配置不变，以便单独测量此入口优化；增量 GC 留作后续独立实验。

## 回退与重新应用

撤销本次提交，回到“保留 SDK 优化、恢复原 OnGUI”的代码状态：

```powershell
git -C "D:\vrcontent\MOSAIC-VR\VR_project\VBSOED" revert checkpoint/ongui-gc-optimization-20260919
```

此操作生成反向提交，不重置整个工作区。本说明也会随反向提交移除；如果本次文件之后又有编辑，应先保存并处理冲突。此前其他未提交内容不属于标签备份，不使用 `git reset --hard` 来切换。

撤销后重新应用：

```powershell
git -C "D:\vrcontent\MOSAIC-VR\VR_project\VBSOED" cherry-pick checkpoint/ongui-gc-optimization-20260919
```

查看变更：

```powershell
git -C "D:\vrcontent\MOSAIC-VR\VR_project\VBSOED" show checkpoint/ongui-gc-optimization-20260919
```

回退或重新应用后，Editor 需要完成重新编译；既有 Player 文件不会自动更新。
