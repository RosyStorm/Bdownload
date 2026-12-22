# Bdownload Windows 安装包

在 Windows x64 上使用 PowerShell 7，从项目根目录运行以下命令。

```powershell
.\setup-tools.ps1
.\build.ps1 -Package
.\installer\build-installer.ps1
```

安装包从 `Bdownload.exe` 读取版本号，并核对 `src/Bdownload.csproj`。例如 1.2.0 会生成 `Bdownload-Setup-1.2.0-x64.exe`，同时打印 SHA-256。构建脚本不包含代码签名步骤。

首次运行从 [NSIS 官方发布目录](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/) 下载 `nsis-3.13.zip` 到 `.check\installer`，每次构建均按 [Chocolatey 公布的 SHA-256](https://community.chocolatey.org/packages/nsis.portable/3.13.0) 核验后解压。可提前将同一压缩包放到该目录以便离线构建。编译器只在项目内运行，许可证见压缩包中的 `COPYING`。安装器使用项目图标、简体中文向导和 LZMA 压缩。

## 安装和卸载

安装位置固定为 `%LOCALAPPDATA%\Programs\Bdownload`。安装程序只写入当前用户的程序目录、快捷方式和卸载记录。启动后可从开始菜单找到 Bdownload，完成页可选创建桌面快捷方式。更新前请退出正在运行的程序。

在 Windows 设置的“已安装的应用”中卸载 Bdownload。卸载按构建时的文件清单逐项移除，只清理空文件夹，保留视频、偏好设置、下载记录和用户另存的文件。

## 隔离检查

```powershell
.\installer\build-installer.ps1 -SmokeTest
```

该命令会另行编译测试安装包，使用随机生成的测试目录和临时 `HKCU\Software\Bdownload.SetupTest.*` 项，不创建快捷方式或启动主程序。它会静默安装、逐一校验文件、重复安装再卸载，并检查额外放入的文件是否保留。测试结束后清理临时目录，正式安装包保持不变。
