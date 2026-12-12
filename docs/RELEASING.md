# 发布 Shima

推送版本标签会构建 GitHub Release 草稿。已公开的附件和已签名的草稿均不会被工作流覆盖。网站日常更新和应用正式发版分开执行。

1. 在本地完成 Release、Debug、ARM64 构建与 WeatherProbe、AirPodsProbe。确认标签与项目版本相同，检查 CI 结果和更新日志。
2. 从草稿取回 Shima.exe、SHA256SUMS.txt 和 update.json。先与本次构建产物核对，使用维护者的离线签名流程为清单原始字节生成 update.json.sig。上传配对签名附件，把两份清单文件按原字节同步到 site 目录。不要在编辑器里重排 JSON 或转换换行。
3. 将草稿的四个附件再次下载至新目录。在仓库根目录执行下方命令，替换标签和目录。它会核验签名、官网待部署副本、下载地址、文件长度和两份 SHA-256 记录。任一条件不符时保持草稿，修正后重新核验。

~~~powershell
node tools/verify-release.mjs v1.2.5 ./out/verified-draft
~~~

4. 确认草稿未再变化，公开该版本。紧接着执行 tools/deploy-site.ps1 部署配对清单，等待远端读取校验成功。核对应用检查更新、网站主下载和 GitHub 备用链接。旧站点在配对文件上线前仍指向旧版。
5. 正式构建需要调整时用新版本号。不要改写已发布版本的文件。

本地部署使用 tools/pack.ps1 -Deploy -DeployPath 指定目标路径。若托盘应用没有可关闭的主窗口，先从托盘正常退出，避免覆盖仍在使用的程序。
