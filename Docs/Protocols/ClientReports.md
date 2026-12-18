# 客户端连接检查与报告

实现为 `LocalClientReportPackets`、`LocalClientReportModule`，在正式 `GameplayRoutes` 组合中注册下述27个 Game/C2S/class1编号（其中194与 `LocalVideoCommunicationModule` 共享入口：`362+5×tailCount` 周期遥测走只读观察，短正文保留旧版兼容视频通信分支）。包体不含帧头、CRC或线上填充。没有更改未知协议的通用分发，也没有接入新的佣兵、IGA、公会或第三方登录业务。

## 读取和回复边界

| C | 本版命令名 | 完整正文 | 当前行为 |
|---|---|---|---|
|1270|CHECK_USER_CONNECTION|空|持久owner/epoch读核验，无回复|
|123|CHARACTER_STATISTIC|6×U32，24B|只读统计|
|171|CLIENT_SPEC_STATISTIC|U8 kind/U8 flag/U8 count=4，随后4×(U8/U32/U32)，39B|只接此已证形态|
|1256|LOG_CONNECT_PROCESS|13B不透明前缀/U32 stage/U32 elapsed，21B|只读启动阶段报告|
|1314|LOG_DOMAIN_CONNECT|13B不透明前缀/4×U32，29B|只读连接报告|
|1563|CLIENT_BEGINNING_MEMORY|U32 N，随后N×(U32/U32)，4+8N|只读内存指标，本服上限64行|
|1134|FRAMELAG_PER_DUNGEON|U32 N，随后N×(U32/U32/U8/U32/U32)，4+17N|只读副本帧延迟报告，每批最多55行|
|468|COMPATIBILITY_INDEX|U8/U8/U32/4×U16/U8/U8，16B|只读兼容指标|
|585|SECURITY_STATUS|按下表子型|仅记录已证结构；未知子型明确Unavailable，无成功回复|
|433|MERCENARY_INFO|U8 N，随后N×U8 ID，1+N|佣兵业务Unavailable，ACK433=`00 0000`|
|943|REQ_IGA_VER|15B不透明正文|IGA业务Unavailable，ACK943=`00 0000`|
|1566|CLIENT_COUNTER_1566|U32，4B|只读观察，无回复|
|744|CLIENT_STATISTICS_744|固定744B（37行）|只读观察，无回复|
|1419|CLIENT_STATISTICS_1419|U32/U16 N，随后N×42B（0≤N≤64）|只读观察，无回复|
|1280|WISH_ITEM_INFO|U32，4B|只读观察，无回复|
|1281|WISH_ITEM_LIST|U16 N，随后N×11B（0≤N≤64）|只读观察，无回复|
|250|CLIENT_STATISTICS_250|U8/7×(U16/U32)/U16/U32/U16及不透明尾部，至少55B|只读观察，无回复|
|279|NOTICE_LIST_REPORT|U8 count及剩余字节，至少1B|只读观察，无回复|
|194|PERFORMANCE_TELEMETRY_194|361B头部/U8 tailCount，随后tailCount×5B（0≤tailCount≤64，362+5×tailCount）|周期性能遥测只读观察，无回复；短正文保留视频通信兼容入口|
|862|CLIENT_REPORT_862|U8，1B（如`FF`）|只读观察，无回复|
|1499|SEARCH_GUILD_RANKING|U32，4B（如`01000100`）|只读观察，无回复|
|1532|CLIENT_REPORT_1532|U8 count，随后count×(U8/U16/U8)（1≤count≤64，1+4×count）|只读观察，无回复|
|1927|TENCENT_CLOUD_SYSTEM_LOGIN_CHECK|固定17B（仅限Game/C2S/class1）|只读观察，无回复；不影响未央S2C/class0 N1927|
|465|CLIENT_REPORT_465|6B或10B|只读观察，无回复|
|417|CLIENT_METRIC_417|U8=0/U32 len，随后len字节可见ASCII（`0x20..0x7E`，5+len）|埋点字符串只读观察，无回复|
|682|CLIENT_EXIT_STATUS_682|U8，1B|异常/退出状态只读观察，无回复|
|122|COMPANION_MONOLOGUE_122|U8 kind∈{2,3}/U16=0/U32/U32 textLen，随后textLen字节（11+textLen）|宠物/同伴自言自语只读观察，无回复|

