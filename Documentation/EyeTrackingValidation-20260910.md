# 13点眼动追踪评估任务

> 版本说明：下文保留 2026-09-10 的 v1 实现记录。当前刺激几何和指标已升级 v2，参见 [可见性与指标 v2](EyeTrackingValidation-VisibilityMetricsV2-20260911.md)；新任务需更新 PC 和 Quest 两端。

2026-09-10。采集端新增独立13点评估任务，复用当前Quest科研眼射线、可靠网络传输和实验记录目录。任务结束自动导出准确度、精密度及数据充分性报告。它测量当前佩戴、系统、SDK和场景条件下的应用眼动输出，不拟合纠偏，也不替代Meta系统眼动校准。

## 操作

1. 使用包含本次代码的PC采集端和Quest APK，进入实验场景，等待Quest连接和时钟同步就绪。
2. 调整头显佩戴，先在Quest系统中完成眼动校准。当前程序不能核实系统校准是否已完成。
3. 在采集主界面按 **F10**，或展开右下角 **13点眼动评估 [F10]** 后点击 **开始评估 [F10]**。
4. 头显显示10秒准备说明。随后站稳、舒适地保持头部稳定，注视白色十字，直到它移到下一点。每点5秒，共39次，名义总时长205秒。
5. 结束后恢复原实验显示，PC面板显示结果摘要和CSV路径。再次按F10/点击取消，或参与者按Quest **B/Y**，可取消并保存部分数据。

输入框有焦点时F10不响应；F9仍用于现有第一视角镜像。退出采集界面会取消活动评估。旧81秒眼动/头动任务、动捕空间预校准与本任务互斥，避免改变参考坐标或争用显示。

评估可以在正式 **Record** 期间进行，也可以先评估再开始Record。共用实验目录，分别拥有文件；评估按钮不启动或停止正式Record。记录中的`RecordAlreadyActive`、`RecordStarted`、`RecordStopped`标注两任务重叠区间。活动任务期间不能改保存目录，开始Record不会重置活动眼动任务的时钟映射。

## 固定协议

| 项目 | 当前默认值 |
|---|---|
| 布局 | 外层9点：方位角/仰角分别为−15°、0°、+15°的3×3；内层4点：(±5°, ±5°) |
| 参考坐标 | 开始时头部位置和朝向建立的固定世界球面，之后不跟随头动 |
| 球面距离 | 1 m；要求TrackingSpace单位缩放，1 Unity单位=1 m |
| 目标 | 白色十字，初始参考位置看去总角尺寸约0.7°；测量时黑底仅显示目标 |
| 顺序 | 每轮13点无放回随机排列，3轮；种子及39项顺序写入session.json |
| 时序 | 10 s准备，每点1 s稳定期+4 s测量期；进入下个点的时间以实际应用渲染边界为准 |
| 反馈 | 不显示参与者眼动落点，不等待gaze命中，不按误差大小剔除样本 |

此角度数组是本项目明确规定的13点布局。它参考文献图形，不能宣称是原作者逐点数组的精确复现。程序动态创建任务显示，不需要手动给场景挂载39个目标或切换Unity场景资源。协议支持更多距离/重复配置，但本次PC入口固定上述默认值，避免未经记录混用条件。

每点计时在应用目标后开始，实际总时长可能略超过205秒。目标更新和稳定期转换在`Application.onBeforeRender`处理；眼数据关联最近已完成渲染的目标状态，避免把换点之前的读取归入新目标。`TargetOnsetOvrSeconds`及`TargetUnityFrame`是应用可观测边界，不是头显光子出现时刻。旧目标仍可见时，最后一个样本的`TrialElapsed`可以略大于5秒，原值保留。

## 输出文件

每次运行单独新建：

`实验目录/EyeTrackingValidation_日期时间_唯一后缀/`

