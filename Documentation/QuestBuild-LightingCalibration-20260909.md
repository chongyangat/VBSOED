# Quest Pro 光照同步 / 标定监控部署记录 — 2026-09-09

## 构建范围

- 功能基线：`aa1ed8cdd6495ad689e2a462e032bf04ef968b7d`，修复 PC→Quest 光照同步，并增加 PC 标定第一视角重建与眼动叠加。
- 从当前工作区构建，不是 clean commit 检出构建。保留并包含已有字体、ExperimentSchemeDataFileCatalog、FunctionalVision 等未提交内容；不替用户提交这些修改，不修改 IP。
- 用户确认关闭 VBSOED 编辑器后开始构建。Unity 2022.3.62f3，`-batchmode -nographics -quit -buildTarget Android`。
- 构建入口：`Codex.Editor.CodexQuestBuildTools.BuildAndroidPlayerV3WithFreshBundles`，依次更新 HybridCLR DLL、YooAsset 内置资源和 Android ARM64 / IL2CPP Player。
- YooAsset 版本：`2026-09-09-842`。
- GameLogic.dll 与 Assets/AssetRaw/DLL/GameLogic.dll.bytes 的 SHA-256 相同：`BA49D1BC22C0C7676A361B52B340717073C39293C687C9D9F7CEC258220026D2`。
- 本轮 IL2CPP 生成的 `GameMain.Runtime__1.cpp` 包含 SceneLightIntensityRequest、SceneLightIntensityState、客户端消息注册及 OnStateReceived 等新光照同步实现。

## 产物与校验

- APK：`Build/Android/VBSOED-Quest-Pro-V3.apk`。
- 本轮日志：`Build/Android/LightingCalibration_20260909_135809-build.log`。
- 旧 V3 备份：`Build/Android/Archive/LightingCalibration_20260909_135809/VBSOED-Quest-Pro-V3.apk`，SHA-256 为 `37898BA653ADDE18F8C170331CF3B2AF3436D1ECE8DD9C9BCB1B5CB61E6A9440`。
- 新 APK：966,937,156 字节，文件生成时间 2026-09-09 14:09:45（本机时间）。Unity 记录构建成功并正常退出，return code 0。BuildSummary 的内容总大小不等于最终 APK 文件大小。
- 新 APK SHA-256：`5C175900F38D8D66D1F70437B32D76BB328A4076CD27717EF10A6B0F64CCB72B`。
- APK 签名验证通过（v2），证书与旧包一致，证书 SHA-256：`b63c1737b4d9fd021d6e1ce22f5c71982b728ef6ce8e7a7fa835d78148441558`。
- 从最终 APK ZIP 内直接读取 DefaultPackage.version，确认为 `2026-09-09-842`。
- 最终 APK 中 ARM64 ABI、required headtracking、Quest VR intent category、vr_only、focus-aware 均正确；眼动、手势权限保留；未启用 boundaryless。

## 安装与验收边界

- 目标设备：USB Quest Pro `230YC01D7L00RW`。
- 包名沿用 `com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest.NoAvatar`，显示名称沿用 `VBSOE用户端_无数字人`。
- `adb install -r` 返回 `Success`。未卸载、未清除应用数据。
- PackageManager 显示 lastUpdateTime `2026-09-09 14:13:02`；versionCode 130 / versionName `1.4.9.3.26071504_Debug` 沿用。
- 通过 PackageManager 查询实际 base.apk 路径并执行设备端 sha256sum，与本次新 APK 完全一致，确认实际覆盖安装内容，不仅依赖版本号。
- 安装后眼动、手势权限仍为 granted。
- 核验时头显处于休眠（mWakefulness=Asleep、mProximityPositive=false）。本轮没有执行完整佩戴、光照拖动或独立标定功能验收，不能将安装成功表述为这些真机功能已通过。
- 下一步：PC 打开并运行当前新版代码，Quest 启动更新后的应用并连接 PC；检查两场景滑条同步、加载/重连快照，以及标定期间 PC 第一视角重建、眼动叠加和结束后的画面恢复。PC 预览是重建，不是 Quest 视频投屏。烘焙光照不随实时灯光强度归零，标定黑场由独立隔离实现。

## 工作区保护

- 同一备份目录的 `PreBuild/`、`PreBuildHashes.clixml`、`BuildState.clixml` 保存构建前文件与构建信息，共保护 110 个文件。
- 构建只额外重写 Open XR Package Settings.asset 的一段引用列表。已按本轮构建前版本恢复这段自动改写，保留原有未提交差异；所有 110 个文件 SHA-256 均与构建前一致。
- 不提交现有未提交源码、字体或 XR 设置；本轮仅将本部署记录单独提交 Git。
- 未删除历史 Bundles、其它 APK 或用户数据。构建后 D 盘剩余约 51.51 GiB。
