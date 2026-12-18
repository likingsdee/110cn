# 魔界大战实施计划

> 按已确认设计逐项实施；使用 subagent-driven-development 分派独立证据和资源工作，主任务统一接入、验证与交付。

**Goal:** 在当前云服实现魔界大战五模式原生全流程。
**Architecture:** 现有五项目；GameSession/共享队伍为唯一状态owner；既有地图/战斗/资产共同事务。只读资源准备与请求执行分离。
**Tech Stack:** C# .NET10、MySQL、现有C#测试入口和真实TCP夹具。

## 1. 资源目录
- [ ] 新增 Server/src/Serve100.Game/LocalEvildomWarResources.cs，定义不可变mode/rules/dungeon/reward资源对象。
- [ ] 新增 Server/src/Serve100.Infrastructure/Resources/LocalEvildomWarCatalog.cs，准备etc/semiraid/evildomwar/evildomwar.etc的5模式、30图、原始奖励与唯一引用，并复用LocalDungeonCatalog.ParseDefinition。
- [ ] 在Server/tests/Serve100.Tests/LocalEvildomWarResourceTests.cs先用独立合成resource验证缺目录失败；真实PVF检查五模式、地图可达、怪物、warp/层和资源hash。测试先失败再实现，不把资源准备称为玩法可用。

## 2. 协议证据与编解码
- [ ] 在仓库外protocol-evidence保存同哈希原生C12、专用开始/进度/结果/奖励请求与消费者地址及字节合同。
- [ ] 新增 Server/src/Serve100.Protocol/LocalEvildomWarPackets.cs，以独立字节用例验证完整成功、拒绝、截断及尾部检查；未知字段保持raw，不猜opcode。

## 3. 队伍、准入与场景
- [ ] 在Game/LocalEvildomWar.cs及Host/LocalEvildomWarModule.cs接C12、模式选择、67/1与67/2、开始与单次疲劳/次数提交，普通困难复用真实4人队伍，其他真实单人。
- [ ] 在Program.cs注册唯一目录/executor/routes。SpecialChannel规则对符合本挑战的area2和频道66等级100做精确校验。
- [ ] Game与真实TCP分别覆盖合法创建、重放、错误频道/模式/人数/等级/疲劳/次数与旧owner。MySQL覆盖共同扣除、回滚和冷读。

## 4. 挑战推进与恢复
- [ ] 新增Game/LocalEvildomWarProgress.cs，以本次run/seed固定原生随机图标、清图、剑盾增益、隐藏图及最终Boss资格。C15/C16与加载、过房、死亡只消费当前挑战事实。
- [ ] 接撤退/继续、断线等待与恢复、失败/超时、退出重入，不重抽和重复扣除。以现有时钟生命周期完成取消与退出等待。
- [ ] 每模式测试一条完整合成流程，另测未清图跳Boss、重复死亡、迟到请求和恢复。

## 5. 奖励与退出
- [ ] 新增Game/LocalEvildomWarRewards.cs，通过原生完整资源奖池/容器规划，在既有SQL事务发材料、符文、护石并留永久收据；真实UID和特殊实例复用既有资产接口。
- [ ] Host发送已提交结果/奖励/回城与退队投影。测试通关后领取、重放、背包拒绝、回滚、发送失败恢复及重进隔离；不把没核对的奖励组raw语义猜成概率。

## 6. 验证和交付
- [ ] 隔离输出先运行对应新用例，再覆盖实际改动的普通队伍/洞察/普通副本/特殊大厅调用方；不重复无关全套。
- [ ] 用 dotnet build Server/Serve100.sln -c Release -p:ArtifactsPath=<本任务目录> 构建，按现有Tests --group/--case入口定向执行，保留失败报告与构建身份。
- [ ] 更新Docs/Modules/Dungeon.md、Entry.md及专用协议说明，说明实际客户端未观察部分。检查 git diff --check 与公开文档链接。
- [ ] 本地提交本任务文件，保留其他任务改动，不自动推送；若已有授权部署则复用原子部署入口。最后将用户游戏内待验与代码验证分开交付。
