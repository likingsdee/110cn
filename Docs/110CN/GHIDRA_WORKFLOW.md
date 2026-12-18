# 110CN DNF.exe Ghidra 12.1 持久化逆向分析工作流手册

本文档记录 110CN 客户端（无 ACE 重建候选 PE）在 **Ghidra 12.1** 中的环境核验结果、持久化工程结构、局部按需反编译规范、符号与注释批量导入/导出脚本用法，以及与 `mapped.bin` 的 RVA 换算约定。

> **隔离与安全红线**：所有 Ghidra 工程数据库与大文件均独立存放在 `C:\Games\110CN\ghidra-project\`，严禁放入 Git 工作树；分析过程不修改原客户端/服务端文件，亦不触碰任何运行中进程。

---

## 1. 环境核验实测结果

| 检查项 | 实测值 | 状态 |
|---|---|---|
| Ghidra 版本与路径 | `C:\ghidra` — **Ghidra 12.1 PUBLIC** (`build 20260513`) | 正常 |
| Ghidra JDK 要求 | `application.java.min=21`, `application.java.compiler=21`（来自 `C:\ghidra\Ghidra\application.properties`） | 需 JDK 21+ |
| 系统环境变量 `JAVA_HOME` | `C:\Program Files\Microsoft\jdk-17.0.14.7-hotspot\`（JDK 17） | 不满足 21 |
| 系统 `PATH` 中的 `java` | `C:\Program Files (x86)\Common Files\Oracle\Java\java8path\java.exe`（JRE 1.8.0_441） | 不满足 21 |
| **Ghidra 实际生效 JDK** | `%APPDATA%\ghidra\ghidra_12.1_PUBLIC\java_home.save` → `C:\Program Files\JetBrains\IntelliJ IDEA 2025.3.1.1\jbr`（**OpenJDK 21.0.9**，含 `java.exe` 与 `javac.exe` 21.0.9） | **已实测可用** |
| 内置 Gson 库 | `C:\ghidra\Ghidra\Framework\Generic\lib\gson-2.13.2.jar` | 脚本直接可用 |
| `analyzeHeadless.bat` 实测 | 工程创建、232MB PE 导入、Java 脚本实时编译与执行全部退出码 `0` | **通过** |

> **说明**：如果未来卸载或升级 IntelliJ IDEA 导致 `jbr` 路径变化，只需安装任意标准 **JDK 21**（如 Eclipse Temurin 21 / Microsoft OpenJDK 21），并在 `C:\ghidra\support\launch.properties` 中设置 `JAVA_HOME_OVERRIDE=<你的JDK21路径>`（或更新 `%APPDATA%\ghidra\ghidra_12.1_PUBLIC\java_home.save`）即可恢复。

---

## 2. 持久化工程路径与目标 PE 结构

### 2.1 关键路径清单

- **Ghidra 工程目录**：`C:\Games\110CN\ghidra-project\`
  - 工程文件：`C:\Games\110CN\ghidra-project\DNF110CN.gpr`
  - 数据库目录：`C:\Games\110CN\ghidra-project\DNF110CN.rep\`
  - 工程内程序名：`/DNF.exe`
- **导入的目标 PE**：
  - 路径：`C:\Games\110CN\analysis-20261123\startup-recovery\reconstructed-candidate-20261123-221604\DNF.exe`
  - 大小：`232,853,504` 字节（约 222 MiB）
  - SHA256：`e33229fd15b3e331ac95d8add33f40bd8aaefa9392c4bfb5173e51de164de22b`
  - 清单文件：`C:\Games\110CN\analysis-20261123\startup-recovery\reconstructed-candidate-20261123-221604\candidate-manifest.json`（含 699 个 IAT 槽位与 1 条推断导入）
- **Ghidra 脚本目录**：`C:\Games\110CN\analysis-20261123\index-110cn\ghidra-scripts\`
  - 导入脚本：`Import110CNSymbols.java`
  - 导出脚本：`Export110CNSymbols.java`
- **一键运维脚本**：`C:\Games\110CN\analysis-20261123\index-110cn\init_ghidra_project.ps1`
- **默认符号清单**：`C:\Games\110CN\analysis-20261123\index-110cn\protocol-index-110cn.json`
- **默认导出归档**：`C:\Games\110CN\analysis-20261123\index-110cn\symbols-110cn-export.json`

### 2.2 基址、架构与实测节区表

- **Loader**：Portable Executable (PE)
- **Language / Compiler**：`x86:LE:64:default:windows`
- **ImageBase**：`0x140000000`
- **重建入口点**：`entry_rva = 115051992` (`0x6db8b58`) → VA `0x146db8b58`
- **重建 TLS 回调**：`tls_callback_rva = 115052116` (`0x6db8bd4`) → VA `0x146db8bd4`

以下节区表由 `Export110CNSymbols.java` 直接从持久化工程读取核验：

| 节区名 | 起始 VA | 结束 VA | 大小 (Hex) | 权限 | 用途说明 |
|---|---|---|---|---|---|
| `Headers` | `0x140000000` | `0x140000fff` | `0x1000` | `R--` | PE 头与节区表 |
| `.text` | `0x140001000` | `0x147467fff` | `0x7467000` | `R-X` | 主可执行代码段（约 116 MiB） |
| `.rdata` | `0x147468000` | `0x14affcfff` | `0x3b95000` | `R--` | 只读数据、字符串、RTTI 及 699 个重建 IAT 槽位（起于 `0x147468000`） |
| `.data` | `0x14affd000` | `0x14ca55fff` | `0x1a59000` | `RW-` | 可读写全局/静态数据 |
| `.pdata` | `0x14ca56000` | `0x14cddbfff` | `0x386000` | `R--` | x64 异常展开表（`RUNTIME_FUNCTION`，可辅助快速确定函数边界） |
| `_RDATA` | `0x14cddc000` | `0x14ce22fff` | `0x47000` | `R--` | 附加只读数据 |
| `.rsrc` | `0x14ce23000` | `0x14ce8efff` | `0x6c000` | `R--` | 资源段 |
| `.tvm0` | `0x14ce8f000` | `0x14ddf4fff` | `0xf66000` | `R-X` | 保护器/虚拟化相关代码段 |
| `.ace` | `0x14ddf5000` | `0x14de09fff` | `0x15000` | `RWX` | 原 ACE 残留节区（候选已绕开启动路径） |
| `.rbuild` | `0x14de0a000` | `0x14de10fff` | `0x7000` | `R--` | 重建导入目录（`IMAGE_IMPORT_DESCRIPTOR` 等） |

---

## 3. 在 GUI 中打开工程与按需局部反编译（防卡死指南）

本工程导入时刻意使用了 `-noanalysis`，避免对 232MB 可执行文件执行耗时的全量自动分析。

### 3.1 打开步骤

1. 双击或运行 `C:\ghidra\ghidraRun.bat` 启动 Ghidra GUI。
2. 菜单选择 `File -> Open Project...`，打开 `C:\Games\110CN\ghidra-project\DNF110CN.gpr`。
3. 双击工程中的 `/DNF.exe` 打开 CodeBrowser。
4. **关键**：弹出 *"DNF.exe has not been analyzed. Would you like to analyze it now?"* 对话框时，**务必点击 `No`！**
   - 如果误点 `Yes` 执行默认全量分析，232MB PE 的全局数据流/栈帧/交叉引用分析会耗时数十分钟甚至触发堆内存不足。

### 3.2 推荐的按需局部反编译流程

1. **快速定位**：按快捷键 `G`（Go To），输入目标 VA（如 `0x146db8b58`）或通过 `Window -> Bookmarks` 按 `110CN` 类别直接跳转。
2. **局部反汇编**：若目标地址尚未反汇编，按 `D`（Disassemble）仅反汇编当前分支可达指令。
3. **创建函数并反编译**：将光标放到函数起始地址，按 `F`（Create Function），右侧 `Decompile` 窗口会在 1–3 秒内生成 C 伪代码。
   - **提示**：若不确定某段代码的函数起点，可先查看 `.pdata` 中的 `RUNTIME_FUNCTION` 记录，或在 `Analysis -> One Shot -> Windows x86 PE Exception Handling` 中仅对选定范围执行异常表解析。
4. **命名与注释持久化**：
   - 重命名函数或标签：`L`
   - 编辑函数签名：`F`（在已有函数处）或右键 `Edit Function Signature`
   - 添加 Plate Comment（函数头块注释）：`/`
   - 添加 Pre Comment（指令上方注释）：`Ctrl+Shift+;`
   - 添加 EOL Comment（行尾注释）：`;`
   - **保存落盘**：按 `Ctrl+S` 保存到 `DNF110CN.rep`，并定期运行 `Export110CNSymbols.java` 导出纯文本 JSON 归档。

### 3.3 堆内存调优（可选）

如果后续需要在 GUI 里同时打开多个大函数或跑局部引用扫描，可在 `C:\ghidra\support\launch.properties` 或环境变量中增加最大堆内存：
- Headless 专用环境变量：`GHIDRA_HEADLESS_MAXMEM=6G`（`init_ghidra_project.ps1` 默认设为 `6G`）
- GUI 通用环境变量：`GHIDRA_MAXMEM=8G`（视本机空闲内存设定）

---

## 4. 符号导入与导出脚本使用指南

两个脚本均采用 Ghidra 内置 Java 脚本机制（`GhidraScript` + Ghidra 自带 `gson-2.13.2.jar`），无需额外 Python/Jython 环境。

### 4.1 在 GUI 中挂载与运行

1. 在 CodeBrowser 中打开 `Window -> Script Manager`。
2. 点击右上角 `Manage Script Directories`（列表图标），添加目录：
   `C:\Games\110CN\analysis-20261123\index-110cn\ghidra-scripts`
3. 刷新后在左侧分类树展开 `110CN`：
   - 双击 `Import110CNSymbols.java`：若默认文件 `protocol-index-110cn.json` 存在则直接导入；若不存在会弹出文件选择器供手动选择 JSON。
   - 双击 `Export110CNSymbols.java`：直接导出至 `C:\Games\110CN\analysis-20261123\index-110cn\symbols-110cn-export.json`。

### 4.2 在命令行（Headless）或一键脚本运行

> **Windows 批处理注意**：`analyzeHeadless.bat` 是 `.bat` 脚本，Windows `cmd.exe` 会把未加引号的 `=` 当作参数分隔符拆分。因此命令行传参**推荐使用无等号的两段式参数**（`-f <path>`、`--iat <path>`、`-o <path>`）；脚本内部已同时兼容两段式与 `key=value` 写法。

#### 方式 A：使用一键 PowerShell 包装脚本（推荐）

```powershell
cd C:\Games\110CN\analysis-20261123\index-110cn

