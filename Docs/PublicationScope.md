# 文件范围

当前Git仓库包含五项目、入口、文档、通用配置、必要工具、独立合成测试材料，以及维护者明确指定的三个配套运行资源。Script.pvf不随Git交付，现有本地文件保留，并继续作为只读运行输入校验。顶层许可待定，已有第三方许可证与署名保留。

Git携带Server/Data/resource-manifest.json中 `IncludedInGit=true` 的频道脚本、sk.dat及配套解码配置；PVF标记为false，禁止重新加入跟踪。精确范围及自行提供PVF的步骤见[BundledResources](BundledResources.md)；其余客户端/启动器/脱壳二进制、NPK、其他profile/密钥、玩家库、原始抓包/完整解码JSON、转储、运行产物和本机配置仍不携带。Git源码ZIP不包含PVF或.git对象。

此前含四资源的交接ZIP属于历史交付材料，本次Git范围调整未改写那些包。本地[PUBLISH程序包](Distribution.md)仍可在校验本地PVF后携带四个运行输入，与Git源码ZIP的资源范围不同。

PublicSamples全部由显式测试字段独立生成，普通序号属于测试值，内联原始帧已改为读取合成样本。保留字段、CRC、长度、边界、业务、事务和TCP验证；原始兼容验证从显式外部目录读原字节，继续使用固定manifest和原帧哈希。

生成器、测试常量和文档同样纳入文件审查。Tool/Check-PublicSource.py扫描已跟踪和未忽略候选文件，按 `IncludedInGit` 检查三个Git资源的纳入状态、大小与SHA256，并拒绝将Script.pvf纳入Git；其余文件继续检查禁止目录/扩展、本机路径、其他密钥特征、Markdown断链及样本分类。运行资源检查仍校验四个输入，新增任意Data文件不会自动得到例外。扫描通过不单独证明许可已落实。

SourceOrigin保留初始公开导入的来源对照及后续代码基线；其中Files是历史摘要，不能当作当前文件清单。外层交付清单也只描述对应历史包；当前Git范围以实际跟踪文件及资源清单的 `IncludedInGit` 标记为准。原项目和完整审查档案保持私有只读，来源作者和第三方许可不因新快照而消失。

Issue/PR提供最小必要复现和准确验证，合成材料明确标识；完整游戏资产和原始账户/会话数据不作为附件。
