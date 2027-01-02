using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Bdownload;

if (args is ["--test-parent"])
{
    Console.ReadLine();
    return;
}
if (args.Length != 2) throw new ArgumentException("Expected an installer path and version");
if (UpdateInstaller.CanInstall) throw new Exception("The test host must never self-update");
string package = Path.GetFullPath(args[0]);
var version = Version.Parse(args[1]);
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
var scratch = Directory.CreateTempSubdirectory("BdownloadUpdate-");
string root = scratch.FullName;
string target, settings;
string marker = Path.Combine(root, "update-pending.txt");
bool attached = false;
try
{
    if (OperatingSystem.IsMacOS())
    {
        target = Path.Combine(root, "测试 & Applications", "Bdownload.app");
        settings = Path.Combine(root, "Application Support", "Bdownload", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        File.WriteAllText(settings, "history");
        await InstallPreviousMacRelease();
    }
    else
    {
        // NSIS smoke builds have a unique per-run registry key and a private
        // install location. Never run release EXEs in this harness.
        var folder = new DirectoryInfo(Path.GetDirectoryName(package)!);
        var work = folder.Parent!;
        if (!OperatingSystem.IsWindows() || folder.Name != "中文 & 空格" || !Regex.IsMatch(work.Name, "^[0-9a-f]{32}$") ||
            work.Parent?.Name != "installer" || work.Parent.Parent?.Name != ".check")
            throw new InvalidDataException("Expected an isolated NSIS smoke build");
        target = Path.Combine(folder.FullName, "试装 Bdownload");
        settings = Path.Combine(target, "settings.json");
        if (File.ReadAllText(settings) != work.Name) throw new Exception("Missing isolated test installation");
    }

    string saved = File.ReadAllText(settings);
    string probe = OperatingSystem.IsWindows() ? Path.Combine(target, "README.md") : Path.Combine(target, "Contents", "Info.plist");
    if (OperatingSystem.IsWindows()) File.WriteAllText(probe, "Old documentation");
    var previous = Hash(probe);
    await Install(package, new string('0', 64), success: false);
    if (Hash(probe) != previous) throw new Exception("Digest failure changed original installation");

    if (OperatingSystem.IsMacOS())
    {
        var bad = Path.Combine(root, Path.GetFileName(package));
        File.WriteAllText(bad, "invalid DMG");
        await Install(bad, Hash(bad), success: false);
        if (Hash(probe) != previous) throw new Exception("Invalid image changed original installation");
    }
    await Install(package, Hash(package), success: true);
    if (Hash(probe) == previous || File.ReadAllText(settings) != saved)
        throw new Exception("Upgrade was not applied, or settings changed");
    if (OperatingSystem.IsMacOS())
    {
        await Run("/usr/bin/codesign", "--verify", "--deep", "--strict", target);
        await Run(Path.Combine(target, "Contents", "MacOS", "Bdownload"), "--smoke-test");
    }
    Console.WriteLine("Updater verified package integrity, installed the new version and preserved settings.");
}
finally
{
    if (!attached) scratch.Delete(recursive: true);
}

static string Hash(string file)
{
    using var stream = File.OpenRead(file);
    return Convert.ToHexString(SHA256.HashData(stream));
}

async Task Install(string path, string digest, bool success)
{
    var start = new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false, RedirectStandardInput = true,
        ArgumentList = { "--test-parent" }
    };
    using var parent = Process.Start(start)!;
    var original = OperatingSystem.IsMacOS() ? new Version(1, 6, 0) : version;
    using var child = UpdateInstaller.StartWorker(path, digest, version, target, marker, parent.Id, original);
    await Task.Delay(500, timeout.Token);
    if (child.HasExited || !File.Exists(marker)) throw new Exception("Worker did not wait for parent shutdown");
    parent.StandardInput.Close();
    await parent.WaitForExitAsync(timeout.Token);
    await child.WaitForExitAsync(timeout.Token);
    if ((child.ExitCode == 0) != success || File.Exists(marker) == success)
        throw new Exception($"Unexpected worker outcome {child.ExitCode}, expected success = {success}");
    if (!success) File.Delete(marker);
}

async Task InstallPreviousMacRelease()
{
    bool arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
    var sha = arm ? "824e70109540caafe2a34233348d0ed4eaf5e880a13209df9e9d26427a73bbb7" :
                    "e8653d57d55a6b0c8d505fd4fb50d3ca9860b3eaa34377c82b9efc92db562f72";
    string rid = arm ? "arm64" : "x64";
    string url = $"https://github.com/RosyStorm/Bdownload/releases/download/v1.6.0/Bdownload-1.6.0-osx-{rid}.dmg";
    string old = Path.Combine(root, "1.6.0.dmg");
    await Run("/usr/bin/curl", "-fsSL", "--proto", "=https", "--proto-redir", "=https",
        "--retry", "3", "--max-time", "180", "-o", old, url);
    if (Hash(old) != sha.ToUpperInvariant()) throw new InvalidDataException("Original Mac release digest mismatch");
    var mount = Path.Combine(root, "source");
    await Run("/usr/bin/hdiutil", "attach", "-readonly", "-nobrowse", "-mountpoint", mount, old);
    attached = true;
    try
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await Run("/usr/bin/ditto", Path.Combine(mount, "Bdownload.app"), target);
    }
    finally
    {
        await Run("/usr/bin/hdiutil", "detach", mount);
        attached = false;
    }
    await Run(Path.Combine(target, "Contents", "MacOS", "Bdownload"), "--smoke-test");
}

async Task Run(string exe, params string[] arguments)
{
    var start = new ProcessStartInfo(exe) { UseShellExecute = false };
    foreach (var arg in arguments) start.ArgumentList.Add(arg);
    using var process = Process.Start(start)!;
    await process.WaitForExitAsync(timeout.Token);
    if (process.ExitCode != 0) throw new Exception($"{exe} exited with code {process.ExitCode}");
}
