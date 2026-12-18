# 110CN 版本基线固定、既有解包全景索引与定点脱虚拟化准入规范

> **生成时间**：2026-11-24（Asia/Shanghai）  
> **配套机读清单**：[baseline-manifest.json](file:///C:/Games/110CN/analysis-20261123/index-110cn/baseline-manifest.json)  
> **安全声明**：本文及配套 JSON 严格遵守只读与脱敏红线——未干扰任何运行中进程，未修改原客户端/实验副本/运行中服务端文件，亦未读取或输出任何密钥、RSA 私钥、AES 主密钥或数据库连接串明文。

---

## 一、版本基线核对总表

### 1.1 客户端二进制与内存映像资产

| 资产类别 | 文件路径 | 大小（字节） | 修改时间（+08:00） | SHA-256 | 实测角色与状态 |
| --- | --- | ---: | --- | --- | --- |
| 原生客户端 EXE | [DNF.exe](file:///C:/Games/110CN/110CN/DNF.exe) | 125,735,616 | 2024-01-11 07:48:23 | `A6C109CD4CF93292F3F69ACBD6EF3BDD58C1801ED2D0BD5E58B74DD01242CB81` | 原始只读母本；PE32+ x64，8 节，EP=`0xde09361`（`.ace`），含 `.tvm0`（`0xce8f000..0xddf5000`） |
| 原生壳组件 DLL | [DNFBase.dll](file:///C:/Games/110CN/110CN/DNFBase.dll) | 35,309,760 | 2024-01-11 07:48:23 | `CD7005234455B555612EE6FC7871164EE68BBB6F1ADC819C8699DDD41390E1BC` | 原始只读母本 |
| 实验副本 EXE（无 ACE 实验） | [DNF.exe](file:///C:/Games/110CN/启动实验/client-20261123-181951/DNF.exe) | 125,735,616 | 2024-01-11 07:48:23 | `A6C109CD4CF93292F3F69ACBD6EF3BDD58C1801ED2D0BD5E58B74DD01242CB81` | 与原生 EXE 一致（实验后已还原） |
| 实验副本 EXE（桥接联调） | [DNF.exe](file:///C:/Games/110CN/启动实验/client-bridge110-20261123/DNF.exe) | 125,735,616 | 2024-01-11 07:48:23 | `A6C109CD4CF93292F3F69ACBD6EF3BDD58C1801ED2D0BD5E58B74DD01242CB81` | 与原生 EXE 一致；当前实测 `GameLoader.exe`（PID 69756）运行于此副本目录 |
| 无 ACE 重建候选 EXE | [DNF.exe](file:///C:/Games/110CN/analysis-20261123/startup-recovery/reconstructed-candidate-20261123-221604/DNF.exe) | 232,853,504 | 2026-11-23 22:16:04 | `E33229FD15B3E331AC95D8ADD33F40BD8AAEFA9392C4BFB5173E51DE164DE22B` | **静态分析首选 PE**；9 节全 1:1 VA=Raw 对齐，EP=`0x6db8dd8`，TLS=`0x6db8e54`，`.rbuild` 含 699 项标准导入（34 DLL） |
| 入口前干净内存映像（主程序） | [DNF.exe-0x140000000.mapped.bin](file:///C:/Games/110CN/analysis-20261123/startup-recovery/clean-entry-imports-20261123-213723/before-crt-59548/DNF.exe-0x140000000.mapped.bin) | 232,824,832 | 2026-11-23 21:37:40 | `CBF6A7EC44D50F5B43BEA9D0DC4E4A11A459C0087593FE9972E0F56E7EF8704D` | PID 59548 `before-crt-entry` 外部无注入转储，`unreadable=0`，为重建候选底本 |
| 入口前干净内存映像（DNFBase） | [DNFBase.dll-0x7ffb91960000.mapped.bin](file:///C:/Games/110CN/analysis-20261123/startup-recovery/clean-entry-imports-20261123-213723/before-crt-59548/DNFBase.dll-0x7ffb91960000.mapped.bin) | 35,659,776 | 2026-11-23 21:37:40 | `49A045E93E674775A24FA67B4D146E4514C6037FE7C14292D934710486BA062F` | PID 59548 同期转储，`unreadable=0` |
| 入口前抓取清单与边界 | [snapshot.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/clean-entry-imports-20261123-213723/before-crt-59548/snapshot.json) / [capture-boundary.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/clean-entry-imports-20261123-213723/before-crt-59548/capture-boundary.json) | 17,190 / 236 | 2026-11-23 21:37:40 | `54F479BA...917765F` / `DB20EBD0...4051BE2C` | 完整哈希见 JSON；记录入口 RVA `0x6db8dd8` 原始字节与模块列表 |

### 1.2 导入重建材料与客户端 110CN 资源资产

| 资产类别 | 文件路径 | 大小（字节） | 修改时间（+08:00） | SHA-256 | 说明 |
| --- | --- | ---: | --- | --- | --- |
| 699 导入绑定表 | [api-imports-after-105.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/import-batch-all-20261123-220055/before-crt-57492/api-imports-after-105.json) | 825,017 | 2026-11-23 22:03:00 | `75DDE29EAD27918F03C8F1428C8B1AB4D8C1F7FAB24FE6FB4C2277106041728E` | PID 57492 外部绑定：698 精确导出 + 1 未解析（后合理推断为 `SetUnhandledExceptionFilter`） |
| 导入调用方验证表（含尾调） | [validated-import-callers-with-tails.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/validated-import-callers-with-tails.json) | 1,097,863 | 2026-11-23 21:59:15 | `406605B6B329C1E34E66288B25F1CB6A501495833A508DCD7EE16BA123A4A0D2` | 699 槽位中 646 槽有已验证调用方，补齐 404 条尾调引用，53 槽静态无直接调用方 |
| 候选重建清单 | [candidate-manifest.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/reconstructed-candidate-20261123-221604/candidate-manifest.json) | 99,363 | 2026-11-23 22:16:04 | `7396A78FAF38B9C0981BF80D520925C983A3ED1E652360801D0EA680C75EC3E2` | 关联源 EXE、底本快照、导入绑定与 699 项槽位映射 |
| 客户端 110CN PVF | [Script.pvf](file:///C:/Games/110CN/110CN/Script.pvf) | 472,685,265 | 2024-01-11 07:47:11 | `E988AE05F854962153607CE203A126F6C52FCC65E5DC3CA92E5D89EE9771EBD6` | 分段加密 NKPI（46×10 MiB 分段、3,812,361 文件）；两份实验副本完全一致 |
| 客户端密钥侧车（仅元数据） | [sk.dat](file:///C:/Games/110CN/110CN/sk.dat) | 1,664 | 2024-01-11 07:47:11 | `BBA291F6C68E759599C6D0B07D7A31C2CC72694AE1188C7D33A61EAC7E70FF40` | 敏感文件，仅登记存在性/大小/摘要 |
| 提取的 110 解码配置（仅元数据） | [Client110Profile.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/resource-material-scan-20261123-192026/Client110Profile.json) | 1,010 | 2026-11-23 19:22:54 | `559430D04FC1E25DA26C844EE2276266897B493614AA93B3A9DF932D6F68100D` | 敏感文件，仅登记存在性/大小/摘要 |

### 1.3 运行中服务端实例（`server-runtime-110`）与源码仓库基线

| 资产类别 | 文件/仓库路径 | 大小（字节） | 修改时间（+08:00） | SHA-256 / Commit | 实测状态 |
| --- | --- | ---: | --- | --- | --- |
| 运行实例主程序集 | [Serve100.Host.dll](file:///C:/Games/110CN/analysis-20261123/startup-recovery/server-runtime-110/app/Serve100.Host.dll) | 3,480,064 | 2026-11-24 04:12:22 | `BD34644CAF5D54C28D9BC726E24D8E3C48818A8025070747BE444876CE4059D0` | 与 `next-ready.json` `HostSha256` 一致 |
| 运行实例业务程序集 | [Serve100.Game.dll](file:///C:/Games/110CN/analysis-20261123/startup-recovery/server-runtime-110/app/Serve100.Game.dll) | 9,739,264 | 2026-11-24 03:58:22 | `77F865A2794EF8786D29555BC436857BCCEBF8EDD52DE8230F042B1CEEB4D3C0` | 配套运行程序集 |
| 运行实例基础设施程序集 | [Serve100.Infrastructure.dll](file:///C:/Games/110CN/analysis-20261123/startup-recovery/server-runtime-110/app/Serve100.Infrastructure.dll) | 5,003,264 | 2026-11-24 03:58:30 | `CF9DF0C1F88CAAEB8322296A542BC67993008F19DFA2C41E8640FCE295AC58A8` | 配套运行程序集 |
| 运行实例协议程序集 | [Serve100.Protocol.dll](file:///C:/Games/110CN/analysis-20261123/startup-recovery/server-runtime-110/app/Serve100.Protocol.dll) | 1,287,168 | 2026-11-24 04:04:39 | `40B0ABFCEF96E1CBAF4031866D812306EA0A64E8AA59FB5588440ED788037405` | 配套运行程序集 |
| 就绪凭证 | [next-ready.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/server-runtime-110/runtime/next-ready.json) | 789 | 2026-11-24 04:15:58 | `661D049C5BEBA6A8667E2A99BCD1BBECDC4F45EF6F4FEBB286A4120F6314E88D` | PID `57768`（`dotnet`，存活），RunId `72890e6555224755b799a5ea2ad078c0`，端口 `28001` / `28019` |
| 服务端实际加载 PVF（100 级） | [Script.pvf](file:///E:/PC/DNF100/DNF100/CloudLauncher100/ServerSource/Server/Data/Pvf/Script.pvf) | 302,158,808 | 2026-11-13 20:48:29 | `A6550DA9395230567228341F711104BE1300A46AD76B177B1B2BCA0F9E7C1200` | 与 `next-ready.json` `PvfSha256` 一致（**见第三节 PVF 错位提醒**） |
| 服务端配置解码文件（仅元数据） | [Client100Profile.json](file:///E:/PC/DNF100/DNF100/CloudLauncher100/worktrees/bridge-110cn-20261123/Server/Data/Pvf/Client100Profile.json) | 1,023 | 2026-11-23 11:04:08 | `DF01E9A78304C92F9F00A6B8C596F3EBADD4F5C5B20D2051A6A5EC019B25305A` | 敏感文件，仅登记元数据 |
| 服务端频道脚本 | [channel_info.etc](file:///E:/PC/DNF100/DNF100/CloudLauncher100/worktrees/bridge-110cn-20261123/Server/Data/channel_info.etc) | 5,097 | 2026-11-23 11:04:08 | `9396598201BE4FD8479E16432CBF136A2529B5DA2785ABE6B3BF6D3359722793` | 与 `ServerSource\Server\Data\channel_info.etc` 字节完全一致 |
| 服务端源码 Worktree | [bridge-110cn-20261123](file:///E:/PC/DNF100/DNF100/CloudLauncher100/worktrees/bridge-110cn-20261123) | — | 2026-11-24 04:17:16 | `feat/110cn-bridge` @ `bc524075bb3e36f9baae9b35c4431035486623d2` | 标题：`feat(bridge110): implement Wave 5 mall/gifts, spring festival items and dungeon P0/P1 fixes` |

- **Git 工作树现状（`git status -s`）**：非干净工作树，存在 2 项已修改与 2 项未跟踪文件：
  - ` M Server/global.json`
  - ` M Server/src/Serve100.Host/FoundationService.cs`
  - `?? Tool/Commands/WATCH_110CN_PROBE.bat`
  - `?? Tool/Watch-ClientProbe.py`
- **构建时间差提醒**：运行中 `app\Serve100.*.dll` 构建于 `03:58:22 ~ 04:12:22`，早于 `HEAD` 提交时间 `04:17:16`（及后续工作树未提交修改）。因此记录协议实测证据时，必须同时锚定 `next-ready.json` 中的 `HostSha256` 与源码 `HEAD`。

---

## 二、与旧分析材料交叉比对结论

1. **核心哈希与结构完全一致**：
   - [delivery-086-verification.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/delivery-086-verification.json)：原版 `DNF.exe`、`DNFBase.dll`、实验副本还原件以及无 ACE 重建候选 `DNF.exe` 的 SHA-256 全部 100% 吻合。
   - [structural-verification.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/reconstructed-candidate-20261123-221604/structural-verification.json) 与 [runtime-verification.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/reconstructed-candidate-20261123-221604/runtime-verification.json)：文件字节数（`232,853,504`）、SHA-256、`entry_rva=0x6db8dd8`、`tls_callback_rva=0x6db8e54`、699 项导入（含 1 项推断 `SetUnhandledExceptionFilter`）全部一致。
   - [snapshot.json](file:///C:/Games/110CN/analysis-20261123/startup-recovery/clean-entry-imports-20261123-213723/before-crt-59548/snapshot.json)：两份 `before-crt-59548` 内存映像的 `sha256_mapped` 与磁盘 `sha256_disk` 均与实测一致且零不可读页。
2. **补齐 087 报告悬而未决的版本核对**：
   - [087-开发提速与继续脱壳的边界.md](file:///C:/Games/110CN/操作历史/2026-11-23-启动排查/087-开发提速与继续脱壳的边界.md) 中提到“当前实际可进房 EXE 与既有候选是否同一版本，本轮未核对”。本次实测明确结论：
     - 两份实验副本（`client-20261123-181951`、`client-bridge110-20261123`）内的 `DNF.exe` 均为 **原生加壳母本**（`A6C109CD...`），且当前实测运行中的 `GameLoader.exe`（PID 69756）位于 `client-bridge110-20261123`。
     - 也就是说：**当前已跑通进赛丽亚房间的是“原生加壳客户端副本 + 110 桥接服务端”链路**，而无 ACE 重建候选（`E33229FD...`）虽然与原生客户端来自完全同一份 `DNF.exe` 二进制母本，但两者运行链路不同，静态分析结果可直接跨两者映射（同一份 `.text`/`.rdata`/`.data` RVA 布局），运行时排错则须区分链路。
3. **发现并修正 3 处旧引用路径偏差**：
   - `087-开发提速与继续脱壳的边界.md` 不在 `startup-recovery\`，实际位于 [C:\Games\110CN\操作历史\2026-11-23-启动排查\087-开发提速与继续脱壳的边界.md](file:///C:/Games/110CN/操作历史/2026-11-23-启动排查/087-开发提速与继续脱壳的边界.md)。
   - `validated-import-callers-with-tails.json` 不在 `import-batch-all-20261123-220055\before-crt-57492\`，实际位于 [startup-recovery 根目录](file:///C:/Games/110CN/analysis-20261123/startup-recovery/validated-import-callers-with-tails.json)。
   - `candidate-manifest.json` 不在 `import-batch-all-20261123-220055\before-crt-57492\`，实际位于 [reconstructed-candidate-20261123-221604 目录](file:///C:/Games/110CN/analysis-20261123/startup-recovery/reconstructed-candidate-20261123-221604/candidate-manifest.json)。

---

## 三、PVF 基线错位提醒（重要）

> [!WARNING]
> **当前运行态存在明确的 PVF 版本基线错位**，在进行 110 级功能排查与数值/表项核对时务必区分“协议差异”与“资源表错位”：

| 维度 | 客户端（110CN） | 当前运行中服务端（`server-runtime-110`） | `feat/110cn-bridge` 源码能力 |
| --- | --- | --- | --- |
| PVF 路径 | `C:\Games\110CN\110CN\Script.pvf` | `E:\...\ServerSource\Server\Data\Pvf\Script.pvf` | 支持通过 `Resources:Pvf` 只读挂载外置 110CN PVF |
| 大小 / SHA-256 | 472,685,265 B / `E988AE05...9771EBD6` | 302,158,808 B / `A6550DA9...E7C1200` | — |
| 封装与解码 | 46×10 MiB 分段加密（每段前 10 KiB AES-256-CBC）+ `sk.dat` | 100 级封装 + `Client100Profile.json` | 已内置 [SegmentedSkEnvelope.cs](file:///E:/PC/DNF100/DNF100/CloudLauncher100/worktrees/bridge-110cn-20261123/Server/src/Serve100.Infrastructure/Resources/SegmentedSkEnvelope.cs) 与 [PvfArchive.cs](file:///E:/PC/DNF100/DNF100/CloudLauncher100/worktrees/bridge-110cn-20261123/Server/src/Serve100.Infrastructure/Resources/NativePvf100/PvfArchive.cs) 集成 |
| 资源预算策略 | 110 级（含 1.12 MiB `stackable.lst`、2.66 MiB `equipment.lst`、弓箭手 `job=16`、Lv110） | `local.json` **未配置 `Resources:Version`**，按 [EffectiveConfiguration.cs](file:///E:/PC/DNF100/DNF100/CloudLauncher100/worktrees/bridge-110cn-20261123/Server/src/Serve100.Host/EffectiveConfiguration.cs) 回退为 `ResourceBudgetPolicy.Default100` | 已内置 [ResourceBudgetPolicy.cs](file:///E:/PC/DNF100/DNF100/CloudLauncher100/worktrees/bridge-110cn-20261123/Server/src/Serve100.Infrastructure/Resources/ResourceBudgetPolicy.cs)（`Resources:Version = "110"` 启用 `Client110`）及 [110CN 补充表说明](file:///C:/Games/110CN/analysis-20261123/startup-recovery/server-runtime-110/app/Data/110CN/README.md) |
| 桥接开关 | — | `Server:Client110BridgeEnabled = true` | 已启用 110 协议桥接 |

**开发注意**：在服务端正式切换至 `Resources:Version = "110"` + 外置只读 110CN `Script.pvf` 之前，涉及 110 独有道具/技能/地图/弓箭手职业/105–110 装备的缺项或查表失败，应先确认是否由服务端仍加载 100 级 PVF 引起，避免误判为客户端协议变更。

---

## 四、现有 `startup-recovery` 解包与分析产物分类速查表

`C:\Games\110CN\analysis-20261123\startup-recovery\` 下共有 198 个顶层文件/目录（含多轮实验过程目录）。以下按 6 大类提炼可直接复用的核心产物入口：

| 分类 | 核心代表产物（相对 `startup-recovery\`，除注明绝对路径外） | 核心价值与复用场景 |
| --- | --- | --- |
| **1. 主程序映像与重建候选** | `reconstructed-candidate-20261123-221604\DNF.exe`、`candidate-manifest.json`、`structural-verification.json`、`runtime-verification.json`；`clean-entry-imports-20261123-213723\before-crt-59548\DNF.exe-0x140000000.mapped.bin` & `DNFBase.dll-0x7ffb91960000.mapped.bin`；`build_reconstructed_candidate.py`、`verify_reconstructed_candidate.py`、`delivery-086-verification.json` | 持久静态分析底本（无需再次脱壳或重新抓取内存）、重建流程复现、完整性校验基线 |
| **2. 导入与 TLS 恢复** | `import-batch-all-20261123-220055\before-crt-57492\api-imports-after-105.json`；`validated-import-callers-with-tails.json`；`clean-entry-imports-20261123-213723\before-crt-59548\tls-callback-candidates.json`；`tls-and-tail-import-review.txt`、`ace-crt-common-main.txt`、`ace-original-entry-candidates.json`；`capture_api_slots.py`、`recover_tail_import_callers.py`、`run_import_batch.py` | 查阅 699 项外部 API 槽位（RVA → DLL/函数名）、646 槽调用方及 404 条尾调映射、原 CRT 入口（`0x6db8dd8`）与 TLS 回调（`0x6db8e54`）证据 |
| **3. TCLS / GameLoader 启动链路** | `tcls-static.json`、`tcls-layout-full.txt`、`tcls-record-builder.txt`、`tcls-launch-strings.json`；`loader-mapping-disassembly.txt`、`loader-decode-key.txt`、`loader-init-context.txt`、`loader-copydata-boundary.txt`、`loader-component-architectures.json`；`tenproxy-static-readers.txt`、`verified-run-summary.json`、`ace-causality-review.json` | 排查启动参数、共享内存映射结构（`0x80000` fixture）、`WM_COPYDATA` 边界、频道连接初始化及 ACE/TenProxy 依赖因果 |
| **4. 110 频道脚本与 PVF 提取** | `pvf-110-read-20261123-191930\receipt.json`；`resource-material-scan-20261123-192026\native-header-validation.json` & `Client110Profile.json`（敏感）；`channel-resource-110-20261123-192347\channel_info.etc`、`published-local-channel-group1.etc`、`text-receipt.json`、`publication-receipt.json`；`channel-directory-parse.txt`、`channel-script-parser.txt`、`channel-selection-functions.txt`、`candidate-channel-selection-native.txt`、`extract_channel_resource.py` | 110CN NKPI 头与 3,812,361 文件目录验证证据、110 频道脚本解析与本地投影脚本（`published-local-channel-group1.etc`）、选频道客户端函数 RVA 反汇编 |
| **5. 启动脚本与复现入口** | `C:\Games\110CN\启动无ACE客户端.cmd`、`C:\Games\110CN\复现无ACE启动实验.cmd`、`C:\Games\110CN\无ACE启动实验说明.md`；`START_110CN_TO_BRIDGE.bat`、`launch_110_to_host.py`、`run_reconstructed_candidate.py`、`run_native_fixture.py`、`run_bridge_host.py`、`create_test_clone.ps1`、`server-handoff-110cn.json`、`084-client-report-padding-only.patch` | 一键复现原生副本联调（`START_110CN_TO_BRIDGE.bat`）或无 ACE 候选启动（`启动无ACE客户端.cmd`）；所有运行脚本均自动隔离在实验副本内 |
| **6. 已知限制与残余虚拟化边界** | `C:\Games\110CN\操作历史\2026-11-23-启动排查\087-开发提速与继续脱壳的边界.md`；`reconstructed-candidate-20261123-221604\runtime-verification.json`、`rebuilt-uninjected-start-20261123-222647\`、`ace-exit-base-functions.txt`、`ace-mms-file-consumers.txt` | 明确继续脱壳边界、无 ACE 候选尚未验证的登录/进房路径，以及移开 `DNFBase.dll`/`TerSafe.dll` 磁盘文件会早退的未解依赖 |

---

## 五、不同场景应复用哪份二进制映像（决策矩阵）

| 工作场景 | 首选映像 / 文件 | 备选 / 辅助参考 | 严禁误用与原因 |
| --- | --- | --- | --- |
| **IDA / Ghidra 持久化静态逆向**（协议编解码、opcode 分发、结构体布局、字符串交叉引用） | `reconstructed-candidate-20261123-221604\DNF.exe` | `candidate-manifest.json` + `validated-import-callers-with-tails.json` | 不要直接加载原生加壳 `DNF.exe`（`.text`/`.pdata` 在磁盘处于加密压缩态）；也不要把 `mapped.bin` 当普通 PE 直接拖入（其 PE 节头 `PointerToRawData != VirtualAddress` 会导致节偏移错位） |
| **核对无壳改写原始字节 / 排查重建脚本是否误伤** | `clean-entry-imports-20261123-213723\before-crt-59548\DNF.exe-0x140000000.mapped.bin`（按 flat 镜像基址 `0x140000000` 加载） | `import-batch-all-20261123-220055\before-crt-57492\DNF.exe-0x140000000.mapped.bin` | 不要以 `mapped.bin` 替代候选直接执行 |
| **分析 `DNFBase.dll` 内部逻辑** | `clean-entry-imports-20261123-213723\before-crt-59548\DNFBase.dll-0x7ffb91960000.mapped.bin` | `dnfbase-static-disassembly.txt`、`ace-exit-base-functions.txt` | 原磁盘 `DNFBase.dll` 存在壳保护，仅用于哈希基线比对 |
| **日常服务端协议联调、抓包（进赛丽亚房间 / 选角 / 副本）** | `C:\Games\110CN\启动实验\client-bridge110-20261123\`（经 `START_110CN_TO_BRIDGE.bat` / `launch_110_to_host.py` 启动） | 服务端帧日志 `server-runtime-110\runtime\logs\frames.jsonl` | 严禁直接修改 `C:\Games\110CN\110CN\` 原客户端目录 |
| **无 ACE 独立启动实验与早期握手复现** | `C:\Games\110CN\启动无ACE客户端.cmd`（自动在 `client-20261123-181951` 内临时切换候选并退出还原） | `C:\Games\110CN\复现无ACE启动实验.cmd` | 严禁直接在 `analysis-20261123\startup-recovery\reconstructed-candidate-20261123-221604\` 目录双击运行 `DNF.exe` |
| **110CN 资源结构解析与脚本提取** | 只读访问 `C:\Games\110CN\110CN\Script.pvf`（配合侧车 `sk.dat` 及 `SegmentedSkEnvelope`） | 已提取的 `channel-resource-110-20261123-192347\channel_info.etc` | 严禁把 `Client110Profile.json` / `sk.dat` 内容写入仓库、文档或日志 |

---

## 六、阶段四：定点脱虚拟化 / 去混淆准入规范与登记模板

遵循 [087-开发提速与继续脱壳的边界.md](file:///C:/Games/110CN/操作历史/2026-11-23-启动排查/087-开发提速与继续脱壳的边界.md) 的核心原则：**“是否继续脱壳由具体函数的可分析性决定，不以完整去掉所有保护作为全部服务端开发前置条件。”**

### 6.1 准入门槛（全部满足方可立项进入阶段四）

1. **确有功能阻塞**：目标函数直接阻塞某个具体的服务端协议实现、状态机校验或关键 Bug 修复（必须关联明确的功能模块与具体 opcode / 断线现象 / 报错日志）。
2. **静态常规分析已穷尽**：已在重建候选 `DNF.exe`（`E33229FD...`）中完成调用链定位，并证实以下至少一种不可静态还原形态：
   - 入口或核心分支直接跳入 `.tvm0`（RVA `0xce8f000 .. 0xddf5000`）虚拟机分发器；
   - 存在无法通过常规反编译消除的强控制流平坦化 / 间接跳转混淆 / 自修改解码桩；
   - 关键字段编码/校验算法被包在虚拟化 handler 中，无法仅靠黑盒帧对照唯一确定。
3. **黑盒与周边证据不足以低成本绕过**：已检查 `frames.jsonl` 真实收发帧、100 级既有 `Serve100` 实现以及调用方前后文（如参数结构体、返回值消费点、明文日志/错误码），确认仍无法唯一确定语义或字段边界。
4. **目标粒度严格收敛**：每次定点任务只针对**单个或同一闭环内的极少数函数 RVA**，禁止泛化为“全量脱 `.tvm0`”或“重做整包脱壳”。

### 6.2 明确排除项（禁止立项脱虚拟化）

- 反作弊、心跳上报、环境检测、ACE/TenProtect 自身保护逻辑（除非它直接阻断当前隔离本地联调，且无法通过服务端忽略/应答兼容）。
- `.text` 内可正常反编译但仅因缺符号/结构体命名而显得晦涩的普通原生函数（应归入阶段二/三的静态逆向与类型恢复，而非脱虚拟化）。
- 可通过 100 级服务端已知语义 + 真实抓包帧比对直接验证的普通协议包。

### 6.3 定点处理标准流程（四步闭环）

1. **登记准入**：在下述登记模板中填清功能阻塞点、函数 RVA、跳入 `.tvm0` 的指令证据及已排除的常规手段。
2. **最小范围采集**：优先对候选或隔离副本做针对该 RVA 的定点观测（入口参数 / 返回值 / 内存读写 / 有限指令 trace），保持原客户端与运行中服务端零改动。
3. **语义还原与交叉验证**：产出清晰的伪代码 / 算法说明 / 字段表，并用真实 `frames.jsonl` 样本或单元测试完成双向校验（Encode/Decode 一致）。
4. **沉淀并关闭**：将还原结论回写至协议索引与 `Serve100` 单元测试，更新登记表状态为 `CLOSED`，避免团队重复投入。

### 6.4 定点脱虚拟化任务登记模板

> 后续每新增一项阶段四定点任务，按以下字段追加登记（建议落盘于 `index-110cn\devirt-registry.md` 或对应阶段四目录）：

```markdown
### [DV-YYYYMMDD-001] <简明功能与目标名称>

- **状态**：`PROPOSED` | `APPROVED` | `IN_PROGRESS` | `VERIFIED` | `CLOSED` | `REJECTED`
- **关联基线**：`reconstructed-candidate-20261123-221604/DNF.exe`（`E33229FD...`）
- **阻塞的功能与协议**：<例如：C2S opcode XXXX / S2C opcode YYYY 校验失败或字段含义不明>
- **目标函数 RVA**：`0x...`（调用方 RVA：`0x...`；跳入 `.tvm0` 目标：`0x...`）
- **准入核查（四项须全勾）**：
  - [ ] 确有具体服务端功能阻塞（附日志/帧号证据：`<run_id / frame_index>`）
  - [ ] 已在重建候选静态确认落入 `.tvm0` 或强混淆无法常规反编译
  - [ ] 已排查调用前后文、100 级既有逻辑与抓包帧，仍无法唯一确定语义
  - [ ] 目标范围限定为单个函数 / 单一闭环，不扩大为整包脱壳
- **采用手段**：<参数/返回值观测 | 定点 Trace | 符号执行/切片还原>
- **还原结论与产物路径**：<伪代码、字段定义、回归测试路径>
- **验证证据**：<实测帧样本或单元测试通过记录>
```
