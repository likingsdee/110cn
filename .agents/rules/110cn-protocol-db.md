---
trigger: always_on
alwaysApply: true
---
# 110CN 协议与函数知识库查表与回写规则

在排查、设计或修复任何 110CN（`bridge-110cn`）协议包、帧序、客户端函数 RVA 或服务端桥接路由问题时，必须严格遵守以下工作流：

1. **查表优先（严禁盲目重复反编译）**：
   - 遇到任何 Opcode、未知包、RVA、结构体偏移或时序疑问，**第一步必须先查询 110CN 协议知识库**：
     - 知识库目录：`Docs\110CN\protocol-db\`
     - 秒查命令：
       - `python Docs\110CN\protocol-db\query_110cn.py <opcode>`（查该 Opcode 的 C2S / ACK / NOTI 全方向、加密槽、体长、是否期望 ACK、客户端 RVA、服务端状态、关联函数与流程）
       - `python Docs\110CN\protocol-db\query_110cn.py --rva <0xRVA>`（按 RVA/VA 查函数职责与关联包）
       - `python Docs\110CN\protocol-db\query_110cn.py --search <关键词>`（跨协议/函数/流程全文搜索）
       - `python Docs\110CN\protocol-db\query_110cn.py --missing [--domain <域>]`（查客户端存在但服务端未对接的包）
   - 仅当知识库记录为未精标骨架（`auto_binary`/`auto_server`）、字段不足或实测出现反证时，才针对该 RVA 做定向反汇编验证。

2. **新结论必回写（持续沉淀，杜绝二次踩坑）**：
   - 凡通过反汇编 `DNF.exe`、分析抓包日志或联调验证得到的新结论（包括协议字节布局、是否期望 ACK、关键函数 RVA、结构体偏移、实测坑点与帧序铁律），**必须在当前任务完成前同步回写到知识库**：
     - 方式 A（快速单条）：运行 `query_110cn.py --add-packet / --add-func / --add-flow`（写入 `overrides/manual_updates.json` 并自动刷新入库）；
     - 方式 B（批量精标）：更新 `overrides/domain_*.json` 对应业务域文件后，运行 `python Docs\110CN\protocol-db\build_knowledge_db.py` 刷新 `dnf110_knowledge.db`、`exports/*.jsonl` 与 `README.md`。
   - 严禁将未经验证的猜测或 100 级 32 位地址写入 110CN 知识库；所有回写条目必须写明 `verified_source`（如 `DNF.exe RVA`、抓包日志或服务端源码路径）。
