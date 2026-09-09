# Quest Pro 标定 v2 部署记录 — 2026-09-09

## 构建范围

- 生产功能提交：`0913c6e4`（四段 10 s 说明与动作交替，总时长 81 s，Quest 黑场显示与退出恢复）。
- 本次构建发现测试资源 GUID 长度为 33 字符；已修正为 32 字符并提交 `2a54072d`。仅测试资源元数据变化，不改变运行逻辑。
- 从当前工作区构建，保留并包含已有的 ExperimentSchemeDataFileCatalog、FunctionalVision 等未提交工作；不是 clean commit 检出构建。本次不提交这些原有修改，不修改 IP 配置。
- Unity 2022.3.62f3，参数 `-batchmode -nographics -quit -buildTarget Android`。
- 入口：`Codex.Editor.CodexQuestBuildTools.BuildAndroidPlayerV3WithFreshBundles`。
- 重新编译 HybridCLR DLL、重新构建 YooAsset，然后构建 Android ARM64 / IL2CPP Player。
- YooAsset 成功版本：`2026-09-09-729`。
- GameLogic 编译输出和 DLL.bytes 输入 SHA-256 均为 `886062820CCA0679B696CD363DA83C7C6E551CA5032355F9006CB247E870B400`。

## 产物与备份

- 输出：`Build/Android/VBSOED-Quest-Pro-V3.apk`。
- 日志：`Build/Android/CalibrationV2_20260909_120424-build.log`。
- 原 V3 备份：`Build/Android/Archive/CalibrationV2_20260909_120424/VBSOED-Quest-Pro-V3.apk`。
- 原工作区文件备份和哈希：同目录 `PreBuild/` 与 `PreBuildHashes.json`，共 36 个文件。
- 标准 APK、V2 APK 和旧资源目录不做额外清理。
- Unity 构建成功，正常退出码 0；APK 实际大小为 966,698,424 字节（约 921.9 MiB），不是 BuildSummary 所显示的全部构建内容大小。
- APK SHA-256：`37898BA653ADDE18F8C170331CF3B2AF3436D1ECE8DD9C9BCB1B5CB61E6A9440`。
- 从最终 APK 内读取 `assets/package/DefaultPackage/PackageManifest_DefaultPackage.version`，确认 `2026-09-09-729`。
- 最终 APK 清单确认 required headtracking、Quest VR intent category、`vr_only`、focus-aware 全部存在，ABI 为 arm64-v8a，眼动与手势权限均保留；未启用 boundaryless。
- 本轮 IL2CPP 输出 `Library/Bee/Android/Prj/IL2CPP/Il2CppBackup/il2cppOutput/GameMain.Runtime__3.cpp` 明确包含协议版本 2、四段 10 s 说明、81 s 总时长、新阶段 9/10/11，以及实际调用的 VisualIsolation Begin/Maintain/Dispose；不是仅保留类型名称。

## 安装与验收

- 当前 USB Quest Pro：`230YC01D7L00RW`。
- 包名沿用 `com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest.NoAvatar`，显示名称仍为 `VBSOE用户端_无数字人`。
- `adb install -r` 返回 `Success`，未卸载或清除应用数据。
- versionCode 130、versionName `1.4.9.3.26071504_Debug` 沿用原字段；设备 lastUpdateTime 为 `2026-09-09 12:19:54`。
- 从设备 PackageManager 查询实际安装位置后，对 `base.apk` 做设备端 sha256sum，结果与本轮新 APK 完全相同；不依赖相同 versionCode 判定。
- 设备眼动与手势权限仍为 granted，Wi-Fi 已连接 `EYE-VRLab`。
- 已发送 UnityPlayerActivity 启动请求，但检查时 `mWakefulness=Asleep`、`mProximityPositive=false`，尚无应用进程/XR 渲染初始化证据。已请用户戴好头显；本记录不声称实际沉浸画面或完整 81 s 标定已通过真机验收。
- 完整功能验收需 PC 运行新版代码、连接 Quest，选择正确 NOKOV 头显刚体或明确的 Eyes/HMD-only 模式，再检查四轮说明/动作、黑场白十字、同步预览和结束后的场景恢复。

## 工作区保护

构建后只有 `Open XR Package Settings.asset` 被 Unity 构建回调重新序列化。按本轮构建前备份恢复后，36 个受保护文件的 SHA-256 全部与构建前一致；原有未提交修改保持原样。项目根下新增的部署记录单独提交，不提交原有 FunctionalVision 等工作。构建后 D 盘剩余约 35.01 GiB，本轮未清理用户数据或历史 Bundles。
