# 商品位置稳定性与自然取物中的视觉搜索和眼头手协同

本版本在保留旧版 A1–C3/五项购物任务协议的前提下，新增 V4 研究模式，用于当前四轮 F/G 研究方案。

## 研究协议

- 每轮 8 个目标商品，每个目标数量为 1；保留完整购物清单和自由取物顺序。
- F 组在四轮中保持同一空间映射，G 组按起始配置循环使用 L1–L4。
- `StartConfig` 取 1–4，用于在受试者之间平衡起始布局。
- 布局和购物清单使用独立的版本号与 hash；PC 是布局事务的唯一发起端，Quest 只应用并确认。
- 每轮 8 项全部完成后自动记录 `TrialEnded`/`ShoppingRoundCompleted`，不再依赖收银台结算页。

## 代码改动

- `ResearchStudyV4Rules.cs`：V4 版本、E01–E08 目标目录、L1–L4 选择规则、任务定义 hash 和完整状态 hash。
- `FixedProductLayoutCatalog.StudyV4.cs`：四套固定同层布局；不做格内内部交换，堆叠/成排陈列组整体平移，保留原商品的碰撞、刚体和抓取组件。
- `MainLogicSystem.ProductLayouts.cs`：扩展 PC–Quest `prepare → ready → verify → applied → tasks → tasksReady → release` 握手，增加 study/group/startConfig/round/list hash 字段；旧协议 API 保留。
- `MainLogicSystem.ResearchShoppingRounds.cs`：V4 轮次切换时将权威 SyncList 重建为 8 项任务，Quest 通过任务完整 hash 确认。
- `ManagerFixedProductLayoutPanel.cs`：将研究界面改为 Group F/G、Start 1–4、Round 1–4 和 L1–L4 选择。
- `TaskSystem.cs`、`TaskListForm.cs`：兼容旧五项和 V4 八项任务；研究轮次保留完整清单、自由顺序，自动记录轮次边界；V4 清单强制使用两列网格，因此八项固定显示为 4×2。
- `ProductMovementRecorder.cs`：在布局事件 sidecar 中增加 V4 购物清单快照和研究 marker，支持 `RoundTransition`、`ResetVerified`、`TargetAcquired`、`TrialEnded`、失败状态以及 `tCue/tReady/t0/tF/tOrient/tA/tH/tG/tB` 字段。
- `ManagerFixedProductLayoutPanel.cs`、`MainLogicSystem.ProductLayouts.cs`：界面同时显示待加载的 Selected layout 和已完成握手的 applied layout。按钮只改变待选参数；点击 `Load / New Round` 后才重建 PC、Quest 商品和八项清单。
- `Assets/AssetRaw/Actor/Products/Icons/`：补齐 V4 五个原先缺失的商品图标（奥利奥、AD 钙、好丽友原味派、汤达人日式豚骨、太平葱香味），避免清单出现白图。

## 兼容与物理边界

旧版 A1–C3、五项清单仍使用原协议和原接口；V4 通过 `ProtocolVersion = 4`、`CatalogVersion = 4`、`GroupId = 10004` 和任务 ID 500–507 隔离。布局加载不会添加 Joint、永久 parent、永久冻结刚体或关闭 Collider；布局阶段只改变经过验证的初始位姿。

## 验证

Unity 生成的 `GameLogic.csproj` 在代码审计时不会立即包含新增脚本。本次编译验证临时把两个新增 `.cs` 加入生成项目，执行 `dotnet build GameLogic.csproj --no-restore`，结果为 **0 errors**；恢复了生成项目文件，未将其作为源码改动提交。构建仍有项目原有的引用版本和未使用字段警告。

正式采集前仍需在 Unity 编辑器中刷新脚本并运行一次 PC–Quest 联机回归，确认四套布局的实际货架几何、Quest 任务 SyncList 和真实商品图标资源均与研究清单一致。

## 本次界面与轮次说明

`F` 组用于固定空间映射的重复测量。以 `S2` 为例，`R1–R4` 都是 `L2`；Round 仍会记录轮次、清零八项任务并写入边界事件，但不会改变商品位置。`G` 组用于跨轮切换空间映射；以 `S2` 为例，`R1→L2`、`R2→L3`、`R3→L4`、`R4→L1`。因此仅切换 Round 按钮不会改变场景，必须点击 Load 才会应用并同步。
