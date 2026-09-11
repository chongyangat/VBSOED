# VARID → Unity 采集端视觉模拟模块：源码可行性评估

日期：2026-09-11。结论：**可以模块化移植，适合作为采集端可启停、按左右眼配置、由眼动驱动的视觉损伤模拟模块。应迁移配置和视觉算法，重写 Unity 渲染适配；不能直接导入 UE4 插件或其 DLL。当前虚拟超市场景适合作为首个接入场景。**

本次完成静态源码、配置、平台与许可证审计；没有实现移植，没有编译或运行上游 UE 项目，也没有测量 Quest GPU 性能。以下设计名称均为建议，尚非已有组件。该模块改变参与者看到的画面；它不提高眼动传感器精度，也不替代眼动验证、注视分析或热图算法。

## 1. 核查范围

- 上游 [VARID-XR/VARID-plugin-ue4](https://github.com/VARID-XR/VARID-plugin-ue4)，develop 固定提交 `9791949d57a7b85d89a3f72765e2e02e752185bd`，提交日期 2023-12-04。已下载并阅读 Source、Shaders、Content/Profiles 和根目录说明/许可证，共 50 个检出文件。没有在 UE 编辑器内打开二进制 Blueprint 或地图；对其配置的描述仅引用 README。
- 采集端 `D:/vrcontent/MOSAIC-VR/VR_project/VBSOED`，代码基线 `bcb6027c3cf0b5b4206213aeef2b3e2086a832b7`。当前 Unity 2022.3.62f3、URP 14.0.12、Meta XR Core 72.0.0。已同时检查实际 Quality/XR 资产引用和既有未提交功能，未把未跟踪代码当作已发布能力。
- 研究端 `D:/vrcontent/MOSAIC-VR/VR_project/EyeTrackingResearcher`，只读核对现有时间轴与 TrialEvents 接点。
- 上游针对 UE 4.26/4.27 的实现依赖 SceneViewExtension、RDG、RHI 及 Renderer 私有头。它是 Unreal Runtime 模块，没有 Unity C# 包入口。[Build.cs](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/Source/VARID/VARID.Build.cs)、[插件描述](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/VARID.uplugin)。`bUseUnity=false` 是 Unreal 的合并编译选项，与 Unity 引擎兼容性无关。

## 2. 实际可移植的能力

| 能力 | 已核验的真实实现 | 移植方式与相对工作量 |
|---|---|---|
| 双眼 profile | 一个 JSON，左右眼分别包含 blur/contrast/inpaint/warp 视野图 | 高复用价值；改写为 C# 配置模型和严格解析，工作量较小 |
| 注视驱动效果 | 输入左右两个相对中心的二维 gaze 偏移，移动视野图 | 可对接现有科学眼动事件；需新建坐标、有效性与时钟适配，工作量中等 |
| 模糊 Blur | Gaussian 图像金字塔，视野图决定采样层级 | 移植 HLSL 数学并重写资源/调度，工作量中等 |
| 对比度 Contrast | 最多 10 个空间频带的 Laplacian 分解、局部衰减和重建 | 完整版工作量及 GPU 成本较高；普通全局 contrast 滑块只是近似，须另标算法版本 |
| 视野填补 Inpaint | 低分辨率掩码内，八邻域颜色均值扩散，固定 16 轮 | 工作量较高；没有 AI 模型，大缺损可能填不满 |
| 图像扭曲 Warp | 视野强度梯度驱动 UV 偏移 | 图像实现中等；与交互、AOI、回放的对应处理工作量更高 |
| UE 蓝图、地图、渲染接入 | UE 对象、SceneViewExtension/RDG/RHI | 引擎相关部分重写；示例资产不能直接成为 Unity 组件 |

算法依据：[渲染调度](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/Source/VARID/Private/VARIDRendering.cpp)、[Laplacian shader](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/Shaders/Private/VARIDLaplacianCS.usf)、[填补 shader](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/Shaders/Private/VARIDInpainterFillCS.usf)、[最终合成 shader](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/Shaders/Private/VARIDQuadPS.usf)。

配置也不能仅按字段名照搬：`VARIDModule.cpp:182–307` 接受五元组 `[x角度,y角度,value,min,max]` 或全视野三元组 `[value,min,max]`，内部执行 `1−(value−min)/(max−min)`；负/正对称范围再减 0.5。外部 contrast level 0 表示最低频率，而内部数组反向放到索引 9（`:411–420`）。应保留这些明确语义。源码的数值归一化不是将临床 dB 自动转换为经校准的显示对比度/视力指标，不能只凭 profile 就宣称复现某位患者的全部视觉体验。[配置解析源码](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/Source/VARID/Private/VARIDModule.cpp)

## 3. 当前采集端有明确接入点

实际 Android 配置由 `QuestPerformanceBootstrap.cs:16,121` 强制 Quality=1，对应：

`Assets/Settings/Project Configuration/Standalone Performant Preset.asset` → `Performant URP Renderer Config.asset`。

该 Renderer 当前 features 为空，适合增加独立 `ScriptableRendererFeature/ScriptableRenderPass`。不能只向 GraphicsSettings 指向的 VR Balanced 资产添加效果，否则实际 Quest Quality 路径可能不生效。当前 Performant preset 没有默认启用 OpaqueTexture，应显式申请/复制正确阶段的相机颜色；只采 opaque texture 会漏掉透明物体等内容。URP 14 有官方 RendererFeature/Blitter 接入范例，可据实际相机、双眼与处理阶段实现。[Unity URP 14 文档](https://docs.unity3d.com/Packages/com.unity.render-pipelines.universal@14.0/manual/renderer-features/how-to-fullscreen-blit.html)

APK 当前配置为 Oculus Loader、绑定的 `Assets/XR/Settings/Oculus Settings.asset` 是 Multipass。另一份无空格的 `OculusSettings.asset` 虽写 Multiview，却不是当前绑定文件。移植先按实际 Multipass 验证，再支持其他模式；不要沿用 UE 双眼横向拼接的 UV 假设，也不能因为装了 OpenXR 包就认定 APK 正在走 OpenXR。

眼动可订阅 `Assets/GameScripts/Runtime/OVR/Gaze/GazeDataSender.Geometry.cs:11` 的 `ScientificSampleCaptured`，直接取得左右科学世界射线、有效性、置信度、SDK 时间与 Rig；渲染运行在 Quest 本地，PC 负责控制/记录，避免将眼动绕行 PC 后再驱动画面。

已有 Glaucoma 模块主要是附加相机眼别开关和 Vignette。已有、未跟踪的 FunctionalVision 是条件/试次/作答 pilot，其 contrast 表示目标相对背景的渲染码幅度。两者可提供 UI/任务框架参考，但都不是完整 VARID 效果。

## 4. 建议模块边界与使用方式

建议作为独立本地包或独立程序集 `Mosaic.VisionSimulation`，将配置和 HLSL 效果核心设计为两端可复用，设备采样、UI 和日志分别适配。下列为待实现设计：

| 组件 | 责任 | 当前可复用能力 |
|---|---|---|
| Profile | 读取左右眼参数，检查版本、单位、范围、资源/hash | 项目已有 JSON 库；上游 profile 结构 |
| GazeAdapter | 世界射线转换成每眼视角/投影，管理有效/陈旧输入 | ScientificSampleCaptured 和 Rig |
| Controller | 配置选择、启停、逐眼开关、任务互斥、应用确认 | 现有 Quest 任务 Manager 控制模式 |
| RendererFeature | 每眼生成/应用视野图、blur/contrast/inpaint/warp | URP 14 渲染接入 |
| Recorder | 保存实际采用的参数、眼动输入和渲染状态 | PC/Quest 时间映射、录制目录和消息链 |
| ReplayAdapter | 研究端按时间轴恢复参与者视角与效果 | ReplayTimeline；需新增模拟数据契约 |

用户流程可为：采集端选择“视觉模拟”与 profile → 设置左/右眼效果 → 启用后继续原超市任务 → 结束自动保存参数/事件/输入 → 研究端选择原场景或模拟视图，并叠加 gaze/Debugger/热图。视觉条件成为实验的一个配置维度，不必复制一套超市场景。PC 预览仅是辅助，参与者看到的效果必须应用于 Quest 眼纹理。

记录建议采用独立、版本化的 `simulation-session.json`、`simulation-events.csv` 与必要的逐显示帧输入记录。固定 profile、算法/Shader 版本、源文件 hash，记录 Quest 实际采用配置的时刻，以及每帧采用的 gaze source sequence/SDK time、有效状态、每眼投影和分辨率。SDK 时间和应用呈现回调时间均不冒称实际曝光/光子时间。

现有研究端 TrialEvents 有固定事件白名单；当前不会接受任意 `SimulationChanged`。应扩展版本契约或采用独立 sidecar，再关联 `.vbsoedtd`。FunctionalVision 默认落盘 Quest persistentDataPath，也不能假定 PC 自动拥有这些文件。仅保存 profile 名称不足以复现注视驱动效果。

## 5. 必须解决的空间、统计和任务隔离问题

**眼动映射。** 上游 `RawX/FOV+0.5` 是角度线性归一化，RBF 宽度固定在纹理 UV，warp 梯度取固定像素间隔；直接用于 Quest 会受每眼投影、长宽比、分辨率和双目布局影响。应在明确的视角域定义视野图，从实际左右眼投影映射到像素；旧坐标方式若保留兼容模式，需独立标注，不能声称两者严格等价。不要把三维 gaze hit 直接当作二维偏移。[视野图 shader](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/Shaders/Private/VARIDHeightMapCS.usf)、[warp 梯度](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/Shaders/Private/VARIDNormalMapCS.usf)

**现有眼动能力。** 最近两次数据证明 SDK 独立状态约 30 Hz，后处理可按应用 72 Hz 渲染，但不能产生新的测量。清理后平均角误差约 2.83° / 1.56°，所以小范围、紧贴注视中心的缺损边界需要特别验证定位误差与运动延迟。重复、眨眼、低置信度和陈旧数据要有明确显示策略及记录；插值或预测属于呈现算法。上游眼动结构仅有左右 Vector2，本身没有这套科学数据语义。依据本项目既有眼动分析及采样链路报告，而非新增硬件测量。

**图像与 AOI。** Warp 改变输出像素采样的源图位置，Inpaint 合成新的内容，但场景 collider 没变。原始 gaze 必须保留；基于显示内容的交互/AOI 则需对应图像映射，Warp 可保存输出 UV→源 UV 采样关系，Inpaint 区域未必存在唯一真实物体来源。研究端应分别解释原始射线命中和模拟视图的可见内容归属。原插件的未使用 position map 不能直接当作可靠的可逆映射。

**13 点和空间校准互斥。** `EyeMotionCalibrationVisualIsolation.cs:304` 只关闭 URP 内置 postprocessing；新增 RendererFeature 不会因此自动停止。必须在控制器和 render pass 显式接入可恢复的任务隔离，默认校准/13 点基线验证期间绕过所有模拟效果，异常退出也恢复原状态。需要“模拟条件下的眼动评估”时另建明确协议条件，不能污染当前基线。

**画质一致。** `QuestPerformanceBootstrap` 会动态调整分辨率/foveation，当前只识别 13 点质量 scope。科研模式应冻结相关设置，或将内核按视角重算并完整记录实际状态。研究端旁观相机的画面不等于参与者原来的双眼图像，复现视觉干预需使用记录的参与者视角/投影。

## 6. Quest 性能与平台边界

上游实现不是一个轻量单 pass。静态计数为 mip 数 N 时每次单眼回调登记约 `9N+20` 个 pass，N=10 时约 110；RDG 可能裁剪，这不是实测 GPU 执行次数。原实现关闭单个效果仍会构建大部分效果链。README 的桌面 GTX TITAN X / 4K 约 5 ms 是上游报告，不能用来保证 Quest 72 Hz 的 13.89 ms 总帧预算。[渲染主链](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/Source/VARID/Private/VARIDRendering.cpp)

移植应按启用效果创建 pass，缓存 profile 的静态视野图，复用中间纹理。完整多频带 contrast、inpaint 的清晰度/性能档位必须真机决定。还发现补绘读取低 mip 的登记顺序、立体 dispatch 范围、边界保护等静态风险，详见归档渲染审计；未在 UE 运行复现，不能把原版逐行翻译视为已验证方案。

| 图像路径 | 本项目判断 |
|---|---|
| Unity 虚拟超市及应用持有的纹理 | 可以实现双眼后处理；性能与视觉正确性待原型验证 |
| Quest Pro 原生 passthrough 背景 | 系统独立 compositor 图层；普通 Unity scene-color 后处理覆盖不到其中的真实世界像素 |
| Meta Passthrough Camera API | 当前官方支持范围为 Quest 3/3S，未列 Quest Pro；不能将其作为本项目 Quest Pro 的全套相机滤镜接口 |

Meta 当前文档更新于 2026-04-21，设备前提明确为 Quest 3/3S。[Camera API](https://developers.meta.com/horizon/documentation/unity/unity-pca-overview/)。标准 passthrough 的颜色/透明度/边缘 styling 不等于任意空间模糊、扭曲与补绘的相机纹理访问。[Compositor 路径](https://developers.meta.com/horizon/documentation/unity/unity-passthrough/)、[Styling](https://developers.meta.com/horizon/documentation/unity/unity-customize-passthrough-styling/)。以上更新了上游 README 2023 年的历史描述，不推断所有当前 Quest 都不能访问相机。

## 7. 许可证和旧 Unity 项目

VARID 为 MPL 2.0，适合将复制/改写/翻译的实现保存在边界清楚的文件中，保留来源与修改备注。对外分发时按 MPL 提供受覆盖源码和获取方式；这不是要求整个 Unity 项目全部开源。内含 nlohmann `json.hpp` 为 MIT，Unity 可复用项目已有 JSON 库而不搬这个 C++ 头。[固定版本许可证](https://github.com/VARID-XR/VARID-plugin-ue4/blob/9791949d57a7b85d89a3f72765e2e02e752185bd/LICENSE.md)、[Mozilla FAQ](https://www.mozilla.org/en-US/MPL/2.0/FAQ/)。UE Engine 私有 include 需要用 Unity 接口替代，不作为上游插件自有源码一并搬运。

其前身 OpenVisSim 确有 Unity 2017.4.1f1 工程，但已于 2021 年弃用，采用 GPL v3，代码使用传统 `OnRenderImage/Graphics.Blit` 和旧设备接口。它可作为设计参考，不能当作可直接导入 URP14 的新版 Unity VARID；若实际复制，还需分别处理其许可和兼容条件。[OpenVisSim](https://github.com/petejonze/OpenVisSim)、[许可证](https://github.com/petejonze/OpenVisSim/blob/4394bc436d96542db413cb650a965d6abaf76e0b/LICENSE.txt)。

## 8. 推荐实施范围和验收

建议分三步推进，工程量主要集中在 XR 后处理、受控呈现和科学记录，不是新增一个菜单按钮：

1. **建立模块与可复现基线。** 双眼 profile、开关/选眼、Quest 本地 gaze 适配、URP pass、校准隔离、配置与实际采用事件记录；先完成固定视野图、局部模糊及轻量对比度。轻量近似明确标版本，不称完整 VARID 频带重建。
2. **完成采集—研究回放。** 记录并复用每眼投影、分辨率、渲染输入；研究端恢复参与者视角与效果，再加 gaze/Debugger/热图。验证无效/重复眼动策略和时间轴回退。
3. **扩展完整算法。** 增加多频带对比度、补绘、扭曲，检查操作顺序与图像/AOI 映射；用同输入纹理/profile/gaze/分辨率与上游参考输出比较，再评估是否适合 Quest 独立模式。

验收至少包括：关闭效果后的图像/状态恢复、左右眼无串扰、13 个角度锚点及偏心位置、分辨率变化的角尺度、真机 GPU 时间/内存/持续帧率、眨眼/陈旧 gaze 行为、13 点/空间校准完全绕过、场景切换与异常退出恢复、采集和研究端使用相同算法/参数与视角的回放一致性。原版临床真实性及移植后的视觉效果有效性仍需对应实验验证，不能由“Shader 能运行”推出。

## 归档

源码稀疏副本、固定提交及 50 文件 SHA256、三份独立审计均保存在：

`C:/Users/zhouc/Nutstore/2/VR工作站 (2)/MOSAIC-VR/project_mosaic_vr4s/artifacts/varid_port_feasibility_20260911/`

`capture-integration.md` 记录当前工程接点；`render-audit.md` 记录算法/成本/静态风险；`platform-license.md` 记录当前平台和许可证依据；`source-manifest.json` 固定本次查阅版本。仅本报告进入采集端 Git，上游源码与现有未提交工作均未混入。
