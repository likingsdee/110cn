# 神圣的增幅保护券（10007370）PVF 说明补丁工具

此离线工具复用 `../Festival2021/patch_pvf.py`，仅修改原生道具 `10007370`（`神圣的增幅保护券`，`stackable/ect/chn_random/chn_amplify_protect_10007370.stk`）的 `[explain]` 悬浮说明文字，其余 token 与原文件字节逐一保留。不会原位修改输入，也不读写玩家库或客户端 EXE。

- **名称**：保留原生 `<13::chn_name_10007370>`（神圣的增幅保护券）
- **交易属性**：校验并保留原生 `[attach type] [free]`（自由交易、无期限、无交易次数限制）
- **行为标签**：校验并保留原生 `[action type] [amplify protect equipment]`
- **更新后说明**：说明增幅 `+10` 以上失败时保护装备不销毁且不掉增幅等级、仅失败消耗、不适用于强化、与普通增幅保护券并存时优先消耗本券。

从仓库根目录执行（Python 及依赖同 [Festival2021](../Festival2021/README.md)）：

```powershell
python -m unittest discover -s Tool/SacredAmplifyProtect -p 'test_*.py' -v

python Tool/SacredAmplifyProtect/prepare_patch.py `
  --source '<现有Script.pvf>' `
  --sidecar 'Server/Data/Pvf/sk.dat' `
  --profile 'Server/Data/Pvf/Client100Profile.json' `
  --manifest '<新清单.json>'

python Tool/Festival2021/patch_pvf.py `
  --source '<同一Script.pvf>' `
  --sidecar 'Server/Data/Pvf/sk.dat' `
  --profile 'Server/Data/Pvf/Client100Profile.json' `
  --manifest '<新清单.json>' `
  --output '<新候选Script.pvf>' `
  --receipt '<新收据.json>'
```

生成候选后，将配套 `sk.dat` 复制到候选 PVF 同目录，并设置环境变量 `S9A1_SACRED_PROTECT_CANDIDATE` 指向新候选 PVF 运行服务端资源回归（`--suite full --case "Sacred amplify protection10007370 actual PVF"`）校验读回；确认无误后先备份原文件，再同步替换服务端与客户端 `Script.pvf` 并重启服务端。清单、候选 PVF 与收据保留在仓库外本地目录，不纳入 Git。游戏内悬浮说明与增幅保级效果由用户实测验收。
