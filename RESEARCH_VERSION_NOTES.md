# 商品位置稳定性与自然取物中的视觉搜索和眼头手协同

本版本在保留旧版 A1–C3/五项购物任务协议的前提下，新增 V4 研究模式，用于当前四轮 F/G 研究方案。

## 研究协议

- 每轮 8 个目标商品，每个目标数量为 1；PC 完整显示八项（4 行 × 2 列），Quest 按补充材料 S1 表 S5 的顺序只显示当前单项。
- F 组在四轮中保持同一空间映射，G 组按起始配置循环使用 L1–L4。
- `StartConfig` 取 1–4，用于在受试者之间平衡起始布局。
- 布局和购物清单使用独立的版本号与 hash；PC 是布局事务的唯一发起端，Quest 只应用并确认。
- 商品扫码入篮记录完成状态；每项结算后自动显示下一项。第八项入篮保留 `ShoppingRoundCompleted` 事件，最后一项结算后才记录 `TrialEnded`；不弹出旧结果页，也不自动换轮。

## 代码改动

- `ResearchStudyV4Rules.cs`：V4 版本、E01–E08 目标目录、L1–L4 选择规则、任务定义 hash 和完整状态 hash。
- `FixedProductLayoutCatalog.StudyV4.cs`：四套固定同层布局；不做格内内部交换，堆叠/成排陈列组整体平移，保留原商品的碰撞、刚体和抓取组件。
- `MainLogicSystem.ProductLayouts.cs`：扩展 PC–Quest `prepare → ready → verify → applied → tasks → tasksReady → release` 握手，增加 study/group/startConfig/round/list hash 字段；旧协议 API 保留。
- `MainLogicSystem.ResearchShoppingRounds.cs`：V4 轮次切换时将权威 SyncList 重建为 8 项任务，Quest 通过任务完整 hash 确认。
- `ManagerFixedProductLayoutPanel.cs`：将研究界面改为 Group F/G、Start 1–4、Round 1–4 和 L1–L4 选择。
- `TaskSystem.cs`、`TaskListForm.cs`：兼容旧五项和 V4 八项任务；PC 保留完整清单与完成勾选，Quest 使用有序单目标卡片，自动记录轮次边界；PC V4 清单为四行两列。
- `ProductMovementRecorder.cs`：在布局事件 sidecar 中增加 V4 购物清单快照和研究 marker，支持 `RoundTransition`、`ResetVerified`、`TargetAcquired`、`TrialEnded`、失败状态以及 `tCue/tReady/t0/tF/tOrient/tA/tH/tG/tB` 字段。
- `ManagerFixedProductLayoutPanel.cs`、`MainLogicSystem.ProductLayouts.cs`：界面同时显示待加载的 Selected layout 和已完成握手的 applied layout。按钮只改变待选参数；点击 `Load / New Round` 后才重建 PC、Quest 商品和八项清单。
- `Assets/AssetRaw/Actor/Products/Icons/`：补齐 V4 五个原先缺失的商品图标（奥利奥、AD 钙、好丽友原味派、汤达人日式豚骨、太平葱香味），避免清单出现白图。

## 兼容与物理边界

旧版 A1–C3、五项清单仍使用原协议和原接口；V4 通过 `ProtocolVersion = 4`、`CatalogVersion = 5`、`GroupId = 10004` 和任务 ID 500–507 隔离。布局加载不会添加 Joint、永久 parent、永久冻结刚体或关闭 Collider；布局阶段只改变经过验证的初始位姿。

## 验证

Unity 生成的 `GameLogic.csproj` 在代码审计时不会立即包含新增脚本。本次编译验证临时把两个新增 `.cs` 加入生成项目，执行 `dotnet build GameLogic.csproj --no-restore`，结果为 **0 errors**；恢复了生成项目文件，未将其作为源码改动提交。构建仍有项目原有的引用版本和未使用字段警告。

正式采集前仍需在 Unity 编辑器中刷新脚本并运行一次 PC–Quest 联机回归，确认四套布局的实际货架几何、Quest 任务 SyncList 和真实商品图标资源均与研究清单一致。

## 本次界面与轮次说明

`F` 组用于固定空间映射的重复测量。以 `S2` 为例，`R1–R4` 都是 `L2`；Round 仍会记录轮次、清零八项任务并写入边界事件，但不会改变商品位置。`G` 组用于跨轮切换空间映射；以 `S2` 为例，`R1→L2`、`R2→L3`、`R3→L4`、`R4→L1`。因此仅切换 Round 按钮不会改变场景，必须点击 Load 才会应用并同步。


