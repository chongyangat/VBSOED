# VBSOED 环境配置与运行指南

VBSOED 是基于 Unity 的 VR 视觉行为研究项目，包含 Windows 实验管理端和 Meta Quest Pro 客户端。管理端负责创建参与者会话和选择实验场景，Quest 客户端负责呈现超市或街道场景并接收交互输入。

## 1. 开发环境

| 用途 | 所需环境 |
| --- | --- |
| 获取源码和资源 | Git、Git LFS，以及该 GitHub 私有仓库的访问权限 |
| Unity 编辑与调试 | Windows x64，Unity Hub，Unity **2022.3.62f3**，已激活的 Unity 许可证 |
| 构建 Windows 管理端 | Unity 的 **Windows Build Support (IL2CPP)** 模块，Visual Studio 2022 或其 Build Tools，安装 C++ 桌面开发工作负载及 Windows SDK |
| 构建 Quest Pro 客户端 | Unity 的 **Android Build Support**、**Android SDK & NDK Tools** 和 **OpenJDK** 模块。Unity 的 **Edit → Preferences → External Tools** 使用随该版本 Unity 安装的 Android 工具链 |
| 安装到 Quest Pro | 已开启开发者模式的 Quest Pro、支持数据传输的 USB 线、ADB |

工程将依赖版本记录在 `Packages/manifest.json`，包括 Meta XR SDK `72.0.0`、URP `14.0.12`、Oculus XR Plugin `4.4.0` 和 OpenXR Plugin `1.14.3`。HybridCLR `7.3.0` 和 YooAsset `2.1.1` 随工程提供。首次导入需要联网解析 Unity 包，首次初始化 HybridCLR 也需要联网下载它的 IL2CPP 依赖。 [Unity 版本](ProjectSettings/ProjectVersion.txt) · [依赖清单](Packages/manifest.json) · [Unity Android 工具链](https://docs.unity3d.com/2022.3/Documentation/Manual/android-sdksetup.html)

## 2. 获取工程并在 Unity 中运行

在 PowerShell 中执行。工程里的大资源通过 Git LFS 管理，首次导入和双平台构建还需要留出缓存与产物空间。Windows 上建议把仓库克隆到路径较短的目录。 [Git LFS 安装说明](https://docs.github.com/en/repositories/working-with-files/managing-large-files/installing-git-large-file-storage)

```powershell
git lfs install
git clone https://github.com/chongyangat/VBSOED.git
Set-Location VBSOED
git lfs pull
git lfs fsck
```

1. 用 Unity Hub 添加包含 `Assets`、`Packages` 和 `ProjectSettings` 的 `VBSOED` 目录，以 `2022.3.62f3` 打开，等待资源导入和脚本编译完成。
2. 打开 **File → Build Settings**，将平台切换为 Windows x86_64 对应的 Standalone 目标。
3. 打开 `Assets/Scenes/Launcher.unity`。在 Unity 顶部工具栏将资源模式选为 **EditorMode (编辑器下的模拟模式)**，再点击 **Play**。该模式从当前工程加载资源，Windows 平台的 `MANAGER_SERVER` 编译符号会启用管理端逻辑。 [启动场景](Assets/Scenes/Launcher.unity) · [编译配置](ProjectSettings/ProjectSettings.asset)

编辑器可用于开发和检查管理端流程。Quest 的手势与眼动输入，以及 PC 与头显的联机流程，需要在真机上验证。

## 3. 构建 Windows 管理端和 Quest APK

首次构建先初始化 HybridCLR，再为各目标生成编译桥接代码及 AOT 元数据。建议用同一个 Git 提交分别构建 Windows 和 Quest。构建会使用共用的生成目录，请顺序执行。Windows Player 的输出位于 `Builds`，Quest APK 和下面命令的日志位于 `Build`，这些是本地生成目录。 [.gitignore](.gitignore)

### 命令行准备

关闭已打开此工程的 Unity 编辑器，在 `VBSOED` 根目录打开 PowerShell，按实际 Unity 安装位置设置 `$unity`。在同一个 PowerShell 窗口运行以下准备代码和后续构建命令。生成和打包使用 Release 配置，在编辑器中切换平台时保持 **Development Build** 未勾选。

```powershell
$unity = 'C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe'
$project = (Get-Location).Path
$buildDirectory = Join-Path $project 'Build'
New-Item -ItemType Directory -Path $buildDirectory -Force | Out-Null

function Invoke-VbsoedUnity {
    param([string]$Target, [string]$Method, [string]$LogName)

    $logPath = Join-Path $buildDirectory $LogName
    $unityArguments = @(
        '-batchmode', '-nographics', '-quit',
        '-projectPath', ('"{0}"' -f $project),
        '-buildTarget', $Target,
        '-executeMethod', $Method,
        '-logFile', ('"{0}"' -f $logPath)
    )
    $process = Start-Process -FilePath $unity -ArgumentList $unityArguments -Wait -PassThru -WindowStyle Hidden
    if ($process.ExitCode -ne 0) {
        throw "Unity exited with code $($process.ExitCode). See $logPath"
    }
}
```

在这个工程副本中首次构建时运行一次 HybridCLR 初始化。编辑器也提供 **HybridCLR → Installer**。

```powershell
Invoke-VbsoedUnity Win64 Codex.Editor.CodexQuestBuildTools.InstallHybridClr 'hybridclr-install.log'
```

### Windows 管理端

```powershell
Invoke-VbsoedUnity Win64 HybridCLR.Editor.Commands.PrebuildCommand.GenerateAll 'windows-prepare.log'
Invoke-VbsoedUnity Win64 UnityGameFramework.Editor.ReleaseTools.AutomationBuild 'windows-build.log'
Select-String -Path .\Build\windows-build.log -SimpleMatch 'Build success:'
Get-Item .\Builds\Windows\Release_Windows.exe
```

在编辑器里也可先切换到 Windows x86_64，执行 **HybridCLR → Generate → All**，再执行 **Game Framework → Quick Build → 一键打包Window**。打包入口会刷新 Windows 热更新程序集和 YooAsset 资源。确认构建日志出现 `Build success:` 且 EXE 的修改时间为本次构建。运行或复制时保留完整的 `Builds/Windows` 输出目录，包括 EXE 旁的 `_Data` 目录与 DLL。 [Windows 打包实现](Assets/GameScripts/Editor/ReleaseTools/ReleaseTools.cs)

### Quest Pro 客户端

Quest 构建入口要求 Unity 从 Android 目标启动。首次运行时先创建 `Assets/StreamingAssets/package`，供 Android HybridCLR 生成步骤使用。随后的构建会刷新 Android 热更新程序集和 YooAsset 资源，生成 ARM64 IL2CPP APK。 [Quest 打包实现](Assets/Editor/CodexQuestBuildTools.cs)

```powershell
New-Item -ItemType Directory -Path .\Assets\StreamingAssets\package -Force | Out-Null
Invoke-VbsoedUnity Android Codex.Editor.CodexQuestBuildTools.GenerateHybridClrAllWithoutBundles 'quest-prepare.log'
Invoke-VbsoedUnity Android Codex.Editor.CodexQuestBuildTools.BuildAndroidPlayerWithFreshBundles 'quest-build.log'
Select-String -Path .\Build\quest-build.log -SimpleMatch 'Quest APK build succeeded:'
Get-Item .\Build\Android\VBSOED-Quest-Pro.apk
```

### 安装 APK

开启 Quest Pro 的开发者模式后连接 USB，在头显里确认 USB 调试授权。以下示例使用 Unity Android SDK 自带的 ADB。若 `devices` 列出多台设备，用 `-s <序列号>` 指定 Quest。若覆盖安装报签名不一致，先核对已装版本的签名和设备里的本地数据。

```powershell
$adb = Join-Path (Split-Path -Parent $unity) 'Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe'
& $adb devices -l
& $adb install -r .\Build\Android\VBSOED-Quest-Pro.apk
```

看到安装结果 `Success` 后，在 Quest 应用库的 **未知来源（Unknown Sources）** 中打开应用。首次运行时，根据使用的实验功能授权设备请求的手势或眼动权限。

## 4. 启动 PC 与 Quest 联机实验

1. 将 Windows PC 和 Quest Pro 接入允许设备互访与局域网广播的同一网络。PC 先运行 `Builds/Windows/Release_Windows.exe`。如果使用项目已有的 Windows 发布包，运行包内的 `MOSAIC-VR-PC.exe`。
2. 在 Quest 打开客户端。Windows 管理端会启动主机并广播，Quest 会自动发现并尝试连接。连上后头显显示 **Waiting to start**，等待管理端开始实验。
3. 在管理端依次选择 **Collect → Create User**，填写参与者信息并点击 **Confirm**。等待客户端就绪后，选择 **Supermarket** 或 **Street**。
4. 需要采集时，在管理端选择记录输出目录，使用 **Start Recording** 开始、**Stop Recording** 结束。需要接入 NOKOV 动捕或进行眼动与动捕校准时，按对应文档配置设备、数据源和刚体 ID。 [实验版本说明](RESEARCH_VERSION_NOTES.md) · [眼动与动捕校准](Documentation/EyeMotionCalibration-20260908.md)

Quest 一直搜不到 PC 时，检查 Windows 防火墙及网络隔离设置，确认只有一个管理端实例在运行。项目的 Mirror 发现广播使用 UDP `47777`，会话使用 KCP UDP `7777`。Quest 端 Unity 日志可用 `& $adb logcat -s Unity` 查看。 [网络配置](Assets/Arts/Actor/Network/NetworkManager.prefab)

## 5. 代码和资源位置

| 路径 | 内容 |
| --- | --- |
| [`Assets/Scenes`](Assets/Scenes) | 启动场景及其他 Unity 场景 |
| [`Assets/GameScripts`](Assets/GameScripts) | 运行框架、管理端和客户端逻辑、编辑器工具 |
| [`Assets/GameScripts/HotFix`](Assets/GameScripts/HotFix) | HybridCLR 热更新逻辑，包括实验流程、界面、任务和数据采集 |
| [`Assets/AssetRaw`](Assets/AssetRaw) | YooAsset 打包的场景、预制体和实验资源 |
| [`Packages/LocalPackages`](Packages/LocalPackages) | 工程内维护的 Unity 包 |
| [`Documentation`](Documentation) · [`Tools`](Tools) | 专项说明与验证工具 |
