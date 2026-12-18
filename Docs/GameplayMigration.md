# Serve100玩法迁移范围

本轮业务参考固定为Serve100 `fd59e68ed6191d736476b5fc0689d2d737c60064`，S9A1首轮起点为 `2025a3f636fa28182d7482b23b26d72afaf6c1db`。参考源的实验、静态消费者和自测不等于当前候选已通过客户端验收；早先new100审计使用的其他固定版本不约束本次Serve100迁移。

实现保留Host、Protocol、Game、Infrastructure、Tests五项目。共享 `GameSession` owner和串行队列，使用 `LocalCharacter.Gameplay` 与 `LocalAssetsSnapshot`，复用同一prepared SQLite事务；没有搬入整套旧GameHandler、旧JSON存档、第二在线表或独立发奖通道。新增玩法字段采用[Skills](Modules/Skills.md)的一次性初始化政策，原有等级/stats/库存/钱包不重算，不补历史奖励。

## 当前能力表

“接入”表示正式代码、真实请求路由及存储边界已具备相应范围；客户端UI是否正确显示及交互，仍须对应候选的单独证据。下表不表示全部100玩法已迁移。

| 能力 | 当前支持 | 主要限制与依据 |
| --- | --- | --- |
| 普通资产与穿戴 | 冻结模板、独立UID、普通装备/堆叠、完整119核心、移动/拆分/合堆/交换、普通装备原生槽与actor穿戴投影 | 核对等级/基础职业/类别/容量；未知存量事实保留，普通新授予拒绝未确认强化/附魔/detail等；不能据穿戴字段宣称装备属性、打造玩法已完成。见[Assets](Modules/Assets.md)、[Equipment](Modules/Equipment.md)，当前规则入口 `LocalItemAssets` |
| 时装、宠物与宠物装备 | 完整153核心及专用详情、独立实例/详情UID、事务内宠物原生序号；真实19移动、穿脱、容量资格、登录和回城完整投影 | 不提供特殊商城购买、宠物饲养/进化/克隆或战斗效果；已有完整实例按冻结事实移动。见[SpecialAssets](Modules/SpecialAssets.md) |
| Gold/Coin/CERA与仓库 | 角色金币/复活币、账号CERA；角色个人仓库与全账号共享仓库移动，账号资产CAS；费用及物品共事务 | 个人容量默认152、账号容量默认0；未开放容量拒绝移动；没有容量购买、交易、拍卖或公会仓库。见 `LocalAssets`、`LocalAssets.Gameplay` 与[Storage](Modules/Storage.md) |
| NPC商店/销售/分解 | 当前受支持城镇NPC放置、角色及shop绑定白名单；金币购买、批量销售、普通装备NPC分解 | 拒绝特殊货币、交换、期限、限购、陌生配方/附加输出池；分解无色公式是沿用的本服兼容规则。见[Commerce](Modules/Commerce.md) |
| cash recoveryitem | 普通实物药剂记录、原生支付类型0（CERA），账号扣费与角色库存共同授予 | 券/期限/礼包/契约/装扮/赠送/限购/账号服务等拒绝；购买药剂不表示已迁移其使用、恢复量和冷却效果。见 `LocalCommerceCatalog`、`LocalCommerceExecutor` |
| 邮件 | 系统稳定key投递，完整普通附件保UID，金币/附件批量领取、读/收藏/删除状态及永久delivery receipt | 无玩家发信/附件交易入口；重复已领claim拒绝，未领资产不能删信；投递删除后重试不复活邮件。见[Commerce](Modules/Commerce.md) |
| 普通SP技能/快捷栏 | 本职业普通SP批次学习/退还、完整最终前置校验、主动快捷位交换、PVF明确初始授予及两树投影 | 不接TP学习/取得、固定或特殊技能、独立双build、客户端增量学习永久幂等；等级、转职/觉醒资格来自保存事实与PVF。见[Skills](Modules/Skills.md) |
| 任务/成长 | 城镇接受/放弃/对话、采集、父子链、位置条件；本地委托死亡/清房/通关推进受支持战斗目标；固定奖励+经验/逐级SP+有限觉醒+收据同事务 | 3145依据已接受任务选择真实任务maze1，普通地图不能代替76126；重复/账号/事件/问答/PVP/电影/使用物品条件及一般转职/二觉奖励拒绝。等级上限90，TP无新增规则。见[Quests](Modules/Quests.md) |
| 疲劳 | 北京时间每日06:00恢复，在线通知、离线选角补刷；入图扣1、首访新房扣1、回访及重放免扣 | 入图零疲劳拒绝，已入图非入场扣除最低0。刷新与用药资格见[疲劳恢复道具](Modules/FatigueItems.md)。 |
| 死亡/复活/回城 | 当前玩家自报死亡作为本服放弃存活政策，HP置0；复活币扣1与HP/MP恢复同事务；死亡10秒单调时钟回城，真实城镇位置确认后完整恢复投影 | 只处理当前玩家及当前run/cycle，旧timer/冲突报告不产生新变化；不是服务端伤害裁决，不产生怪物死亡/任务/掉落/通关资格。见 `LocalRevival`、`LocalRevivalModule` |
| 格兰迷宫、清房与结算 | 普通及受支持任务maze预热；独立run、连接内不复用actor、首次加载与缓存回访；本地客户端死亡→共同经验/任务/收据→清房过门→Boss117/46结算→69..72空奖池与回城 | 明确信任客户端伤害/死亡；完整身份和正文校验不提供逐击服务端裁决。已接入明确本服有限池规则的普通装备/金币掉落及43拾取；特殊战利品/实物翻牌、困难度和断线运行实例恢复仍缺少实现。见[Dungeon](Modules/Dungeon.md)与[Combat](Modules/Combat.md) |

