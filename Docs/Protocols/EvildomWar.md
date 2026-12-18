# 魔界大战原生协议

业务、资源和本服规则见[魔界模块](../Modules/EvildomWar.md)。本页区分已核对的字节与本服调度/提交政策，不以静态分析或Sent代替游戏内验收。

客户端SHA256为`C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`，ImageBase为`0x140000000`，以下均为RVA。本轮复用同摘要只读代码快照，以Capstone有界反汇编交叉核对原字节。REA入口不可用，没有取得新REA/Ghidra结果；受保护producer的未恢复范围继续登记为未知，原始切片及摘要在仓库外研究材料保存。

## 频道54

实现为[LocalEvildomWarPackets](../../Server/src/Serve100.Protocol/LocalEvildomWarPackets.cs)和[Host](../../Server/src/Serve100.Host/LocalEvildomWarHost.cs)。下列是解码应用包体，帧、加密、CRC仍属于PacketCodec。

| 方向/class/opcode | 完整包体及限制 | 依据/用途 |
| --- | --- | --- |
| C2S/1/12 | 共用19+N字节建队体，semiRaidType=5，mode=0/1/2/4/6，difficulty=5，人数4/4/1/1/1 | 00964AC0、00964E61、00964F40；N9沿完整共同读取，无type5专尾 |
| C2S/1/1644 | 空 | 01240A38～01240A4D；开始 |
| C2S/1/15 | 恰`U32 dungeon`，4字节 | 013873A0～013873C4；随后立即发共同C16 |
| C2S/1/16 | 既有完整21字节入场体 | 不借用洞察C15条件尾 |
| C2S/1/72 | `01 02 01` | 013886BB～013886FD；共同完整ACK72 |
| C2S/1/1735 | 空 | 007834F0～00783505；共同失败请求/ACK |
| C2S/1/117 | 共同完整39字节对象确认，保留原体及已证零字段 | 只确认实际生成对象，不建立清除事实 |
| C2S/1/1645 | 恰`01`，无class1 ACK | 02B563CB～02B563EF；影片关闭 |
| S2C/0/537 | `U32 dungeon / U8 dailyRemaining / U8 weeklyRemaining`，6B | 033F8340；5428共用剩余数 |
| S2C/0/1659 | `U8 state / U8 subtypeRaw / I32 seconds / I32 rows`；每行`I32 dungeon / U8 rawA / U8 rawB / U8 rawC` | 0123D5E0；10+7*n字节完整快照，无条件尾 |
| S2C/0/1660 | 空 | 0340BD00；仅跳过/关闭影片 |
| S2C/0/1661 | `U32 clearTimeRaw / U8 members`；每成员`U8 slot / U8 items`，每项`U8 cardKind / U32 item / U32 count / U32 extraRaw` | 033FB1C0；5+Σ(2+13*n)字节，无条件尾 |

01240600状态跳表中，1659/state1倒计时，2运行，3/subtype1直接播放成功动画及`Video/EvildomCutScene/Ending.avi`，5/subtype2失败。rawB的0/1分类均已清除后开放最终图，2/3分别为剑/盾增益；rawC的0/1/2分别为可选、占用、已清除。rawA保留0，不命名为隐藏开关。

本服5秒后进入state2。非最终图实际清除事务成功后，投影战斗通知、已清战况，再N23/N24回67/2；最终图成功提交后直接state3/subtype1，不插入普通N31/C46/N35。C1645只读展示实际已保存资产和1661；正常回城不发失败状态。该相对包序及最终C39同时保存奖励的时点是本服政策，未证明原商业服帧序或资产提交时点。

1661使用真实队伍槽位及各自冻结结果。clearTimeRaw按本服毫秒投影，与012E5D80的3600000封顶及绘制相符，完整原始单位运算仍待证。cardKind使用资源牌型列0～3的同值显示政策，不是开箱布尔flag；extraRaw含义未知，保留0。未发现该专用窗口要求普通C71领取的producer。

共同C39保留完整输入；C40/C41及N32/N14沿[复活协议与规则](../Modules/Revival.md)，共享撤退边界见模块。C117 producer位于保护解释器，尚未证明魔界每图必经；对象确认兼容不能替代正式C39清除来源，C46、加载和动画完成也不制造通关事实。

54的合格C117只回N115的`01 00 actor:U16`，不发ACK117或普通N31。033D1809～033D1811在第二flag0时直接返回，不启动场景清除。当前真实已加载actor可作无副作用确认；最近一次已提交清图的迟到确认还须核对实际C39收据和对应已清route。owner持有最多4份最近实际成员场景，挑战结束同时释放；它不提供独立死亡资格。拒绝回复`00 00`。

## 频道66

00781E70的type5映射仅适用于54；04F53FE4～04F53FED把66映射到town124。area2/gate244对应400000105；057FC0DD～057FC0F6写脚本类型92，它不是wire SemiRaidType。指定难度2由04F8C2F3～04F8C307读取并覆盖普通UI选择。

66沿共同C15/C16和各人真实加载/移动，不发送1644/1659/1661。终点后发N31；033D9D10～033DA2D1共同消费者调用03EA2AD0发送C46。N35在033D3FF5～033D4018进入普通结果板state1，随后共同C71免费牌/C72退出。资源没有显式禁用result-board，缺tag不能解释为禁用。

共同免费牌已有匹配版本语法依据，本轮未完整恢复受保护C71 producer。每人3个装饰是用户指定的本服通关奖励，跟随实际终点事务保存，结果板及免费牌不重复发放。客户端动画、机关、牌面均为`NOT_OBSERVED`。
