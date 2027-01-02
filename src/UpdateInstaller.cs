using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Bdownload;

// The caller has authenticated the release and its package digest. The independent
// worker rechecks the actual file after Bdownload has released its executables.
// No install path, switches or commands come from the release manifest.
internal static class UpdateInstaller
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string Settings = OperatingSystem.IsMacOS()
        ? Path.Combine(Home, "Library", "Application Support", "Bdownload")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bdownload");
    private static readonly string Pending = Path.Combine(Settings, "update-pending.txt");
    private static readonly Version Current = typeof(UpdateInstaller).Assembly.GetName().Version!;

    internal static bool CanInstall => InstalledLocation() != null;

#if BDOWNLOAD_UPDATE_TESTS
    // Only the standalone upgrade harness defines this symbol. Never target a real
    // installation from the harness, even when exercising the public release feed.
    internal static Action<string, string, Version>? TestDispatch;
    internal static Action<ProcessStartInfo>? TestWorker;
#endif

    private static string? InstalledLocation()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe == null) return null;
            if (OperatingSystem.IsWindows()) return WindowsLocation(exe);
            if (OperatingSystem.IsMacOS())
            {
                foreach (string root in new[] { "/Applications", Path.Combine(Home, "Applications") })
                {
                    var app = Path.Combine(root, "Bdownload.app");
                    if (exe == Path.Combine(app, "Contents", "MacOS", "Bdownload") &&
                        Directory.Exists(app) && new DirectoryInfo(app).LinkTarget == null)
                        return app;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return null; // e.g. a portable EXE, a mounted image, or an app in translocation.
    }

    [SupportedOSPlatform("windows")]
    private static string? WindowsLocation(string exe)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Bdownload");
        if (!string.Equals(exe, Path.Combine(folder, "Bdownload.exe"), StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(folder, "Uninstall.exe")) || new DirectoryInfo(folder).LinkTarget != null)
            return null;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\RosyStorm.Bdownload");
        return string.Equals(key?.GetValue("InstallLocation") as string, folder, StringComparison.OrdinalIgnoreCase)
            ? folder : null;
    }

    internal static void ApplyOnExit(string packagePath, string sha256, Version version)
    {
#if BDOWNLOAD_UPDATE_TESTS
        if (TestDispatch == null) throw new Exception("Missing isolated update dispatch");
        TestDispatch(packagePath, sha256, version);
#else
        var target = InstalledLocation() ?? throw new InvalidOperationException("请从安装目录打开 Bdownload。");
        if (version <= Current) throw new InvalidOperationException("更新版本必须高于当前版本。");
        Directory.CreateDirectory(Settings);
        using var worker = StartWorker(packagePath, sha256, version, target, Pending, Environment.ProcessId, Current);
#endif
    }

    // This marker also covers an interrupted shutdown or an OS that blocks the worker.
    internal static string? TakeFailureNotice()
    {
        try
        {
            var file = new FileInfo(Pending);
            if (file.Exists && file.LinkTarget == null && file.Length <= 64)
            {
                var value = File.ReadAllText(Pending);
                File.Delete(Pending);
                if (Version.TryParse(value, out var version) && version > Current)
                    return $"上次更新到 v{version} 尚未完成。请检查安装目录写入权限和磁盘空间，或从 GitHub 下载安装包手动更新。";
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    // Also exercised in an isolated test installation, never exposed as a CLI.
    internal static Process StartWorker(string packagePath, string sha256, Version version,
        string target, string pending, int parentPid, Version original)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (!Path.IsPathFullyQualified(packagePath) || !File.Exists(packagePath) ||
            new FileInfo(packagePath).LinkTarget != null || sha256.Length != 64 || !sha256.All(Uri.IsHexDigit) ||
            version.Build < 0 || version.Revision > 0 || parentPid <= 0)
            throw new InvalidDataException("更新文件或版本信息不正确。");

        bool mac = OperatingSystem.IsMacOS();
        string arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        string number = version.ToString(3);
        string name = mac ? $"Bdownload-{number}-osx-{arch}.dmg" : $"Bdownload-Setup-{number}-x64.exe";
        if (Path.GetFileName(packagePath) != name) throw new InvalidDataException("安装包不适用于当前系统。");

        string system = mac ? "/" : Environment.GetFolderPath(Environment.SpecialFolder.System);
        var start = new ProcessStartInfo(mac ? "/bin/bash" : Path.Combine(system, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = system
        };
        // Static script text. Data, including paths containing quotes, never becomes source code.
        if (mac)
        {
            start.Environment.Clear();
            start.Environment["HOME"] = Home;
            start.Environment["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin";
            start.Environment["LANG"] = "en_US.UTF-8";
            start.Environment["BD_CPU"] = arch == "arm64" ? "arm64" : "x86_64";
            foreach (var arg in new[] { "--noprofile", "--norc", "-c", MacInstall })
                start.ArgumentList.Add(arg);
        }
        else
        {
            foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", WindowsInstall })
                start.ArgumentList.Add(arg);
        }
        start.Environment["BD_PACKAGE"] = packagePath;
        start.Environment["BD_VERSION"] = number;
        start.Environment["BD_ORIGINAL"] = original.ToString(3);
        start.Environment["BD_SHA256"] = sha256.ToLowerInvariant();
        start.Environment["BD_TARGET"] = target;
        start.Environment["BD_PENDING"] = pending;
        start.Environment["BD_PARENT"] = parentPid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // CreateNew avoids following a symlink and prevents competing installers.
        using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            file.Write(Encoding.ASCII.GetBytes(number));
#if BDOWNLOAD_UPDATE_TESTS
        TestWorker?.Invoke(start);
#endif
        return Process.Start(start) ?? throw new IOException("系统无法启动安装程序。");
    }

    private const string WindowsInstall = """
        $ErrorActionPreference = 'Stop'
        try {
            $parent = Get-Process -Id $env:BD_PARENT -ErrorAction SilentlyContinue
            if ($parent -and !$parent.WaitForExit(120000)) { exit 1 }
            $exe = [IO.Path]::Combine($env:BD_TARGET, 'Bdownload.exe')
            if (![IO.File]::Exists($exe)) { exit 1 }
            $current = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
            if ($current.FileVersion -ne ($env:BD_ORIGINAL + '.0')) { exit 1 }
            # Keep the executable open without write/delete sharing through startup.
            $file = [IO.File]::OpenRead($env:BD_PACKAGE)
            try {
                $hash = [Security.Cryptography.SHA256]::Create().ComputeHash($file)
                if ([BitConverter]::ToString($hash).Replace('-', '') -ne $env:BD_SHA256) { exit 1 }
                $meta = [Diagnostics.FileVersionInfo]::GetVersionInfo($env:BD_PACKAGE)
                if ($meta.ProductName -ne 'Bdownload' -or $meta.ProductVersion -ne $env:BD_VERSION) { exit 1 }
                $install = [Diagnostics.ProcessStartInfo]::new($env:BD_PACKAGE, '/S')
                $install.UseShellExecute = $false
                $child = [Diagnostics.Process]::Start($install)
                $child.WaitForExit()
                if ($child.ExitCode -ne 0) { exit 1 }
            } finally { $file.Dispose() }
            $result = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
            if ($result.FileVersion -ne ($env:BD_VERSION + '.0')) { exit 1 }
            [IO.File]::Delete($env:BD_PENDING)
        } catch { exit 1 }
        """;

    private const string MacInstall = """
        set -euo pipefail
        for ((i=0; i<120; i++)); do
            if ! kill -0 "$BD_PARENT" 2>/dev/null; then break; fi
            sleep 1
        done
        if kill -0 "$BD_PARENT" 2>/dev/null; then exit 1; fi

        # macOS ships Bash 3.2. Never rely on errexit for compound [[ ... ]] tests.
        inspect() {
            local bundle=$1 plist=$1/Contents/Info.plist
            [[ -d "$bundle" && ! -L "$bundle" ]] || exit 1
            [[ "$(plutil -extract CFBundleIdentifier raw -o - "$plist")" == io.github.rosystorm.Bdownload ]] || exit 1
            [[ "$(plutil -extract CFBundleExecutable raw -o - "$plist")" == Bdownload ]] || exit 1
            lipo "$bundle/Contents/MacOS/Bdownload" -verify_arch "$BD_CPU" || exit 1
            codesign --verify --deep --strict "$bundle" || exit 1
        }
        check_new() {
            inspect "$1"
            local plist=$1/Contents/Info.plist
            [[ "$(plutil -extract CFBundleShortVersionString raw -o - "$plist")" == "$BD_VERSION" ]] || exit 1
            [[ "$(plutil -extract CFBundleVersion raw -o - "$plist")" == "$BD_VERSION" ]] || exit 1
            for tool in ffmpeg ffprobe yt-dlp; do
                lipo "$1/Contents/Helpers/$tool" -verify_arch "$BD_CPU" || exit 1
            done
        }

        parent=$(dirname "$BD_TARGET")
        work=$(mktemp -d "$parent/.Bdownload.XXXXXXXX")
        mount="$work/mounted"
        mounted=0
        complete=0
        cleanup() {
            local status=$?
            set +e
            if [[ $mounted == 1 ]]; then
                hdiutil detach "$mount" || exit 1
            fi
            if [[ $complete != 1 && -d "$work/previous.app" ]]; then
                if [[ -d "$BD_TARGET" && ! -e "$work/new.app" ]]; then
                    mv "$BD_TARGET" "$work/new.app" || exit 1
                fi
                # Never remove the backup if rollback fails.
                [[ ! -e "$BD_TARGET" && ! -L "$BD_TARGET" ]] || exit 1
                mv "$work/previous.app" "$BD_TARGET" || exit 1
            fi
            [[ "$work" == "$parent"/.Bdownload.* ]] && rm -rf -- "$work"
            exit "$status"
        }
        trap cleanup EXIT
        # Inspect and mount the same private copy, independent of later changes
        # to the download cache (for instance, cleanup by a newly launched app).
        image="$work/update.dmg"
        cp "$BD_PACKAGE" "$image"
        digest=$(shasum -a 256 < "$image")
        [[ "${digest%% *}" == "$BD_SHA256" ]] || exit 1
        hdiutil verify "$image"
        hdiutil attach -readonly -nobrowse -mountpoint "$mount" "$image"
        mounted=1
        check_new "$mount/Bdownload.app"
        ditto "$mount/Bdownload.app" "$work/new.app"
        hdiutil detach "$mount"
        mounted=0
        check_new "$work/new.app"
        # A manual installation made after this worker started takes precedence.
        inspect "$BD_TARGET"
        [[ "$(plutil -extract CFBundleShortVersionString raw -o - "$BD_TARGET/Contents/Info.plist")" == "$BD_ORIGINAL" ]] || exit 1
        mv "$BD_TARGET" "$work/previous.app"
        mv "$work/new.app" "$BD_TARGET"
        check_new "$BD_TARGET"
        complete=1
        rm -f -- "$BD_PENDING"
        """;
}
