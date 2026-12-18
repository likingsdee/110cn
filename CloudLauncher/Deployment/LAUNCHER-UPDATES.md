# 登录器程序发布

登录器0.1.10起在启动、更新按钮及登录前检查自身版本。旧版资源清单继续仅管理游戏资源和配套工具，不包含外壳EXE。0.1.9及更早版本必须首次手动安装支持自更新的版本。

云网关通过 `HF100_LAUNCHER_UPDATES_ROOT` 指向独立绝对目录。未配置时检查端点返回204（下载端点返回404），客户端继续原流程；已配置但数据缺失或损坏时返回503并阻止带错包启动。

目录内容：`manifest.json` 和 `files/<大写SHA256>`。清单固定结构为：

```json
{"schema":1,"profile":"s9a1-100cn-v1","version":"0.1.10","size":66379048,"sha256":"替换为实际EXE的64位SHA256","architecture":"win-x64"}
```

示例大小和摘要必须替换为实际发布文件值，版本必须与EXE的FileVersion前三段相同，且比已发布版本高。同版本不强制替换，不自动降级。发布Win x64 self-contained single-file，并启用IncludeNativeLibrariesForSelfExtract及EnableCompressionInSingleFile；不要发布依赖外部DLL的壳或测试可执行文件。

先写完整blob并核对大小、摘要、PE版本，再原子替换manifest。新接口为原TLS网关上的 `/api/v1/launcher/manifest.json`、`/api/v1/launcher/files/{sha256}`；仍使用已配证书指纹，不开放7080端口的登录器例外，不接受清单携带任意URL、目标文件名或启动参数。接口只下载当前清单引用的blob。

旧登录器收到新包后，由同包的专用更新模式核对父进程和文件身份、等待正常退出，再替换并重开。暂存和本次恢复文件仅在登录器目录的 `.dnf100-launcher-updates` 下；不会修改账号、角色数据库或主动结束游戏。

验证入口包括Gateway的 `--self-test-launcher-updates`、原 `--self-test-updates`、Verification的 `--launcher-download-tests` 和真实合成进程交接验证。发布验收应分别记录元数据、blob下载摘要、进程替换证据和未观察的玩家界面行为。