| 文件 | 内容 |
|---|---|
| `session.json` | 协议、种子、目标角坐标与顺序、距离/尺寸、时序、时钟含义和初始状态 |
| `EyeTrackingValidation.csv` | 全部应用眼读取，含准备/稳定/测量阶段；目标身份及位姿、左右/合成眼射线、SDK有效性/confidence、应用frame、SDK表达与读取时间、重复标志、TrackingSpace TRS、头部raw/render位姿及同步质量 |
| `events.csv` | 起停请求、Quest状态、正式Record重叠边界和写盘End计数；PC事件观察时间不表示传感器曝光时间 |
| `metrics.csv` | 每个测量试次×左右/合成眼的指标和质量字段，缺失指标留空 |
| `results.json` | 试次、13个目标和三种眼分组的完整报告及计算定义 |
| `completion.json` | 最终状态、设备/运行时版本、接收/写入/丢失计数、文件完成标志 |

`Completed`表示任务是否正常完成，`FilesComplete`表示文件是否成功排空关闭；取消时文件可以完整保存，但任务仍是`Cancelled`，结果的`Completed=false`。`QualitySufficient`独立表示是否满足软件的数据充分性条件，不能解读成眼动硬件达到某个准确度等级。

任务检查会话、连接、协议版本、连续序号和目标身份；连接/场景变化、重定位、TrackingSpace改变、SDK读取或渲染停顿、失焦/暂停、写盘失败、队列溢出均会停止任务并保留已有数据。旧APK不支持新消息时，PC超时提示更新Quest APK。

每个文件使用CreateNew，不覆盖既有采集；后台队列有容量上限，失败不会静默补点或把部分记录标成完整。

## 指标定义和限制

分析只使用预定的`Measuring`阶段，直接使用科研世界眼射线，不使用眼动显示点、raycast命中点、热图或原生注视事件DLL。合成眼使用采集端记录的左右眼合成原点/方向，且要求双眼有效。

对眼原点`o`、归一化眼方向`g`和目标位置`p`：

`t = normalize(p - o)`

`accuracy = acos(clamp(dot(g, t), -1, 1)) × 180 / π`

每个试次报告角误差均值、中位数和P95。目标方向及世界up定义水平/垂直残差轴；精密度为：

`SD = sqrt(sampleVariance(horizontalResidual) + sampleVariance(verticalResidual))`

`RMS-S2S = sqrt(mean(deltaHorizontal² + deltaVertical²))`

单位均为度，误差值越小越好。RMS只连接同一试次连续有效、不同SDK表达时间的相邻样本；SDK表达和应用读取间隔均需在(0, 50 ms]内。不跨无效、重复、缺口或目标切换计算，不插值、不平滑、不按误差删点、不设置confidence门槛。

SDK重复/无效读取仍原样记录。`TimeInterval*`描述试次内不同SDK表达时间的实际间隔，保留超过50 ms的间隔；另报大间隔数、时间倒退数及应用读取最大间隔。SDK表达时间不同不保证眼相机曝光不同。实际输出可能已经由Meta SDK平滑，因此结果是应用可获得输出的质量，不是未滤波眼相机噪声。

每个试次/每种眼的默认充分性条件：至少20个有效不同SDK表达时间；累计至少2秒连续有效相邻区间；有效且不同时间的样本数/测量行数至少50%。这些是可审计的软件条件，不是文献公认的仪器认证阈值。报告保留头位姿相对本试次首次有效头位姿的最大平移/旋转，不擅自根据头动剔除试次。

合格试次先等权汇总到目标，再对目标等权汇总；避免更新率高的点支配总体结果。不足的目标明确标识，部分汇总须连同贡献目标/试次数和质量标志阅读。`MeanTrialMedianDegrees`/`MeanTrialP95Degrees`是试次分位数的均值，并非把所有样本混在一起得到的分位数。JSON数值字段的默认零只有在相应`HasMetrics/HasPrecision/HasRms`为真时才是测量值。

