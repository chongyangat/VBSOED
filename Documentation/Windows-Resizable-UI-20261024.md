# Windows 管理端窗口与界面适配（2026-10-24）

## 原因与变更

Windows Player 的 `resizableWindow` 原为 `0`，导致窗口无法通过标准标题栏最大化，
也不能拖动边缘调整大小。本次开启该选项，继续使用 Windowed 模式和 1920×1080
默认窗口尺寸。

PC 管理端实际初始化入口 `MainLogicSystem.OnInit` 从 `GameModule.UI.UIRoot`
取得根 CanvasScaler，在 `MANAGER_SERVER` 条件下设置：

- `ScaleWithScreenSize`；
- 参考区域 `1920×1080`；
- `ScreenMatchMode.Expand`。

界面按完整参考区域等比例适配窗口。与原先按宽度缩放相比，较宽而较矮的窗口不会
因缩放参考区域而裁掉底部；不同宽高比可能产生额外空间。底部管理工具栏仍使用已有
父容器尺寸计算位置。缩小窗口会同时缩小文字和按钮，并不保证任意小窗口均可清晰操作。
用户可通过标题栏最大化/还原或拖动边缘调整窗口；未增加每帧强制分辨率设置。

缩放配置仅编译到 PC 管理端，未修改 Quest 相机、渲染、手腕菜单、商品物理、布局或
实验同步协议。本次也未重新安装 Quest APK。

## 构建与验证

在原项目目录使用 Unity 2022.3.62f3 构建 Windows x64 IL2CPP + HybridCLR。
HybridCLR 准备和 Windows Player 构建均返回 0，最终资源版本 `2026-10-24-7`。

- 从最终 `globalgamemanagers` 读取确认 `resizableWindow=true`、Windowed 模式
  （值 3）、默认 1920×1080。
- 从最终资源包提取 GameLogic，检查 `MainLogicSystem.OnInit` 中的 CanvasScaler
  设置，以及 GameApp 注册并调用该系统的初始化链路。
- 使用最终 EXE，以窗口模式 1600×800 的启动参数运行。日志出现
  `PC UI: fit 1920x1080 reference area with CanvasScaler Expand.`，随后完成
  `RoomOnline` 初始化；未出现找不到 CanvasScaler 的警告。
- 727 份资源、10 份 DLL（含 7 份 AOT）、九轮布局清单和 15 种图标验证通过。
- 最终 EXE 内的原生 ADB 自检七项通过；本次未调用启动 Quest 的诊断开关。

运行日志中仍有本机缺少 OpenXR 运行时和 Nokov 服务未连接（错误 15）的环境提示，
本次未将它们判作窗口修复已解决的问题，也未进行动捕或头显端到端测试。

Windows 桌面自动化工具初始化失败，因此未实际点击最大化/还原、拖动窗口或对
进入实验后的 Shopping List 做可视化验证。上述结果分别证明成品设置和真实启动
路径，不能替代这些界面操作的实测。

构建及验证报告保存在：
`Build/Windows/Deploy-20261024-000022-ResizableFinal/`。
主要报告为 `resizable-player-verification.json`、`resizable-ui-il-verification.json`、
`window-startup-verification.json`、`nine-round-windows-verification.json` 和
`il2cpp-adb-self-test.json`。

构建后恢复工具自动改写的项目配置，保留构建前已有的用户修改；临时构建脚本已移除。
便携包包含完整程序目录、ADB、镜像工具、所需本地运行库、版本说明和校验清单。
分发时解压整个压缩包，不能仅复制或替换 EXE。
