# 商品位置稳定性与自然取物中的视觉搜索和眼头手协同

本版本在保留旧版 A1–C3/五项购物任务协议的前提下，新增 V4 研究模式，用于当前四轮 F/G 研究方案。

## 2026-11-10 眼动命中物体对照表

配套版 Quest 与 PC 采集程序在正式录制期间生成 `EyeHitColliders.csv`。停止录制后，它与 `EyesTracking_*.csv` 位于同一实验目录，并登记在方案文件中。保留整个目录供分析端读取。文件只记录本次 Quest 实际物理射线可用的 Collider；同一实例上的多个 Collider 分列，同款商品的独立实例保留各自的 `productId`。环境对象的商品字段为空。

- Quest 在开始录制、眼动发送器重启、布局成功核验时建立快照。同一 L1 重新加载也分配新的 `sceneLoadEpoch`。录制中的布局核验需等 PC 收齐并刷写快照后才能放行搜索。录制开始到首份快照之间的样本可能早于映射起点。
- 有效命中先按 `EyeGeometrySessionId + sceneLoadEpoch + EyeGeometryCombinedHitColliderInstanceId` 匹配，再验证 `validFromFrame ≤ EyeGeometryUnityFrame < validToFrame`。会话编号用 64 位整数或原样字符串读取；碰撞体编号保留正负号。表内 `layoutId` 描述陈列，`productId` 描述实例，`skuKey` 描述包装品种。移动商品不改变其身份。
- 眼动 CSV 最后一列为 `sceneLoadEpoch`。正值为 Quest 已核验的批次，0 表示过渡期，空值表示旧发送端或无可用几何包。校验失败、缺失映射和断线尾部未经确认的帧应保留为未知。录制中的 `.partial` 是增量日志；分析使用完成后的区间表。
- 分析时用已呈现试次的 `targetScope` 判断当前目标，例如命中实例 14 属于奥利奥原味 13–16 的允许集合。稳定命中使用独立眼动姿态的源时间；计算提示到命中的时间差还需要有效的时钟对齐。旧实验继续使用分析端已有的回放重建，读不到其运行时 Collider 的真实身份。

## 2026-11-09 系统眼动校准后开始录制

在 Quest 中完成或退出系统眼动校准。如出现系统暂停菜单，在头显中选择 **Resume** 回到超市。PC 会复查校准前的实验应用是否已恢复；也可在系统眼动校准面板点击 **检查状态** 或 **重试返回**。确认返回后再点 **Start Recording**。菜单仍在前台时提前点击会提示当前状态，正式录制从之后的有效点击开始。

如 Quest 显示校准失败，先记下头显原文。PC 能读取到明确的失败提示时会保留该结果，并等待实验人员决定重试或退出。PC 的 Player.log 用 `[QuestSystemEyeCalibration]`、UTC 时间与本次 `attempt` 编号关联页面状态和返回过程。Done 按钮消失、实验恢复和网络就绪只说明流程推进，眼动质量需另行评估。

## 2026-11-09 Windows 管理端录制

超市场景顶部的 **Start Recording** 和 **Stop Recording** 文字及圆形图标都可点击。勾选 **Performance** 后，管理端先打开并核验当前会话的眼动、头手位姿、商品运动、布局与任务事件文件，再启动实时性能监控。本版默认勾选 Performance，生成独立的网络性能 CSV；实验员可在录制前取消勾选。启动失败时，管理端显示具体写入器或目录，详细错误见 Player.log。

采集逐件取物数据时，先确认计时开始、按钮显示 **Stop Recording**，再加载或重启研究轮次，以便从首件提示开始记录。

## 2026-11-09 逐件取物的主要结局（V4，Catalog 8）

八件商品共用持续可见的货架。四轮均以**当前目标提示呈现**作为每件商品的起点。PC 与 Quest 使用配套的 Catalog 8 版本。采集时，先点 PC 的 **Start Recording**，再加载本轮。每次加载或重启生成独立的 `roundToken`，每件试次的 `trialId` 为 `roundToken:taskSequence`，序号为 1–8。

