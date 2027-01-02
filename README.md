<p align="center">
  <img src="./docs/assets/banner.svg" width="100%" alt="Bdownload · 哔哩哔哩、抖音、小红书、微信视频号下载工具">
</p>

<h1 align="center">B站视频下载器</h1>

<p align="center">
  <a href="https://github.com/RosyStorm/Bdownload/releases/latest"><img src="https://img.shields.io/github/v/release/RosyStorm/Bdownload?style=flat&amp;logo=github&amp;label=Release&amp;color=2563EB" width="132" alt="最新版本"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?style=flat" width="154" alt="Windows 10 / 11 x64">
  <img src="https://img.shields.io/badge/macOS-M%20series%20%2F%20Intel-263859?style=flat" width="153" alt="macOS M 系列和 Intel">
  <img src="https://img.shields.io/badge/.NET-8.0-6546CC?logo=dotnet&amp;logoColor=white" width="91" alt=".NET 8">
  <a href="https://github.com/RosyStorm/Bdownload/releases"><img src="https://img.shields.io/github/downloads/RosyStorm/Bdownload/total?style=flat&amp;label=Downloads&amp;color=079675" width="108" alt="GitHub 累计下载次数"></a>
</p>

<p align="center">
  <strong>粘贴 BV 号或链接，批量保存 MP4 或 M4A。</strong><br>
  支持哔哩哔哩、抖音、小红书和微信视频号<br>
  <sub lang="en">Bdownload · Bilibili Video Downloader for Windows and macOS</sub>
</p>

<p align="center">
  <a href="https://github.com/RosyStorm/Bdownload/releases/download/v1.7.2/Bdownload-Setup-1.7.2-x64.exe"><img src="./docs/assets/setup.svg" width="160" alt="下载 Windows x64 安装版 EXE"></a>&nbsp;
  <a href="https://github.com/RosyStorm/Bdownload/releases/latest/download/Bdownload-win-x64.zip"><img src="./docs/assets/portable.svg" width="160" alt="下载 Windows 免安装便携版 ZIP"></a><br>
  <a href="https://github.com/RosyStorm/Bdownload/releases/download/v1.7.2/Bdownload-1.7.2-osx-arm64.dmg"><img src="./docs/assets/mac-arm64.svg" width="160" alt="下载 Mac M 系列 DMG"></a>&nbsp;
  <a href="https://github.com/RosyStorm/Bdownload/releases/download/v1.7.2/Bdownload-1.7.2-osx-x64.dmg"><img src="./docs/assets/mac-x64.svg" width="160" alt="下载 Mac Intel DMG"></a>
</p>

<p align="center">
  <a href="https://rosystorm.github.io/Bdownload/"><b>图文教程 ↗</b></a> ·
  <a href="#快速开始">安装</a> ·
  <a href="#平台支持">平台</a> ·
  <a href="#去水印">去水印</a> ·
  <a href="#常见问题">FAQ</a> ·
  <a href="#赞助主包">💗 赞助</a>
</p>

<p align="center">
  <a href="./docs/assets/queue.png"><img width="49%" src="./docs/assets/queue.png" alt="下载队列演示，显示音画合并、仅音频任务和保留 B 站弹幕选项"></a>
  <a href="./docs/assets/watermark.png"><img width="49%" src="./docs/assets/watermark.png" alt="本地去水印演示，框选画面右下角的 DEMO 标识"></a><br>
  <sub>下载队列与本地去水印演示 · 点击图片查看大图</sub>
</p>

## 快速开始

所有安装包都已包含运行环境、yt-dlp、FFmpeg 和 FFprobe。两端共用下载核心，支持相同的四个平台、音画输出选项、B 站弹幕和本地去水印。

### Mac 安装

在苹果菜单  →「关于本机」查看芯片或处理器，选择对应的 DMG。

