Version:1.1.2225 （发布稳定版本）
更新说明：
*)接口调整，更新依赖库 2.0.22.23
-)移除回调中的辅助打印消息
适配XINGYING/CONG2223以及以上

Version:1.2.3092
+)增加支持修改IP地址连接指定服务器
+)V1增加刚体平滑与Marker点平滑
+)增加半身模型支持
+)增加Csys选项，设定为Global, 内部转换为localPosition,localRotation
*)BoneNamingConvention：Cong由最小的15段关节增加到21段关节完整映射
*)位移数据单位转换为m（符合unity约定）
*)sdk更新至2.4.0.2957
-)移除非必要骨骼命名转换风格
适配XINGYING/CONG3034以及以上

Version:1.2.3226
+)增加Markerless名称转换
*)替换模型，面部显示正常
适配XINGYING/CONG3034以及以上

Version:1.2.3682
+)增加53人体贴点方式支持(CONG_53)
+)刚体增加（PositionOnly/RotationOnly/RotationAndPosition)选项支持，适用于VR
适配XINGYING/CONG3655以及以上

Version:1.2.3802
*)调整目标模型面向Z轴正方向，同动捕软件观察角度一致
*)修改Cong53命名转换适配最新多Spine骨架

Version:1.2.3866
*)修改Cong53命名增加SNeck

Version:1.3.4109
*）修改默认连接方式为V2
*）修改默认欧拉角选择顺序为ZYX

Version:1.3.4110
*)更新sdk版本至2.5.41.9
*)XingYing/Nokov/Markerless/No Convertion

Version:1.3.4296
*)适配最新人体命名规则（同MB）

Version:1.3.4318
b)解决2021.3.8f1版本（连接频繁失败）：
Illegal byte sequence encounted in the input.

Version:1.3.4638
+)增加android版本支持（armeabi-v7a ndkr23b）
+)增加手指支持转换规则：XingYingWithHand

Version:1.3.5128
+)使用CSNokovSDK

Version:1.3.5523
*)适配Markerless最新版本(XINGYING3.3.0.3611)

Version:1.3.5535
+)增加VRBody类型(9刚体骨架支持)
+)增加SDK局部数据的支持
b)修复5344：IL2CPP打包无法获取数据的问题