| 时点 | Quest 端事件与操作定义 |
| --- | --- |
| `t0QuestUs` | 当前卡片的目标图片已加载，左手菜单已显示，图像位于头显眼相机的可渲染视野内。取首次满足条件的应用渲染帧回调时间。指标表示提示呈现时刻，眼睛实际识别目标的时刻须由其他测量判断。 |
| `tGQuestUs` | 当前任务中，任一正确商品实例被同一只手连续选中至少 100 ms，取首次确认的时刻。保留首次有效抓取的 `grabStartQuestUs`、`grabHand`、`grabProductId`。同手松开再抓从新一次 Select 开始计时。 |
| `tBQuestUs` | 商品已经扫码，通过 Quest 购物篮的当前任务与去重规则，且 PC 接受此次正确提交。数值取自 Quest 本地入篮，PC 确认时间另见 `pcConfirmedUnixMs`。错品行保存 `actualProductId` 和 `basketAttemptQuestUs`，`tBQuestUs` 留空。 |

**结算表** `StudyTaskEvents_*.csv` 每件已结算商品一行。`searchToGrabMs = (tGQuestUs − t0QuestUs)/1000`，涵盖提示辨认、搜索、接近和伸手。`grabToBasketMs = (tBQuestUs − tGQuestUs)/1000`，涵盖拿起后的搬运、扫码和放入。三个原始时点以同一 Quest 进程的单调时钟计时，单位为微秒。时间缺失、时钟不同或先后倒置时，对应区间留空。首次拿起与最终入篮为同款不同实例时，记录两个实例和原始时点，搬运区间留空。分析时可用 `timingStatus` 和 `success` 筛选，并报告每项结局的有效样本数。

**原始事件** `ProductLayoutEvents_*.jsonl` 中，按 `sessionId` 和 `trialId` 关联各行。按 `questClockId`、`questUs` 排序可核查抓取开始、短触结束、首次稳定抓取和入篮。`alignedPcMs` 只在设备时钟已同步时提供，便于与眼、头、手数据对齐。`timePcMs` 为 PC 记录时刻。中途停止录制时，已收到的事件保存在该次录制中。中途开始录制时，之前的时点留空。

**菜单查看**以 `MenuStateAtTrialStart` 的显隐作为试次初态，`MenuOpened` 和 `MenuClosed` 更新状态。`initialDisplay=true` 标识自动显示。菜单跨题保持打开时，以新试次初态接续打开区间，换图产生该件的 `QuestCuePresented`。计算手势唤起次数时只计主动打开，计算累计时长时将打开区间裁剪至逐件分析窗口，并可按 `tGQuestUs` 拆分拿起前后。该指标量化菜单打开行为，眼动用于判断是否实际注视。

`NetworkPerformance_*.csv` 跟随 PC 界面的 Performance 勾选状态与本次 Start/Stop Recording 一起启停，成功生成后登记进方案。网络性能流出现故障时，核心实验录制继续。既往版本的 `SceneRevealed`、`TargetCueAvailable`、`TargetAcquired` 为轮次、队列或业务事件，旧数据无法直接恢复本版的逐件三时点。

本版通过 Unity 2022.3.62f3 的 Android 与 Windows x64 Player 脚本编译。验证入口 `Codex.Editor.CodexShoppingRecordingValidation.ValidateQuestTimingAndCompile` 可复现队列与权威结算回调校验，在 PC 目标还会核对正式记录器写出的 CSV、JSONL 及录制开关。抓取时窗另由 `Tools/ProductDisplayPhysicsSmoke` 的 16 项主机用例覆盖。正式实验前的真机验收应包含菜单持续打开时换卡、收起后再抬手、短触松开及误取入篮四种情况。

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


## 2026-11-04：所有实验轮次使用完整商品提示图

