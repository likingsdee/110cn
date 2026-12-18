# 伊奇挑战商店的城镇索引修复

在仓库根目录执行。工具复用Festival2021的PVF候选写入器，仅向`list/town.lst`追加`124 -> town/chn_theevildomwar_challenge.twn`，不修改商品、费用、限购、地图或副本。输入必须已经包含原生挑战城镇实体；已注册124时停止，先核对现有资源，避免覆盖其他任务。

```powershell
python Tool/ChallengeShop/patch_ikki_index.py `
  --source <原始Script.pvf> `
  --sidecar <匹配sk.dat> `
  --profile Server/Data/Pvf/Client100Profile.json `
  --output <新目录/Script.pvf> `
  --manifest <新目录/manifest.json> `
  --receipt <新目录/receipt.json>
```

输出目录需预先建立，三个输出路径须不存在。保留匹配的sk.dat供资源提供器重读；不要将PVF或本机绝对路径加入Git。客户端与服务端的原输入若不同，应分别生成候选，不互相覆盖原有差异。收据记录输入／输出摘要、替换条目的前后摘要和保留项；写入器重新打开候选，检查所有未修改条目的原始字节一致。

部署前使用正式资源提供器确认town124可解析、area0出生点及0→1道路有效，并用正式商店目录解析NPC400001110/shop400000102的两份完整报价。商品490014135／490014136各以490014021×3支付，各账号累计2次；保持原始期限。此检查不代表客户端UI或挑战副本已验收。

部署须与对应服务端修复配套，先保留原PVF、sk.dat及摘要作为回滚；关闭已经核对路径、PID、启动时间及归属的客户端／服务端后更换，重启读取新输入。不得在一端运行旧版本时单独发布另一端资源。云端上传依仓库约定另需用户明确授权；不修改玩家存档。
