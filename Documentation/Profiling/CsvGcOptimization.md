# CSV 临时字符串分配优化（2026-09-19）

本次目标是减少眼动、网络性能和手部 CSV 后台写入线程的临时字符串，同时保持记录值、精度、字段、行数与顺序。根据 16:12 Profiler，这三个线程合计约 0.9711 MiB/s，占当时可见分配的 48.56%；这是线程总预算，不是承诺全部可消除的字符串量，也不是开启增量 GC 后的新测量值。

## 版本与范围

- 改动前 HEAD：`f8fd26dd73e0a429c3966607bab8ebbbda9972d6`，已经包含 SDK 帧复用和 NetworkTransform 诊断 OnGUI 优化。
- 改动前本地标签：`checkpoint/pre-csv-gc-optimization-20260919`。
- 本次优化提交的本地标签：`checkpoint/csv-gc-optimization-20260919`。
- 用户开启的 `ProjectSettings.asset` 中 `gcIncremental: 1` 保持原样，仍作为用户已有的未提交设置；未混入本次 CSV 代码提交。
- 字体、实验文件目录、OpenXR、FunctionalVision、RawEyeRecordingSmoke 等既存改动均未纳入本次提交。标签仅保存已提交文件，不备份这些工作区内容。

## 实现与数据语义

新增 `Assets/GameScripts/Runtime/Recording/CsvFormatting.cs`，供同一 `GameMain.Runtime` 程序集中的三个 writer 共用。

`CsvFormatting.Append` 使用 Unity 运行库自身的 `TryFormat`，将数值或日期写入栈上字符缓冲，再追加到原有 `StringBuilder`，避免每字段 `ToString()`。不引入自定义舍入算法：float 仍按 float 格式化，double 仍按 double 格式化；Gaze 的旧向量与 Geometry 的 double G9 路径分别保留。原有 InvariantCulture、CurrentCulture、F1/F2/F3/F6/F9/G9、日期格式、负零、NaN/Infinity 与缺失值规则均保留。遇到超过临时缓冲容量的特殊自定义格式/文化设置时回退原 `ToString`，允许分配但不截断输出。

`CsvLineBuffer` 由每个写入 worker 独立持有，复用可增长 `char[]`。它将 `StringBuilder` 和原 writer 的换行符一次复制到数组，调用同一个 `StreamWriter.Write(char[], ...)`，避免最终的整行字符串。内容较长时只扩容，不截断，也不复用其他线程正在使用的缓冲。沿用原 UTF-8/BOM、文件模式、表头、AutoFlush 与定时 Flush；不会改成少写行、少写列或降采样。

改动位置：

- `GazeDataSaver`：行输出、日期、数值；采集时戳和收到数据时的快照不动。
- `EyeGeometryCodec.AppendCsv`：数值字段和已知状态名称；Encode/Decode 与网络协议不动，未知枚举保留旧字符串行为。
- `NetworkPerformanceMonitor.Recording`：格式化完整行直接落盘；延迟值和滚动统计计算不动。
- `HandRigidPoseCsvWriter`：行输出、数值与非 LateUpdate phase 的数字格式；summary JSON、姿态有效性和时间映射不动。

性能 CSV 同时修正了一个停止排空边界：原来 `Join(1000)` 超时后仍会关闭 writer，慢盘时可能和尚未完成的写入竞争。现在先在入队锁内关闭接收，再等待 worker 实际排空后关闭文件；回调在同一锁内复查是否还录制，并完成唤醒。**慢盘会延长 Stop 等待时间**，不再以一秒超时冒充完成。Start/Stop 仍按既有 Unity 主线程生命周期调用，不宣称新增了任意并发 Start/Stop 或跨会话事件的完整隔离机制。

## 验证

验证日志和只读工作区校验保存在 `D:/vrcontent/MOSAIC-VR/ValidationRuns/csv-gc-optimization-20260919`。可复算工具为 `Tools/CsvAllocationSmoke`：从 Git 中提取改动前生产代码作为独立差分参考，在隔离 Unity 工程执行，不覆盖用户工程的 Library 程序集或停止正在运行的 Editor。

在 **Unity 2022.3.62f3 / Mono 6.13** 中运行独立测试，最终 **14/14 项通过**（`smoke-20260919-172627/summary.json`，原输入哈希全部保持不变）。差分用旧 Git 源码生成参考输出，而非用新实现自己对照自己：共 **7,932 次完整行比较、2,585 次数值/日期比较**，包括四种 culture、有效完整眼动几何/未命中/缺失/未知枚举、数值极值与特殊值，结果一致。每个 writer 实际排空 2,000 条合成数据，检查完整行和顺序、文件关闭及重启会话。

预热后，每条固定合成行的格式化、行复制、UTF-8 编码和非分配输出流写入所记录的 `GC.Alloc` 事件如下（每条路径测 256 行）：

| 路径 | 旧版事件总数 | 新版事件总数 | 每行旧→新 |
|---|---:|---:|---:|
| 眼动，92列 | 21,248 | 1,024 | **83 → 4** |
| 手部，60列 | 11,264 | 0 | **44 → 0** |
| 网络性能，23列 | 5,888 | 1,024 | **23 → 4** |

