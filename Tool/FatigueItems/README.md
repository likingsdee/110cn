# 疲劳药本地规则补丁

此离线工具扫描本版完整398种注册的单一 `[add fatigue]` 道具，生成绑定输入及每项原始字节 SHA256 的补丁清单，复用 `../Festival2021/patch_pvf.py` 输出新候选。不会原位修改输入、读写玩家库或修改客户端 EXE。

本地规则取消每日使用次数、冷却、最高等级不足100、网吧与炼金使用资格；保留原恢复量、最低等级、绑定、堆叠和期限。统一允许城镇及赛丽亚房间。两种可重复使用道具保留 `delete booster`，使用不扣来源；普通药每次扣一瓶。8221重复冲突绑定保留末项账号绑定；其他未核对冲突、附加效果和数量异常拒绝生成。156点药仍要求剩余疲劳为0。

赛丽亚区域商店的第二页追加490000031，显示名“抗疲劳秘药（156点，无次数限制）”，售价1金币、无使用冷却与使用次数限制。该源原本没有获取期限；不移除其他疲劳药的来源期限。

在仓库根目录运行（Python及依赖同 Festival2021 工具）：

```powershell
python -m unittest discover -s Tool/FatigueItems -p 'test_*.py' -v
python Tool/FatigueItems/prepare_patch.py --source '<现有Script.pvf>' --sidecar '<配套sk.dat>' --profile '<配套Client100Profile.json>' --manifest '<新清单.json>'
python Tool/Festival2021/patch_pvf.py --source '<同一Script.pvf>' --sidecar '<配套sk.dat>' --profile '<配套Client100Profile.json>' --manifest '<新清单.json>' --output '<新候选.pvf>' --receipt '<新收据.json>'
```

候选先通过服务端原生读取器的398项资源/赛丽亚商品回归，再备份并同步客户端与服务端PVF。用例可通过 `S9A1_FATIGUE_CANDIDATE` 指定待验候选。PVF、私有配置、清单原文和候选收据不加入Git。游戏内实际显示、使用及购买由用户验收。

## 110CN 赛丽亚 156 点药

使用 `prepare_patch_110cn.py` 读取当前 110CN 的 `Script.pvf`、配套 `sk.dat` 和 `Client110Profile.json`。参数与上面的清单生成命令相同。它只生成 490000031 和赛丽亚商品表两项修改。用同一补丁工具生成新包，将配套 `sk.dat` 放在候选包旁。

将 `DNF110_SERIA_FATIGUE_CANDIDATE` 指向候选包，将 `DNF110_PROFILE_PATH` 指向 110 解析配置。使用独立测试 MySQL 运行 `--suite full --group Client110EndgameEntryCostTests --case "candidate Seria 156"`。用例核对上架职业、购买扣费及零疲劳使用，并验证满疲劳拒绝后不会扣瓶。