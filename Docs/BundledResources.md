# 配套资源与本地PVF

当前Git仓库提供三个精确配套资源：`Server/Data/channel_info.etc`、`Server/Data/Pvf/sk.dat` 和 `Server/Data/Pvf/Client100Profile.json`。`Script.pvf` 不随Git提供，但仍是服务端运行必需的本地只读输入。全新检出或Git源码ZIP需要用户自行提供与客户端一致的PVF（可自行修改），放到 `Server/Data/Pvf/Script.pvf`；本仓库不提供PVF下载链接。普通启动不需要旧服务器目录、脱壳研究材料或原始抓包。

已验证的参考Script.pvf是客户端原始文件的逐字节副本，未解密重打包或改写；其SHA256为 `8D305CF207B2372A4E73FD308F3964ECCFCDCD65F7A2F097B22C42C70EF3A465`，大小302793466字节，封装识别为 `client100_sk_nkpi`。已核对配套客户端与服务端文件的完整大小和SHA256一致，并使用现有sk.dat及封装读取配置完成只读解析和full资源回归。现有本地PVF保留，不因取消Git跟踪而删除。sk.dat同样取自配套客户端。频道文件及封装读取配置取自已验证可运行的服务端配套资料，三个Git配套输入仍要求登记的原始字节，本地PVF允许编辑，其历史大小与SHA256只作来源参考。

此前登记的300635816字节、SHA256 `C54B5AE9845E068D6AB9F5EC03CF2B6D5984DABC3539ACF9231384CEF8DB8348` 是历史NKPI输入；它与当前SK输入的完整字节身份不同，不宣称整份资源等价。历史摘要仅作来源记录；研究预检不再以固定摘要拒绝PVF，冻结原始证据仍保留原身份，具体边界见[Setup](Setup.md#客户端与可选研究输入)。当前资源登记更新不改写PVF、sk.dat或读取配置，也不代表客户端UI已验收。

精确文件清单见[resource-manifest.json](../Server/Data/resource-manifest.json)，其中 `IncludedInGit` 区分Git交付资源与本地PVF；PVF只检查存在且非空，不限制固定大小与SHA256；三个默认配套文件保留大小与SHA256校验。[CHECK_RESOURCES.bat](../Tool/Commands/CHECK_RESOURCES.bat)只输出文件名、大小和核对结果，不显示解码配置内容。高级 Tool/Commands/START_SERVER启动前自动检查；缺失、空文件或配套文件校验失败时指出具体路径并返回非零退出码，不等到编译后才显示异常堆栈。

默认配置相对Server解析，服务端不读取本机DNF.exe。local.json和环境变量仍可指定其他只读资源路径；检查工具对自定义路径检查文件存在性，最终封装解析和业务资源验证由Host执行。替换资源不代表已经完成相应客户端的兼容/UI验收。

## 可选赛丽亚商品派生文件

按维护者要求另存的赛丽亚商品版本基于上述原始SK输入生成，大小302457508字节，SHA256 `6D3791116A6242C4BDDB39726650BE77AC95EE19EA7679FE7FBE28B1240CC60F`，沿用相同sk.dat。仅新增原索引15所指的 `ItemShop/EquipmentShop7.shp`（NPC2、两商品），对490016727与490016725追加金币价格1，并将后者使用上限及`levelUpByTable`上限85改为99。原任务券内容、其余资源和2030到期时间保留；封装另存重排导致整文件摘要变化。

这是未激活的本地派生产物，不替换默认原始PVF，不修改四项运行清单或编译启动入口，也不随Git提供。客户端与服务端实际使用时应选择同一版本。已完成两次独立生成的字节一致性、修改条目读回及服务端资源验证；客户端商店和使用UI仍待用户验收。商品与胶囊业务边界见[商店模块](Modules/Commerce.md#赛丽亚dpl商品与直升100胶囊)。

## 仓库与交付范围

保留 `.gitignore` 和 `Server/Data` 的三个精确资源例外。`Script.pvf` 由Git忽略，普通 `git add .` 不应加入PVF，禁止使用 `git add -f` 或修改忽略规则重新跟踪它；该边界不扩展到其他资源。Git检出与 `git archive` 源码ZIP均不包含PVF，运行前按上面的路径自行补齐。

此前含四个资源的Repository交接包属于历史交付范围，本次Git范围调整不表示历史包已被更改。原包 Checks、file-manifest.json 和 SourceOrigin 的历史文件摘要不参与运行，不能当作当前Git文件清单。当前本地[程序发布工具](Distribution.md)会复制四个运行输入到程序包，PVF允许本地编辑版本，另三个文件仍按清单校验；发布清单记录实际打包文件摘要；这种本地程序包与Git源码分发的资源集合不同。

客户端EXE/DLL、启动器二进制、NPK、玩家数据、原始抓包、dump及个人配置不随Git交付。使用配套客户端是独立事项；只启动服务端无需安装客户端。

## 来源与许可记录

当前Git资源范围根据维护者要求排除Script.pvf，其余三个精确资源例外保留。资源的权利和授权范围不由服务端代码的许可证推导，也不由打包行为改变；此候选没有附加或声称第三方游戏资源的新许可证。顶层源码许可仍为PENDING，见[LICENSE_STATUS](../LICENSE_STATUS.md)。保留[第三方来源通知](../THIRD_PARTY_NOTICES.md)。
