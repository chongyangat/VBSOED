# MoCap SDK 转换分配定位（2026-09-19）

## 本次改动与范围

在 `Assets/NokovMotionCapture/Nokov/Scripts/StreamingClient.cs` 的
`OnNokovSDKFrameReceived` 中，用静态 `ProfilerMarker` 标记
`eventArgs.MarshaledFrame` 的读取范围，名称为 **`MOSAIC.MoCap.MarshalFrame`**。

SDK 的该属性会在缓存为空时调用 `Marshal.PtrToStructure`，所以标记包含缓存检查及实际发生的原生帧到托管结构转换，不包含后续刚体、标记点状态处理或性能记录。`Auto()` 确保异常退出时也结束标记；没有逐帧日志或逐帧创建标记对象。

本次是诊断改动，不是降低分配的优化。没有修改 SDK、帧内容、网络协议、锁、GC 设置或 Quest 配置。

## 为什么需要这次采样

2026-09-19 13:58:26 的既有 Profiler 片段中，匿名脚本线程 #75356 占总托管分配的约 75.13%，存在 477 批、每批 214,036 B 的重复分配；其中约 211,632 B 的固定结构/数组模式与 SDK 帧结构高度吻合。但旧采样没有分配调用栈，尚不能据此确认具体函数归属。

本次标记用于核实这部分分配是否发生在转换入口。线程 ID 每次运行可以变化；75.13% 是旧样本中整条线程的比例，不是新标记必须达到的比例，也不代表 GC 暂停时间占比。

## 是否需要重新打包

| 本次采样运行位置 | 操作 |
| --- | --- |
| PC 上 Unity Editor 的 Play 模式 | 停止 Play，等待脚本编译完成、确认 Console 无编译错误，再进入 Play。Quest 沿用已有 APK。 |
| 已构建的 PC 可执行程序 | 重新构建并运行 PC Development Build，连接 Profiler；旧 exe 不包含新标记。Quest 沿用已有 APK。 |
| 希望在 Quest 自身观察这个标记 | 需要重新构建并部署 Quest Development Build，然后将 Profiler 连接到 Quest。 |

当前目标是定位此前 PC 侧采样中的 SDK 转换分配，因此不需要为此重新打包 Quest。脚本修改不会自动更新任何已经构建的 exe 或 APK。

## 采样与判读

1. 使用与原采样相同的设备、动捕配置及工作负载。先确认 PC 正在使用包含本次改动的 Editor 或 Development Build。
2. 打开 Unity Profiler，选择正确的 PC 目标，启用 CPU Usage；启用 `Call Stacks > GC.Alloc`，保持 Deep Profile 关闭。调用栈采集会增加开销，主要用于归因，不应直接用作优化前后的最终延迟基准。
3. 稳定运行后录制约 5–10 秒，保存 `.data`；同时保留 NetworkPerformance CSV 和 UnityLog，方便与卡顿、帧号对齐。确认分配归属不必等到一次 GC 暂停发生。
4. 在 CPU Usage 的 Timeline 中查找 `MOSAIC.MoCap.MarshalFrame`，展开它实际所在的回调线程，检查其范围内的 `GC.Alloc` 子样本。也可在 Hierarchy 中选择同一线程，再检查该标记的 GC Alloc、调用次数和子项；不要只看默认 Main Thread。
5. 对多个稳定帧统计每次标记内分配字节数和调用频率。此前结构推断预计转换主体约为 211,632 B/次，伴随 200 次约 544 B 的分配；旧样本转换批次约 90 次/秒。这些是核对线索，实际值以新采样为准，可能随运行后端、配置或缓存命中情况变化。
6. 若重复分配模式落在该标记内，便获得直接的函数范围证据；若大部分分配在标记外，应继续查找外部处理，不把整条线程的分配都归因于转换。若新标记未出现，先检查编译、Profiler 目标和采集设置，再排查原生 SDK 回调线程的 Profiler 可见性；不要在主线程代为注册，也不要随意添加没有对应结束调用的线程注册。

NetworkPerformance CSV 用于观察帧间隔、链路指标和 GC 计数变化；它不会因为这次改动自动新增标记列。具体转换归属要查看 Profiler `.data` 中的新标记及其子样本。

## 提交前验证

- 使用 Unity 2022.3.62f3 自带编译器与现有 Windows Editor 编译参数，编译当前真实源码及程序集引用：通过，0 错误；4 条警告均来自 `MouseLookAdvanced.cs` 中已有的 `Screen.lockCursor` 过时 API。
- Windows Player 的旧缓存编译引用存在 `PositionFollower.SnapHorizontalTo` 缺失问题（`MotionCapAvatarSetup.cs:201`）。将本文件换回修改前 HEAD 版本后，编译诊断完全相同，确认与本次打点无关；因此不能把本次检查称为完整 PC 构建通过。
- 编译产物与日志单独保存于 `D:/vrcontent/MOSAIC-VR/ValidationRuns/mocap-profiler-20260919`，没有替换工程内的程序集。
- 这只是 C# 编译与代码审查，未执行 Unity 完整构建、设备联调或新一轮 Profiler 采样。打点的实际可见性与分配归属仍需按上述步骤采集确认。

## Git 版本与恢复

- 修改前提交：`c389f8e8f2bf338f9313a884b121fe060ec34df8`。
- 修改前本地标签：`checkpoint/pre-mocap-profiler-20260919`。
- 本次诊断提交的本地标签：`checkpoint/mocap-profiler-20260919`。
- 本次提交只包含 `StreamingClient.cs` 与本文档。开始时已有的字体、实验配置、XR 配置及 FunctionalVision 等未提交内容保留在工作区，没有包含在这些提交或标签内。

推荐在不丢弃其他工作区内容的情况下撤销本次提交：

```powershell
git revert checkpoint/mocap-profiler-20260919
```

这会创建一个反向提交，移除本次打点与本文档，不会退回整个工程历史。若这两个文件后来有其他编辑或提交，应先保存那些改动，再处理可能的冲突。撤销后等待 Editor 重新编译即可；如采样使用 PC exe，则仍需重建 PC 版本。

查看本次修改或修改前历史：

```powershell
git show checkpoint/mocap-profiler-20260919
git show checkpoint/pre-mocap-profiler-20260919
```

需要反复对比时，可在撤销后的提交上用 `git cherry-pick checkpoint/mocap-profiler-20260919` 重新应用诊断提交。不要使用 `git reset --hard` 切换，这会危及已有未提交工作；标签也不是未提交文件的备份。
