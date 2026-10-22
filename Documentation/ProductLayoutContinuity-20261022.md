# 实验布局记录与分析回放连续性（2026-10-22）

## 记录与读取约定

当前研究使用 A1/A2、B1/B2、C1/C2 六张固定材料。布局变化属于实验数据：分析端必须读取当时实际商品位姿，不能按布局名、随机种子或本地物理模拟重新推算。

采集端现有 `ProductMovementRecorder` 已执行下列规则，本次增加真实写入器回归验证，不修改商品碰撞、刚体、抓取、XR 或现有网络同步流程：

- 每次开始录制，写出当时全部有效商品的世界位置和旋转，建立本文件的初始基线。先选布局再开始录制也可正确记录。
- 录制过程中加载下一轮布局或还原时，在同一 PC 毫秒写完整布局 JSONL 快照和商品 CSV 基线。未被拿起的静止商品也包含在内。
- 布局事件记录 ID、版本、revision、hash、事件序号及同步状态；Quest 后续确认仅追加状态事件，不另造一次位置变化。
- 普通取物运动继续使用原来的商品运动记录。停止录制先排空写入队列，再关闭文件；再次录制以新的实时位姿开始，不能复用旧位置。

每批数据保留以下文件及其原始配对关系：

| 文件 | 用途 |
| --- | --- |
| 实验 `.vbsodtd` 清单 | 声明当前实验实际使用的数据文件 |
| `ProductMovement_<同批次后缀>.csv` | 初始/重置基线及商品真实运动 |
| `ProductLayoutEvents_<同批次后缀>.jsonl` | 完整布局、切换时刻、条件信息与同步确认 |
| 同批次 QuestPose、手部、动捕等文件 | 同一时间轴上的其他数据 |

复制数据到分析端时应复制完整实验目录，不要仅复制商品 CSV，不要合并或手动改名不同批次的伴随文件。新版清单按声明路径读取；旧版或无清单数据仅按精确同后缀发现唯一伴随文件。

如需六轮作为一份实验连续回放，在首轮前开始录制，保持录制跨轮，按实验分配顺序手动加载下一布局，待两端确认后开展下一轮，末轮结束后再停止录制。若操作员每轮停止并重新录制，各文件仍有独立完整基线，但需要按各自实验清单读取。

## 连续性的含义

在一个连续录制中，某时刻的商品状态等于“该时刻之前最后一次完整布局快照 + 此后截至该时刻的真实商品运动”。轮间重排是时间轴上的瞬时边界：不会把商品从旧货架到新货架的重置过程插值成搬运轨迹。回放倒拖或跨过多个重置时刻时，应恢复对应时刻的位置、布局标签和同步状态。

分析端本次修复自动动捕导入遗漏布局 JSONL 的入口，并修复旧版伴随文件发现的跨批次歧义。打开另一记录时清空上一记录状态；每份独立录制自带完整初始基线。本次不增加把多个独立录制拼成单一时间轴的功能。

没有触发布局变化时，仍可连续读取原有 CSV；完全没有布局伴随文件的历史记录保持兼容。清单明确声明布局文件但文件丢失，与真正的旧版无布局文件不同：分析端会报告缺失，不会宣称布局边界已完整恢复。

## 可重复验证

Unity 编辑器批处理入口：

```powershell
& 'D:/Program Files/unity/2022.3.62f3/Editor/Unity.exe' -batchmode -nographics -quit -projectPath 'D:/vrcontent/MOSAIC-VR/VR_project/VBSOED' -buildTarget Win64 -executeMethod Codex.Editor.CodexProductLayoutContinuityValidation.ExportAndValidate -logFile 'D:/vrcontent/MOSAIC-VR/VR_project/VBSOED/Build/LayoutContinuity-20261022/unity-writer.log'
```

`Assets/Editor/CodexProductLayoutContinuityValidation.cs` 调用生产 `ProductMovementRecorder`，创建 206 个真实 Product 组件，覆盖录制前选 A1、录制中切到 A2、一次真实采样路径的普通运动、Quest 状态确认事件及停止/重新录制后读取当前位姿。它逐项核对 CSV/JSONL 的时间、ID、位置、旋转和事件序号。测试使用合成位置、哈希与商品编号，输出带有 `SYNTHETIC-NOT-HUMAN.txt` 标记，不能当作正式受试者数据或真实 A1/A2 几何审核。

随后在分析端项目根目录运行：

```powershell
dotnet run --project Tools/ProductLayoutSmoke/ProductLayoutSmoke.csproj -c Release -- --capture-directory 'D:/vrcontent/MOSAIC-VR/VR_project/VBSOED/Build/LayoutContinuity-20261022'
```

消费者直接使用分析端生产回放源，检查完整快照、真实运动、轨迹边界、时序及倒拖，不另写替代解析器。相关 NUnit 入口为 `ProductMovementRecorder_RecordsLayoutBoundariesAndRestartsFromCurrentLayout`；批处理执行同一场景函数。

测试产物与日志位于两个项目忽略的 Build/Logs 目录，不纳入 Git。此项验证覆盖写入和回放协议，不替代 Quest 佩戴、网络连接或实际抓取试验。

2026-10-22 执行结果：

- 采集端 Unity 2022.3.62f3 原生编译与上述真实写入器入口通过，进程退出码 0；最终日志为 `Build/LayoutContinuity-20261022/unity-writer-final.log`。
- 两份真实写入器文件交给分析端生产读取器后，15 组既有/新增协议场景加 2 份文件消费，共 17/17 通过；包括 206 商品全量位姿和一条普通运动。
- 分析端原生 `ReplayCoreTests`、`MocapAutomaticImportIntegrationTests`、`MocapSavedSessionDiscoveryTests` 共 81/81 通过，0 失败、0 跳过；结果位于分析端 `Logs/LayoutContinuity-20261022/NativeFinal/results.xml`。
- 额外自动导入/文件发现 host 回归通过。测试没有增加 Quest 逐帧工作量；采集端本次新增内容均为编辑器验证、测试及说明。
