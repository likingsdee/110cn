# 110CN 服务端资源接入与补充数据表说明

本目录存放 **110 级（110CN）服务端专用补充配置表**，用于与只读挂载的 110CN 客户端 `Script.pvf` 配合运行，并保持与现有 100 级服务端资源（`Server/Data/Pvf/`）的严格版本隔离。

---

## 一、双版本资源隔离规范（100 级零回归）

服务端通过配置项 `Resources:Version` 显式区分 100 级与 110 级策略：

| 配置值 | 对应预算策略 | 核心边界 | 默认资源目录 |
| --- | --- | --- | --- |
| 未配置 / `"100"` / `"client100"`（默认） | `ResourceBudgetPolicy.Default100` | `MaxListBytes = 1 MiB`（`equipment = 4 MiB`）、`MaxScriptBytes = 1 MiB`、`MaxJobId = 15`（16 职业）、`MaxLevel = 100`、赛丽亚门户严格 `gate_seria.map` / `(r)gate_seria.map` | `Server/Data/Pvf/`（原 100 级行为零改动） |
| `"110"` / `"110cn"` / `"client110"` | `ResourceBudgetPolicy.Client110` | `MaxListBytes = 8 MiB`（兼容 1.12 MiB `stackable.lst` 与 2.66 MiB `equipment.lst`）、`MaxScriptBytes = 4 MiB`、`MaxJobId = 16`（纳入弓箭手 `job = 16`）、`MaxLevel = 110`、赛丽亚门户优雅回退 `(r)` / `(f)` / `gate_seria_0.map` | 外置只读 110CN `Script.pvf` + 本目录补充表 `Server/Data/110CN/` |

---

## 二、外置 `Script.pvf` 与 `Client110Profile.json` 挂载规范

110CN 客户端资源封装采用 `Script.pvf`（46 个 10 MiB 分段，每段前 10 KiB 为 AES-256-CBC）+ 侧车密钥表 `sk.dat`（1,664 B）+ 外部解码配置 `Client110Profile.json`。服务端通过 `SegmentedSkEnvelope` 按需仅缓存 46 × 10 KiB = 460 KiB 解密前缀，不整包读入内存。

部署 110CN 本地测试服时，请在本地隔离配置文件（例如独立工作目录的 `config/local.json`，**不得提交至 Git**）中以只读方式指向外置路径：

```json
{
  "Resources": {
    "Version": "110",
    "Pvf": "<外置只读 110CN Script.pvf 绝对路径>",
    "ClientProfile": "<外置只读 Client110Profile.json 绝对路径>"
  }
}
```

### 安全红线（严禁违反）

1. **严禁密钥入库**：禁止将 `Client110Profile.json`、`sk.dat`、RSA 私钥或 AES 主密钥明文写入本目录、源码、测试夹具或日志。
2. **严禁二进制入库**：禁止将 `Script.pvf`、客户端 EXE/DLL 或 NPK 提交到 Git 仓库。
3. **只读隔离原则**：服务端仅对客户端资源执行只读访问，绝不修改原始 110CN 客户端目录，亦不共享原 100 级生产服端口（`7001`/`10019`）与玩家数据库。

---

## 三、本目录服务端补充数据表清单

客户端 110CN `Script.pvf` 天然缺失部分仅由服务端托管的掉落池与 105/110 级成长参数，由 `Client110SupplementalCatalog.LoadFromDirectory(...)` 强类型加载并做严格边界校验：

| 文件名 | 用途 | 校验约束 |
| --- | --- | --- |
| `independent_drop_110.json` | 补齐 110CN 客户端 0 字节 `etc/independentdrop.lst` 的服务端地下城独立掉落池初始配置（含金绿柱石、炉岩核、史诗灵魂、105 史诗池示例配置）。 | `schemaVersion == 1`、池 ID 唯一、等级区间合法、条目标识非零、权重非负且池总权重 `> 0`、掉落数量区间 `1 <= minCount <= maxCount`。 |
| `epic_105_110_options.json` | 定义 105/110 级装备 4 词条成长等级（Lv 1..80）累计经验曲线与普通/完美喂养系数，供 `Core188` 装备结构 `+0x9A..+0xBB` 词条字段持久化与结算使用。 | `schemaVersion == 1`、`1 <= optionSlotCount <= 4`、成长等级严格单调递增（`1..maxOptionLevel`）、经验与属性加成非负且经验单调非降、喂养系数有限且合法。 |

> **缺失降级策略**：当目录不存在或任一 JSON 文件未配置时，`Client110SupplementalCatalog.LoadFromDirectory` 会安全降级返回空表（`Empty`）而不崩溃；一旦文件存在但格式或校验非法，则会显式抛出 `InvalidDataException` 拒绝启动。