- 当前 V4 R1–R4 的 8 种商品、旧 A1–C3 的 15 种商品，去重共 20 种，全部从实际货架 prefab 的 MeshFilter、原包装纹理和 UV 离线渲染。PC 与 Quest 继续共用同一图片资源路径；轮次切换仅按原队列选择图片。
- 新增的奥利奥、AD 钙奶、好丽友派、汤达人、太平梳打原先是 512×512 不透明包装展开图。现改为具有完整外轮廓的透明 PNG。对全部 20 种检查了四方向候选。汤达人从 24 个角度中选用 45°，使品牌和口味插画位于正面。2026-11-09 复核货架摆放后，好丽友原味派（E04，实例 95、96）改用模型局部 180° 视图，保留通道侧包装的文字方向。PC 和 Quest 四轮均引用此图，其余商品使用 0° 视图。
- 使用与原白茶提示图相同的离线 Unlit 包装色彩路径，保持源纹理颜色，做一次线性到 sRGB 编码。禁止把包装材质 atlas 直接缩放成提示卡片；导出检查会拒绝空图、错误着色器、边界裁切和不透明背景。
- 图标在运行时导入为 Single Sprite、保留 Alpha、关闭 mipmap，最长边上限 512，保持原商品长宽比例。渲染相机只用于编辑器导出，运行时加载静态图片。
- 修正 TaskItem 图片与计数重叠：PC 预留 22 像素计数区、Quest 预留 33 像素状态区，图片底边再留 4 像素间隔，顶部留 8 像素；原完成勾选和单项结算逻辑保留。
- 可复现入口：`CodexShoppingTeaIconTools.ExportAllShoppingCandidates`（四方向候选）、`ExportCupFineAngleCandidates`（杯面角度细查）、`ExportAndValidateStudyCues`（导出、验证与编译）。验证脚本为 `CodexShoppingCueValidation`，报告和四轮实际 TaskItem 预览位于 `Build/ShoppingCueValidation/`。预览是独立卡片渲染，不冒充头显实测画面。

本轮最终验证：

- Unity 2022.3.62f3：Windows 与 Android 原生 Player 脚本编译均通过，包含 GameMain.Runtime、GameLogic、GameProto 及 Mirror Weaver；两次批处理最终退出码均为 0。
- 两平台分别通过 20 个实际 PNG/Sprite 的透明边界、尺寸、导入设置和引用覆盖检查，20 个原有资源 GUID 全部保留。
- 实际 TaskItem 在 145×106、175×220、175×160 三种尺寸下通过图片与状态区 4 像素间隔、保持比例和完成勾选检查。Windows 导出 R1–R4 四张 4×2 卡片图版，已逐张目视核对完整商品轮廓与顺序。
- S1 队列回归验证通过：四轮 32 项队列、结算推进、错误/旧 token 与重复结算拒绝、重启首项、末项不循环。
- 报告：`Build/ShoppingCueValidation/validation-StandaloneWindows64.txt`、`validation-Android.txt`；编译报告：`Build/StudyQueueValidation/Player-StandaloneWindows64/validation.txt`、`Player-Android/validation.txt`。
- 本轮未生成、安装 APK/EXE，未做真实头显或网络联机测试。现有安装包需在后续重新构建资源与程序后才会包含新版提示图。


## 2026-11-05：扫描入篮后自动推进与 Quest 单目标大图

研究版本：**商品位置稳定性与自然取物中的视觉搜索和眼头手协同**。

