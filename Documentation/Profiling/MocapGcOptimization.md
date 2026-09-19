# MoCap 帧读取分配优化（2026-09-19）

## 版本与本次范围

按照要求，先撤销诊断打点提交 `31eea1f8`，生成回退提交 **`b3afb67d`**。已用 `git diff c389f8e8 b3afb67d` 确认两个提交的文件树完全一致。随后在这个基线上实施本次优化；没有通过硬重置丢弃工作区内容。

- 原始基线：`c389f8e8f2bf338f9313a884b121fe060ec34df8`。
- 实施优化前：`b3afb67d21530316eb91a85bd688810448313c8d`。
- 优化前本地标签：`checkpoint/pre-mocap-gc-optimization-20260919`。
- 优化后本地标签：`checkpoint/mocap-gc-optimization-20260919`。
- 上次 `MOSAIC.MoCap.MarshalFrame` Profiler 标记已经移除，本次没有重新添加打点。

开始时已有的字体、实验配置、Open XR 配置、FunctionalVision 和 RawEyeRecordingSmoke 等未提交内容保留，没有包含在本次提交或标签内；标签不备份这些未提交内容。

本次只针对已确认的 SDK 帧转换路径和随之可移除的无标签点临时数组，未修改 Mirror、GC 模式、厂商 DLL、网络协议或记录开关。IMGUI 的独立分配问题留待另一次对照优化。

## 修改内容

原路径每次 `MarshaledFrame` 使用 `Marshal.PtrToStructure`，会物化完整 SDK 固定容量数组，包括业务没有读取的 200 个名称数组。打点采集已测得每次 **211,632 B / 206 次 GC.Alloc**，约 **18.17 MiB/s**，占那个 5.254 s 片段总分配的 **74.43%**。

新路径：

1. `NokovFrameReader` 从原 SDK 类型取得 native 字段偏移、步长和固定容量；只读取实际有效 count 对应的刚体、骨骼、标签点和无标签点，写入可复用数组。首次读取或有效数量超过历史容量时允许扩容，稳定容量不再逐帧创建整帧数组。
2. SDK 事件参数提供 `ApplicationFrame`，同一回调中的两个消费者共享一次读取结果。缓冲按活动回调上下文隔离，通过线程本地空闲链表复用；并发回调使用不同上下文，嵌套回调也不会覆盖仍在使用的外层帧。
3. `StreamingClient` 与 `EyeMotionCalibrationNokovBridge` 同步读取该应用帧视图，然后把数值复制到原有状态/校准样本中。骨骼和无标签点数据已在回调内复制，不把 native 指针带到异步线程。无标签点原来逐点创建的 `float[3]` 随之移除。
4. 保留原始 `MarshaledFrame` getter 用作兼容和离线差分参考；当前两个业务消费者不再调用它。应用帧视图不是完整 SDK 类型的替代品，未使用的名称、模拟量和刚体附属 marker 指针没有保留。

计数负值、超出 SDK 容量、有效载荷非空但指针为空时会报错，不会静默截断数据来降低开销。复用数组只允许访问有效 count 范围；其内容只在同步回调期间借用，不能跨回调或放入异步队列。

## 延迟指标的边界

网络性能记录调用保留在读取帧之后，没有提前到只读 header 的位置。新读取器先准备当前业务需要的有效载荷，再到达这个记录点。

需要明确：旧实现的骨骼指针解码和无标签点复制位于记录点之后，本次将它们纳入读取器，因此移到了记录点之前。记录调用位置没有提前，但它之前包含的工作并非逐项完全相同。不会把后移计算量制造的数值下降称为优化收益；最终仍应同时比较帧处理、分配、实际 GC 与记录完整性。

## 验证

可重复验证工具位于 `Tools/NokovFrameReaderSmoke`。它使用真实 SDK 托管 DLL 和合成 native 帧，对比原解码与新读取器，不连接设备、不改原始记录，也不覆盖用户工程中的 Library 程序集。

本次独立 Unity 2022.3.62f3 / Mono 6.13 / 64 位运行结果：

| 检查 | 结果 |
| --- | --- |
| 差分、边界、容量复用、native 内存释放后数据、缓存失效、双消费者、并发/嵌套回调与异常恢复 | 13 项核心测试全部通过 |
| 新读取器，预热后 4,096 次读取 | **0 次 GC.Alloc** |
| 新回调上下文与读取器，预热后 4,096 次 | **0 次 GC.Alloc** |
| 原完整解码阳性对照，128 次 | **26,368 次 GC.Alloc，即 206 次/转换** |
| Unity Mono 实际 SDK native 帧大小 | 152,208 B；所需字段与原解码逐项对照 |
| Windows Editor 的真实 Assembly-CSharp 编译 | 43 个源文件，包括新增读取器及 `MANAGER_SERVER` 校准桥；0 错误，4 条已有 `Screen.lockCursor` 过时警告 |