三条旧路径均构成非零阳性对照。计量区外完成构造、反射、委托创建和预热，并限制同线程采样及检查 recorder 容量；不会把失效的采样器当作零分配。`ProfilerRecorder.Value` 实际单位为 `TimeNanoseconds`，因此只采用事件数，**不换算成分配字节、MiB/s 或整个工程的零分配**。手部 0 事件仅适用于该热态固定输入路径；网络接收、排队、初始化、真实磁盘及整个 Unity 场景不在此分配微基准范围。

残余事件另作了单项诊断：该 Mono 的日期 `yyyy-MM-dd` 格式化为 3 次/调用，`HH:mm:ss.fff` 为 1 次/调用，组合日期时间为 4 次/调用，与眼动和网络每行剩余 4 次相符。本次保留运行库的日期与文化规则，没有为追求零事件另写日历格式化算法。

额外用阻塞超过 1.2 秒的输出流验证性能 CSV 的停止：阻塞期间 Stop 未完成，且尚未进入关闭方的 Flush/Dispose；停止后并发调用和已等候入队锁的调用被拒绝，恢复后已接受的 80 行全部排空，再关闭文件。慢盘行为因此是等待完整写入，不是提前返回成功。

最终 PC Editor + `MANAGER_SERVER` 真实引用编译通过：重新收集当前运行时程序集的 **132 个源文件，0 错误、6 条警告**，包括新增 helper 和最终停止排空修改。结果位于 `compile/20260919-172043/compile-results.json`。编译输出写入隔离目录，未覆盖 Library。

Android 缓存条件的托管编译也通过（0 错误、3 条警告），但发生在最后一次唤醒事件锁位置调整之前，只作 API 兼容性参考。Desktop Player 的旧缓存响应文件缺少 URP/Core 引用，18 个诊断与受影响源码回置 `f8fd26dd` 后完全一致；本次未修无关缓存，也没有把它写成 Player 构建成功。上述均不包含 Mirror weaving、完整 PC/Android 构建、IL2CPP 或设备测试。

五套原有 .NET 宿主测试共 **130 项通过**：LegacyEyeCapture 27、EyeTrackingValidation 35、EyeTrackingValidationManager 25、EyeMotionCalibrationWriter 26、EyeMotionCalibrationManager 17。相关项目已补上共用格式化器的编译引用。旧故障注入只覆盖 `WriteLine(string)`，现补充 `Write(char[], ...)`，继续测试真实写入失败和恢复，不通过删除故障检查适配新实现。这些宿主测试不能替代 Unity/Quest 真机验证。

## 新一轮采集

1. PC 用 Editor 时先停止 Play，等待重编译且无错误后重新进入 Play。PC exe 则需要重新构建；旧 exe 不会随源码更新。
2. **本次 PC CSV 测试可以继续使用现有 Quest APK。** 传输协议与发送内容未变，三个目标 writer 的收益在 PC 录制端；如果要把源码更新部署到 Quest，则仍需 Android 构建和真机验证，本次托管编译不能替代 IL2CPP。
3. 保留当前增量 GC 设置、相同采样率/数据列/场景和网络条件，并保持前后 Profiler 模式一致。预热后等时重复录制，建议每轮 5–10 分钟，保存三类 CSV、手部 summary、UnityLog 和覆盖稳定区间及 GC 事件的 Profiler `.data`。
4. 看三个具名写入线程的 GC.Alloc 事件和字节量，以及全进程 MiB/s、GC/长帧和延迟 P50/P95/P99/P99.9、阈值超限比例。线程 ID 会变化，应按名字匹配。
5. 核对眼动 accepted/written/flushed、手部 enqueued/written/dropped/summary、性能文件序号和停止后的末尾记录；同时检查跟踪有效性，不能将“文件行数完整”等同“每个传感器样本均有效”。

该优化不改变已有的通信延迟定义，也不保证常规延迟按分配比例下降。首次初始化、缓冲扩容、罕见格式回退和错误处理仍可能分配；接收、网络、队列扩容及其他模块也仍有自己的分配。

## 回退与重新应用

推荐用反向提交只撤销本次改动，保留此前 SDK/OnGUI 优化以及其他文件的未提交内容：

```powershell
git -C "D:\vrcontent\MOSAIC-VR\VR_project\VBSOED" revert checkpoint/csv-gc-optimization-20260919
```

这会恢复本次涉及代码到优化前的版本，不关闭你保留在工作区的增量 GC 设置。本说明和新增测试工具也会随撤销移除。若之后又修改了相同文件，应先保存并处理可能的冲突；不要用 `reset --hard` 丢弃当前工作区。

撤销后重新应用：

```powershell
git -C "D:\vrcontent\MOSAIC-VR\VR_project\VBSOED" cherry-pick checkpoint/csv-gc-optimization-20260919
```

查看本次提交或原始基线：

```powershell
git -C "D:\vrcontent\MOSAIC-VR\VR_project\VBSOED" show checkpoint/csv-gc-optimization-20260919
git -C "D:\vrcontent\MOSAIC-VR\VR_project\VBSOED" show checkpoint/pre-csv-gc-optimization-20260919
```

切换后重新编译或构建对应的 PC 程序。上述标签均为本地标签，本次未推送远端。
