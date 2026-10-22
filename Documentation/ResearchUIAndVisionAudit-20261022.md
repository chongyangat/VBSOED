# 2026-10-22 研究布局入口、操作面板与视觉模拟参数核查

## 操作界面

- `Config > Fixed Layout` 仅保留 Material A/B/C、Round 1/2、Load / New Round、Restart Current Round 和 Restore Original Scene。
- 移除 Legacy S/M/H 切换界面、九张旧图生成方法、公开加载入口及对应 golden 文件。六张研究布局沿用版本 2，位置哈希不变；原始还原沿用版本 1。已有记录仍可按保存的位姿快照回放。
- 保留 65 个显式陈列组、206 件商品、同层整格置换、堆叠和前后成排整体移动。五项清单仍各需 1 件，完整清单、自由取物顺序及操作员轮间切换不变。
- 13 点眼动评估及 Eye / Motion Calibration 展开时，将面板置于同级最前。各校准／视觉模拟面板的指针按下和控件选择也会提升整个面板；后台状态刷新不会抢走焦点。
- 置前使用同一 Canvas 的 sibling 顺序，同时修正绘制和 GraphicRaycaster 命中顺序，不增加遮挡层或每帧查找。F10 仍调用原任务分发路径。
- 本次没有修改商品碰撞、刚体、拾取、相机、双目渲染、校准状态机或视觉模拟算法。

## 已完成的验证

| 验证 | 结果 |
|---|---|
| 真实几何提取 | 206 件商品、128 项几何依赖通过 |
| FixedProductLayoutSmoke | 143,998 条断言通过，六张研究图哈希不变，原始还原通过 |
| ResearchTaskSmoke | 141 条断言通过，五项各 1 件、任意取物顺序及 Quest 购物篮计数分支通过 |
| Unity 实际 Canvas / GraphicRaycaster | 1920×1080 下复现旧遮挡后验证 13 点 Start、头动 Start、视觉参数选择、F10、系统校准置前全部通过 |
| Unity 2022.3.62f3 Android Player 脚本编译 | 119 个程序集，无编译错误 |
| Unity 2022.3.62f3 Windows x64 Player 脚本编译 | 118 个程序集，无编译错误 |
| 两目标原生资产核查 | 真实碰撞体边界、65 个商品视觉网格引用、六图及原始恢复通过 |

原生验证入口：

```text
Codex.Editor.CodexOperatorPanelFocusValidation.Validate
Codex.Editor.CodexFixedProductLayoutValidation.ValidateAndCompileActiveTarget
```

面板验证需 Win64 / MANAGER_SERVER，保留图形设备（不使用 `-nographics`）。它创建临时 Canvas、相机和 RenderTexture，实际调用 GraphicRaycaster，结束后清理；不保存场景，不启动 Quest 任务或录制。

本次日志在 `Build/ResearchUI-20261022/`；汇总在 `Build/OperatorPanelFocus/validation.txt`、`Build/FixedLayouts/PlayerCompile-Android/validation.txt` 和 `Build/FixedLayouts/PlayerCompile-StandaloneWindows64/validation.txt`。本轮没有构建 APK 或进行头显实机显示、物理交互和联网验收。编译存在项目既有警告，但本次原生脚本编译错误数为零。

## 论文参数核查

以下是 `VisionSimulationProtocol.CreatePreset` 的当前预设，不能替代实际采集时保存的应用配置：

| 条件 | 参数和效果 |
|---|---|
| N | 关闭视觉模拟 |
| C | 中央半径 7°，过渡 2°，FillStrength=1；7°以内以区域外颜色填补，7–9°平滑恢复原图；无有效填补种子时使用 RGB 各 0.5 |
| P | 保留半径 20°，过渡 5°；20–25°渐增处理；BlurDegrees=2，低／中／高频损失 0.8/1/1；外围仍保留低频粗结构 |

- 边缘是从 r 到 r+f 的三次 smoothstep，不是以 r 为中心对称过渡。
- XR Multipass 下，左右眼各用自己的注视方向、视图和投影，不使用 combined gaze 替代；预设左右参数一致。
- 默认跟随注视，最大样本年龄 100 ms；置信度至少 0.5 且不低于采样源阈值。无效或过期时仅该眼旁路显示原图，不保持上次效果。100 ms 不是实测 gaze-to-display 延迟。
- 当前中央填补和周边模糊／频带衰减同时改变处理区域和机制，研究须解释为两种复合视觉限制，不能声称仅操纵缺损位置或已等效于具体患者疾病。
- 购物运行仍允许动态分辨率、注视点渲染和 LOD 调整；约 2 Hz 模拟状态遥测不足以恢复每显示帧旁路。正式采集需冻结显示策略并完成独立时延、角边界和有效曝光验证。本次仅核查和修正文稿，未擅自改变性能或显示策略。

代码依据：`VisionSimulationProtocol.cs`、`VisionSimulationRenderState.cs`、`VisionSimulationRendererFeature.cs`、`MosaicVisionSimulation.shader`、`QuestPerformanceBootstrap.cs`。

修订 Word：`MOSAIC_VR_视野缺损与行为代偿_参数核实与文献补充稿_20261022.docx`，保存于用户 `Downloads/2`。保留原文件及既有任务／计时定义，补充正文引用、三项完整参考文献、原始研究参数对照及代码核查批注；使用 Word 导出并逐页检查 9 页排版。

新增方法依据为 [Jones 等，2020](https://doi.org/10.1038/s41746-020-0242-6)、[Nuthmann 与 Canas-Bajo，2022](https://doi.org/10.1167/jov.22.1.10) 和 [David 等，2021](https://doi.org/10.1167/jov.21.7.3)。[Veerkamp 等，2025](https://doi.org/10.1167/jov.25.8.6) 保留用于参数与任务对照，明确其采用组间设计。这些文献支持受控模拟与材料平衡的研究路径，不证明本项目布局等难或预设参数的临床等效性。
