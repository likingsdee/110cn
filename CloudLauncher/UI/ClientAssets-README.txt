100 客户端界面素材

云服登录器复用用户提供的匹配 100 客户端中的 TCLS 登录界面元素：
- TCLS/ui/movie/static/media/winbg.png：星空背景和银色外框；
- gamerole.png：男女格斗家立绘；aside-bg.png：账号面板；
- btn-lg.png：通用按钮；btn-login.png：原生金色登录按钮的四种状态；
- TCLS/ui/movie/static/css/main*.css 中 .aside-logo:before 和 .win-btn
  的内嵌 PNG：DNF 标志和最小化/关闭按钮。

从仓库根目录准备素材：
powershell -NoProfile -ExecutionPolicy Bypass -File .\CloudLauncher\UI\Prepare-ClientAssets.ps1 -ClientDirectory '<完整客户端目录>'

CloudLauncher/Build.ps1 自动执行上述准备。之后可直接构建 UI 项目。
素材复制到 UI/artifacts/ClientAssets，受现有 artifacts 忽略规则保护；
这些客户端原始素材和本地来源摘要不加入 Git，也不扩展仓库运行资源清单。
构建时素材嵌入登录器程序集；玩家无需另外复制 TCLS 界面文件。
缺失素材时构建报错，按提示重新从匹配客户端准备，不回退到无关图片。
source-manifest.json 记录各项来源相对路径和 SHA-256，供本地构建核对。
这些素材属于原客户端权利方；此复用不构成对客户端素材的重新许可。
