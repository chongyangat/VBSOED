# PC 端系统眼动校准

## 使用

PC 采集主界面右下方新增 **系统眼动校准** 按钮，位于原有视觉模拟入口上方。它打开 Quest Pro 自带的眼动校准页面；页面内的 **Start 校准** 由 PC 操作员单独触发，不运行 F10 的 13 点准确度评估。

按钮右侧的 **展开 / 收起** 独立控制状态区。收起后仅保留一行入口，释放上方画面；校准进行中、自动返回中或返回失败时也可以收起，后台流程及任务保护保持有效。再次展开可查看状态或使用“检查状态 / 重试返回”，展开本身不会启动校准。

1. 用 USB 连接一台 Quest Pro，保持头显唤醒；首次连接须在头显内允许 USB 调试。
2. 结束正式录制、头动标定、13 点评估、视觉模拟和 Quest 上的空间预校准。
3. 在 Quest 中打开本轮使用的 VBSOED 实验应用并保持在前台。PC 将记录这个实际运行的应用版本；没有明确的前台实验应用时，不会启动校准。
4. 在 PC 点击 **系统眼动校准**。如果 Quest 上已经有本轮校准页，PC 会接续该页面，不重复打开或重置进度；停在 Start 时，展开状态区并点击 **Start 校准**。新打开或已接续的 Start 页面都会先确认 Start 卡片，再向 Quest VR 输入显示屏发送一次定向触摸；只有触摸失败且再次观察到 Start 卡片时，才尝试一次同一显示屏上的 `KEYCODE_DPAD_CENTER`。如果无法读取 Start 卡片，PC 不会盲目点击后续步骤。
5. 受试者保持佩戴并按系统提示完成校准。PC 会持续检查校准页面；当 UI 自动化树同时暴露完成提示（例如 `Calibration is complete`）和唯一启用的 Guidebook `Done`/确认控件时，PC 自动定向点击并最多重试 3 次，随后观察页面退出。中间步骤的普通 Done/Continue 不带完成提示时不会被点击；页面状态不可读或存在多个候选时，PC 保持等待并提示人工确认，不会猜测坐标推进流程。
6. PC 连续两次确认页面退出后，自动返回刚才的实验应用；确认实验应用已回到前台后才恢复允许启动采集任务。待采集连接恢复，可继续实验或按 F10 评估准确度。
6. 返回失败时，PC 保持任务保护状态并显示原因。处理连接或头显前台状态后点击 **重试返回**。若原实验进程已结束，请在头显手动重新打开同一实验版本，再点击重试；PC 会提示检查重建后的实验状态。

按钮不自动判断校准质量，也不将 Android 的 `Status: ok` 或 ADB 输入命令成功当成校准成功。PC Start 会在输入后读取一次 Activity 视图状态；只有仍观察到 Start 卡片时才发送一次定向 DPAD 回退，若 Start 卡片消失则提示已观察到页面前进。完成确认使用可访问树中唯一、启用且可点击的退出确认节点，或带完成提示的 Guidebook Done/Confirm/Continue 控件；中间页面的普通按钮不会被点击。自动返回以校准页面退出为触发条件；确认原实验 Activity 已回到前台后，如果 Quest 的 `vrshell/.FocusPlaceholderActivity` 仍处于前台，PC 会先读取 `dumpsys input` 识别动态的 1280×800 `AndroidPanelLayer-com.oculus.systemux-#main` 暂停面板。该面板是 Meta 私有、不可聚焦的 XR 虚拟显示屏，普通 `adb shell input` 即使命令返回成功也不会触发 Resume；因此 PC 不再发送默认屏幕中心的伪点击，而是保持任务保护并提示受试者在头显点击 Resume，再在 PC 点击“重试返回”。取消并退出校准也会返回实验应用。它不读取或修改系统校准参数，不自动开始或恢复录制。

## 连接与部署

只需重新构建/更新 Windows PC 采集端，系统校准的执行使用 Quest 上已有的系统程序；本功能不要求重装 Quest APK。既有构建产物不会因修改源码而自动更新。

PC 需要可用的 `adb.exe`。程序会寻找应用目录及其 `platform-tools`、项目自带的 `Tools/scrcpy/scrcpy-win64-v4.1`、Android SDK 环境变量、当前用户 Android SDK，以及 PATH。也可在启动 PC 应用前设置 `MOSAIC_ADB_PATH` 为 adb.exe 的绝对路径。若把 Platform-Tools 随 PC 程序部署，请保留其配套 DLL；不要只复制 adb.exe。

未授权、离线、没有 Quest Pro、连接多个 Quest Pro 或 ADB 启动失败时，按钮旁显示原因。不会随意选择多台头显中的一台，不执行 root，也不安装 APK。

启动入口：

```text
adb -s <识别出的唯一 Quest Pro> shell am start -W -n com.oculus.guidebook/.CalibrationNuxActivity --es uri /calibration_nux/EYE
```

该非公开系统入口已在本次 Quest Pro 真机验证：Android 12、构建增量号 `50658080129300330`、guidebook `93.0.0.39.218`；普通 `uid=2000(shell)` 成功启动，佩戴者完成校准并确认成功。固件更新后须复测。无线 ADB 未纳入本次验证。

