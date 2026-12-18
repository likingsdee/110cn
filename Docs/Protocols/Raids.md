# 攻坚队协议

本页记录[普雷、希洛克与奥兹玛](../Modules/Raids.md)的消息边界。字节实现见 [LocalRaidPackets](../../Server/src/Serve100.Protocol/LocalRaidPackets.cs)、[LocalRaidRecruitPackets](../../Server/src/Serve100.Protocol/LocalRaidRecruitPackets.cs)、[LocalRaidPartyPackets](../../Server/src/Serve100.Protocol/LocalRaidPartyPackets.cs) 与 [LocalRaidStagePackets](../../Server/src/Serve100.Protocol/LocalRaidStagePackets.cs)。原生解析能力不授予角色、团长、run、清图或奖励资格；这些资格由当前会话与共享攻坚队 owner 复验。

## 证据与表示

既有招募／分队条目复用来源仓库 `7d7de62f9069688243dbcf520d17d638b200cf57` 已核对的 DNF.exe SHA256 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`、ImageBase `0x140000000` 及相同可执行节快照；后续竞拍补证见末节。以下地址均为 RVA，整数均小端；表内长度是解码后的业务包体，不含公共帧头。客户端 UI 为 `NOT_OBSERVED`。

文本是原生当前代码页转换后的原始字节，使用 U32 字节长度，不含 NUL；不是 UTF16 或固定 UTF8。攻坚队标题上限255B，第二姓名字段上限16B。解码器拒绝截断、附加尾和越界长度；raw 字段保留位模式，不据字段名推导业务规则。

## 客户端请求与命令回复

请求均为 Game/C2S/class1，回复沿用同 opcode 的 S2C/class1。

| opcode | 请求完整包体 | 回复边界与发送依据 RVA |
|---|---|---|
| 650 | U8 requestKindRaw，恰1B；已证初次0、刷新1，无 raidType | 成功01，失败00/U16 error；02D5364F..02D5367A |
| 652 | U8 cardKindRaw/U8 slotRaw，恰2B | 成功01；翻牌动画点选确认 |
| 654 | U32 key/U32 value/U8 mode，恰9B；mode仅0/1/2 | 无新增 ACK；02D537C0..02D5383F |
| 656 | U8 raidType/U32 titleBytes/title/四个U8 single、hard、singleSubtype、recruitRoles | 成功01/U32 raidId，失败00/U16 error；0318E262..0318E303 |
| 657 | U16 memberUid，恰2B | 成功01/U8 notificationRaw；失败00/U16 error；02D536A0..02D5371F |
| 658 | 空，恰0B | 成功01；失败00/U16 error；error17或217后必须有U32 count/U32[count]；02D444F9..02D4451D |
| 659 | U8 action/U8 raidType，恰2B；已证action0，无raidId | 成功01或失败00/U16 error；登记分支，不当作列表查询；031919BE..03191A00 |
| 660 | U32 raidId，恰4B | 成功01，失败00/U16 error；断线重连进入原攻坚队 |
| 661 | U32 action/U32 memberUid/U32 value，恰12B | 成功01或失败00/U16 error；0234700D、02347B60、02D4A710 |
| 662 | U8 raidType/U32 titleBytes/title/U8 option，恰6+标题长度 | 0318D12C..0318D18E；不虚构未闭合的专用成功尾 |
| 1634 | U32 actionRaw/U32 partySlotRaw/U32 areaKeyRaw，恰12B | 无C2S ACK，变更经N1583广播；0234A223..0234A24F |

C654 的 mode0/1/2 分别为赋值、加、减；请求没有 raid、party、run、actor 或操作代次。Host 只把已支持的 mode0 来源值绑定到调用者当前真实 run/room fence，再由 Game 来源消费者验证 Ready 成员、控制器、Boss、key 与值域。只向客户端投影已提交的符号效果，不回声任意请求。ACK658 明细仍为 raw，不解释为物品或成员 ID。

普通创建模式为0/0/0，引导为1/0/0，困难为0/1/0，小队为1/0/3。招募角色掩码 bit0/1/2 来自 dealer/synergy/buffer；解析成功不放开当前来源和费用规则未支持的模式。

建团成功时，团长须先收到同一团号的 N578 action0 完整资料与成员，再收到 ACK656。100 版 ACK656 在 02D35B7B 读取团号，02D43F4E 保存当前团号，02D43FAA..02D43FBD 立即用它打开窗口 0xCE。N578 action0 在 02D3D053..02D3D09B 查找或创建对象、读取资料和成员并登记。进等待区仍属同一个团时刷新完整资料；action1 会在 02D373A3..02D373B3 清除当前对象引用，留给实际离团或换团。

团本频道进入就绪状态后发送一次 N1220（class0，正文 U8 零）。04F9C978 注册 04F9DF40，读取一个字节后经 02D36FA0 记录客户端时钟。团本窗口在 0319227C／031A04E9 调用 02D4E100，时钟尚未初始化或未满 3000 毫秒时显示文本 0x5E1「请稍后再试」。普通目录刷新不重发该通知。90 版卢克的同类通知是 N1228；此处编号和读取逻辑取自 100 版匹配快照。

攻坚队搜索窗口 031923B1 调用 02D52BF0 发送 C825。kind0 带 U32 起始行、排序项、方向、本频道、排除进行中、招募职业掩码（各 U8）、3 字节结构体填充和长度前缀标题。每页 33 行；填充在实际客户端可能非零。03191A7A..03191C1A 的排序控件依次为网吧、频道、队名、阶段、人数、模式，默认按人数。目录取当前频道具备招募资格的实际攻坚队，按标题、招募职业、起始行和排序生成本页；同频道、招募中及未登记的网吧标志在此目录内均相同。

客户端 C1 版的 RaidModeSelectWindow 用选项 3 表示 single（RVA 021E2C2C）；希洛克模式表将选项 1、2 写为频道类型 67（021E70CA、021E71AF），选项 3 写为 68（021E729A、021E72AC）。选择窗口先比较当前频道类型（021E24F9）。需要切换时，按目标类型筛选频道目录（02E52DC0）；遍历后没有可用项就显示 67143「频道切换失败。请再次尝试」（021E26F3、021E2835），此时还没有 C656 建团请求。目录必须发布类型 68，连接后使用对应频道身份。类型 68 的传输端口为 10068。

同版客户端将奥兹玛 76 和 78 分派到同一菜单。普通选项 1 的目标是 76（RVA `021E616A`），引导选项 3 和小队选项 6 的目标都是 78（`021E6271`、`021E635C`）。跨频道开关在 `021E24E4` 检查，启用后才比较当前频道。在普雷 50 和漩涡 45 的菜单中，普通和引导均关闭该开关（`021E6698`、`021E66C8` 和 `021E4D68`、`021E4ED6`）。半团本使用各自的建队模式，魔界大战 54、洞察之眼 63、流放者山脉 72 和黑鸦周常 73 的引导均可在该频道建队。

云服登录器 0.2.7 通过 HTTPS 请求启动授权时携带 `sirocoGuideChannel=true` 和 `ozmaGuideChannel=true`，让网关返回含 10068、10078 的端口列表。0.2.6 仅请求含 10068 的列表，更早版本沿用原列表。滚动更新时，登录器将网关实际授予的完整列表交给直连组件。

N743（02D2FD72 注册 02D3DA60）才会填充搜索窗口并解除等待。客户端先读 U32 总数用于计算页数，将下一 U32 截断到总数并缓存，再读 U32 本批行数。服务端前两项均给出匹配总数；每行复用完整攻坚队资料，加 U8 真实人数和逐成员 U8 分类／U32 原字段。共享名册尚无已核验的个人职业定位，两项保留零值。N577 继续用于频道目录。C825 kind1 只有一个字节，来自独立待机成员窗口 031A00BC；N742 的 U32 登记人数与每人 64 字节由 02D3DED0 消费，随后回调同一窗口 031A3840。当前 C659 未开放登记，因此该分页以空名册应答。

## 招募、子队与 peer 身份

110CN 巴卡尔的队员右键菜单 145 发送 C661 的三个 U32 为 `1, 目标 UID, 0`。仅当前团长可委任本团其他在队成员，沿用兼容动作 4 的 N578 团信息、成员和 N577 列表更新。委任保留各分队和小队长。移回待编队使用 `0, 目标 UID, 0`，攻坚中仍拒绝。

| 消息 | 完整解码包体 | 边界 |
|---|---|---|
| C10 kind10 | U16 targetLeaderUid/U8(10)/U32 summaryRaw/U16 auxiliaryRaw/U32(0) | 恰13B，02D513E0 |
| C11 kind10 | U16 applicantUid/U8(10)/U32(0) | 恰7B；普通申请审批 |
| C11 kind0 | U16 targetUid/U8(0)/U32(0) | 恰7B；N581触发的真实子队确认，02D5297C/98 |
| N7 kind10 | U16 applicantUid/U8(10)/U32 summary/三个U16 raw；type76再有三个U8 raw | type50/67为13B、type76为16B；0342FE10 |
| ACK10 | 成功01；失败00/U16 error/U8(10) | 不给成功分支附加尾 |
| ACK11 | 成功01/U16 uid/U8 variant；失败00/U16 error/U8 variant | 审批variant10，自动子队variant0；两分支均不可省略variant |

N7 之前必须让收件人具有申请者真实 Mode0 UID 信息，不能用 Mode1 创建缺失的角色缓存。N9 仅投影同一真实 N1 group/channel 下、已知 UID 的1～4人子队；物理槽0～3与 UID 分别唯一，保留完整 raw 头和尾。N9 自定义标题上限独立为63B：03407410向04FB41D0传入容量0x40，长度≥64会走不消费文本的分支并错位后续字段；不沿用其他攻坚队标题消费者的255B上界。子队不是第二份攻坚队成员身份；退出子队不自动退出攻坚队。

普通普雷的 C661 只调整攻坚编队和座次。成员到同一船侧形成实际战斗小队后，服务端才向队员投递 N11（地址）、N9（小队名册）、N11（更新名册上的地址）和 N26（队长槽位）。普通希洛克和奥兹玛在 C658 成功扣票并冻结编队后按此顺序连接，单人队只需名册。同一频道里的其他攻坚团、异队成员和已离队的连接均无权使用该队的中继。端点登记可以先完成，也可以在实际成队后补齐。

## 服务端通知

均为 Game/S2C/class0，计数和全部条件尾必须完整。

| opcode | 完整解码包体 | 消费者 RVA |
|---|---|---|
| 570 | U8 count/(U32 key/U32 value)[count] | 02D41010 |
| 571 | U8 count/{U32 dungeon/U8 kind/U8 uidCount/U16[uidCount]}[count] | 02D3B1A0。kind 1、2 将一队 UID 追加到地下城，2 为静默追加。kind 0、3 按 UID 从各队移除成员并删除空队，0 为静默移除（02D49880）。kind 4 发送通关提示。空 UID 列表无法移除仍有成员的队伍。 |
| 572 | U8 prefix/U8 count/(U32 dungeon/U8 state)[count]/U32 tail | 02D3BE30 |
| 573 | U32 dungeon/U8 unused/U8 state，恰6B | 02D3AEA0 |
| 574 | U8 state/I8 substate，恰2B | 02D41590 |
| 575 | U8 prefix/U32 textBytes/text，5+L，L≤255且无NUL | 02D3C900 |
| 576 | U16 uid/U8 state，恰3B | 02D3C780 |
| 577 | U32 count/{RaidMetadata/U8 listRaw110}[count] | 02D3C0A0 |
| 578 | U32 raidId/U32 action/动作尾 | 02D3C9D0 |
| 581 | 空 | 02D3A5C0按团本类型播放原生开战倒计时动画，普雷另进02D3A720甲板分支 |
| 583 | I8 keyKind/U32 keyIndex/U32 A/U32 B，恰13B | 02D413C0 |
| 584 | U8 key/U32 remainingSeconds，恰5B | 02D3E740 |
| 585 | U32 count/(U16 realMemberUid/U8 A/U16 B)[count] | 02D3BEE0 |
| 587 | U8 rewardKind/U8 playerCount/{玩家及翻牌条目}[playerCount] | 02D40020 |
| 588 | U8 resultKind/U8 phaseIndex/U32 clearSeconds/U16(0)/U8(0)/U8(0)，恰10B | 阶段结果。服务端发送 0 表示通关，1 表示失败。客户端在 02D3E94D 先按结果分支，再按阶段和团本选择提示及演出。 |
| 823 | U32 raidId/U8 raidType/U16 remainSeconds，恰7B | 断线保留槽位查询回执 |
| 1583 | U32(4)/U32 actionRaw/U32 partySlotRaw/U32 areaKeyRaw，恰16B | 023479B5..02347AB5（普雷状况板目标标记） |
| 2066 | U32 count/{U32 uid/U32 current/U32 max/U8 inChaos}[count] | 奥兹玛理智实时同步 |

普通普雷的 N574 在 02D41590 读取状态和子状态，随后转到 02347200。状态 2、子状态 0 会走 023475CC 的第一阶段初始化分支。服务端在准备期间发送 (1,0)，开船时发送 (2,0)，再以 N23／N24 通知成员进入中央甲板（59/3）。第二阶段使用 (2,1)。

希洛克引导的 N588 带实际阶段索引。N587 的首字节经 02B969C0 映射奖励类别，0 和 1 均进入组 0，3 进入组 2。希洛克消费者 02B97930 经 02B9A4D0 将这两组分别交给选牌和个人奖励控件。02D40B46 检查组 2，02D40F13 检查当前场景和已有窗口，随后可打开 0x320 奖励窗。成员从战斗房间回城时，服务端在 C35 确认并完成 N120 场景恢复后发送阶段结果，依次投递已获得的 party_card（0）和 squad_item（3）。每项都来自该成员冻结结算中实际获得的物品及数量。

攻坚阶段或总时限耗尽、失败关闭已提交时，战斗房和等候区成员先收 N23/N24 返回招募区。C35 确认、N120 恢复场景后，服务端发送一次 N588 失败结果，再发送 N578 解散。已在招募区且无需切场的成员直接接收结果。

N570 的 count0 不修改；显式 key0/value0 清空符号表并提前退出，不能互换。N572 的最终 U32 即使空列表和零值也必须存在；副本状态 open/close/hide/clear 对应0/1/2/3。N578 action0带完整 metadata和成员、1删除、2完整metadata、3成员、4固定八字节状态尾，不能以差量代替收件人首次完整投影。N582消费者未闭合，不猜测发送。

奥兹玛引导从副本回城结算时，客户端先以 C35 确认回城。一阶段切二阶段时，服务端完成 N120 场景恢复后先发送二阶段开场 N574(2,1)，再分步发送带阶段索引的 N588、启动横幅播放的 N574(3,0)、启动全屏翻牌面板的 N574(4,0) 与实际发放的 N587，避免 N574(2,1) 清空刚写入的一阶段翻牌数据；二阶段在回城恢复后同样按 N588、N574(3,0)、N574(4,0)、N587 顺序分步投递，再延迟发送 N578 解散。组队翻牌奖励 `party_card` 使用类别 0，个人奖励 `squad_item` 使用类别 3。有两类奖励时先发组队奖励，缺少某类奖励时省略对应列表。希洛克与奥兹玛引导的最终结果已提交、展示尚待投递时，同一角色在同一服务进程内重连原频道并确认进入招募区，可补收该次结果和奖励列表。补投复用原结算与领取收据。

N581 空正文使用已建立的攻坚队选择动画。匹配客户端 RVA 02D3A960 的跳表覆盖安徒恩、卢克、超时空漩涡、普雷、希洛克和奥兹玛。类型6、7分别使用 `UI/Raid/Siroco/Siroco_Message/Effect/Ani/m_countdown.ani` 和 `Contents/2021/Ozma_Raid/Xui/Message/m_countdown.ani`。首次确认扣票后投递 N574(1,0)、N581、N583(7,99999) 和 N584(1,剩余秒数)，随后投递初始符号和地下城列表。重连或补齐快照仅同步剩余计时，开战动画只在首次准备时发送。

N585 每真实成员一行。A0表示数量不足、A1匹配本地足量；A2仅证实跳过校验，不作业务成功。B保留U16位模式，不足分支按signed16比较；足量显示饱和32767只是本服投影政策，Game仍保存完整数量。N583 type3使用B为相对秒，type6/7使用A为与N1一致的Unix秒截止；时钟与挑战代次由Game复验。

匹配N583消费端在02D413FC以`movsx eax, byte ptr [rsp+68]`读取类型。普雷已知四座魔塔的普通族500来源时钟保留于VM，通过220～223位置／截止符号同步；不为其构造截断的N583键。该窄过滤不改变其它计时器的范围检查，完整规则见[团本模块](../Modules/Raids.md)。

共享副本开始复用 [LocalDungeonPackets.StartShared](../../Server/src/Serve100.Protocol/LocalDungeonPackets.cs)：普通 Start 包体与完整原有字段不变，仅把最后的单人 FF 替换为收件人真实物理槽0～3。消费者033E3738读取，03F99CF0解析，033E3797比较本地actor。不得把攻坚队全团顺序当作四人子队槽。

独立合成字节、来源规则及真实TCP测试分别验证对应边界；通过结果由实际测试输出记录。协议能力、当前资源绑定、MySQL提交与游戏内显示分别验收，不用单层测试结果代替其他层。

## 竞拍

[LocalRaidBiddingPackets](../../Server/src/Serve100.Protocol/LocalRaidBiddingPackets.cs)沿上述相同 DNF.exe SHA256补证；匹配 `.text` SHA256为 `DBF5826883B138768F3698A6823976DFAAEACEB620291527D7E391D602AA2EA1`，地址仍为 RVA。

| 消息 | 完整解码包体 | 匹配消费者／发送器 |
|---|---|---|
| C1901 | U8 kindRaw／U32 price，恰5B | 00231280；002312DE写U8，002312ED写U32 |
| ACK1901成功 | 01／U16 UID／U32 nameBytes／name／U8 lotIndex／U32 rawA／U32 rawB／U32 price／U8 outcome，21+L B | 0022CDB0，0022CDEE～0022CE45完整读取 |
| ACK1901失败 | 00／U16 error，恰3B | 0022CF88失败清除pending；不读取成功尾 |
| N2067 | U32 template／U32 raw4／U32 initialPrice，恰12B | 0022D3B0→00230610 |
| N2068 | U32 count／{U32 template／U32 count／U8 tierRaw}[count] | 0022D060→00230110 |
| N2069 | U32 count／{U16 actualUID／U8 eligible}[count] | 0022D1B0→00230CA0 |

姓名是当前代码页的U32长度原始字节，最多31B且无NUL。C1901 kind0来自快捷加价，kind1来自手输／大额确认，不能解释为放弃。成功outcome0更新最高价并重启计时，1表示有人拍得，2表示无人出价；UID0／空名只用于真实无人拍得结果，不捏造参与者。

N2067消费者递增当前拍品序号，核对对应template；第三U32在该拍品首次开始时保存为起价，第二U32在完整函数未使用，本服reserved0。超出完整拍品数组的最后一次N2067走原关闭分支。N2068按template创建完整物品显示对象、按第二U32设置数量；第三字段在008A329A／010340A1进入结果显示行，008A334D取显示tier最大值，不能称为未消费字段。0089F5A6→0089FD42将初值设0；008A7F59～008A7F86对0走合法普通计时／绘制分支，对1、2／4另开品质横幅。本服竞拍使用neutral0，不推断PVF尾列映射，也不写物品稀有度。

ACK rawA／rawB进入0022DC50的72B历史记录+0x34／+0x38。历史vector全部消费者为初始化／析构／append、0022E6C0只取+0x3C价格、0022EB50只取UID、0022F911重放最后一行；重放再次进入00230850。该应用函数仅存两项raw，显示002371D0只消费价格参数，rawB不传入、rawA参数不读取。因此本服发0是明确展示政策，不是已恢复的原商业语义。

C1901不含auction／lot／request ID。原意图重放、当前完整发送fence及无法区分的旧帧边界见[竞拍规则](../Modules/RaidBidding.md#原生展示及边界)，不得把新接收时刻的当前lot冒充客户端选择证明。