本次实现在采集端生成专用结果；研究端现有EyesTracking/热图读取器尚不负责解析此专用文件。静态13点评估不依赖NOKOV，也不能据此估计眼动传感器时间延迟或保证全视野/所有距离性能。新任务需要更新PC和Quest两端；源码编译或自动测试不能代替参与者真机试采。

## 方法参考

- Wei、Bloemers、Rovira，IMX 2023：1 m球面、13点、每点5秒独立验证。[论文记录](https://www.psych.ox.ac.uk/publication/1525522)。本文角度布局为本项目定义。
- Aziz等，ETRA 2024：佩戴、视野与条件影响Quest Pro眼动数据质量。[作者预印本](https://arxiv.org/pdf/2403.07210)。
- Rocchi等，IEEE Access 2025：多个距离与头动条件。[论文](https://doi.org/10.1109/ACCESS.2025.3562672)。
- [Meta Eye Tracking文档](https://developers.meta.com/horizon/documentation/native/android/move-eye-tracking/)及[Khronos眼动时间语义](https://registry.khronos.org/OpenXR/specs/1.0/man/html/XrEyeGazesFB.html)。本工程Meta XR SDK版本72.0.0。

## 开发验证

本次最终验证：

| 范围 | 结果 |
|---|---|
| 生产统计、协议、后台writer，真实Unity CoreModule/Mirror引用 | 27/27；包含已知角误差/噪声、重复/缺口、39试次完整写盘，以及Flush/Dispose失败时独立关闭文件 |
| 新任务生命周期host | 23/23；生产新旧Manager，生命周期/时钟/网络为测试替身 |
| 旧81秒任务生命周期host回归 | 15/15 |
| Unity 2022.3.62f3实际PlayMode | 20/20，0失败、0跳过；新面板5、目标View5、旧第一视角4、显示隔离6 |
| GPU界面 | RTX 4060/D3D11真实Camera截图，中文完整、两个入口无重叠；使用专用测试场景，未连接头显或加载正式实验 |
| Desktop/Android生产代码 | UDP、Runtime、GameLogic、Assembly-CSharp共8个程序集编译通过，零错误 |
| Mirror IL后处理 | 两端均通过，每端验证20个相关自动生成读写方法，覆盖13点任务全部消息与嵌套样本 |

Unity测试程序集原本属于PlayMode，EditMode初次发现0个测试，未把0测试当通过。上述20项是随后真实执行的PlayMode结果。编辑器导入/动态字体测试造成的字体及OpenXR资源写回，已按运行前快照恢复；已有Catalog等无关改动保持原字节。

复跑命令（在VBSOED目录运行）：

```powershell
dotnet run --project Tools/EyeTrackingValidationSmoke/EyeTrackingValidationSmoke.csproj -c Release
dotnet run --project Tools/EyeTrackingValidationManagerSmoke/EyeTrackingValidationManagerSmoke.csproj -c Release
dotnet run --project Tools/EyeMotionCalibrationManagerSmoke/EyeMotionCalibrationManagerSmoke.csproj -c Release
./Tools/LegacyEyeCaptureCompile/Compile.ps1 -Profile Both
# 将上一条输出目录填入 -FreshCompileRoot：
./Tools/EyeMotionCalibrationCompile/VerifyBridges.ps1 -Profile Both -FreshCompileRoot <输出目录>
./Tools/EyeMotionCalibrationCompile/VerifyMessages.ps1 -Profile Both -FreshCompileRoot <输出目录>
```

Unity原生测试筛选：`Project.Test.EyeTrackingValidationOperatorPanelTests`、`Project.Test.EyeTrackingValidationViewTests`及旧第一视角/隔离fixtures；准确fixture全名及本次实际结果见归档XML。

详细证据与源码SHA-256保存在交接项目的`artifacts/eye_tracking_validation_13point_20260910/validation/`。本次没有构建/安装新APK，也没有执行Quest真机试采；部署前须重新构建更新PC采集端和Quest APK，并实测F10起停、完整39试次、退出恢复及一组正常采集。
