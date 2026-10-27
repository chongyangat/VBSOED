# PC 管理端显示、录制及 Quest 视觉模拟修复（2026-10-27）

## 报告与证据范围

用户在另一台电脑的 EXE 中报告：场景图像遮挡 Shopping List、PC 提示视觉模拟已应用但 Quest 无效果、勾选 Performance 后录制计时与按钮不变，以及新购物图片偏色。本机没有该电脑当次 Player.log，不能把下面识别出的录制失败路径断言为远端唯一原因。

在原项目目录修改；保留此前九轮固定布局、每轮五类各一件、自由取物顺序及按轮切换方案。本次未改变商品碰撞、刚体、拾取、布局算法、记录字段和分析端读取协议。

## 修改

### PC 界面

- 第一人称观察 RawImage 曾放在 ManagerMainForm 内靠前的 sibling。Shopping List 与 Config 是异步加载的独立窗体，窗体加载顺序不同会使不透明观察画面覆盖它们。现在观察画面使用单独 Canvas，排序低于实际生效的操作 UI Canvas，并禁止 raycast；移除会覆盖所有 uGUI 的 IMGUI 全图后备绘制。
- CanvasScaler Expand 虽可适配窗口，但原背景开口拉伸、固定偏移的购物清单等窗体不随之移动，导致非 16:9 下错位。现在所有 UIGroupHelperBase 使用共同的 1920×1080 居中参考区域，整体等比例缩放，额外空间只在四周留边。中心仍透明，保留普通场景相机和 F8 观察图像。
- 晚创建的 UI 分组在其 Start 后校正一次，不增加逐帧层级扫描。此修改仅用于 PC。

### Quest 视觉模拟

- 对此前实际 APK 的内容检查确认 Android OpenXR 使用 SinglePassInstanced（值 1），当前视觉模拟渲染实现只支持 MultiPass 的独立双眼 Tex2D 目标，会跳过不支持的数组目标。Renderer Feature、Shader 和引用资源本身存在。历史 a45668c4 已使用相同的 SinglePassInstanced 设置，不能归因于本次窗口改动。
- Quest 构建入口在受控构建范围内使用 MultiPass（值 0），在预处理末尾及场景处理再次验证；结束后恢复编辑器原设置。没有重新实现单通道立体 Shader，也未修改相机姿态或双眼投影。
- Quest 对不支持的渲染模式明确拒绝非 Normal 效果。PC 显示区分“已接收配置”和“正在实际渲染”，并保留逐眼回报。不能再把仅收到配置当作头显已出现效果。
- 需要更新 Quest APK；仅替换 PC EXE 不会改变旧 APK 的渲染目标。
- MultiPass 相比 SinglePassInstanced 可能增加渲染开销。代码和构建检查不能证明实际帧率、双眼一致性或遮罩效果，需在 Quest Pro 复测。

### 正式录制与 Performance

- Record 回调在可选面板初始化前绑定；各可选面板异常分别隔离并报告，避免一次面板初始化失败使录制按钮未注册。
- Performance 为附加诊断流，初始化失败时清理其局部状态并提示，核心实验流继续。其 CSV 随会话创建，不再等待时钟同步 Ready；原 `syncValid/syncState` 等列继续标记未同步数据，不把它们当作有效跨设备延迟。
- 启动确认检查实际眼动、商品、Quest 位姿、手部 writer 状态，以及方案文件和布局事件文件。必要流未打开时逐项关闭其他流、回退按钮并显示错误，日志记录完整异常。
- 只有必要文件确认就绪后才启动计时，采用实际经过时间。无效路径、布局未准备好、校准占用、前次手部流未关闭等原因显示在录制区域。停止/关闭页面也会清理会话；Performance 选项在会话期间锁定。

### 购物图片

- 原离线预览读取线性颜色后直接写 PNG，导入为 sRGB 时再次解码，造成偏暗/偏色。根据实际 RenderTexture 的颜色空间，只对 RGB 执行一次线性到 sRGB 编码，透明度保持不变；仅离线导出使用 HDR 预览精度。
- 从实际商品模型/纹理重导出 11 张新增图片，保留原来正常的百醇原味、红牛、黄色乐事和草莓 Q 蒂四张图片。15 张图片的 GUID 保持不变，清单引用和显示尺寸不变。
- 四组已知颜色经真实预览、PNG 编码解码检查，每通道误差不超过 3/255，透明背景保留。此修改不改变运行时场景光照或商品材质。

## 验证

