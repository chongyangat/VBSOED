# Quest 光度渐变修复记录（2026-10-10）

## 现象与原因

Quest 在亮度滑块拉到最暗时，双眼画面的底部仍有一条弧形亮区。修复前的截图显示这条亮区左右眼对称，并且露出的是同一块地面纹理；它与 Quest 镜片畸变后的每眼视口边界一致。场景灯光和商品已经被压暗，因此亮区不是遗漏的灯具，而是 `ScreenSpaceCamera` UI 四边形在每眼非对称投影下没有覆盖到的视口边缘。

## 修改

- Quest 不再使用相机空间 UI 四边形作为遮罩。
- 新增 `SceneBrightnessFadeRendererFeature`，在 URP `AfterRenderingPostProcessing` 阶段绘制一个全屏三角形，并以 `Blend Zero SrcColor` 将当前相机颜色乘以平滑亮度值。
- 全屏三角形使用 URP 的 XR 顶点宏，直接覆盖实际眼睛视口，不依赖近裁剪面、Canvas 尺寸或单眼投影矩阵。
- 该 pass 不读取颜色纹理、不申请临时 RenderTexture、不改变商品材质和实时灯光；亮度为满值时不会入队。
- PC 端继续使用低排序层级的 ScreenSpaceOverlay，保留 Lighting 和其他操作面板的显示与交互。

## 验证

- Unity 2022.3.62f3 当前编辑器已重新编译脚本，未出现新的 C# 编译错误。
- 修改前 Quest 最暗状态截图保存在 `ValidationRuns/QuestBrightness-20261010/before-min.png`，作为底部亮弧对照。
- Android APK 构建尝试被正在打开同一项目的 Unity 编辑器锁定；关闭编辑器后需重新构建并在 Quest 上确认底部边缘全黑。