分配使用 Unity 自身的 `ProfilerRecorder`，限定当前线程。其 `GC.Alloc` 的 Value 单位实际为 `TimeNanoseconds`，因此这里报告事件次数，不把 Value 误写成字节。该版本的 `GC.GetAllocatedBytesForCurrentThread` 虽然存在，但连旧解码也返回 0；首次验证的阳性对照主动发现了这个问题，最终不采用该接口作为分配证据。旧路径每次 211,632 B 的字节量来自先前真实采集的 GC.Alloc Size 元数据。

日志、输入哈希、SDK 实际布局与编译结果单独保存在 `D:/vrcontent/MOSAIC-VR/ValidationRuns/mocap-gc-optimization-20260919`。验证工具复制当前源码到独立最小工程，未覆盖正在运行的用户工程。缓存 Player 编译参数陈旧，不能作为当前完整 Player 构建验证；本次未执行完整 PC/Quest 打包或 IL2CPP 验证。

最终运行结果在 `smoke-20260919-152523/summary.json`，包含负零、Infinity 和 NaN 位模式的差分校验；编译摘要在 `compile/validation_summary.md`。Player 缓存的 `PositionFollower.SnapHorizontalTo` 缺失错误在 `c389f8e8` 基线对照中完全复现，未由本次改动引入，但也不能将该检查写为 Player 构建成功。

尚未进行新版本真机联调或实际录制，因此不能声称已经消除了整项目 GC 或取得确定的延迟改善。读取器的分配检查不包含状态对象、GUI、网络与写盘等其他路径。

## 新一轮测试

1. PC 使用 Unity Editor 时，先退出 Play，等待编译完成且 Console 无编译错误，再进入 Play。使用 PC exe 时需要重新构建并运行 PC 版本。
2. **当前 PC 侧复测可以继续使用原 Quest APK。** 协议与数据格式未变；要让 Quest 自身也运行新读取器，才需要另做 Android/IL2CPP 验证、打包和部署。本次 PC Mono 测试不能替代该端验证。
3. 保持设备、场景、有效刚体/marker 数量、采样率、记录功能、构建类型和 Profiler 设置一致。先预热并确认实时追踪、骨骼、marker、校准录制均正常，再录制相同工作负载。
4. 除了与原先约 33 秒记录对照，建议每组持续记录 3–5 分钟并重复。保存 NetworkPerformance CSV、UnityLog、位姿与手部 summary，以及几个稳定区间的 Profiler `.data`；若发生 GC/卡顿，再保存覆盖该事件的片段。明确每个 `.data` 实际覆盖的时间，不把默认短历史当成整段实验。
5. 主要比较：全部线程 GC.Alloc 的 B/动捕帧和 MiB/s、GC 计数/实际 `GC.Collect` 耗时、主线程长帧、两个 PC 入站链路的 P95/P99/最大值、长记录空档和集中补记、帧数与完整性。日志中的“GC帧耗时”仍是 Update 入口间隔，不能替代 Profiler 的回收耗时。
6. 本版不再有 `MOSAIC.MoCap.MarshalFrame` 标记。先比较总分配与相关 Scripting Threads 的重复分配模式；线程 ID 会变化，不能固定寻找 #67488。分配调用栈只在需要额外归因时短时开启；正式时延对比避免 Deep Profile 等额外开销，前后设置一致。

如果出现错误、记录缺失或姿态差异，先保留日志及数据再回退；不能只因延迟数值下降就视为优化正确。降低分配量不会保证 GC 暂停按同样比例下降，首次初始化/扩容也仍可能分配。

## 回退与重新应用

推荐撤销本次优化提交，保留此前历史和其他工作区内容：

```powershell
git -C "D:\vrcontent\MOSAIC-VR\VR_project\VBSOED" revert checkpoint/mocap-gc-optimization-20260919
```

这会恢复本次涉及的应用代码到 `b3afb67d` 对应状态（其已提交树与 `c389f8e8` 相同），不重新加入打点，也不丢弃其他文件的未提交改动。如果这些文件后来又被编辑，应先保存并处理可能的冲突。本说明与本次新增测试工具也会随反向提交移除。

在撤销之后重新应用优化：

```powershell
git -C "D:\vrcontent\MOSAIC-VR\VR_project\VBSOED" cherry-pick checkpoint/mocap-gc-optimization-20260919
```

查看对应变更：

```powershell
git -C "D:\vrcontent\MOSAIC-VR\VR_project\VBSOED" show checkpoint/mocap-gc-optimization-20260919
```

切换后需要让 Editor 重新编译；已构建的 PC exe 不会自动更新，需要重建。不要用 `git reset --hard` 处理仍有未提交内容的工作区。