# 1. 演练导入（dry-run + readOnly，不改动工程数据库）
.\init_ghidra_project.ps1 -ImportSymbols -ImportIAT -DryRun

# 2. 正式导入 protocol-index-110cn.json 与 699 个 IAT 槽位注释
.\init_ghidra_project.ps1 -ImportSymbols -ImportIAT

# 3. 仅标注 699 个 IAT 槽位与入口/TLS 注释
.\init_ghidra_project.ps1 -ImportIAT

# 4. 导出当前工程中的用户自定义函数名、标签、注释与 110CN 书签
.\init_ghidra_project.ps1 -ExportSymbols

# 5. 若需从零重建工程（谨慎：会覆盖原工程数据库，请先导出备份！）
.\init_ghidra_project.ps1 -ForceOverwrite
```

#### 方式 B：直接调用 `analyzeHeadless.bat`

```powershell
$env:GHIDRA_HEADLESS_MAXMEM = "6G"

# 导入自定义 JSON + candidate-manifest.json（加 dry-run 可仅演练）
& "C:\ghidra\support\analyzeHeadless.bat" `
  "C:\Games\110CN\ghidra-project" "DNF110CN" `
  -process "DNF.exe" -noanalysis -max-cpu 4 `
  -scriptPath "C:\Games\110CN\analysis-20261123\index-110cn\ghidra-scripts" `
  -postScript "Import110CNSymbols.java" `
    "-f" "C:\Games\110CN\analysis-20261123\index-110cn\protocol-index-110cn.json" `
    "iat"

