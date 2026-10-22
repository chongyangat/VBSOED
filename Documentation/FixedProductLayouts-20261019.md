# 固定商品布局第一版（2026-10-19）

> 历史实现记录：S/M/H 模块已于 2026-10-22 移除。当前使用 A1/A2、B1/B2、C1/C2，操作见 [研究材料与手动换轮](ResearchProductLayouts-20261021.md)。以下旧界面和生成规则不适用于当前版本，保留供审计历史记录。

## 基线与范围

在原项目目录 `VBSOED` 修改。起点 `70b9e570` 的已提交文件树与 `a45668c4b908eab33520e6c81234ba6d55e0da2b` 一致；本次没有创建另一份工程或重写已有 Git 历史。

固定布局仅适用于 `Assets/AssetRaw/Scenes/Supermarket/SupermarketForZBLib2.unity` 的原始 206 件商品、4 个货架 × 5 层。原商品 prefab、Collider、Rigidbody、抓取组件、ProductDisplayPhysics、XR 相机/双目投影、渲染和亮度设置均不属于本次修改。开始任务前已有的字体/XR/包元文件修改单独保留，不纳入提交。

## 操作

PC 进入超市场景后，在 **Config** 面板的亮度滑条下方显示 **Fixed Layout** 子面板：

1. 点选 **S / M / H** 与 **1 / 2 / 3**。
2. 点 **Load S1** 等按钮加载对应条件；每次加载同一编号都回到同一布局，不受上次排列或商品当前位置影响。
3. 点 **Restore Original** 还原首次进入场景的商品位置和朝向。
4. 等状态显示 `applied and verified on PC + Quest` 后开展该条件。未连接 Quest 时允许 PC 预览，并明确显示 `PC only`。

Config 和 Fixed Layout 分别点击各自标题展开/收起，不依赖鼠标悬停，不使用键盘输入框。收起 Config 再展开时，保留 Fixed Layout 的选择及折叠状态；仅收起 Fixed Layout 时亮度滑条仍可用，外层高度自动缩小。正在加载时禁止重复请求。须先松开商品；有商品已扫码或已入篮时拒绝换布局，应先完成/重开该次购物任务。该限制避免销毁商品后篮子或收银机保留旧对象引用。未触发加载时，场景继续使用原始摆放。

| 条件 | 商品格之间 | 格子内部 |
| --- | --- | --- |
| S1–S3 | 保留原货架和层 | 每格最多一次安全堆叠组交换 |
| M1–M3 | 四架整体轮换 1 / 2 / 3 架，保留层高 | 每格最多两次安全组交换 |
| H1–H3 | 不同层分别在四架之间轮换 | 每格最多五次安全组交换 |

S/M/H 是第一版的空间排列变化梯度，尚不代表已通过受试者预实验验证的任务难度。第一版保留每件商品原始 Y 和朝向，不跨层交换；不同层的净高不同，后续若要跨层，须单独验证支撑与空间容量。

## 摆放和物理交互

- 初始 X/Z 接近的上下堆叠商品组成一组，共享同一个平移，完整保留组内偏移；不再通过商品组的平均 Y 对齐目标槽位。
- 整格平移使用原场景的真实层板锚点。四架相邻间距约为 0.709 / 0.701 / 0.703 米，并有毫米级深度差，不能用统一 0.7 米代替。
- 格内候选交换只有通过实体碰撞包络、商品格范围、层板边缘支撑检查才会采用。无安全交换时保留对应组，不使用强制摆放兜底。
- 原 prefab 负责正常碰撞与拾取。重生商品沿用首次入场已有的展示锁：未拿起前稳定展示，首次抓取后沿用 Meta SDK 的抓取及释放逻辑。本次没有把商品永久改为无碰撞或运动学刚体。
- 短暂的加载事务只暂停商品的可交互组件，拒绝正在被握持的商品；完成、超时、断线或退出时恢复组件。没有新增每帧商品/物理扫描。

## PC / Quest 同步与故障处理

PC 生成固定布局，Quest 使用 Mirror SpawnMessage 中的真实位置、旋转和缩放。两端不会各自随机计算。

加载过程先在不可见父节点下准备完整替换对象，再向 Quest 请求准备确认。确认后在同一个主线程批次内撤下旧对象并生成新对象，保留旧服务器对象直到提交成功；部分生成失败会尝试恢复旧对象并记录回滚边界。Quest 对商品数量、ID、网络 ID、位置及旋转进行校验，PC 收到确认后才显示两端成功。

准备阶段失败时保留原布局；已经提交但 Quest 校验失败时显示明确错误，不声称两端一致。此时禁止开始新的正式录制，应重新连接并加载成功或重开试验。若之前已经在录制，低频 `LayoutSyncStatus` 事件将失败写入数据，分析端能区分 `pending / verified / pc-only / failed`，不会把同步状态确认当成一次商品位移。