- Unity 2022.3.62f3，原项目运行集成检查，`pc-ui-validation-7.log` 退出码 0、`ALL CHECKS PASSED`。
- 实际窗体 prefab、项目 UI 分组 helper：1920×1080、1600×800、1280×1024，分别测试两种加载顺序，检查 Shopping List/Config、观察图像和普通 3P 场景开口，并输出 PNG。
- 五种 Canvas 尺寸的底部菜单显示与原生 raycast、评估 Start、视觉模拟输入、F10、头眼和系统校准控件检查通过。
- 实际 `OnOpen → Toggle → SchemeSys → writer` 集成检查：Performance 不可用、可选面板异常、必要文件创建、真实时间计时、停止刷盘、未同步诊断标志、无效路径、启动失败回滚重试、眼动 writer 缺失拒绝启动。测试未启动 Mirror 网络，输出明确标注 `SYNTHETIC-NOT-HUMAN`。
- 九轮布局/清单顺序记录、Stop 刷盘、Restart 接续当前状态、较早开始录制等待清单就绪等检查通过。数据格式未改动。
- 图标颜色往返检查及 15 图标的 GUID/四张原图未变检查通过。

### Android 成品

HybridCLR 准备退出码 0。Unity 的 C#、Shader、IL2CPP 原生编译完成，第一次 Gradle 最终包装因中文资源路径的 `malformed input` 失败（保留退出码 1 与日志）；使用同一生成工程、显式 UTF-8 的 Gradle `assembleRelease` 重试，54 秒完成、退出码 0。没有跳过 lint 或改写失败记录。

最终 APK 为 `Build/Android/VBSOED-Quest-Pro.apk`，978,915,391 字节，资源版本 `2026-10-27-965`。SHA-256：`12e8f6c92830b07fd671f1c76f5d7ebb47d0ed32063ce6ebf06ba7184af3f9c6`。

直接解析 APK 验证：OpenXR MultiPass（0）、活动视觉模拟 Renderer Feature、Performant Renderer 引用、遮罩 Shader 均存在；727 份打包资源与生成资源逐项一致，九轮清单、15 图标、热更 DLL/AOT 内容验证通过，APK v2 签名有效。旧 APK 已备份到本次 Android 部署目录，未安装到远端设备。

### Windows 成品与运行

Windows x64 IL2CPP + HybridCLR 的准备与 Player 构建均退出 0，资源版本 `2026-10-27-992`。最终文件审计通过：727 份资源、10 份 DLL（含 7 份 AOT）、九轮清单、15 图标；从最终热更 DLL 检查录制绑定/就绪/回滚、真实渲染回报和居中布局调用链；实际 Player 设置仍为可调整大小、Windowed、默认 1920×1080。

使用最终 EXE 运行原生 ADB 自检，七项通过。以 1600×800 参数实际启动，日志确认新布局初始化及 RoomOnline 完成。通过 Windows 界面工具实际点击标题栏最大化和还原，完整界面等比适配。边框拖动未确认成功，不将它计入实测通过项；不同宽高比的场景菜单覆盖由前述 Unity prefab 渲染/点击检查覆盖。

随后完成一次无其他管理端占用端口的可见启动，RoomOnline 正常初始化；未进入需 Quest 就绪的完整实验。运行环境仍有本机无 OpenXR 运行时、无 Nokov 流（错误 15）提示，不将其计为本次已解决的硬件问题。

构建后校验并恢复 131 份原有项目配置/资产快照，保留本次工作前已有的本地字体、XR 和包元数据修改；清理临时构建入口及图片 meta 的纯空白改动。发行包包含本地运行库、ADB、镜像工具、使用说明与 SHA-256 清单，需解压并使用整个目录。

完整证据目录：`Build/Windows/Deploy-20261027-PCRepairs` 和 `Build/Android/Deploy-20261027-PCRepairs`。主要报告为 `nine-round-windows-verification.json`、`resizable-player-verification.json`、`il2cpp-adb-self-test.json`、`window-startup-verification.json`、`gui-window-verification.json`、`apk-resource-verification.json` 和 `Build/VisionSimulation/20261027/quest-apk-after.json`。原生界面测试中曾短暂重叠启动两个本任务实例导致端口占用；该日志单独保留，关闭后单实例重测通过，未将该测试操作造成的冲突归因于产品修改。

## 目标电脑短测

更新完整 PC 发行目录和配套 Quest APK。进入场景后检查 Shopping List、窗口最大化/还原和底部菜单；应用中央/周边模拟，核对 PC 的实际渲染回报与头显画面。选择可写目录，勾选 Performance，开始后确认计时增加，再切换两轮并停止。保留整批目录，供分析端连续读取布局、清单、轨迹和事件。如有失败，保存当次 PC Player.log 和 Quest 日志，界面中的具体原因可帮助定位。

本次未连接远端 Quest、未进行真人采集或动捕设备测试，不能将本机合成检查称为端到端实验实测。