已接入结构均验证完整尾部，单个报告正文上限4096B。64行内存指标及1024B标识块是本服输入预算，不宣称为原服固定上限。已证布局中的未知语义字段以未命名标量或不透明段保留在协议DTO，不赋予经验、伤害、货币或认证含义。585未列子型只返回明确拒绝结果：跳过其有界未证尾部，Values/Opaque为空、不回ACK；这不表示未知布局已解析或获得支持。新云实际日志新增的49、61、2、19、6、41、3、1、0、84、58、56、42、14、62、63子型已按以下完整长度核对，字段仍保持未命名标量，不据此推断业务语义。

| C585 subtype | 后续字段 | 完整长度/限制 |
|---|---|---|
|15、48、79、49、61、2、19、6、41、3、1、0、84、58、56、42|U32 value|8B|
|14、55、62、63|U32 value/U32 extra|12B，不能按8B分支读取|
|50|U32 byteLength/raw bytes|8+byteLength，本服最多1024B|
|78|U32 byteLength/raw pairs|8+byteLength，长度偶数且最多256B|

报告可能先于账号准入或选角到达。没有账号快照时，普通报告只产生诊断元数据，不推进认证；1270必须已有账号。已有账号时，各路径在原会话队列通过 `LocalHeartbeatCommand` 调用既有 `ValidateLocalOwnerAsync`，核对持久owner/epoch，不要求已选角色。过期owner拒绝，不回复Unavailable包；该命令不准备写事务、不改变角色、资产或存档revision。

业务诊断只记录命令名、编号、长度、数量、子型和阶段，不写硬件标识、不透明段或按键内容。既有显式原始抓包合同保持不变。客户端报告不成为认证或玩法资格依据。1270的结果也不使用 `LocalPing`，因此不会触发1715心跳的附加玩法投影。

433与943的三字节失败来自各自完整原生失败分支，状态是 `LocalClientFeatureUnavailable`，不计为已实现业务。433成功会清理并重建佣兵组、支持ID及角色名单；943成功会读取IGA版本结构及条目，因此不能发送单字节成功或猜测空名单。中性error0是本服选择，没有声称捕获过原服相同业务错误帧。

585确实存在ACK消费者：成功只读丢弃一个U32，失败不读附加字段；它没有状态setter，报告发送后自行增加本地次数，不依赖该回调推进。当前不发送猜测的ACK585。class0同号通知分别属于其他业务：N1270是CUSTOM_ABILITY_PART_SET_OPTION、N433是COMBO_SKILL_INFO、N585是RAID_ENTRY_COST_INFO，不能作为本页请求的回复。

## 本版原生依据

