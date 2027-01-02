# Bdownload Windows 安装包

在 Windows x64 上使用 PowerShell 7，从项目根目录运行以下命令。

```powershell
.\setup-tools.ps1
.\build.ps1 -Package
.\installer\build-installer.ps1
```

安装包从 `Bdownload.exe` 读取版本号，并核对 `src/Bdownload.csproj`。例如 1.4.0 会生成 `Bdownload-Setup-1.4.0-x64.exe`，同时打印 SHA-256。构建脚本不包含代码签名步骤。

首次运行从 [NSIS 官方发布目录](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/) 下载 `nsis-3.13.zip` 到 `.check\installer`，每次构建均按 [Chocolatey 公布的 SHA-256](https://community.chocolatey.org/packages/nsis.portable/3.13.0) 核验后解压。可提前将同一压缩包放到该目录以便离线构建。编译器只在项目内运行，许可证见压缩包中的 `COPYING`。安装器使用项目图标、简体中文向导和 LZMA 压缩。

## 生成自动更新清单

从 v1.7.0 开始，安装版在退出时通过独立进程安装已验证的新版本。Windows 通过当前用户的 NSIS 安装包覆盖安装，Mac 在原目录旁临时展开新应用，校验签名、应用标识、架构和版本，替换失败时尝试恢复旧应用。Windows 便携版只检查版本，避免覆盖用户自行整理的文件。

1. 同步修改 `src/Bdownload.csproj` 和 `mac/Bdownload.Mac.csproj` 的三段式版本号。构建并验证 Windows 安装包、ZIP、两个 Mac 架构的 DMG，把成品放在仓库根目录。请先确认二进制文件与各构建记录的 SHA-256 对得上。
2. 在发布者的 Windows 账户中用 PowerShell 7 运行 `.\installer\sign-update.ps1`。脚本生成 `Bdownload-update.json`，包含三个安装包的版本、文件名、长度、SHA-256 与 ECDSA P-256 签名。若更改任何安装包，请重新签名。
3. 在同一个正式版草稿中上传四个下载文件和 `Bdownload-update.json`，检查远端文件的长度与摘要，设置为最新正式版后发布。客户端从 `https://github.com/RosyStorm/Bdownload/releases/latest/download/Bdownload-update.json` 获取清单。请勿更改附件名或只上传安装包。缺少有效签名时客户端不会自动安装。
4. 用旧版本的「更新」检查已发布清单。v1.6.0 及更早版本需手动升级。开发时 `tests/UpdateChecks.cs` 使用一次性测试密钥，`installer/update-checks` 在隔离目录验证真实的安装逻辑。

正式发布时，[自动更新验证](../.github/workflows/verify-updates.yml) 会在 Apple 芯片、Intel 和 Windows x64 上使用 v1.7.1 的版本号和验证公钥，读取最新签名清单，完整下载安装包并检查退出时只提交一次更新。Mac 测试还会在临时目录中安装已发布的 v1.7.1，依次验证错误摘要、损坏的 DMG、替换失败后的回滚和升级后启动。Windows 正式包只校验下载，安装逻辑由下方隔离安装测试覆盖。

可在目标系统上运行 `dotnet run --project installer/update-checks/UpdateChecks.csproj -c Release -- --published 1.7.2` 复查，将最后一个参数换成当前正式版号。构建 Mac 包时可选设置环境变量 `BDOWNLOAD_BILI_LIVE` 为有权下载的公开 BV 号，以便在临时目录内实测下载与完整音视频解码。同时将 `BDOWNLOAD_BILI_MIN_HEIGHT` 设为 `1080` 可分别验收「最高可用」和 1080P，要求每个成品的短边达到 1080 像素。测试完成后会清理媒体文件。

验证公钥位于 `src/UpdateKey.cs`。签名私钥由 Windows DPAPI 绑定到创建它的用户配置，保存在仓库外的 `%LOCALAPPDATA%\BdownloadPublisher\release-signing-key.dpapi`。不要提交、上传或公开密钥。请保留原发布账户及其密钥的安全备份。单独复制该文件到另一账户不能解密。初始化选项仅供首次建立独立发布身份，不能用于日常更新。若丢失原密钥，已安装的客户端无法自动信任新密钥，需要手动升级。

## 正式发布后校验与清理

将同一版本的安装包和便携包上传到 GitHub，公开发布并设为最新正式版。在发布流程的最后一步运行下方命令。普通打包和隔离测试都会保留旧安装包。

```powershell
# 可选，先预览将移除的旧安装包
.\installer\build-installer.ps1 -FinalizeRelease -Preview

# 校验成功后自动清理
.\installer\build-installer.ps1 -FinalizeRelease
```

这一步不会重新构建或上传文件。脚本匿名查询 `RosyStorm/Bdownload` 的公开 Release，要求最新版标签与 `src/Bdownload.csproj` 中的版本一致，并逐一核对当前 EXE 安装包和 ZIP 便携包的文件名、下载地址、大小和 SHA-256。若新版校验失败、GitHub API 限流或网络不可用，会在删除前停止。待发布信息可用后可重复运行。

脚本只检查项目根目录下格式为 `Bdownload-Setup-主版本.次版本.修订号-x64.exe` 的普通文件。旧版必须有对应的公开正式发行记录，且本地文件与其发布资产校验一致。未列在最近 100 条发行记录中的版本、本地修改过的安装包、链接文件和子目录都会保留。脚本不会清理 `.check`、用户视频或 GitHub 上的文件。

## 安装和卸载

安装位置固定为 `%LOCALAPPDATA%\Programs\Bdownload`。安装程序只写入当前用户的程序目录、快捷方式和卸载记录。启动后可从开始菜单找到 Bdownload，完成页可选创建桌面快捷方式。更新前请退出正在运行的程序。

在 Windows 设置的“已安装的应用”中卸载 Bdownload。卸载按构建时的文件清单逐项移除，只清理空文件夹，保留视频、偏好设置、下载记录和用户另存的文件。

## 隔离检查

```powershell
.\installer\build-installer.ps1 -SmokeTest
```

该命令会另行编译测试安装包，使用随机生成的测试目录和临时 `HKCU\Software\Bdownload.SetupTest.*` 项，不创建快捷方式或启动主程序。它会静默安装、逐一校验文件、重复安装再卸载，并检查额外放入的文件是否保留。测试结束后清理临时目录，正式安装包保持不变。

单独运行 `.\installer\test-finalize-release.ps1` 可离线检验发布后清理逻辑。测试在 `.check` 的独立目录内模拟 GitHub 响应和安装包，覆盖预览、校验失败、断网、版本筛选和重复执行。