# 导出符号与注释为稳定排序 JSON（只读模式，不锁写盘）
& "C:\ghidra\support\analyzeHeadless.bat" `
  "C:\Games\110CN\ghidra-project" "DNF110CN" `
  -process "DNF.exe" -noanalysis -readOnly -max-cpu 4 `
  -scriptPath "C:\Games\110CN\analysis-20261123\index-110cn\ghidra-scripts" `
  -postScript "Export110CNSymbols.java" `
    "-o" "C:\Games\110CN\analysis-20261123\index-110cn\symbols-110cn-export.json"
```

### 4.3 `Import110CNSymbols.java` 参数与幂等保护规则

- **支持参数**：
  - `-f <path>` / `--file <path>` / 直接传 `<path>`：指定任意 JSON 文件（可传入多个）。自动识别以下 JSON 结构：
    - `ghidra_symbols` 数组（如 `protocol-index-110cn.json`）
    - `symbols` 数组或顶层 JSON 数组
    - `imports` 对象（`candidate-manifest.json` 格式，含 `imports`、`inferred_imports`、`entry_rva`、`tls_callback_rva`）
    - `Export110CNSymbols.java` 导出文件（`functions` / `labels` / `comments` / `bookmarks`，支持完整回放恢复）
  - `iat` 或 `--iat <manifest.json>`：导入 `candidate-manifest.json` 中的 699 个 IAT 槽位 EOL 注释、推断导入说明以及入口/TLS 书签。
  - `overwrite`：允许覆盖已有用户自定义函数名/标签（**默认关闭**）。
  - `dry-run`：演练模式，仅解析与输出统计，不写入数据库。
  - `-b <hex>`：指定输入 VA 的参考基址（默认 `0x140000000`）。