## 分析与旧数据兼容

继续使用原 `ProductMovement` CSV 列，不新增逐帧网络消息。配套 `ProductLayoutEvents` JSONL 仍为 schemaVersion 1；每次有效布局变化保存商品 ID、实际世界位置/朝向、revision、条件 `difficulty / layoutId / layoutVersion / layoutHash`。布局 ID 如 `S1`、`M2`、`H3`、`ORIGINAL`。另用无商品位置的低频状态事件记录 Quest 的确认结果。

分析端工程为同级 `EyeTrackingResearcher`：按事件时间还原实际商品位置，在布局边界断开轨迹，支持加载、还原、倒放和同毫秒多事件；不依赖随机种子重新推演。开始录制前已加载布局时，录制文件以当前实际商品位姿及条件建立基线。

老 CSV 无 sidecar、老 sidecar 缺条件字段、从未触发布局切换，仍可从头到尾播放。缺失同步状态的老数据标为 unknown/legacy，不冒充经过本版 Quest 确认。

## 验证方式与边界

真实数据回归入口和已锁定的九套布局哈希见 `Tools/FixedProductLayoutSmoke/README.md`。测试直接链接生产 C# catalog，读取真实配置、prefab/mesh 和货架几何；不使用另一套模拟排列实现。

Unity 验证入口：`Codex.Editor.CodexFixedProductLayoutValidation.ValidateAndCompileActiveTarget`。分别以 Android 与 Win64 启动原工程，验证真实 Collider 包络、128 个几何依赖和九套布局哈希，再执行 Unity 原生 PlayerBuildInterface 脚本编译。报告位于 `Build/FixedLayouts`。

几何测试、原生脚本编译和分析回放测试不等于 Quest 佩戴实测或帧率测量。本版需在两端同版程序上验收：加载九个条件/还原、堆叠商品抓取释放、握持时拒绝加载、断线提示、连续录制与分析跳转。运行期新增的主要工作发生在点击加载时，会短暂批量重生商品；未声称加载瞬间没有帧时尖峰。

## 本次实际验证结果

- 生产 C# catalog + 真实资产：207,214 项断言全部通过，206 件商品、128 个几何依赖、9 个不同的固定布局。
- Unity 2022.3.62f3 实际导入验证：全部 Collider 包络、128 个文件签名、九个布局哈希及 Original 还原通过；Unity 与 .NET 的九套商品坐标/旋转逐位一致。
- Android 原生 PlayerBuildInterface 编译通过，119 个程序集，Unity 进程退出码 0。报告：`Build/FixedLayouts/PlayerCompile-Android/validation.txt`；日志：`Build/FixedLayouts/unity-android-validation-6.log`。
- Windows 64 位 PC 原生 PlayerBuildInterface 编译通过，118 个程序集。报告：`Build/FixedLayouts/PlayerCompile-StandaloneWindows64/validation.txt`；日志：`Build/FixedLayouts/unity-win64-validation.log`。
- 分析端 Unity 原生编译及 `ReplayCoreTests` 32/32 通过，0 失败/跳过；生产代码直连协议测试 13 组通过。日志及 XML：分析工程 `Logs/FixedLayoutSyncValidation-20261019-200609/`。
- 分析端提交 `cb502b0`（轨迹边界/旧数据兼容）及 `5dda577`（真实 CSV 基线重复处理/Quest 确认状态）。没有推送远端。

验证过程实际修复了 Editor 验证器的类型名歧义、中文资产路径 JSON 转义规范差异，以及 Mono/.NET 对三项 float 求和的 1 ULP 差异。最终采用显式 double 运算后一次转换为 float，原始 Y/旋转保留原值；更新了尚未发布首版的 M/H 固定哈希，全部几何断言和逐位一致性重新通过。没有通过放宽校验掩盖差异。

这里的原生编译是 Unity Editor/Player 脚本编译和后处理验证；本轮未生成或安装新的 APK，也没有声称完成 IL2CPP/Gradle 打包或 Quest 佩戴实测。

## Config 嵌套面板调整

后续将 Lighting 标题改为 Config，保留内部类名/资源路径及亮度调节接口；Fixed Layout 移入 Config 内容容器。两级均改为标题点击即时折叠，避免鼠标移到子控件时外层自动关闭。Config 扩宽至 406，保留原左边缘；内部宽度 382，展开/收起子面板时外层高度随内容变化。真正退出表单才解除监听和关闭子面板，单纯折叠不会重置布局选择。

此 UI 调整已通过基于 Unity 真实缓存引用的 Desktop/Android 双配置脚本编译，各三个程序集共六项均退出码 0，日志 `Build/ConfigPanel/compile.log`；同时检查标题点击范围、嵌套尺寸、事件重复订阅和复用逻辑。没有为本次 UI 调整关闭正在运行的 Unity 编辑器或重新打包 APK；该项检查不等同于运行中的画面验收。
