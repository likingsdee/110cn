# 黄金增幅书客户端堆叠候选

清单适用于 SHA-256 为 `5480b0c2985738a3923169b24b946d98f738d881c62f254b9d9124068a209542` 的本版 Script.pvf。扫描 80,410 条 `stackable` 索引项并解析显示名，核对原始 `[stack limit]` 标签后的整数。清单修改原上限为 1 的 31 个「纯净的黄金增幅书」模板和 1 个「远古的黄金增幅书」模板。每个目标只替换一个整数 token，从 1 改为 1000。原有更高上限、无显式上限的条目、黄金增幅券和同名礼盒保留原始数据。

从仓库根目录运行，候选和收据均使用新路径。构建要求见 [PVF 候选工具](../Festival2021/README.md)。

```powershell
python Tool/Festival2021/patch_pvf.py `
  --source '<原始 Script.pvf>' `
  --sidecar '<配套 sk.dat>' `
  --profile '<配套 Client100Profile.json>' `
  --manifest Tool/GoldBookStack/client-stack-limit.json `
  --output '<新候选 Script.pvf>' `
  --receipt '<新候选收据.json>'
```

候选是客户端独立配套，服务端部署仍使用原资源。原生读取器逐项核对 32 个目标仅出现指定 token 变化，并检查其余 69 个名称匹配项的 raw 字节与输入完全一致。游戏内拖拽与使用流程待验。

服务端使用原版 PVF，按相同模板 ID 给原上限为 1 的黄金增幅书提供 1000 的有效上限。存档和回执继续保存原始上限。整理消耗品栏时会合并已有散堆，优先填满靠前的格子。只有模板、期限、绑定、交易状态以及其余实例属性完全相同才合并。锁定物品、快捷栏、仓库和礼盒不参与此次整理合堆。
