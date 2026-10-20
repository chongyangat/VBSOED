# 商品显示网格定向合并（2026-10-20）

## 来源与合并范围

来源提交为 `410c0d8dce7c5f7647d81c5c8f3ee429aa63d189`，更新前采集端基线为
`37d796794b974adeaa9aa7f478ab7cd0b4fe802d`。操作在原工程目录完成。

该提交已存在于当前 Git 历史中，相关内容曾经被回退。普通 merge 不会再次应用已回退的改动，
因此本次从该提交提取实际使用的 65 份商品网格，按审查后的资源清单定向合并。
没有整份覆盖远端场景、预制体或工程设置。

65 份新网格存入 `Assets/AssetRaw/Actor/Products/VisualMeshes_410c0d8d/`，
内容与来源提交的 Git blob 完全一致，使用新的独立 GUID。65 个商品预制体各只替换一处
`MeshFilter.m_Mesh`，覆盖运行配置中的全部 206 个商品实例。
源提交中未被这些商品引用的 12 份额外网格没有导入。

## 碰撞、拾取和固定布局

此前 61 个商品预制体的显示网格与 MeshCollider 共用同一资源。直接覆盖原 mesh 会同时改变碰撞几何。
本次把新网格只接到 MeshFilter，保留所有原网格、meta、MeshCollider、BoxCollider、
Rigidbody、抓取组件、材质、Transform、商品 ID 和 BuildingBlock 实例 ID。
所有既有商品预制体除唯一显示引用外的字节均保持原样。

S/M/H 各三套固定布局仍为版本 1，算法、冻结的碰撞几何、支撑板数据、堆叠关系、
坐标和九个 golden hash 不变。布局校验的依赖签名包含完整预制体文件，
所以显示引用变更会改变依赖文件哈希；在验证 206 条几何记录、20 块支撑板及原碰撞资源均不变后，
仅更新 `ReviewedGeometrySignature`。这不表示重新生成或重新编号任何布局。

显示网格和原碰撞包围盒的最大外扩约为 0.8543 mm。该检查可排查明显的整体尺寸错位，
不代表逐顶点轮廓一致或已完成 Quest 抓取、碰撞实测。
本次未修改 XR 相机、双目投影、Shader、光照、眼动校准或 Config 界面。

## 分析端同步与旧记录

分析端导入相同字节、相同 GUID 的 65 份显示网格，并仅替换对应商品的显示引用。
回放场景的 65 种、206 个目标实例沿用原预制体继承关系，场景和轨迹数据无须改写。
商品 ID、记录格式、布局事件、PC/Quest 同步消息和分析端读取逻辑保持现状。

旧记录仍使用原来的实际姿态回放，无随机重置的记录也可从头读到尾。
新旧记录都会显示本次更新后的商品外观；本次没有增加按录制版本自动切换外观的功能，
因此不承诺旧实验画面的像素级还原。

## 复核与验证入口

导入来源、原/新引用和 SHA-256 均保存在 `Tools/ProductVisualMeshImport/manifest.json`。

```powershell
python Tools/ProductVisualMeshImport/import_visual_meshes.py verify
python Tools/FixedProductLayoutSmoke/read_geometry.py
dotnet run --project Tools/FixedProductLayoutSmoke --configuration Release -- Tools/FixedProductLayoutSmoke
```

Unity 菜单 `Tools > Codex > Validate Product Visual Meshes` 实际加载全部 65 份 mesh，
检查 prefab 的渲染引用与原碰撞引用分离。固定布局验证入口也包含该资源检查：

```text
-executeMethod Codex.Editor.CodexFixedProductLayoutValidation.ValidateAndCompileActiveTarget
```

分别配合 `-buildTarget Android` 和 `-buildTarget Win64` 验证实际 Collider 几何、
九套布局以及原生 Player 脚本编译。网格导入结果位于
`Build/ProductVisualMeshImport/unity-validation-{target}.json`，
本次验证日志和操作前备份位于 `Build/ProductVisualMeshes-20261020-1532/`。

本次不构建 APK、不安装 Quest。显示网格的变化也不等于帧率已经验证，
最终外观、抓取接触和 PC/Quest 联动仍需后续使用新构建在设备上测试。

## 本次验证结果

- 资源静态校验：65 份源提交网格逐字节一致，65 个预制体只改显示引用，206 个商品完整覆盖。
- 几何与布局回归：206 个商品几何记录、20 块支撑板、14 组堆叠与更新前一致；
  .NET 生产目录测试通过 207,214 项断言，全部九个原有布局哈希保持一致。
- Unity 2022.3.62f3 Android 和 Win64：均实际加载 65 份显示网格，验证 206 个商品碰撞体、
  128 个依赖哈希、九套布局及还原行为成功。
- 原生 Android Player 脚本编译成功：119 个程序集。
- 原生 Win64 Player 脚本编译成功：118 个程序集。
- 分析端 Unity 显示资源验证通过；32/32 回放测试与 13/13 布局回放场景通过。
  分析端临时测试依赖及恢复说明见对应工程同名文档。

代码、文档及预制体差异检查通过。新导入的 Unity mesh/meta 保留来源序列化文本中的空字段尾空格，
以维持源文件字节和 SHA-256 一致，不对来源资源做额外格式化。
