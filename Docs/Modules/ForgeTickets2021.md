# 2021固定8锻造券

2021礼包奖励图中的`[equipment separate reinforcement ticket] 8 100 fixed -1`沿既有装备打造管线使用。获取完整券与实际使用分开：资源准备同时校验完整来源和固定8/100%效果，使用消费1张券，将可锻造、未锁定且满耐久的永久普通武器从低于8的等级设为锻造8。不扣普通锻造材料或金币；已锻造8、错误票据、模式、目标、来源资源、锁或期限均拒绝且不扣券。

既有目标UID、容器、槽位、品质、耐久、强化、增幅、附魔及徽章孔保留，只修改typed Forge与Raw119偏移87。新票据种类追加在既有enum末尾，不改变旧枚举值。沿现有装备打造收据、prepared事务、提交前复算及owner/epoch/revision保存，未另建钱包、改造状态或数据库结构。SQL失败回滚扣券与属性，提交后即时重放沿既有收据返回原结果，不重新执行；冷恢复读取已提交事实。

本版5A客户端的物品本地action103打开目标选择流程；票据确认沿C430发送，结构仍为`list U8 / targetSlot U16 / targetReference U32 / materialSlot I16 / displayName GBK block / mode U8`。固定券模式为1，materialSlot指向券；普通锻造模式0保持原流程。成功ACK共13字节：`01 / ticketSlot I16 / remaining U32 / previous U8 / result U8=0 / new U8=8 / list U8 / targetSlot U16`。固定券有独立ACK构造方法，普通模式仍要求成功仅增加1级。失败沿既有C430错误包，通知顺序继续复用当前Forge处理。

依据为DNF.exe SHA256 `5A578D9AC83B9A7A9BBB465BE943ABC6BF7CB296F6241B546541C3FD161E9EDC`，ImageBase `0x140000000`，本轮映像RVA对应文件偏移。原生052DDBCC解析票据字段；039F0589识别action103，039F17B7注册本地callback03A00A30；039FF6BC–039FF6C4将票据模式设为1，03958948/0395897E传入发送器03B2AB20。03B2AC12–03B2ACE2写出C430，03955E76–03955ED0读取完整应答，039560A7–03956104直接应用返回的锻造等级，未要求逐级增加。定向Capstone5.0.7证据保留VA、RVA和原始bytes；配置的REA环境不可用，未执行客户端。

自动验证覆盖独立请求/ACK、普通模式约束、来源与目标拒绝、实际2021奖励图来源和真实武器的完整规划复验，以及隔离MySQL迟发失败、伪造证明、原生Handler投影、即时重放和冷恢复。游戏内选取、确认及视觉效果为NOT_OBSERVED，由用户验收。