| 关于本机显示 | 安装包 |
| --- | --- |
| Apple M 系列芯片 | **[Mac · Apple 芯片（arm64）](https://github.com/RosyStorm/Bdownload/releases/download/v1.7.2/Bdownload-1.7.2-osx-arm64.dmg)** |
| Intel 处理器 | **[Mac · Intel（x64）](https://github.com/RosyStorm/Bdownload/releases/download/v1.7.2/Bdownload-1.7.2-osx-x64.dmg)** |

双击 DMG，把 **Bdownload** 拖到 **Applications（应用程序）**，推出磁盘映像后从「应用程序」启动。建议使用 macOS 15 或更新版本。

> [!IMPORTANT]
> Mac 版采用本地临时签名，未使用 Apple Developer ID 签名，也未经过 Apple 公证。首次打开可能收到系统提示。请先核对[发行页](https://github.com/RosyStorm/Bdownload/releases/latest)上的 SHA-256，确认来源可信后再按 [Apple 官方说明](https://support.apple.com/zh-cn/102445)操作，无需关闭系统安全保护。

### Windows 10 / 11 x64

- **[安装版 EXE](https://github.com/RosyStorm/Bdownload/releases/download/v1.7.2/Bdownload-Setup-1.7.2-x64.exe)**　推荐日常使用。按向导安装，从开始菜单或桌面快捷方式打开。
- **[便携版 ZIP](https://github.com/RosyStorm/Bdownload/releases/latest/download/Bdownload-win-x64.zip)**　解压整个压缩包，双击 `Bdownload.exe`，保留旁边的 `tools` 文件夹。

### 自动更新

**v1.6.0 和更早的用户请先手动安装一次 v1.7.0 或更高版本。** 此后 Windows 安装版和位于「应用程序」的 Mac 版默认自动更新。Windows 便携版、从 DMG 直接运行的 Mac 版只检查版本。

- 启动时检查 GitHub 正式版，正常检查间隔为 12 小时。点击右上角「更新」可立即检查或关闭自动更新。
- 应用在后台下载当前系统和芯片对应的安装包，核对发布者的数字签名以及文件的 SHA-256。看到「待安装」后正常退出即可安装，下次启动时在「更新」里确认版本。
- 不会强制退出，也不会上传任务、设置或视频链接。更新请求会连接 GitHub。若安装目录不可写、系统策略阻止安装或校验失败，请从上方下载对应安装包，退出应用后手动升级。

### 怎么下载B站视频到电脑？

第一次用可以复制 `BV1gE411a7hi`，跟着[图文教程](https://rosystorm.github.io/Bdownload/#steps)试试[这段 13 秒的公开素材](https://www.bilibili.com/video/BV1gE411a7hi/)。

1. **粘贴链接**　打开 Bdownload，按 <kbd>Ctrl</kbd> + <kbd>V</kbd>（Mac 用 ⌘ V）粘贴分享文案、视频网址或 BV 号。
2. **[选择输出方式](#输出与弹幕)**　默认「音画合并」会把当前集保存为一个 MP4。想一起保存弹幕，勾选「保留 B 站弹幕（ASS）」。
3. **开始下载**　确认画质、分 P 和保存目录，点击「开始下载」或按 <kbd>Ctrl</kbd> + <kbd>Enter</kbd>（Mac 用 ⌘ Return）。完成后点「播放」或「打开目录」。Windows 默认保存到「视频」里的 `Bdownload`，Mac 默认保存到 `~/Movies/Bdownload`。

**想一次下载多个视频？** 四个平台的链接可以混合粘贴，每行一条，每批最多 100 条，自动去重。下载同一视频的全部分 P 时，只需粘贴一条链接并选「全部分 P」。[对照示例选择下载范围 →](https://rosystorm.github.io/Bdownload/#batch)

<details>
<summary><b>更新、卸载与文件校验</b></summary>

更新前先退出旧版。Mac 可在「应用程序」里替换或移除 Bdownload，在终端用 `shasum -a 256 ~/Downloads/Bdownload-*.dmg` 核对安装包。

Windows 安装版默认装在 `%LOCALAPPDATA%\Programs\Bdownload`，可从 Windows「已安装的应用」卸载。安装版和便携版共用当前用户的设置和下载记录。卸载不会删除已下载的视频和个人设置。

Windows 程序和安装包没有 Authenticode 签名。应用内的自动更新会另外验证发布者签名的更新清单。在下载目录打开 PowerShell，运行下方命令，将输出值与[发行页的 SHA-256](https://github.com/RosyStorm/Bdownload/releases/latest) 核对。

```powershell
Get-FileHash .\Bdownload-Setup-1.7.2-x64.exe -Algorithm SHA256
# 如果下载的是便携版，请改用下面这条命令
Get-FileHash .\Bdownload-win-x64.zip -Algorithm SHA256
```

</details>

## 输出与弹幕

四个平台都支持以下选项。设置只对新任务生效，重试或继续时会沿用原任务的选择。

| 想保存什么 | 选择 | 每个视频或分 P 的文件 |
| --- | --- | --- |
| 日常播放的视频 | **音画合并**（默认） | 一个 MP4，包含原片可用的声音和画面 |
| 只听声音 | **仅音频** | 一个 M4A |
| 只看画面 | **仅画面** | 一个静音 MP4 |
| 分开剪辑画面和声音 | **音画分离** | 一个静音 MP4 和一个同名 M4A |

**离线观看 B 站弹幕**　勾选「保留 B 站弹幕（ASS）」后，每个有可用弹幕的分 P 会多一个同名 `.ass` 字幕文件。把它和 MP4 放在同一目录，用支持 ASS 的播放器加载，播放时可以开关弹幕。

「仅音频」不使用画质、优先无水印或弹幕选项。B 站会尽量只下载所需的音轨或画面。抖音、小红书和微信视频号会先下载公开 MP4，再在本机提取所需内容，完成后只保留所选成品。

## 平台支持

| 平台 | 可以粘贴 | 勾选「优先无水印」后 |
| --- | --- | --- |
| **B 站** | BV / av 号、短链、视频页、公开番剧页 | 优先选择未标注水印的播放流，保留画质和分 P 设置 |
| **抖音** | 分享文案、短链、视频页 | 请求无平台水印的播放版。若不可用，可取消勾选后重新添加 |
| **小红书** | 分享文案、短链、视频笔记页 | 优先选择公开的原片或未标注水印的播放源 |
| **视频号** | 微信分享短链、公开预览页 | 优先使用标记为无水印的地址，其次使用播放地址 |

> [!NOTE]
> 仅下载和处理本人作品或已获授权的公开内容。可用画质取决于平台。图文笔记、直播、私密视频及需要登录、验证或付费的内容不在支持范围内。

<details>
<summary><b>B 站画质、分 P 与断点续传</b></summary>

- 支持 `b23.tv` 和 `bili2233.cn` 分享短链。短链失效时，请重新复制播放页网址。
- 默认选「最高可用」，也可指定 1080P、1440P 或 4K（2160P）等画质。指定画质不可用时，优先选择不高于目标的版本。
- Mac 在普通视频页遇到 HTTP 412 时会核对同一分 P 的公开高清轨道。若只有较低清晰度的完整播放源，就按可用画质保存。程序不会把低分辨率视频放大到所选画质。选「仅音频」时会跳过高清画面查询。
- 「当前分 P」保留链接里的 `?p=2` 等参数，未指定时取第一集。「全部分 P」保存该视频的所有分 P。番剧单集链接只取对应集，整季链接按所选范围处理。
- 点击「继续」时会尝试复用下载目录中 `.Bdownload` 的临时文件。能否续传取决于视频源。其余三个平台停止后会清理临时文件，下次从头下载。

</details>

<details>
<summary><b>抖音和小红书的分享文案怎么粘贴？</b></summary>

在 App 的分享菜单选择「复制链接」，直接粘贴整段文字即可。

抖音短链、分享页或视频服务器连接临时中断时，程序会对当前请求自动重试最多 2 次。仍未成功时，请查看提示中的失败环节。短链无法跳转时可以改用视频播放页网址。若视频传输中断，点击「重试」会按原来的无水印设置重新下载。

- **抖音**支持 `v.douyin.com` 短链、移动分享页、带 `modal_id` 的网页和 `https\://` 转义形式，无需删除口令或日期。默认保存带平台水印的分享版。
- **小红书**支持 `xhslink.com` 短链和 `explore`、`discovery/item` 等视频笔记页。分享参数可能有时效，遇到失效提示时请重新复制完整文案。

程序不读取浏览器 Cookie。小红书长链接可能含访问参数，本机历史记录会保留重试需要的参数。反馈问题时请遮住链接中的参数、个人路径和账号信息。

</details>

<details>
<summary><b>微信视频号只显示封面怎么办？第三方解析会发送什么？</b></summary>

支持 `weixin.qq.com/sph/…` 短链和 `channels.weixin.qq.com` 分享预览页。默认仅请求微信公开预览。如果预览没有视频地址，可在确认同意后勾选「允许视频号第三方解析」，再点击「重试」。

- 程序会向 [ynvan.com](https://ynvan.com/wechat-channels) 发送规范化的视频号短链，服务方可见该链接和请求 IP。不会发送账号信息、浏览器 Cookie、本地文件、其他分享文字或其他平台链接。
- 程序核对作品链接、作者和文案后，从腾讯视频服务器下载视频。信息不匹配或只返回封面时会停止下载。
- 该选项与「优先无水印」相互独立。关闭后，排队中的任务也会停止使用第三方解析。已经发出的请求无法撤回。重启程序后该选项默认关闭。

</details>

## 去水印

**下载前**，勾选「优先无水印」。这个选项默认关闭，对新加入的任务生效，重试会沿用原选择。两种版本分别命名，原文件不会被覆盖。标为「播放版」的视频仍可能有内嵌标识。

**下载后**，如果画面上还有固定标识，可以用本地工具处理。四个平台下载的文件和已有的本机 MP4 都能打开。

1. 点击已完成任务右侧的「去水印」，或在主窗口点击「本地去水印」选择文件。多分 P 视频请先选择要处理的一集。
2. 拖动时间轴，在画面上框选标识，最多可选 **16 处**。点击「预览效果」检查不同时间点，点「返回框选」可继续调整。
3. 点击「导出副本」。程序会在原目录生成文件名带「去水印」的 MP4，保留原片，导出过程可以取消。

> [!TIP]
> 框选时尽量贴近标识边缘，避开字幕。选区作用于整段视频，无法跟踪移动标识。工具在本机用周围画面填补选区，重新编码视频并复制音轨。复杂背景可能留下模糊痕迹，视频不会上传。

## 常见问题

<details>
<summary><b>为什么会看到音频和画面两个文件？视频没有声音怎么办？</b></summary>

想直接播放，请选「音画合并」并等队列显示「已完成」。B 站有时会分别传输声音和画面，下载过程中请保留临时文件。程序用 FFmpeg 优先复制原始音视频流，格式不兼容时再转码，并检查成品。

文件名带 `[分离]` 的 MP4 只有画面，声音在同名 M4A 里。要得到带声音的 MP4，请改选「音画合并」并重新添加链接。原片没有音轨时无法补出声音。若合并失败，请检查磁盘空间，Windows 请确认程序旁的 `tools` 文件夹完整，Mac 请从 DMG 重新复制完整的应用。

</details>

<details>
<summary><b>为什么弹幕不全，或播放时看不到弹幕？</b></summary>

先检查 MP4 旁是否有同名 `.ass` 文件。若播放器没有自动加载，在字幕菜单中手动打开它。程序仅保存 B 站公开接口提供的滚动、固定和逆向弹幕（模式 1–6），数量可能少于网页显示的总数。暂无可用弹幕或获取失败时，队列会提示，视频仍会保留。

</details>

<details>
<summary><b>链接无法识别，或下载时提示暂不可用</b></summary>

请复制具体视频的播放页或分享链接。首页、个人主页和专栏网址无法定位单条视频。先确认浏览器能直接播放，再复制新链接重试。站点限流或网络超时时可稍后重试。

从 v1.7.1 起，Mac 版在读取普通 BV 或 av 视频信息时遇到 HTTP 412，会自动用系统 WebKit 打开一次 B 站公开播放页。无需设置，也不会读取 Safari 的登录信息。若仍提示 412，请用同一网络打开原网页确认能否播放，稍后再试。登录、付费和地区限制仍然适用。

如果多个公开 B 站视频持续解析失败，请先检查是否有新版。Mac 请完整更新应用。Windows 还可退出程序，从 [yt-dlp 官方发行页](https://github.com/yt-dlp/yt-dlp/releases) 获取适用于 Windows x64 的版本并替换 `tools\yt-dlp.exe`。

</details>

<details>
<summary><b>已下载的视频会过期吗？清空记录会不会删文件？</b></summary>

下载的文件保存在电脑上，可以离线播放、复制和备份。移除任务或清空记录不会删除文件。

用「音画合并」重新下载时，如果程序发现同名旧文件损坏、时长明显不足，或 B 站提供了音轨但旧文件缺少声音，会保留旧文件，将重新下载的成品另存为 `[补全].mp4`。若补全版也已损坏，请先移走它或更换目录。

保存位置、画质和最近 100 条已结束任务在 Mac 上保存在 `~/Library/Application Support/Bdownload/settings.json`，在 Windows 上保存在 `%LOCALAPPDATA%\Bdownload\settings.json`。重启时尚未完成的任务显示为「已停止」，点击「继续」即可。

</details>

还有问题？欢迎[提交 Issue](https://github.com/RosyStorm/Bdownload/issues/new)，附上程序版本、平台、错误提示和复现步骤。请勿上传个人设置文件或含访问参数的完整链接。

## 开发与构建

<details>
<summary><b>从源码构建、运行测试和生成安装包</b></summary>

**macOS**　安装 .NET 8 SDK、Xcode 命令行工具和 Python 3，在项目根目录执行 `bash mac/build.sh`。脚本根据本机架构打包，校验组件，挂载 DMG 并复制应用，测试通过后输出到 `mac/out/`。[GitHub Actions](./.github/workflows/macos.yml) 分别运行 Intel 和 Apple 芯片构建。[Mac 组件说明](./mac/NOTICE.txt)

**Windows**　在 Windows x64 上准备 .NET 8 SDK 或兼容的新版本 SDK、PowerShell 7，以及支持 7z 的 Windows tar 或 7-Zip。在项目根目录执行以下命令。

```powershell
.\setup-tools.ps1
.\build.ps1
dotnet run --project .\tests\Checks.csproj -c Release
.\build.ps1 -Package
.\installer\build-installer.ps1
```

- `.\setup-tools.ps1 -VerifyOnly` 离线核对已有组件。应用通过独立进程使用 [yt-dlp](https://github.com/yt-dlp/yt-dlp) 和 [FFmpeg / FFprobe](https://ffmpeg.org/)，随附版本、来源和许可见 [tools/licenses](./tools/licenses)。
- `.\build.ps1 -Package` 在项目根目录生成便携包。使用 `.\installer\build-installer.ps1 -SmokeTest` 可在隔离目录验证安装、覆盖安装、卸载和文件保留。详见[安装包构建说明](./installer/README.md)。
- 维护者请在发布前生成并附上[签名更新清单](./installer/README.md#生成自动更新清单)。公开发布新版后，可运行 `.\installer\build-installer.ps1 -FinalizeRelease -Preview` 核对清单，再去掉 `-Preview` 清理已在 GitHub 备份且校验一致的本地旧安装包。

联网测试会把文件保存到 `.check`。请将示例中的占位符替换为有权使用的公开视频链接。视频号联网测试会启用上文提到的第三方解析服务。

```powershell
dotnet run --project .\tests\Checks.csproj -c Release -- --online --ui-online
dotnet run --project .\tests\Checks.csproj -c Release -- --douyin-online "https://v.douyin.com/REPLACE_WITH_ID/"
dotnet run --project .\tests\Checks.csproj -c Release -- --douyin-online "https://v.douyin.com/REPLACE_WITH_ID/" --douyin-clean
dotnet run --project .\tests\Checks.csproj -c Release -- --xhs-online "https://xhslink.com/o/REPLACE_WITH_ID" --xhs-clean
dotnet run --project .\tests\Checks.csproj -c Release -- --wechat-online "https://weixin.qq.com/sph/REPLACE_WITH_ID"
```

</details>

## 赞助主包

<p align="center">
  <strong>如果 Bdownload 帮到了你，随意赞助一下主包吧 ☕</strong><br>
  <sub>用微信扫一扫，或给项目点颗星 ⭐，都是对主包的鼓励。</sub>
</p>

<p align="center">
  <a href="./docs/assets/wechat-sponsor.png"><img src="./docs/assets/wechat-sponsor.png" width="230" alt="微信赞助二维码，点击查看原图"></a>
</p>

<p align="center">
  感谢你的支持，祝你用得顺手！<br><br>
  <a href="https://github.com/RosyStorm/Bdownload#readme">回到顶部 ↑</a>
</p>
