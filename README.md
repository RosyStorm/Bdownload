# Bdownload · 哔哩哔哩、抖音与微信视频号下载

[下载 Windows x64 安装版](https://github.com/RosyStorm/Bdownload/releases/download/v1.3.0/Bdownload-Setup-1.3.0-x64.exe) · [下载免安装便携包](https://github.com/RosyStorm/Bdownload/releases/latest/download/Bdownload-win-x64.zip) · [查看版本与校验值](https://github.com/RosyStorm/Bdownload/releases/latest)

适用于 Windows 10 / 11 x64。下载好的 MP4 可以离线播放、复制到其他硬盘或自行备份。程序不会定期清理视频。

## 安装与启动

- **安装版**适合日常使用。运行 `Bdownload-Setup-1.3.0-x64.exe`，按向导操作。程序安装到当前用户的 `%LOCALAPPDATA%\Programs\Bdownload`，可从开始菜单启动，也可选择创建桌面快捷方式。更新前先退出程序。可通过 Windows“已安装的应用”卸载，卸载会保留已下载的视频和个人设置。
- **便携版**解压后双击 `Bdownload.exe`，保留旁边的 `tools` 文件夹。两个版本都已包含运行环境和下载组件，共用当前用户的下载记录和设置。
- 本版本没有代码签名。可用 PowerShell 的 `Get-FileHash` 核对下载文件的 SHA-256 与发布页是否一致。

## 保存视频

1. 在抖音或微信视频号的分享菜单中选择“复制链接”，或复制[哔哩哔哩](https://www.bilibili.com/)视频播放页链接、分享短链或 BV 号。
2. 点击“粘贴链接”或按 Ctrl + V。可以混合粘贴三个平台的链接，每行一个，每批最多 100 个不同链接。
3. 确认保存位置。只有微信视频号任务可选用第三方解析。点击“开始下载”或按 Ctrl + Enter。
4. 下载完成后，点击“播放”或文件夹图标。默认目录是当前 Windows 用户的“视频”文件夹下的 `Bdownload`。

首次使用可用[这段约 13 秒的公开素材](https://www.bilibili.com/video/BV1gE411a7hi/)试一下。

## 抖音

支持 `https://www.douyin.com/video/…` 视频页、`https://v.douyin.com/…/` 短链、移动分享页和带 `modal_id` 的网页链接。可以直接粘贴整段分享文案，包含 `https\://` 的链接也能识别，无需删除末尾的口令或日期。

- **默认保存分享版**，保留平台水印。粘贴抖音链接后，可勾选 **下载无水印版**，再点击“开始下载”。这个开关只对新加入的抖音任务生效，重试时沿用原任务的选择。
- **无水印版**使用抖音公开播放的视频，保留原有画幅和声音，无需裁切、模糊或重新编码。作者嵌入画面的标识和字幕会保留。仅用于自己的作品或已获授权的视频。
- 无水印版文件名以“抖音（无水印）”开头，可和普通分享版同时保留。获取不到该版本时，程序会提示失败。要改为下载分享版，请取消勾选后重新添加链接。
- 程序直接读取抖音公开分享页，不读取浏览器 Cookie，也不会把抖音链接发送给视频号解析服务。
- 每个视频保存为单个 MP4 文件，文件名含作者、标题和作品编号。程序检查文件格式、视频轨道和时长，验证通过后才写入最终文件。停止后会清理临时文件，再次下载从头开始。
- 仅支持公开可下载的单条视频。图集、直播、需登录或受限的作品不支持。若短链失效，请复制完整播放页链接。更新后可直接在原来的失败任务上点击“重试”。

## 微信视频号

支持 `https://weixin.qq.com/sph/…` 分享短链和 `https://channels.weixin.qq.com/finder-preview/pages/sph?id=…` 预览链接。程序会去掉跟踪参数，同一作品的两种链接在同一批次只处理一次。

默认仅请求微信公开预览。部分作品只提供标题和封面，遇到这种情况可以勾选 **允许视频号第三方解析**，然后点击任务旁的“重试”。

- 开启后，新建或重试的视频号任务在微信未返回视频地址时，会向[求原图的公开解析服务](https://ynvan.com/wechat-channels)提交规范化的视频号短链。服务方可见该链接和请求 IP。程序不会向该服务发送账号信息、浏览器 Cookie、本地文件、其他粘贴文字、抖音或 B 站链接。
- 关闭开关也会取消尚在排队的任务使用第三方解析的许可。已发出的请求无法撤回。重新打开程序后开关默认关闭。
- 程序核对微信预览的作者、文案和作品链接后，直接从腾讯视频服务器下载 MP4。下载前后的地址只在本次任务中使用，历史记录中保留分享短链。只有封面、信息不匹配或文件检查失败时不会把任务标为已完成。
- 视频号按网页提供的画质保存。文件名包含作品标识，重复下载会保留已有的同名文件。点击“停止”会清理未完成的临时文件，下次从头下载。直播、图集、私密及付费内容不在支持范围内。第三方服务不可用或限流时可稍后重试。

## 哔哩哔哩

- 支持常见的视频页链接、BV 号、av 号、b23.tv 和 bili2233.cn 分享短链，以及公开可访问的番剧播放页。短链需能跳转到受支持的播放页。
- 默认选择“最高可用”。指定的画质不可用时，程序会优先选择不高于目标的可用画质。完成后可以看到实际分辨率和文件大小。
- “当前分 P”保留链接指定的分 P，如 `?p=2`。没有指定时取第一集。“全部分 P”会忽略普通视频的分 P 参数，按顺序保存各集。番剧单集链接仅对应该集，整季链接可以选择第一集或整季。
- 视频和音频可能分别显示进度。程序会自动合并为 MP4，再检查视频轨道、时长及原视频已知的音频轨道。原片无声时将显示“无音轨”。
- 文件名包含标题、视频标识和实际分辨率。已有同名文件会保留。同名文件若已损坏，请先移走它或更换目录，再重新提交链接。
- 点击“停止”后可以继续。程序会尝试复用保存目录中 `.Bdownload` 下的临时文件，实际续传能力取决于视频源。确认不再需要续传时，可在关闭程序后自行清理该临时目录。

## 保存位置与记录

- 队列按顺序处理。更改保存目录仅影响新提交的任务。移除或清空记录只改变列表，不会删除 MP4。
- 保存位置、画质和最近 100 条已结束的任务记录存放在 `%LOCALAPPDATA%\Bdownload\settings.json`。重启时未完成的任务将显示为已停止，点击“继续”即可。程序不会在后台自动启动或读取浏览器登录信息。

## 遇到问题时

- 只粘贴首页、个人空间或专栏网址无法定位具体视频，请复制视频播放页链接。短链解析失败时，也可以改用完整播放页地址。
- 仅下载自己有权保存的公开内容。需要登录、会员或付费的资源及受保护内容可能无法下载，画质以站点实际开放的版本为准。
- 站点拒绝访问或网络超时时，先确认当前网络能播放该视频，稍后重试。若多个公开视频持续解析失败，可关闭程序后从 [yt-dlp 的官方发布页](https://github.com/yt-dlp/yt-dlp/releases) 获取新的 Windows x64 版本并替换 `tools\yt-dlp.exe`。
- 重要视频请另外备份，避免因磁盘损坏或误删而丢失。

## 组件与开发

程序通过独立进程使用 [yt-dlp](https://github.com/yt-dlp/yt-dlp) 和 [FFmpeg / FFprobe](https://ffmpeg.org/)。随附的版本、来源、校验值和许可见 `tools\licenses`。

### 从源码构建

已下载便携包的用户可以直接运行。源码仓库单独保存程序、测试和许可文件。开发时请在 Windows x64 上安装 .NET 8 SDK 或兼容的新版本 SDK，在项目根目录使用 PowerShell 7 执行以下命令。

```powershell
.\setup-tools.ps1
.\build.ps1
dotnet run --project .\tests\Checks.csproj -c Release
.\build.ps1 -Package
.\installer\build-installer.ps1
```

`setup-tools.ps1` 下载依赖组件并核对 SHA-256，解压时使用支持 7z 的 Windows tar 或安装在默认目录的 7-Zip。运行 `.\setup-tools.ps1 -VerifyOnly` 可离线校验已有组件。构建结果位于项目根目录，使用 `-Package` 时同时生成包含运行环境和组件的 `Bdownload-win-x64.zip`。

最后一步用校验过的 NSIS 编译器生成当前用户安装包。运行 `.\installer\build-installer.ps1 -SmokeTest` 可在独立目录验证安装、覆盖安装、卸载和用户文件保留。

可选的联网测试会把测试视频保存到 `.check` 目录。抖音、微信视频号测试需提供有权使用的公开视频链接。视频号联网测试会启用上文所述的第三方解析服务。

```powershell
dotnet run --project .\tests\Checks.csproj -c Release -- --online --ui-online
dotnet run --project .\tests\Checks.csproj -c Release -- --douyin-online "https://v.douyin.com/REPLACE_WITH_ID/"
dotnet run --project .\tests\Checks.csproj -c Release -- --douyin-online "https://v.douyin.com/REPLACE_WITH_ID/" --douyin-clean
dotnet run --project .\tests\Checks.csproj -c Release -- --wechat-online "https://weixin.qq.com/sph/REPLACE_WITH_ID"
```