## 2026-11-04：S1 有序提示与逐项结算

研究版本备注：**商品位置稳定性与自然取物中的视觉搜索和眼头手协同**。

顺序直接对应《MOSAIC_VR_JoV_补充材料S1_四轮目标菜单与场景布局图解_20261030_五层目标修订》表 S5；顺序由 Round 决定，与 F/G 空间条件、Start 起始配置分开。

| Round | Quest 提示顺序 |
| --- | --- |
| R1 | E01 → E02 → E08 → E03 → E07 → E04 → E06 → E05 |
| R2 | E02 → E03 → E01 → E04 → E08 → E05 → E07 → E06 |
| R3 | E03 → E04 → E02 → E05 → E01 → E06 → E08 → E07 |
| R4 | E04 → E05 → E03 → E06 → E02 → E07 → E01 → E08 |

E01 奥利奥原味；E02 娃哈哈 AD 钙奶；E03 百事可乐罐装；E04 好丽友原味派；E05 Q 蒂红丝绒莓莓味；E06 东方树叶陈皮白茶；E07 汤达人日式豚骨；E08 太平香葱味梳打。商品实例 ID 与原 V4 目录一致。

- PC 和 Quest 共用服务器权威 SyncList；PC 显示全部八项，完成一项勾选一项。Quest 保留原左手菜单唤起方式，但卡片只显示当前目标。
- 取物、扫码、放入购物篮后任务成为 `Completed`；Quest 卡片仍保留并提示结算。点击原收银台结算区域后，服务器校验轮次 token、当前目标 ID 和完成状态，通过后变为 `Completed|Archived`，回传确认才推进下一项。
- 未来目标不能预先完成；空篮、未完成、错误目标、旧轮次消息和重复结算不推进。最后一项结算后停在“本轮完成”，等待 PC Load / New Round 或 Restart Current Round。
- 每次 Load / Restart 都产生新 token，清零任务。恢复当前轮从该轮的第一项开始，不沿用上轮进度。F 组只改变轮次/队列而保持空间布局；G 组同时按原规则改变布局。
- 结算仅清理扫描、购物篮的逻辑引用，不销毁商品，不改刚体、碰撞、拾取、XR 相机或双目设置。已结算商品离篮不撤销完成状态。商品碰撞结算区域不会被当成手部确认。
- 购物快照保留真实队列顺序，每项新增 `sequence`（从 1 起）；新增 `TargetSettled` 与 `TargetCueAvailable` 研究事件，并在结算后写入快照。`TargetCueAvailable` 是服务器队列可用时间，不代表受试者实际抬手看到卡片的时刻。
- 修复跨轮握手误用旧清单 hash 的问题；修复新轮 OP_CLEAR 未清理完成事件去重集合的问题。
- 五张新增图标原 `.meta` 缺少 `.png` 后缀，Unity 自动生成了普通 Texture 导入设置，不能作为清单 Sprite 加载。改为正确的 `.png.meta`、Single Sprite、透明通道并关闭 mipmap；沿用原图片内容与卡片比例。
- Catalog 升至 5，保证旧的 V4 自由顺序程序无法通过新队列校验。新增了 AOT 网络字段/命令，因此 PC 与 Quest 必须更新为同版本；仅替换热更新 DLL 不够。旧五项协议与旧数据事件字段保留。

本轮验证：

- `dotnet build GameLogic.csproj --no-restore --nologo`：0 errors（项目已有引用/未使用字段等警告）。
- Unity 2022.3.62f3 批处理：S1 四轮共 32 项的状态推进、空/旧 token、错误任务、未完成/重复结算拒绝、重启首项及最后一项不循环均通过。八张图片均能以 Sprite 加载，宽高均不小于 128 像素。
- Windows 与 Android 原生 Player 脚本编译：均通过，包含 GameMain.Runtime、GameLogic、GameProto 与 Mirror Weaver；不是仅用 dotnet 代替 Unity 网络代码生成。
- 验证脚本：`Assets/Editor/CodexStudyQueueValidation.cs`；报告与日志：`Build/StudyQueueValidation/`。源码修订不包含 APK/EXE 重打包与设备安装。

头显实际触碰结算、左手菜单可见性和真实网络延迟须另做联机实测，编译/状态机验证不等同于头显测试。