普通与特殊资产拥有不同的原生详情和身份，均已接入同一会话、实际请求路由和共同持久化。保存与投影不代表特殊商城、宠物成长或战斗效果已开放。

## 依赖阻塞的玩法

以下证据的行号按上述固定Serve100提交核对；`Game/`、`Network/`、`Infrastructure/`简写均位于参考仓库的 `Server/Serve100/`，`Patch/`位于仓库根。它们是源码事实，不依赖玩家数据、运行时私有profile或原始抓包。

| 域 | 可参考的源机制与行证据 | 当前缺口与启用条件 |
| --- | --- | --- |
| 服务端逐击裁决与随机战利品 | `Server/Serve100/Network/Handlers/GameHandler.cs:532` 的op38仅校验/日志，`:543`接收客户端死亡报告；`:626`处理结算。旧输入没有形成服务端命中→HP→死亡链 | 当前明确采用本地委托39死亡来源，117/46只确认已提交死亡收据；未声称服务端逐击裁决。普通装备/金币掉落及43拾取已通过死亡/拾取两类永久收据和共同事务接入有限池本服规则；特殊掉落及翻牌实物仍需实际资源和独立验收，不能沿用ForceClear或固定4000经验 |
| Solo Anton | `Game/Session/GameSession.cs:21`（完整前缀为 `Server/Serve100/`）按10200判攻坚频道；`Network/Handlers/GameHandler.Anton.cs:95` 分派650～662；`Game/Raid/AntonRaid.cs:40`、`:59`、`:67`、`:138` 有阶段/时限/visit token/已完成访问；`Game/Raid/AntonRaidService.cs:43`、`:49`、`:78`、`:90` 有周四06:00周界、券消耗和预冻结奖励 | 当前启动工具与频道入口固定7001/10019，无真实攻坚选择/10200流程。源Anton handler`:173`只检查SettlementStarted，`:127`的654客户端operand直接影响护盾；不能据此解锁攻击或发奖。须真实入口、完整原生通知消费、权威阶段资格；稳定instance/visit/phase资格、扣券/时间/周计数和冻结奖励/永久receipt同资产事务。源Service`:94`按type去重的raid账本不能直接当永久完整收据 |
| 同账号Companion | `Network/Builders/CompanionPackets.cs:10`、`:13`明确专用DLL的PRJ1/v3、0x7F41；`Infrastructure/CompanionControls.cs:52`冻结同账号离线快照；`Infrastructure/NativeCompanionEvidence.cs:130`核对PID/source/revision/fingerprint/发送后tick的status4；`Game/Characters/CharacterService.CompanionProgression.cs:17`、`:30`、`:53`将来源/owner/收据共同提交 | 旧源有真实专用consumer，当前启动脚本未启用/安装/验证其helper和配套16职业私有AIC/KEY资源；不是普通actor包可替代。源 `Patch/Launcher/Launcher.cs:38`需--companion或专用环境开关；`Network/Handlers/GameHandler.Companion.cs:24`仍标gameplay_verified=false，`Patch/CompanionProjection100/README.md:46`明确实际召唤/战斗/属性/死亡/换房/回城/退出待验。须匹配当前启动器的完整客户端确认链与验收，稳定投影/奖励事件，多个同账号离线角色expected revision CAS共同外层事务；不得直接沿用generation+seed收据或旧自动技能/任务同步捷径 |

当前[客户端工具](../ClientTools/README.md)只检查匹配外部启动器并传 `--project` 与 `--server-verified`；`ClientTools/Start-Client.ps1:29`约束7001/10019，`:80`的参数没有开启Companion。脚本缺少该能力的验证链不等于断言外部二进制绝无对应代码；当前没有可据以启用的完整证据。为这些依赖阻塞域没有新增空生产接口、伪成功或测试注入奖励入口。

## 共同事务与验收口径

技能、任务、购买、邮件、疲劳与复活共用持久化owner和 `PrepareGameplayChangeAsync`，核对完整before、租约/revision以及提交前实际材料化的全部profile/资产/钱包/收据。创建UID在实际事务内完成，未知COMMIT退休owner，已提交而回复失败由重连恢复，不撤销或再发奖励。系统邮件与任务领取使用各自稳定永久身份；普通购买仅遵守同连接即时重放，技能增量请求没有永久幂等承诺，各域不会把消息序号统一解释成业务资格。

组合流程包括旧角色一次初始化→城镇资产/技能/任务投影，商店或邮件→同一背包采集资格，任务完成→材料/奖励/等级/SP/技能及完整资产投影，入图/新房→共同扣疲劳，死亡/复活/回城→同run/cycle与恢复投影。规则及SQL共同提交不自动证明原生窗口已刷新或游戏行为已正确消费。

历史基础首房间用户确认与本轮新增能力分开。当前新增能力的自动规则、隔离SQLite、独立协议、真实TCP及实际PVF验证以最终候选报告记录；原始兼容回放仅在显式外部证据时运行。客户端UI、远端平台和未执行测试分别填NOT_OBSERVED、NOT_RUN，不能用Sent、自测存在、安装成功、resource-ready或source的实验实现替代验收。验证约定见[Testing](Testing.md)。
