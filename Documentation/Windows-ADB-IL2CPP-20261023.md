# Windows 编译版 ADB 进程修复（2026-10-23）

## 问题与修复范围

Windows x64 成品使用 Unity 2022.3.62f3 IL2CPP + HybridCLR。该运行库的
`System.Diagnostics.Process.CreateProcess_internal` 和 `ShellExecuteEx_internal`
未实现；旧实现调用 `Process.Start` 时在创建 ADB 子进程之前失败，可能显示
`Native error= Success`。直接从 Windows 终端运行同一个 ADB 则正常。

新增 `DesktopChildProcess`，在 Windows Editor 和 Player 中直接使用
`CreateProcessW`。Quest 应用启动、系统眼动校准命令和完整画面镜像统一使用它。
校准的 Activity 判断、Start/Done/返回逻辑与启动程序的设备筛选规则不变。
本次没有修改商品布局、购物清单、碰撞、抓取或 Quest 双目渲染。

- 直接传递可执行文件与参数，使用 Windows CRT 引号规则，不经 CMD。
- stdout/stderr 独立管道、UTF-8 解码、轮流限额读取，避免大输出阻塞。
- HANDLE_LIST 只允许继承本次命令的三个标准句柄，隔离并发命令。
- 超时和取消只终止本次创建的客户端，不停止全局 ADB 服务或 Android 应用。
- 退出后不无限等待 ADB daemon 持有的输出管道；每路输出上限 16 MiB，截断会标注。
- 长运行镜像使用自有进程句柄，关闭时优先 WM_CLOSE，再在必要时终止自身进程。
- 静态 EnumWindows 回调带 IL2CPP AOT 标注。
- PC 启动按钮将完整成功/失败信息写入 Player.log，保留原有界面提示。

## 可复现检查

```powershell
dotnet run --project Tools/DesktopChildProcessSmoke/DesktopChildProcessSmoke.csproj -c Release -- --adb "<发行目录>/platform-tools/adb.exe"
dotnet run --project Tools/QuestSystemEyeCalibrationSmoke/QuestSystemEyeCalibrationSmoke.csproj -c Release
dotnet build Tools/QuestSystemEyeCalibrationSmoke/BackendCompatibility.csproj -c Release
```

原生进程/启动器测试 15 项、101 个断言通过；包含中文路径、复杂参数及 Meta
Casting JSON、双路各 1 MiB 输出、非零返回、超时/取消、并发、继承隔离、句柄回收、
设备授权与型号筛选。眼动校准后端 813 个断言通过；.NET Standard 2.1 编译通过。

## 在实际 IL2CPP 成品中检查

发行目录内执行以下命令。该模式完成后主动退出；正常双击 EXE 不运行自检。

```powershell
.\MOSAIC-VR-PC.exe --mosaic-adb-self-test --mosaic-adb-report "D:\Diagnostics\adb-self-test.json"
```

自检执行随包 ADB 的版本、设备枚举、错误输出、超时、取消、无窗口进程生命周期、
AOT EnumWindows 路径，以及生产眼动校准命令 runner 的只读设备枚举。
不打开眼动校准界面。超时/取消使用不存在的诊断序列号，不向受试者设备发命令。

额外传入 `--mosaic-adb-launch-quest` 时才调用生产 `QuestApplicationLauncherAdb`
完整启动流程，要求唯一已授权 Quest Pro，并验证 `am start -W` 返回 `Status: ok`。
报告中的 `backend` 应为 `IL2CPP / CreateProcessW`，`passed` 应为 `true`。

无窗口自检不等于真实 Meta Casting/scrcpy 窗口的打开和关闭实测，也不等于佩戴头显
完成 Start → 校准 → Done → 回到实验的端到端实测。交付时分别报告这些验证边界。

## 本次成品验证结果

- Windows x64 IL2CPP 构建成功，资源版本 `2026-10-23-1261`。
- 实际发行 EXE 的原生 ADB 自检通过，返回码 0，七项检查全部通过，识别到已授权 Quest Pro。
- 727 份资源、10 份 DLL（含 7 份最终 stripped AOT）、九轮清单及 15 种图标验证通过。
  GameAssembly.dll 和 global-metadata.dat 与本次构建输入一致。
- 完整启动测试没有取得 `am start -W` 的 `Status: ok`，因此未判为通过。
  首次检测头显为 Asleep；用户唤醒后重试仍超时，随后采样又显示 Asleep，且实验 Unity
  Activity 已处于 Resumed。Windows 终端直接执行同一命令也在 45 秒内未返回。
  这不能据此宣称完整启动链路已通过；按用户要求停止头显测试，交付后持续佩戴时复测。
- 没有重新执行佩戴状态下的完整眼动校准或真实镜像窗口开关测试。

构建、自检及未通过的启动测试原始报告保存在
`Build/Windows/Deploy-20261023-205059-AdbFix/`；分别查看
`il2cpp-adb-self-test.json`、`il2cpp-adb-launch-asleep.json`、
`il2cpp-adb-launch-awake.json` 和 `nine-round-windows-verification.json`。
