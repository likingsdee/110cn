# 修复前读哪些文档、从哪里下手

首次进入仓库先读[AGENTS](../AGENTS.md)和[CONTRIBUTING](../CONTRIBUTING.md)的适用规则，明确要修的具体行为；后续按模块和新变化补读，复用未变化的规则与证据。支持范围有疑问时再查[Features](Features.md)。简单修复简述触发、预期、实际和必要验证即可；较大功能按[任务模板](Templates/FeatureTask.md)补齐成功/拒绝及依赖，不要求本地小修复先走完整Issue/PR流程。

| 要修什么 | 模块说明 | 第一处代码 | 继续追踪 |
| --- | --- | --- | --- |
| 频道/本地账号 | [Entry](Modules/Entry.md) | [LocalEntryModule](../Server/src/Serve100.Host/LocalEntryModule.cs) | ChannelEntry、LocalEntry、ChannelProtection |
| 名称/建角/列表/选角/退出 | [Entry](Modules/Entry.md) | [LocalEntryPackets](../Server/src/Serve100.Protocol/LocalEntryPackets.cs) | LocalEntryModule → LocalEntryExecutor → LocalEntry存储 |
| 进出房间/艾尔文/移动/返回点 | [Town](Modules/Town.md) | [Game LocalTownRoutes](../Server/src/Serve100.Game/LocalTownRoutes.cs) | 字段解析、资源路线、保存、通知和消费者 |
| 格兰入口/选图/副本首房间加载 | [Dungeon](Modules/Dungeon.md) | [LocalDungeon](../Server/src/Serve100.Game/LocalDungeon.cs) | LocalDungeonCatalog → LocalDungeonFlow → 原生读取与启动器兼容 |
| 命运的抉择Ⅱ入口、阶段、养成和收藏奖励 | [Fate](Modules/Fate.md) | [LocalFate](../Server/src/Serve100.Game/LocalFate.cs) | 冻结活动资源 → owner命令与共同事务 → [活动协议](Protocols/Fate.md) → 用户实际画面 |
| 已保存武器不显示/重连后丢失 | [Equipment](Modules/Equipment.md) | [LocalEquippedWeapon](../Server/src/Serve100.Game/LocalEquippedWeapon.cs) | LocalEntry存储 → Host角色适配 → Roster/Mode0/Mode1/Mode3 |
| 普通武器穿脱/包格交换/背包刷新 | [Assets](Modules/Assets.md) | [LocalAssets](../Server/src/Serve100.Game/LocalAssets.cs) | op19请求与11/9字节ACK → 单owner prepared事务 → NOTI13/14/Mode1；未知119字节保留，首次城镇投影与重复同步分开 |
| 普通背包丢弃断线/数量未扣/重选恢复 | [Assets](Modules/Assets.md#普通背包丢弃) | [LocalInventoryDiscard](../Server/src/Serve100.Game/LocalInventoryDiscard.cs) | 非空C18与活动空上报分流 → 冻结资源许可与来源 → Commerce共同事务 → 完整ACK18和绝对背包 |
| 消耗品拖入快捷栏提示空间不足/快捷用药不扣数量 | [Assets](Modules/Assets.md#物品快捷栏与获取落位)、[Potions](Modules/Potions.md) | [LocalItemQuickSlots](../Server/src/Serve100.Game/LocalItemQuickSlots.cs) | list0/3～8与65～120共用UID → op19位置及当前数量 → 保存/重选 → op44真实扣除与清槽 |
| 面板或普通攻击伤害异常 | [Combat](Modules/Combat.md) | 先核对角色/武器初始化与匹配客户端计算 | 区域增益、动作倍率、目标属性、取整、压缩及同次扣血；服务端战斗计算尚未实现 |
| 普通药水不恢复、未扣除或冷却异常 | [Potions](Modules/Potions.md) | [LocalPotionModule](../Server/src/Serve100.Host/LocalPotionModule.cs) | 44请求/回调 → 冻结PVF恢复规则 → 来源与场景资格 → 数量/恢复/冷却共同事务 |
| 半包/粘包/坏CRC/收发队列 | [Framework](Modules/Framework.md) | [PacketCodec](../Server/src/Serve100.Protocol/PacketCodec.cs) | FrameAccumulator → TcpServer → Routing |
| 保存失败/重连不一致 | [Storage](Modules/Storage.md) | [MySqlStateStore.LocalEntry](../Server/src/Serve100.Infrastructure/Storage/MySqlStateStore.LocalEntry.cs) | owner/epoch/revision、COMMIT、GameSession发布 |
| 资源缺失/职业属性/区域定义 | [Resources](Modules/Resources.md) | [PvfResourceProvider](../Server/src/Serve100.Infrastructure/Resources/PvfResourceProvider.cs) | LocalCharacterTemplates / Infrastructure LocalTownRoutes |
| 技能、其他背包物品、任务等当前缺失功能 | [Development](Development.md) | 先确认客户端请求/消费者和资源 | 定义真正依赖，再沿现有五项目接入；不预猜opcode |

## 一次修复的必要步骤

以[效率优先的修复流程](../CONTRIBUTING.md#效率优先的修复流程)确定执行次序；以下步骤只应用本轮需要的部分。先用最小故障用例确认修复，再覆盖实际关联风险；已有结论足够时立即实施，避免持续补查不影响本轮的问题。

1. 先复用已有复现、日志和匹配输入证据；需要新的帧证据时用CAPTURE保存完整帧/操作时间。没有请求时检查客户端按钮条件或缺少初始化通知，不默认启动客户端验收。
2. 沿受影响路径定位故障：拆帧 → 字段解析 → 命令 → Game规则 → prepared事务 → 状态发布 → 回复/通知 → 客户端读取。已有定位证据时直接核对相应边界，不每次重走全部环节；只有缺少匹配证据且需要客户端分析时再用REA。
3. 改规则前确认输入、资格、消耗、结果、重复/失败、保存和恢复，未知语义登记待验。跨模块资产变化同一事务。
4. 按[Testing](Testing.md)编译并运行受影响模块或用例；共享依赖变化补实际调用方与组合边界，完整basic/full按需要显式选择。匹配客户端和游戏内验收默认交给用户，自动用例、原始兼容和UI分别记录。
5. 更新所属模块与必要协议文档，必要验证通过后本地提交并交付最终行为、真实命令/结果和用户待验项，不等待非阻断优化或未观察的UI。缺失依赖不能通过空接口或虚构成功回复隐藏。

客户端已有但服务端没有的能力可以依据客户端发送/读取、PVF及实际帧补齐；旧源码不是必备输入。新设计与已证实的原生行为分开，涉及新UI或客户端未知协议时明确配套客户端要求。
