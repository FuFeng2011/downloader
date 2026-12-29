# 扶风下载器

Windows 下载器，基于 C# / .NET 10 / WPF / WPF UI。

- HTTP/HTTPS 多线程分段、断点续传、自动重试、单任务与全局限速
- HLS/m3u8、BitTorrent/磁力链接
- 浏览器接管、视频悬停下载、画面与声音分轨合并
- 任务管理、回收站、自动分类、完成后动作、深浅色跟随系统
- 仅本机运行，不收集数据，不联网检查更新

## 构建与打包

需要 .NET 10 SDK 与 Inno Setup 6。打包命令见 [AGENTS.md](AGENTS.md)。

`tools\ffmpeg.exe` 因超过 GitHub 单文件 100 MB 限制未纳入仓库；本地打包时把 FFmpeg 放在该路径即可。
