## 2026-12-31 00:45
- 改了什么：修正 installer.iss 的 [Files] 源路径从 dist\2.0.0 指向 dist\2.0.1，并把 csproj 的 Version 同步为 2.0.1；打包入口改为相对路径并补充同步检查项。
- 为什么：v2.0.1 安装包元数据是 2.0.1，却打包了 2.0.0 的程序与扩展，导致默认目录和分类逻辑没有生效。
- 验证：静默安装到临时目录确认内嵌 exe 与扩展均为 2.0.1；全新启动写入 DownloadDirectory=C:\Users\扶风\Downloads 且 AutoCategorize=true。

## 2026-12-31 00:06
- 改了什么：默认下载目录改为用户 Downloads，默认按类型自动归类到 Video、Music、Images、Documents、Programs、Compressed；旧默认目录「Downloads\扶风下载器」在启动时自动迁移并开启归类；版本升至 2.0.1。
- 为什么：下载文件直接落在 Downloads 的分类文件夹，不再多建一层「扶风下载器」目录。
- 验证：分类默认与旧设置迁移 8 项、核心下载 20 项、浏览器桥 23 项、扩展名补全 7 项、真实 B 站画面与声音合并均通过；2.0.1 安装包编译成功。
