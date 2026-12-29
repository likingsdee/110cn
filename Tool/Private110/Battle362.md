# 战斗法师 34.3.6.2 兼容测试

## 范围

从 Timing 的 0D0DF6E9 和各测试副本的 Stage 程序生成配套差分。交付端只切换 DNF.exe 和 Script.pvf。独立包用本机原有 Stage 清单校验程序，保留两套图包、sk.dat、旧版还原清单和其他差分。不能从 34.3.6.2 整包或原始客户端直接安装。未经授权不得连接、更新或重启服务器。此工具不改角色存档。

新端参考样本以 BattleMage-Native362 的 audit/inputs.json、reference362 和逐级核对表为准。各 RVA 以对应版本镜像基址 0x140000000 计算。知识库只登记旧端地址。校验范围限本次涉及的技能、对象、图层和技能学习条件。

## 实现及限制

- 397 以同帧 AddA 资源的纵向差值按父子图层比例下移三层金光。396 隐藏结束阶段 TeanaSpawn 残影，保留开始动作和其余特效。
- 406 的角色和独立对象采用新斩击判定数据。两处命中回调跳到各自已有的收尾路径，关闭旧伤痕攻击槽，不移除槽号。
- 398 在原状态 0 选择 418 或 419，一次走完本人或队友动作。两个控制器均为 6600 毫秒，摄像机不额外缩放，眨眼由本人第 51 帧触发。复用旧端方向与图层创建入口，115 条轨道直接从 362 逐帧编排。对象 1 和 5 读多段配置，2、3、4 单次。保留原伤害框。退出走旧端终止请求，离开状态时原保护调用仍读 500 毫秒。不能据调用参数推断所有场景均无敌或最后一击已结算。
- 398 仍缺新版动态目标复制。旧对象大小 0x268，新版复制引用从 +0x278 开始，还依赖取目标、对象构造、登记、逐帧位置与缩放、退出释放。现有旧端动作回调能解析五种攻击名，不能用资源中的新事件名替代这些处理。未移植这组回调及新增方向音效回调。旧端保留已有绘制朝向、透明度、翻转、旋转与混合，略过新版专用采样与着色器标签。五张图的帧号用既有客户端引用交叉核对，明细见 proof.json。没有独立运行时渲染验证。
- 112 地下城等级列 4 是本端下劈读口，开关、容量、周期映射到静态列 21 到 23。320 的 1 至 11 级在 19 列旧布局中对齐 362 攻击和增益，通过旧端基础精通计算。123 保持补球、耗球和窗口，每颗额外球按 1% 计入。
- 学习上限和耗点也会影响旧页。先退 156，再退 320 付费等级。旧版保留的普通发射、棒精通、自动炫纹和未登记 TP 入口有兼容用途。共用技能差异列在技能数值核查.csv 中。没有对所有女法师全局改表。

## 离线复核

从 Tool/Private110 运行，使用父工程的 Lab。需要已安装的 Python、pefile、Capstone、Unicorn、NASM、.NET Framework 4 和 .NET 10。使用新的输出目录，避免覆盖交付文件。下列命令以首次构建为例。

```powershell
$lab = (Resolve-Path ../../../Lab).Path
$env:PYTHONPATH = Join-Path $lab 'BattleMage-C6/deps'
$r = Join-Path $lab 'BattleMage-Release362'
python -B -X utf8 battle_362.py pvf
python -B -X utf8 test_battle_362_scene.py
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $csc /nologo /target:winexe /main:Battle362 /platform:x64 /optimize+ /warnaserror+ /codepage:65001 "/out:$r/BM-362.exe" /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$r/pvf/pvf.delta,pvf" "/resource:$r/pvf/changes.bin,edits" Battle362.cs PrecenciaTrial.cs PrecenciaResources.cs "$r/pvf/SyncData.cs"
& $csc /nologo /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /target:exe "/out:$r/Check362.exe" Battle362Test.cs "$r/pvf/SyncData.cs"
& "$r/Check362.exe" $r "$lab/BattleMage-Review/fixture-ec87157b721c43d0b8ed2cc786bd43aa"
```

Battle362Reader.cs 用本地 Serve100.Game、Infrastructure、Protocol 和 .NET 10 引用编译。运行参数按顺序为带配套 sk.dat 的独立 Script.pvf 路径、Client110Profile.json、生成的 records.json。完整 PVF 单独保存在 Lab，不打进玩家包。自检记录限定为 9917FEEF 与上面这份 Stage 测试副本生成的 2BC5532F。切换校验包括程序错误、第二个文件替换失败回滚、重复、备份损坏、再次恢复和六份文件逐字节摘要。真实客户端、服务端联机、UI 和装备穿戴均未执行。
