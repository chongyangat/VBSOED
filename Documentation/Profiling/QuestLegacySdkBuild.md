# Quest 构建：原 SDK 解码、关闭增量 GC（2026-09-20）

## 范围与原因

基于 `f4b9e2e3`，按用户要求单独调整 Quest Player：不启用 `7b1400e8` 引入的 SDK 有效数量读取、帧缓冲复用和回调上下文池；关闭本次 Quest 构建的增量 GC；保留 OnGUI 与 CSV 临时字符串优化以及后续入场界面修改。PC 当前代码及增量 GC 偏好保留。

此前 Quest 报 `SDK frame array layout is missing: MarkerSets`。本次采用平台隔离恢复原解码，不是让 Android 继续执行反射读取器，也没有声称已经修复该读取器在所有 IL2CPP 后端上的兼容性。

## 实现

- `UNITY_ANDROID && !UNITY_EDITOR` 下，`Client` 恢复 `7b1400e8^` 的共享事件参数和回调生命周期，仅保留旧 `MarshaledFrame` 缓存；不包含新 reader、应用帧视图和线程本地空闲链表。
- `StreamingClient` 的 Quest 分支恢复完整 SDK 帧解码、骨骼指针读取和无标签点指针复制。性能采样调用、有效数量、坐标转换和状态更新逻辑保留。
- `NokovFrameReader.cs` 中的新类型排除 Android Player。校准桥的 Android 分支也使用旧帧，避免在误设管理端符号时引用不存在的新 getter。
- PC 和 Editor 继续走原优化分支，包括选中 Android 构建目标时的 Editor。当前 Windows Player 也配置为 IL2CPP，其新 reader 尚需另行适配验证；本次没有改动该路径。
- `CodexQuestBuildTools.BuildAndroidPlayerInternal` 在 `BuildPipeline.BuildPlayer` 前临时设置 `PlayerSettings.gcIncremental=false`，在 `finally` 恢复原值。该设置是全局项目设置，不能通过永久修改 `ProjectSettings.asset` 来假装只影响 Quest。

只关闭增量回收，**没有禁用自动 GC**。恢复原 SDK 解码意味着 Quest 会重新承担旧路径的托管分配；不把这个版本描述为 Quest GC 性能优化版。

## 可重复构建

先保存并关闭占用同一工程的 Unity Editor，再使用：

```powershell
& 'D:\Program Files\unity\2022.3.62f3\Editor\Unity.exe' `
  -batchmode -nographics -quit -buildTarget Android `
  -projectPath 'D:\vrcontent\MOSAIC-VR\VR_project\VBSOED' `
  -executeMethod Codex.Editor.CodexQuestBuildTools.BuildAndroidPlayerV3WithFreshBundles `
  -logFile 'D:\vrcontent\MOSAIC-VR\VR_project\VBSOED\Build\Android\QuestLegacySdk-build.log'
```

此入口重新编译 HybridCLR DLL、生成 YooAsset 内置资源后构建 APK。Quest GC 策略由本文件中的构建工具入口执行；直接绕过该工具使用其他构建入口时，不能假定仍会自动关闭增量 GC。若进程崩溃，`finally` 可能无法运行，因此打包前仍需备份设置，结束后核查恢复结果。

输出：`Build/Android/VBSOED-Quest-Pro-V3.apk`。覆盖安装使用 `adb install -r`，无需卸载或清除应用数据。包名、签名、内置资源哈希和实际安装 APK 哈希须一并核验，不能仅以相同版本号判断更新成功。

## 验证与部署记录

验证输出保存在 `D:/vrcontent/MOSAIC-VR/ValidationRuns/quest-legacy-sdk-20260920`。完整构建和部署记录随 APK 保存在忽略的 `Build/Android` 目录，避免将大型产物和机器专用日志加入 Git。

应核对 Android 条件编译与原版帧解码/回调的一致性、PC 原有差分与缓冲复用测试、实际 Android 编译产物的新 reader 类型排除、保留 CSV 格式化器和诊断 OnGUI 的默认排除，以及 APK 的 GC 配置。静态验证和成功安装不代替佩戴设备后的动捕、PC 联机与性能复测。

本次隔离验证已完成：PC Unity Mono 原有 13 项测试全部通过，预热后的 reader 和 callback 各 4,096 次仍为 0 次 GC.Alloc；旧解码阳性对照 128 次产生 26,368 次分配事件。Android 宏分支的当前/旧版实现分别通过同一套 98 项宿主检查；Client 的方法 IL、字段和属性与旧版一致，PC 分支与修改前一致。Android 宏分支测试运行于宿主 Mono，不能当作 Quest 真机运行证据。输出在 `ValidationRuns/quest-sdk-isolation-20260920`；独立编译审查在 `ValidationRuns/quest-sdk-exclusion-20260920`。

完整 Android / ARM64 / IL2CPP 构建已成功，Unity 退出码为 0。独立真实引用双编译确认 SDK/StreamingClient 的 56 个方法 IL 与旧版一致，最终 ManagedStripped 的 12 项核验通过。APK 元数据不含新 reader，三个 CSV writer 的优化调用保留，NetworkTransformBase 不含默认诊断 OnGUI。实际原生编译配置中的 `IL2CPP_ENABLE_WRITE_BARRIERS` 未定义，`#if` 有效值为 0，不进入 Boehm 增量初始化分支；APK boot.config 也不再含旧包的 `gc-max-time-slice=3`，不是另写 `=0`。

APK 内置资源版本为 `2026-09-20-580`，所有包内资源与本轮 StreamingAssets 内容哈希一致；三个热更 DLL 与 DLL.bytes 一致，APK 签名与上一包一致。APK SHA-256 为 `34e7084586c550668352f48c7b10e092d06ef7f0241422a9852302ef537335de`，大小 968,007,150 B。构建后恢复了 OpenXR 自动改写的 11 处引用，170 项受保护输入全部与构建前哈希一致，项目增量 GC 恢复为 1。实际设备安装信息另见 `Build/Android/QuestLegacySdk_20260920_093534-deployment.md`。

## 回退

本次改动前的已提交基线是 `f4b9e2e3`。可撤销本次单独提交来恢复源码，避免用 `reset --hard` 丢弃用户已有修改。撤销也会重新启用有兼容性缺陷的 Quest reader，因此不建议将回退后的源码直接重打给 Quest。

本地标签 `checkpoint/pre-quest-legacy-sdk-20260920` 指向改动前提交，`checkpoint/quest-legacy-sdk-20260920` 指向本次改动。撤销代码可使用 `git revert checkpoint/quest-legacy-sdk-20260920`；标签不备份工作区原有未提交内容。

构建前旧 APK 和设置快照位于 `Build/Android/Archive/QuestLegacySdk_20260920_093534/`；其中旧 APK 是此次故障包，仅用于版本追溯，不能称为已修复的回退包。PC 原有未提交字体、实验配置、OpenXR、FunctionalVision 等内容不属于本次提交。
