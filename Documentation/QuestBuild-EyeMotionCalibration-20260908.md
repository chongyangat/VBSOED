# Quest Pro 标定任务部署记录 — 2026-09-08

## 构建与范围

- 功能提交：`ddfc5264`，独立 46 s 眼动/头动标定任务。
- 使用当前工作区构建，保留并包含原有未提交代码（ExperimentSchemeDataFileCatalog、FunctionalVision 等）；本 APK 不是仅由 clean `ddfc5264` 检出构建。本次不提交这些原有修改。
- Unity 2022.3.62f3，启动参数 `-batchmode -nographics -quit -buildTarget Android`。
- 入口：`Codex.Editor.CodexQuestBuildTools.BuildAndroidPlayerV3WithFreshBundles`。
- 新编译 HybridCLR DLL，重新构建 YooAsset，再构建 ARM64 / IL2CPP Android Player。
- YooAsset 构建明确成功，内置包版本 `2026-09-08-1364`；已在最终 APK 中核对版本。
- GameLogic 编译输出与 DLL.bytes 输入 SHA-256 相同：`AC208A2C542FC0D2673EAD84D21E3D6D13E0C3F56E3D84FDB1F5CA4E18FA49A4`。
- Unity 退出码 0；APK 实际大小 966,686,478 字节。Unity BuildSummary 报告的 totalSize 包含其它构建内容，不用它当 APK 文件大小。

## 产物

- 新 APK：`Build/Android/VBSOED-Quest-Pro-V3.apk`。
- SHA-256：`6A278DC280E8F9F0278B56AE6DCA67C0CF4D268C2C6111ACF80EA1EEB696F4DB`。
- 构建日志：`Build/Android/EyeMotionCalibration_20260908_223939-build.log`。
- 旧 V3 APK 备份：`Build/Android/Archive/EyeMotionCalibration_20260908_223939/VBSOED-Quest-Pro-V3.apk`。
- V2、标准包及其它旧产物未覆盖。

最终 APK 清单确认 required `android.hardware.vr.headtracking`、`com.oculus.intent.category.VR`、`vr_only` 和 focus-aware 均存在，包含眼动/手势权限，native ABI 为 arm64-v8a。

最终 IL2CPP metadata 包含 `QuestEyeMotionCalibration`、`EyeMotionCalibrationView`、Control、Batch 和 AlignmentGuard；生成的 C++ 同样含 Quest 标定 Bootstrap。此检查不等同于标定任务真机执行通过。

## 覆盖安装与检查

- 设备：USB Quest Pro `230YC01D9901T6`。
- 目标包名：`com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest.NoAvatar`。
- 显示名称沿用 `VBSOE用户端_无数字人`；未更名，未改其它并存包。
- versionCode 130，versionName `1.4.9.3.26071504_Debug`（沿用原版本字段）。
- `adb install -r` 返回 Success，未卸载/清除应用数据。
- 从 PackageManager 获取实际安装的 base.apk，对它执行设备端 sha256sum，与上方新 APK 完全一致；不是仅根据同一个 versionCode 判断更新成功。
- 眼动和手势授权仍为 granted。
- `am start -W` 冷启动返回 Status ok，Activity 为 UnityPlayerActivity，进程 6899 存在。
- 截至此次检查，仅看到 Android/IL2CPP JNI 初始日志，未观察到 Unity 引擎与 XR 初始化日志。因此**不能声明沉浸式画面、新标定任务或跨端联动已经真机验收通过**。已请求使用者戴好头显确认实际画面，应用保持在启动状态供检查。
- Quest Wi-Fi 开启但未关联网络（DISCONNECTED）；USB 更新不受影响，PC–Quest 标定联动需先连接同一网络。

## 工作区保护

XR 构建回调临时移动的 Simulation assets / metas 与 ProjectSettings preloadedAssets 已在构建后自动恢复。Unity 重新序列化的 Open XR Package Settings.asset 已从本次构建前备份逐字节还原，并核对哈希一致；原有用户修改保持原样。ExperimentSchemeDataFileCatalog.cs 同样核对与构建前一致。本次没有修改或提交生产代码、时间同步算法、采集 CSV 或 IP 配置。
