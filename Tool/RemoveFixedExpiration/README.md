# 离线 PVF 去除固定日期期限工具

本工具用于生成去除物品固定日期期限的新候选 `Script.pvf`，仅作为离线维护脚本使用，**不会原地修改源 `Script.pvf`、`sk.dat` 或配置文件**，也不内置任何私钥。

## 处理范围

仅扫描 `list/stackable.lst` 与 `list/equipment.lst` 中的 type-1 物品脚本：

- **移除**：
  - `[expiration date]`（固定日期，含已过期的历史活动道具与 2030 年到期道具）
  - `[fatiguetime monthly delete]`（每月 1 日 06:00 固定统一删除，例如 `10321125` `[冒险]本职业神器符文神秘礼盒`）
- **保留**：
  - `[usable period]`（相对时长，例如 3 天/7 天/30 天期限道具与租借武器）
  - `[daily delete item]` / `[weekly delete item]`（每日/每周定时删除）
  - `[title expiry date]` / `[action expiration info]`
  - 非物品脚本（`etc/`、`npc/`、`dungeon/` 等）及物品脚本内其余全部 token 逐字节原样保留

## 用法

```powershell
python Tool/RemoveFixedExpiration/prepare_patch.py `
  --source E:\DNF100\DNF100\Script.pvf `
  --sidecar E:\DNF100\DNF100\sk.dat `
  --profile Server\Data\Pvf\Client100Profile.json `
  --output E:\DNF100\DNF100\Script.no-fixed-expiry.pvf `
  --receipt E:\DNF100\DNF100\Script.no-fixed-expiry.receipt.json
```

生成前会原地重建受影响的压缩 group chunk（确保输出文件大小安全位于 `sk.dat` 区域长度边界内），并在落盘前对整包重新解密回读校验所有受影响条目、哈希区块、目录表与字符串池。

> 提示：若将生成的候选 `Script.no-fixed-expiry.pvf` 放在独立目录测试，请在同一目录放置未修改的原版 `sk.dat`（100 封装格式依赖同目录 `sk.dat` 解密）。

## 单元测试

```powershell
python -m unittest discover -s Tool/RemoveFixedExpiration -p "test_*.py" -v
```