绑定DNF.exe磁盘SHA256 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`、ImageBase `0x140000000`；只读运行.text快照SHA256 `dbf5826883b138768f3698a6823976dfaaeaceb620291527d7e391d602aa2ea1`，文件偏移0对应RVA1000。以下均为RVA。命令名由真实初始化的 `LEA RCX → 05069020 → MOV表槽` 与dispatcher使用的command表A4EE2F0、notification表A4EA0A0交叉匹配，不借用其他版本编号。

- C1270发送03A498C0..03A498D5构头后直接发送，03A49923定时参数2710即10000ms。常量站点未找到ACK1270注册，但不将有界扫描夸大为排除了全部动态注册。同号N1270在0341EF40..4F注册033F7010，读取U32和8个U8，属于不同业务。
- C123发送033337F0..033338B3写6个U32；03333849..60计算第三项为第一项/第二项或0。C171发送050090A0..0500913F写3个U8头及4行9B。C1256在00AE6C89..6CC9及04F582FC..58338分别写stage1/3，raw21B；C1314在03387A55..7AAA raw29B。
- C1563在025A1E21..1EF9写U32数量及U32对；C1134在050127AB后以55行分批、05012AC3..12D80发送剩余行，行宽17B；C468在03865FD2..03866083逐字段写16B，末字节置2。上述常量站点未找到对应ACK注册，同号通知不算ACK。
- C585公共标量发送032F96A0按extra是否FFFFFFFF决定8/12B；032F9740按实际长度写块。subtype15发送037E2A85..2AC4；48/79分别由04F81730..1740、04E5A232..2242调用；55由033DD31C..D326调用；50由03388122..8135调用；78由033D9D5B..9D8D或03F2B58F..B5A4调用，032F9430返回元素数×2和256B缓冲。ACK注册032F8543..4F指向032F86B0，成功只读一个U32。
- C433发送01D5D96A..D9CD及01D60BF5..0C71。懒ACK注册000102DC..EB经03A40A70指向01D5DDA0；flag0只使用通用errorU16并执行UI收尾，不再读正文。flag1调用01D5E030，01D5E3DD开始读取组数及完整数据。
- C943发送037D9C46..73或037D9CA9..D4 raw15B；03392E71..80注册0338AD10，失败直达0338B0C2返回；成功从0338AD68读取10B结构及条件条目。共同dispatcher03A41FD2..03A4201E已读取flagU8和失败errorU16。

原始字节、地址映射、枚举名及历史完整帧保存在仓库外研究目录。配置REA入口及迁移候选目录不可用，本轮采用Capstone5.0.7和pefile2023.2.7有界交叉核对，没有新REA/Ghidra结果。历史向量不属于当前ready的d98运行，不能作为本次部署或UI验收；客户端UI为NOT_OBSERVED。

## 审计清单的剩余范围

| C | 已证命令含义 | 当前状态 |
|---|---|---|
|1554|LOGIN_PRECHECK|已接：class1 ACK 正文`[1]`；与100CN服务端`Client100GamePacketBuilder.f`一致|
|1927|TENCENT_CLOUD_SYSTEM_LOGIN_CHECK|100CN服务端未注册该命令；无ACK方法，已按17B C2S class1纳入`LocalClientReportModule`只读观察|
|637|CHARAC_VIEW_HIDDEN_CHARAC_INFO|已接：class1正文`[1,0]`空隐藏角色列表；与100CN服务端`Client100CharacterMaintenanceApplication.A`一致|
|140|GUILD_ALL_MEMBER_LIST|未接公会全成员列表，需要公会业务owner|
|1499|SEARCH_GUILD_RANKING|100CN服务端未注册该命令；无ACK方法，已按4B纳入`LocalClientReportModule`只读观察|
|280|HT_PS|名称已证，字段与业务回复待证|
|495|INFORM_NOTICE_2ND|已证U32请求；当前只读观察，不发送猜测的展示回报|
|469|INFORM_NOTICE|100CN服务端未注册该命令；无ACK方法，按忽略路径处理|
|462|SOLO_TELEPOART（原拼写）|实际100CN客户端发送18字节`User/Npc=FFFFFFFF,Town/Area/X/Y,Direction=5`；兼容18字节之后仅含零填充的正文。成功class1正文`[1]`后N23/N24，失败正文`[0,23,0,0,0,0,0]`；使用装备光环的`PlanAura`原生模式、冷却、落点、事务与重放|

495/469已由`LocalInformNoticeModule`按U32只读观察，不生成成功或展示包，具体展示业务仍未实现；它们不改变上方27个客户报告路由。这9项与433/943仍未开放的业务继续单独登记。接入只读报告和精确拒绝不等于已实现全部审计功能。定向验证入口为 `--group LocalClientReportTests`；full增加隔离MySQL当前owner、未选角、零写入及退役owner拒绝，不需要启动或操作客户端。

新云2026-11-15/17的frames中，1566、744、1419、1280、1281、250、279、194（`362+5×tailCount`周期性能遥测）、862、1499、1532、1927（17B C2S class1）、465、417、682、122已按实际有界帧格式纳入`LocalClientReportModule`只读观察，严禁发送猜测ACK；其余未完成sender/consumer边界核对的368、705等编号仍不注册路由，继续按UnsupportedOpcode记录。

2026-11-16/17用100CN服务端反编译与线上抓包核对：1554/637的精确回复来自`Client100GamePacketBuilder`与`Client100CharacterMaintenanceApplication`；462的`Client100AuraTeleportRequest.Parse`描述32字节及全零尾，但实际客户端帧`01CE011F0000004B1C1AA62700FFFFFFFFFFFFFFFF2600000005A1008A0105`正文只有18字节，原32字节硬校验导致`RejectedProtocol`并断连，现接受18字节正文及全零尾填充形式。成功由`Client100GamePacketBuilder.a(cipher,true,0)`回`[1]`并发送城镇进入体，失败回`[0,23,0,0,0,0,0]`；服务端已按装备光环的`PlanAura`接入成功路径。1927/1499/469/862/1532/465/1419/744/417/682/122及`362+5×tailCount`的194在`Client100GameHandshakeHandler`没有命令回复且客户端无ACK等待，统一按严格有界格式只读观察、不凭空补ACK（本版100CN视频通信使用空体`1:467`，仅短正文`1:194`保留兼容`LocalVideoCommunicationModule`）；495对flag16只执行内部动作不回包；433的class0同号是DarkKnightCombo通知，class1 MercenaryInfo在100CN服务端未注册，保留Unavailable。
