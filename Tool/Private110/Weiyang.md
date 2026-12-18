# 本服未央优化

## 使用说明

- 单人和组队的 1～18 阶都可以在 0 玉荣力时挑战。仍需对应司南、任务资格和疲劳。玉荣穿戴属性、合成和司南融合不变。
- 单刷 12～16 阶，击败固定领主后地上至少有一张下一阶普通单人票。常规掉落的下一阶单人票计入保底。未掉到时，补一张账号绑定单人票。通关后先拾取再离开，单刷从 12 到 17 最多过五次图即可拿到 17 阶票。
- 司南不再抽到减三速或怪物攻击附带减速。旧票保留编号，移除减三速中的移动惩罚和怪物附加减速。旧票的攻击、施放速度分量按原值保留。
- 辟邪玉合成至少保留两块玉中的较高品级。把要保词条的玉放在第一个位置，第一块玉的前两条词条必留，只有一条就保一条。其他位置从两块玉剩余的词条中随机继承。旧负值保持类型并按原本服规则转为正值。交易状态和费用使用原规则。建议先核对主玉顺序再确认。

## 资源与验证

在仓库根目录运行。源文件为本服奶职单刷与星辰百变更新版本。使用原版配套密钥与独立输出目录，构建脚本会检查源摘要、楼层和槽位，重读产物并逐文件核验修改范围。客户端和服务端要使用同一份新 PVF。

```powershell
python Tool/Private110/weiyang.py --source "$inputDir/Script.pvf" --key "$keyDir/sk.dat" --profile Server/Data/Client110Profile.json --out $outDir
```

在独立测试目录中放置候选 PVF 和配套的 sk.dat。设置 PRIVATE110_PVF 为候选 PVF 的路径，设置 WEIYANG_NO_GATE 为 1，再运行 WeiyangGroundRewardTests 和 WeiyangOddPlannerTests。测试会核对每阶玉荣力门槛、减速抽取权重、全部 12～16 阶正权重票、保底票绑定、组队隔离、掉落凭据容量、合成品级和主玉顺序。WeiyangDropPlannerTests 另以小型表核对补票与旧配方重放。实际结算由服务端执行，发布时需要同步服务端新版本。

## 移速核对

**当前阶段 / Current phase**

使用配套资源和本机客户端做静态核对。未启动游戏或改写客户端程序。

**已验证事实 / Verified facts**

1～18 阶的抽取表均包含减三速组和怪物攻击减速。新包共修改 24 个资源条目，其中 1 个入场表、18 个抽取表和 5 个状态文件。司南、玉和武器的物品模板保持原样。

**关键证据 / Key evidence**

- `etc/gcontents/200618_miangdevilpalace/compassdata.etc` 的 18 个 `[odd power require]` 控制入场门槛。
- 同目录 `miangdevilpalaceinstancebuff.etc` 中的 9～12 对应附加状态 12355～12358。四个 `character_reduce_speed_*.apd` 的 `move speed` 原值分别为 −25、−50、−75、−100。129 对应 12310 的 `monster_attack_add_slow_1.apd`。
- 本服客户端样本 SHA-256 为 `1027C97E80AA5E7BD46554E9D097BE67A35D8975BEE3DB7B48E7D61E18A6813A`。未央资源检索未定位独立的 100% 移速上限。全局 `etc/(r)etcparameter.etc` 的 `[limit move speed]` 未改动。

**推断与置信度 / Inference and confidence**

抽取权重和资源字段已回读，旧票提示仍可能保留原文。无法仅凭这些字段认定客户端还有独立的 100% 限制，也无法据此确认实际速度已越过 100%。

**建议下一步 / Suggested next steps**

1. 用相同装备和角色分别核对无减速、旧减速和新司南的进图移速与固定距离耗时。
2. 组队时将邀请等待与进图后的持续延迟分开记录，对照当局直连和中继状态。