返回时使用校准前捕获的完整 Activity component，而非固定包名或任意已安装的实验版本：

```text
adb -s <同一 Quest Pro> shell am start -W -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -n <原实验 Activity> -f 0x10000000
```

仅在原 Activity/task 和进程仍存在、校准已退出、前台是原应用或已知系统主页/Shell 时发送返回请求。项目的 UnityPlayerActivity 使用 `singleTask`，此处只设置 `NEW_TASK`，不请求清空任务或强制停止进程；原实例丢失时不主动冷启动。若用户已手动回到同一个应用，则只读确认前台状态，不重复发送启动命令；若实例已重建，明确提示检查实验状态。

## 与现有模块的关系

- 独立动态面板挂载在 `ManagerMainForm.OnOpen`，未编辑 prefab、场景、字体或 XR 设置。新入口避让原有头动、13 点评估和视觉模拟展开窗口。
- 正式录制/手部文件收尾、头动标定、13 点评估、视觉模拟运行或等待确认时拒绝启动系统校准；不自动停止这些任务。
- 系统校准启动、等待界面退出、返回实验应用和返回失败等待处理期间，拒绝开始新的录制、头动任务、13 点评估和视觉模拟。保留原任务的停止/取消路径。启动拒绝发生在分配实验目录之前。
- 所有进程调用异步运行、有超时，取消只清理自己启动的 ADB 客户端进程；不执行 `adb kill-server`，不杀 Quest 系统校准进程。
- 关闭 PC 控制面板不会终止头显校准，也不会提前解除互斥。独立 Manager 保留等待状态，连续两次明确查询到界面不再显示后开始返回，实际确认原实验应用处于可见前台后才解除。查询失败/断连维持“待确认”，重新连接后继续检查；可点击“检查状态”立即重查。
- 返回请求只发送一次，并进行有界前台确认。返回失败后停止自动尝试，由“重试返回”先重新检查校准页面状态再恢复；不会循环抢占其他前台应用，也不会自动继续实验任务。
- 本次未改 Mirror 协议、Quest 数据采集、时间同步、坐标转换、眼动算法或已有数据文件。

**空间预校准边界：**现有 Quest 远程状态未上报 `MocapQuestPreCalibrationProtocol.State`，PC 无法据此自动判定该本地协议是否活动。使用本按钮前须先结束该协议；不能把 PC 本地对象或已存在的标定文件当作远端状态。本次没有为此更改旧协议或替用户取消空间预校准。

## 验证

初版按钮验证：ADB 后端 133 项检查、头动 Manager 17 项、13 点 Manager 25 项、视觉模拟 Manager 51 项、独立 Unity UI 56 项全部通过，Desktop/Android 源码及桥接编译无错误。

两段式 Start/确认及已有页面接续验证：ADB 后端 763 项检查、.NET Standard 2.1 兼容性编译无警告或错误。测试覆盖 PC Start 与页面启动分离、已有 Start/进行中页面接续、暂停状态返回目标、历史或状态字段不完整的校准 Activity、拒绝后台或多页面、VR 显示屏解析、Start 卡片前置确认、输入后状态观察、失败后的定向 DPAD 回退，以及完成页 Done 控件解析和重试。状态不完整时先用当前 top Activity 证据区分活动页面与历史记录，不把未知状态当作校准已退出。Unity 编辑器检测到脚本变更并完成 Tundra 编译；保留编译器报告的既有未使用字段等警告。完成页的真实佩戴往返仍需在目标 Quest 固件上复测；修改后需要重新构建并重启 PC 采集端。

- `Tools/QuestSystemEyeCalibrationSmoke`：使用准确生产 ADB 源码，覆盖设备识别、多机/授权拒绝、启动错误、页面状态解析、进程输出、超时、取消及参数转义；新增前台目标捕获、多实验版本、返回参数、任务身份、其他应用前台、实例丢失/手动重建、返回过渡状态及成功前台确认。默认运行不操作设备；显式 `--roundtrip` 留作后续真机验证。
- 现有头动、13 点、视觉模拟 Manager smoke 增加互斥回归，验证拒绝时没有新增目录/启动命令，且停止/取消仍可用。
- `Tools/LegacyEyeCaptureCompile/Compile.ps1 -Profile Both` 与 `Tools/EyeMotionCalibrationCompile/VerifyBridges.ps1`：使用 Unity 2022.3.62f3 的真实缓存引用，编译 Desktop/Android Runtime、GameLogic 与 Assembly-CSharp，不覆盖工程 Library。
- 独立 Unity 原生 UI 验证使用准确生产 panel/manager/ADB/gate 与复制的项目字体，设备执行注入替身；验证按钮、等待和关闭生命周期、返回期间保持互斥、失败后显式重试、成功释放与状态提示、1080p/720p 布局。它不是整个实验 prefab 或 Quest 数据流端到端验证。

初版按钮的截图、测试结果和设备验证记录保存在交接工作区 `artifacts/system_eye_calibration_button_20260914`；自动返回增量记录在 `artifacts/system_eye_calibration_return_20260914`；首次真机原始证据在 `artifacts/quest_eye_calibration_remote_20260914`。