- 完成判据改为：当前目标商品先在收银机扫码，再进入购物篮触发区；不要求受试者额外触碰结算按钮。该事件不代表检测到了松手或稳定放置，分析时间应解释为服务器确认扫描入篮的时刻。
- 服务端在一次 SyncList OP_SET 中将当前项置为 `Completed|Archived`，PC 保留八项并打勾，Quest 按 S1 对应轮次顺序立即选择下一项。第八项完成后保留“本轮完成”卡片，不循环；下一轮仍由 PC Load/Restart 触发并回到该轮首项。
- 对旧轮 token、后续目标提前入篮、已完成商品重复入篮、完成后离篮扣减继续拒绝，避免重复计数或误推进。购物篮先登记本地引用再发送进度，兼容即时确认后的引用清理；实物不因自动完成被销毁。
- `TargetAcquired` 与 `TargetSettled` 现在来自同一次服务器确认；记录原因明确包含 `scanned_basket_entry_auto`，不应再将两者时间差解释为受试者按结算按钮的时间。`TargetCueAvailable` 仍表示服务器队列可用时间，不等同于实际看到左手菜单的时间；最后一项写入 `TrialEnded`。旧事件结构与场景布局记录格式保持兼容。
- Catalog 从 5 升至 6、Protocol 仍为 4。自动推进由 PC 服务器实现，PC 与 Quest 必须配套更新；混用旧两步结算版本会在布局握手时被拒绝。
- Quest 单卡使用原菜单 viewport（约 370.636×683.08），四周留 8，卡片约 354.636×667.08；商品区域左右留 8、底部留状态区 33+4、顶部留 50 保护勾选，保持完整比例。PC 四行两列不变。回到原场景/旧多项清单时恢复原有网格尺寸，不改变左手唤起、菜单位置或相机设置。
- 回归入口 `Codex.Editor.CodexShoppingCueValidation.RunAndCompile` 包含资源、卡片几何、S1 四轮自动推进及原生 Player 编译；本轮结果见 `Build/StudyCheckoutFix-20261105/`。

本轮验证结果：

- Unity 2022.3.62f3 的 Windows 与 Android 原生 Player 脚本编译均通过，包含 Mirror Weaver；两次编译批处理退出码均为 0。
- 两平台分别通过四轮共 32 项 S1 顺序及自动推进检查。每件有效入篮只有一次实际 SyncList OP_SET，回调中可读取下一目标；错误商品、超前商品、重复进度、已完成商品离篮、旧轮 token 和迟到手动结算均不能误推进。第八件不循环，重启后回到首项。
- 两平台的 20 个商品图片资源及 PC 卡片几何检查通过；Android 额外通过实际 Quest viewport 的单卡扩大、状态区/勾选区避让、恢复多项清单与再次放大检查。隔离预览覆盖瓶装与横包装商品，保持完整比例；预览仅验证卡片几何和图片，不代表真实头显截图或运行时中文字体验证。
- 验证报告与日志归档于 `Build/StudyCheckoutFix-20261105/`。未做真实头显操作或 PC–Quest 网络传输实测。本次修改不包含新版 EXE/APK 的生成和安装；PC 与 Quest 需配套重新构建后再测试。

## 2026-11-05：错误商品结算、逐项结果 CSV 与 Avatar 默认状态

- V4 正确商品仍在扫码并进入购物篮时自动完成当前任务；PC 清单保留该项并显示原有勾选，Quest 按轮次队列自动切换下一张单项提示。
- V4 错误商品不再在入篮时被静默拒绝。它会保留在购物篮中，直到受试者触发原收银台结算区域；服务端随后把当前任务一次性标记为 `Failed|Archived`，PC 对应卡片在状态区显示红色 `X`，Quest 从同一个权威 SyncList 更新中切换到下一项。错误商品不可能完成后再撤销、重复推进或跨轮生效。
- 正式点击 `Start Recording` 后，和位姿 CSV 同目录新增 `StudyTaskEvents_*.csv`。每行记录一次任务结果及 `timePcMs/timestamp/sessionId/roundIndex/startConfig/group/layoutId/taskSequence/taskId/expectedTargetScope/actualProductId/success/result/reason`。未开始正式录制时不创建任务结果行；已有 `ProductMovement_*.csv` 和 `ProductLayoutEvents_*.jsonl` 的格式保持不变。
- 结算事件由 PC/服务器唯一写入，分析端可按 `sessionId + roundIndex + taskSequence` 与连续眼动、头部、手部和商品运动数据连接；失败行保留实际误取商品 ID，便于区分目标搜索失败与后续操作失败。
- PC 与 Quest Avatar 默认在进入场景、切换布局和首次 Quest 状态同步前关闭渲染；不改变动捕、骨骼、校准或交互数据流，操作人员仍可通过原有面板显式打开。

