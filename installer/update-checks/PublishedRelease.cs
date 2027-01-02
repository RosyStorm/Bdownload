using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Bdownload;

internal static class PublishedRelease
{
    private static readonly UpdateFeed Feed = new(UpdateFeed.Client, UpdateKey.PublicKey);
    private static readonly Version Baseline = new(1, 7, 1);

    private static string Platform => (OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture) switch
    {
        (true, Architecture.Arm64) => "osx-arm64",
        (true, Architecture.X64) => "osx-x64",
        (false, Architecture.X64) when OperatingSystem.IsWindows() => "win-x64",
        _ => throw new PlatformNotSupportedException()
    };

    // Immutable digests from the previous stable release.
    // Never substitute a moving latest version for the reference installation.
    private static UpdatePackage Reference => Platform switch
    {
        "osx-arm64" => new(Baseline, "Bdownload-1.7.1-osx-arm64.dmg", 137357135,
            "C69FF8CADCA095C58A17E6423F4FF890F108A9BCE3360ED195C23EC30EB4C449"),
        "osx-x64" => new(Baseline, "Bdownload-1.7.1-osx-x64.dmg", 146172901,
            "A00BA9718BAEC7E288E102C0876642E38C9647E55C32BC3A052645AC9E65F627"),
        "win-x64" => new(Baseline, "Bdownload-Setup-1.7.1-x64.exe", 148234123,
            "509793BA15716351445E3FA55F329F216A8B8ED764BB74B4F60C5719D8070DCC"),
        _ => throw new PlatformNotSupportedException()
    };

    internal static async Task<string> DownloadBaselineMacAsync(string root, CancellationToken token)
    {
        var baseline = Reference;
        if (baseline.Version.ToString() != UpdateService.CurrentVersion) throw new Exception("Wrong test client version");
        var current = await Feed.LatestAsync(Platform, token);
        if (current.Version < Baseline || current.Version == Baseline && current != baseline)
            throw new InvalidDataException("Latest public manifest does not match the pinned release");
        Console.WriteLine($"Verified signed GitHub feed for {Platform}: v{current.Version}. Downloading v{Baseline}.");
        return await Feed.DownloadAsync(baseline, Path.Combine(root, "previous"), _ => { }, token);
    }

    // Use the same source and assembly version as the v1.7.1 client. The ONLY
    // substituted operation is dispatch to an installer after clean shutdown.
    // Mac tests subsequently run the worker against the downloaded app in scratch.
    internal static async Task<string> CheckAsync(string root, Version expected, CancellationToken token)
    {
        if (UpdateService.CurrentVersion != Baseline.ToString()) throw new Exception("Wrong test client version");
        var current = await Feed.LatestAsync(Platform, token);
        if (current.Version != expected || expected < Baseline || expected == Baseline && current != Reference)
            throw new InvalidDataException($"Expected v{expected}, got v{current.Version} for {Platform}");
        var settings = Path.Combine(root, "Test profile", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        File.WriteAllText(settings, "preserve these settings");
        var service = new UpdateService(settings, Feed, true, null);
        string? downloaded = null;
        UpdateInstaller.TestDispatch = (path, hash, version) =>
        {
            if (downloaded != null || version != expected || hash != current.Sha256 ||
                Path.GetFileName(path) != current.Name || !Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar))
                throw new Exception("Unexpected updater dispatch");
            downloaded = path;
        };
        try
        {
            await service.CheckAsync(manual: false).WaitAsync(token);
            if (!service.Enabled || service.Checking || service.Ready != (expected > Baseline) ||
                downloaded != null || expected == Baseline && !service.Status.Contains(UpdateService.CurrentVersion))
                throw new Exception($"Background check failed: {service.Status}");
            service.OnExit();
            service.OnExit(); // A repeated close must never install twice.
            if ((downloaded != null) != (expected > Baseline) || File.ReadAllText(settings) != "preserve these settings")
                throw new Exception("Expected a single update on normal exit only for a newer version");
        }
        finally { UpdateInstaller.TestDispatch = null; }
        Console.WriteLine($"Public v{expected} feed verified for {Platform}. " +
            (downloaded == null ? "Current version did not request installation." : "New package dispatched once at exit."));
        downloaded ??= await Feed.DownloadAsync(current, Path.Combine(root, "baseline"), _ => { }, token);
        await using var stream = File.OpenRead(downloaded);
        if (stream.Length != current.Size || Convert.ToHexString(await SHA256.HashDataAsync(stream, token)) != current.Sha256)
            throw new InvalidDataException("Downloaded artifacts differ from the signed release");
        Console.WriteLine($"Verified complete public download of {current.Name}, {current.Size} bytes.");
        return downloaded;
    }
}
