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
if (args.Length != 2) throw new ArgumentException("Expected an installer path or --published, followed by a version");
if (UpdateInstaller.CanInstall) throw new Exception("The test host must never self-update");
bool published = args[0] == "--published";
var version = Version.Parse(args[1]);
var baseline = Version.Parse(UpdateService.CurrentVersion);
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(12));
var scratch = Directory.CreateTempSubdirectory("BdownloadUpdate-");
string root = scratch.FullName;
string target, settings;
string marker = Path.Combine(root, "update-pending.txt");
bool attached = false;
try
{
    string package = published
        ? await PublishedRelease.CheckAsync(root, version, timeout.Token)
        : Path.GetFullPath(args[0]);
    // A production Windows installer writes to the current user's profile.
    // Exercise installation only through the isolated NSIS smoke build below.
    if (published && (!OperatingSystem.IsMacOS() || version == baseline)) return;
    if (OperatingSystem.IsMacOS())
    {
        if (version <= baseline) throw new InvalidDataException("The Mac upgrade target must be newer than v" + baseline);
        target = Path.Combine(root, "测试 & Applications", "Bdownload.app");
        settings = Path.Combine(root, "Application Support", "Bdownload", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        File.WriteAllText(settings, """{"Folder":"/tmp/测试","Quality":1080,"History":[]}""");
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
    if (Hash(probe) != previous || File.ReadAllText(settings) != saved)
        throw new Exception("Digest failure changed original installation");
    Console.WriteLine("Wrong digest rejected without changing installed files or settings.");

    if (OperatingSystem.IsMacOS())
    {
        var bad = Path.Combine(root, Path.GetFileName(package));
        File.WriteAllText(bad, "invalid DMG");
        await Install(bad, Hash(bad), success: false);
        if (Hash(probe) != previous || File.ReadAllText(settings) != saved)
            throw new Exception("Invalid image changed original installation");
        // Inject a failure just after the bundle swap. The original rollback
        // code must restore the actual signed app and allow it to launch.
        UpdateInstaller.TestWorker = start =>
        {
            const string check = "check_new \"$BD_TARGET\"";
            var script = start.ArgumentList[^1];
            if (!script.Contains(check)) throw new Exception("Rollback injection point missing");
            start.ArgumentList[^1] = script.Replace(check, "exit 79");
        };
        try { await Install(package, Hash(package), success: false, expectedExit: 79); }
        finally { UpdateInstaller.TestWorker = null; }
        if (Hash(probe) != previous || File.ReadAllText(settings) != saved)
            throw new Exception("Failed replacement did not restore original installation");
        await VerifyMacApplication(baseline);
        Console.WriteLine($"Invalid DMG rejected and rollback restored v{baseline} after a failed replacement.");
    }
    await Install(package, Hash(package), success: true);
    if (Hash(probe) == previous || File.ReadAllText(settings) != saved)
        throw new Exception("Upgrade was not applied, or settings changed");
    if (OperatingSystem.IsMacOS()) await VerifyMacApplication(version);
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

async Task Install(string path, string digest, bool success, int? expectedExit = null)
{
    var start = new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false, RedirectStandardInput = true,
        ArgumentList = { "--test-parent" }
    };
    using var parent = Process.Start(start)!;
    var original = OperatingSystem.IsMacOS() ? baseline : version;
    using var child = UpdateInstaller.StartWorker(path, digest, version, target, marker, parent.Id, original);
    await Task.Delay(500, timeout.Token);
    if (child.HasExited || !File.Exists(marker)) throw new Exception("Worker did not wait for parent shutdown");
    parent.StandardInput.Close();
    await parent.WaitForExitAsync(timeout.Token);
    await child.WaitForExitAsync(timeout.Token);
    if ((child.ExitCode == 0) != success || File.Exists(marker) == success ||
        (expectedExit != null && child.ExitCode != expectedExit))
        throw new Exception($"Unexpected worker outcome {child.ExitCode}, expected success = {success}");
    if (!success) File.Delete(marker);
}

async Task InstallPreviousMacRelease()
{
    string old = await PublishedRelease.DownloadBaselineMacAsync(root, timeout.Token);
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
    await VerifyMacApplication(baseline);
}

async Task VerifyMacApplication(Version expected)
{
    var actual = await Run("/usr/bin/plutil", "-extract", "CFBundleShortVersionString", "raw", "-o", "-",
        Path.Combine(target, "Contents", "Info.plist"));
    if (actual.Trim() != expected.ToString()) throw new Exception($"Expected v{expected}, found {actual}");
    await Run("/usr/bin/codesign", "--verify", "--deep", "--strict", target);
    var result = await Run(Path.Combine(target, "Contents", "MacOS", "Bdownload"), "--smoke-test");
    if (!result.Contains("Bdownload macOS UI OK (" + RuntimeInformation.ProcessArchitecture + ")"))
        throw new Exception("App exited before UI or native architecture confirmation");
    Console.WriteLine($"Verified macOS v{expected} startup on {RuntimeInformation.ProcessArchitecture}.");
}

async Task<string> Run(string exe, params string[] arguments)
{
    var start = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true };
    foreach (var arg in arguments) start.ArgumentList.Add(arg);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
    await process.WaitForExitAsync(timeout.Token);
    if (process.ExitCode != 0) throw new Exception($"{exe} exited with code {process.ExitCode}");
    return await output;
}