本轮验证补充：

- `CodexStudyQueueValidation` 新增错误商品结算状态机检查：同一 SyncList OP_SET 同时设置 `Failed|Archived`，保留 8 项 PC 清单，Quest 当前目标只前进一项，重复失败和正确商品伪失败均拒绝。
- `CodexShoppingRecordingValidation` 新增任务结算 CSV 的创建、字段和落盘检查；CSV 只在正式录制会话中产生，Stop 会等待写入队列排空后再关闭文件。
- 尚未重新生成 EXE/APK 或连接真实 Quest 做手部结算实测；本次改动完成后需要 PC/Quest 配套重编译，不能混用自动推进旧版本。

## 2026-11-06：每项仅尝试一次，错误商品入篮自动失败并推进

研究版本：**商品位置稳定性与自然取物中的视觉搜索和眼头手协同**。

- 修复上一版成功/失败触发条件不一致：现在两者均以“商品已在收银机扫码并进入购物篮触发区”为一次尝试，不再要求错误商品额外点击结算。仅拿起、尚未扫码入篮，不判定结果。该时刻不代表物理松手或稳定放置。
- 当前提示“太平”时误取其他商品：服务端将“太平”这一行设为 `Failed|Archived`、进度 0，PC 原位置显示红色 X；Quest 切到队列下一项。正确时为 `Completed|Archived`、进度 1、PC 打勾。误取某个后续目标不提前完成其对应任务。
- 每轮八个任务各结算一次，失败不重试、不重新加入队列；第八项结束后保持“本轮完成”，只由 PC 显式 Load / Restart 开始新轮。四轮 S1 顺序与商品定义不变。
- 扫码时捕获 round token 和当前 taskId，入篮时原样提交。客户端在等待确认时禁止重复尝试；客户端和服务端均保留每轮已提交商品实例 ID，避免同一商品重复触发或重新扫码误判为下一项失败。旧轮次/旧任务消息拒绝；轮次切换后清空去重。研究模式下额外点击结算、商品离篮不推进或撤销任务。
- CSV 仍只在 Start Recording 后写入，列结构不变；失败 reason 为 `wrong_product_scanned_basket_entry_auto;single_attempt;sequence=...`，同时保留实际误取实例 ID、对应目标、group/start/round。成功 `TargetAcquired` JSONL 同样使用实际实例 ID。应在第一件商品入篮前启动录制；录制前已结算的任务不会补写成正式数据。
- Catalog 由 6 升至 7，布局握手拒绝仍需手动结算失败任务的旧端。新增 Mirror Command，PC 和 Quest 需配套更新；旧 EXE 不能与本 APK 混用。布局/物理/抓取/相机与双目渲染代码未改。
- `CodexStudyQueueValidation` 覆盖四轮各四次成功/四次失败，验证每次仅一次实际 SyncList OP_SET、PC八行状态、下一目标、实际SKU字段、重复/迟到/旧轮次拒绝、八项后不循环以及显式重启。源码路由回归与编译/部署证据保存在 `Build/StudySingleAttempt-20261106/`。

验证结果：Windows 与 Android 原生 Player 脚本编译（含 Mirror Weaver）均通过；两平台的四轮队列回归均通过。`Tools/StudyBasketAttemptSmoke` 直接编译生产 `ShoppingBasket.cs` / `CashRegister.cs` 的 Quest 分支，9组源码路由检查通过，覆盖错误/正确自动提交、扫描上下文、同步确认清理、重复/pending拒绝、离篮及旧五项计数。该轻量检查替代了 Unity 环境与 TaskSystem 协作者，不冒充实际网络或头显行为。CSV创建/成功失败字段/停止录制刷新检查通过；完整双端手部操作仍需佩戴测试。
