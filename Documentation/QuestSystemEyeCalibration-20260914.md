# PC 端系统眼动校准

## 使用

PC 采集主界面右下方新增 **系统眼动校准** 按钮，位于原有视觉模拟入口上方。它直接打开 Quest Pro 自带的眼动校准，不运行 F10 的 13 点准确度评估。

1. 用 USB 连接一台 Quest Pro，保持头显唤醒；首次连接须在头显内允许 USB 调试。
2. 结束正式录制、头动标定、13 点评估、视觉模拟和 Quest 上的空间预校准。
3. 在 PC 点击 **系统眼动校准**。受试者保持佩戴，按系统提示完成校准，无需摘下头显或翻找设置菜单。
4. 以头显内的结果判断是否校准成功，并退出该校准界面。PC 检测到界面退出后恢复允许启动采集任务；回到 Quest 采集应用后可继续实验或按 F10 评估准确度。

按钮不自动判断校准质量，也不将 Android 的 `Status: ok` 当成校准成功。当前实现不自动拉回实验应用，不读取或修改系统校准参数。

## 连接与部署

只需重新构建/更新 Windows PC 采集端，系统校准的执行使用 Quest 上已有的系统程序；本功能不要求重装 Quest APK。既有构建产物不会因修改源码而自动更新。

PC 需要可用的 `adb.exe`。程序会寻找应用目录及其 `platform-tools`、项目自带的 `Tools/scrcpy/scrcpy-win64-v4.1`、Android SDK 环境变量、当前用户 Android SDK，以及 PATH。也可在启动 PC 应用前设置 `MOSAIC_ADB_PATH` 为 adb.exe 的绝对路径。若把 Platform-Tools 随 PC 程序部署，请保留其配套 DLL；不要只复制 adb.exe。

未授权、离线、没有 Quest Pro、连接多个 Quest Pro 或 ADB 启动失败时，按钮旁显示原因。不会随意选择多台头显中的一台，不执行 root，也不安装 APK。

启动入口：

```text
adb -s <识别出的唯一 Quest Pro> shell am start -W -n com.oculus.guidebook/.CalibrationNuxActivity --es uri /calibration_nux/EYE
```

该非公开系统入口已在本次 Quest Pro 真机验证：Android 12、构建增量号 `50658080129300330`、guidebook `93.0.0.39.218`；普通 `uid=2000(shell)` 成功启动，佩戴者完成校准并确认成功。固件更新后须复测。无线 ADB 未纳入本次验证。

## 与现有模块的关系

- 独立动态面板挂载在 `ManagerMainForm.OnOpen`，未编辑 prefab、场景、字体或 XR 设置。新入口避让原有头动、13 点评估和视觉模拟展开窗口。
- 正式录制/手部文件收尾、头动标定、13 点评估、视觉模拟运行或等待确认时拒绝启动系统校准；不自动停止这些任务。
- 系统校准启动请求和等待界面退出期间，拒绝开始新的录制、头动任务、13 点评估和视觉模拟。保留原任务的停止/取消路径。启动拒绝发生在分配实验目录之前。
- 所有进程调用异步运行、有超时，取消只清理自己启动的 ADB 客户端进程；不执行 `adb kill-server`，不杀 Quest 系统校准进程。
- 关闭 PC 控制面板不会终止头显校准，也不会提前解除互斥。独立 Manager 保留等待状态，连续两次明确查询到界面不再显示后才解除。查询失败/断连维持“待确认”，重新连接后继续检查；可点击“检查状态”立即重查。
- 本次未改 Mirror 协议、Quest 数据采集、时间同步、坐标转换、眼动算法或已有数据文件。

**空间预校准边界：**现有 Quest 远程状态未上报 `MocapQuestPreCalibrationProtocol.State`，PC 无法据此自动判定该本地协议是否活动。使用本按钮前须先结束该协议；不能把 PC 本地对象或已存在的标定文件当作远端状态。本次没有为此更改旧协议或替用户取消空间预校准。

## 验证

本次结果：ADB 后端 133 项检查、头动 Manager 17 项、13 点 Manager 25 项、视觉模拟 Manager 51 项、独立 Unity UI 56 项全部通过。Desktop/Android 的源码及桥接编译无错误，保留编译器报告的既有未使用字段等警告。未构建新的完整 PC 安装包，未重复触发第二轮人体校准；真实启动命令的依据为本对话上一轮成功真机校准，新增后端另做了真机只读状态查询。

- `Tools/QuestSystemEyeCalibrationSmoke`：使用准确生产 ADB 源码，覆盖设备识别、多机/授权拒绝、启动错误、页面状态解析、进程输出、超时、取消及参数转义。
- 现有头动、13 点、视觉模拟 Manager smoke 增加互斥回归，验证拒绝时没有新增目录/启动命令，且停止/取消仍可用。
- `Tools/LegacyEyeCaptureCompile/Compile.ps1 -Profile Both` 与 `Tools/EyeMotionCalibrationCompile/VerifyBridges.ps1`：使用 Unity 2022.3.62f3 的真实缓存引用，编译 Desktop/Android Runtime、GameLogic 与 Assembly-CSharp，不覆盖工程 Library。
- 独立 Unity 原生 UI 验证使用准确生产 panel/manager/ADB/gate 与复制的项目字体，设备执行注入替身；验证按钮、等待和关闭生命周期、1080p/720p 布局。它不是整个实验 prefab 或 Quest 数据流端到端验证。

本次详细截图、测试结果和设备验证记录保存在交接工作区 `artifacts/system_eye_calibration_button_20260914`；首次真机原始证据在 `artifacts/quest_eye_calibration_remote_20260914`。