- **幂等保护机制**：
  1. 若地址已有函数且其名称为用户自定义名（非 `FUN_`、`thunk_FUN_`、`LAB_`、`DAT_`、`SUB_`、`EXT_` 且非 `DEFAULT` 来源），默认**绝不覆盖函数名**，而是将建议名称以 `[110CN-Import]` 追加到 Plate Comment 中。
  2. 若地址没有函数（即使位于 `.text` 可执行段），**绝不盲目调用 `createFunction`**，仅安全添加标签、Plate Comment 与 `110CN` 书签，避免破坏尚未确认的函数边界。
  3. 注释采用按行去重合并：重复运行导入脚本不会产生重复注释行或重复书签。

### 4.4 `Export110CNSymbols.java` 参数与过滤规则

- **支持参数**：
  - `-o <path>` / `--out <path>`：指定导出 JSON 路径（默认 `C:\Games\110CN\analysis-20261123\index-110cn\symbols-110cn-export.json`）。
  - `--all-bookmarks`：导出全部书签（默认仅导出 `110CN*` 类别或注释含 `[110CN` 的书签）。
  - `--include-loader`：连同 PE Loader 自动生成的导出函数与 PE 头/IAT/资源段自动注释一并导出（默认跳过这些噪声以保持 Git Diff 干净，并在 `stats.skipped_loader_*` 中记录跳过数量）。
- **排序稳定性**：所有 `functions`、`labels`、`comments`、`bookmarks` 均严格按地址（及名称/类别）升序输出，使用 UTF-8 格式化缩进 JSON，适合直接纳入版本控制或差异比对。

---

## 5. 与 `0x140000000.mapped.bin` 的 RVA 换算约定

在 110CN 逆向流水线中，内存转储文件（如 `capture-*\2-final-DNF.exe.mapped.bin`）与 Ghidra 持久化工程（加载重建候选 `DNF.exe`）共享同一套虚拟地址空间布局：

$$\text{VA} = \text{ImageBase} + \text{RVA} = \text{0x140000000} + \text{RVA}$$

$$\text{RVA} = \text{VA} - \text{0x140000000}$$

### 关键对齐规则

1. **`mapped.bin` 文件偏移 === RVA**：
   - `*.mapped.bin` 是按内存虚拟镜像（`SectionAlignment = 0x1000`）连续转储的二进制，因此任意符号在 `mapped.bin` 中的**文件偏移直接等于其 RVA**。
2. **Ghidra 中显示的 VA === `0x140000000 + mapped.bin 偏移`**：
   - Ghidra 按 PE 节区表将磁盘 `DNF.exe` 映射到 `ImageBase = 0x140000000`，因此 Ghidra 中的虚拟地址减去 `0x140000000` 后，与 `mapped.bin` 文件偏移 **1:1 严格一致**。
   - 注意：磁盘文件 `DNF.exe` 本身的原始文件偏移（Raw Offset）因节区文件对齐可能与 RVA 不同，跨工具传递地址时**统一使用 RVA 或基于 `0x140000000` 的 VA**，切勿混用磁盘 Raw Offset。
3. **对照验证示例**：

| 目标项 | RVA (`mapped.bin` 偏移) | Ghidra VA (`ImageBase = 0x140000000`) | 所在节区 |
|---|---|---|---|
| PE 头起始 | `0x0` | `0x140000000` | `Headers` |
| `.text` 起始 | `0x1000` | `0x140001000` | `.text` |
| 重建入口点 (`entry_rva`) | `0x6db8b58` (`115051992`) | `0x146db8b58` | `.text` |
| 重建 TLS 回调 (`tls_callback_rva`) | `0x6db8bd4` (`115052116`) | `0x146db8bd4` | `.text` |
| 首个 IAT 槽位 (`ADVAPI32!RegCloseKey`) | `0x7468000` (`122060800`) | `0x147468000` | `.rdata` |
| 推断导入 (`SetUnhandledExceptionFilter`) | `0x7468578` (`122062200`) | `0x147468578` | `.rdata` |

4. **JSON 符号表字段约定**：
   - `Import110CNSymbols.java` 优先读取 `rva` / `slot_rva` / `offset` 并加上当前工程的 `ImageBase`；若 JSON 中仅提供 `va` / `address` / `addr`，则按 `ImageBase + (va - 0x140000000)` 映射，即使未来对工程做 Rebase 也能正确对齐。
