using Bdownload;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

internal static class UpdateChecks
{
    private sealed class Handler : HttpMessageHandler
    {
        public required byte[] Manifest;
        public required byte[] Package;
        public bool Redirect;
        public int Checks, Downloads;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            if (uri.Scheme != "https" || uri.Host != "github.com" ||
                !uri.AbsolutePath.StartsWith("/RosyStorm/Bdownload/releases/")) throw new Exception("Unexpected request");
            bool metadata = uri.AbsolutePath.EndsWith("/latest/download/Bdownload-update.json");
            if (metadata) Checks++;
            else Downloads++;
            if (Redirect)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
                    { Headers = { Location = new Uri("https://github.com.invalid/asset") } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(metadata ? Manifest : Package) });
        }
    }

    internal static async Task RunAsync()
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = Convert.ToBase64String(signing.ExportSubjectPublicKeyInfo());
        byte[] payload = RandomNumberGenerator.GetBytes(1 << 20);
        var hash = Convert.ToHexString(SHA256.HashData(payload));
        byte[] Manifest(string version, bool tamper = false)
        {
            var names = new[] { $"Bdownload-Setup-{version}-x64.exe", $"Bdownload-{version}-osx-arm64.dmg", $"Bdownload-{version}-osx-x64.dmg" };
            var data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Product = "RosyStorm/Bdownload", Version = version,
                Files = names.Select(Name => new { Name, Size = payload.Length, Sha256 = hash })
            });
            var signature = signing.SignData(data, HashAlgorithmName.SHA256);
            if (tamper) signature[0] ^= 1;
            return JsonSerializer.SerializeToUtf8Bytes(new { Data = data, Signature = signature });
        }
        const string next = "99.0.1";
        var handler = new Handler { Manifest = Manifest(next), Package = payload };
        using var http = new HttpClient(handler);
        var feed = new UpdateFeed(http, key);
        foreach (var platform in new[] { "win-x64", "osx-arm64", "osx-x64" })
        {
            var selected = await feed.LatestAsync(platform, default);
            Check(platform == "win-x64" ? selected.Name == "Bdownload-Setup-99.0.1-x64.exe" :
                selected.Name == $"Bdownload-99.0.1-{platform}.dmg");
        }
        var root = Directory.CreateTempSubdirectory("Bdownload update checks ");
        var settings = Path.Combine(root.FullName, "settings.json");
        try
        {
            File.WriteAllText(settings, "original history");
            var service = new UpdateService(settings, feed, true, null);
            Check(service.Enabled && !service.Ready);
            handler.Redirect = true;
            await service.CheckAsync(true);
            Check(!service.Ready && handler.Downloads == 0);
            handler.Redirect = false;
            handler.Manifest = Manifest(next, true);
            await service.CheckAsync(true);
            Check(!service.Ready && handler.Downloads == 0);
            handler.Manifest = Manifest("1.0.0");
            await service.CheckAsync(true);
            Check(!service.Ready && handler.Downloads == 0);
            int checks = handler.Checks;
            await service.CheckAsync(false);
            Check(handler.Checks == checks);
            handler.Manifest = Manifest(next);
            handler.Package = new byte[payload.Length];
            await service.CheckAsync(true);
            Check(!service.Ready && handler.Downloads == 1 && Directory.GetFiles(root.FullName, "*.part", SearchOption.AllDirectories).Length == 0);
            handler.Package = payload;
            await service.CheckAsync(true);
            Check(service.Ready && handler.Downloads == 2);
            service.Enabled = false;
            Check(!service.Ready);
            service.OnExit();
            var disabled = new UpdateService(settings, feed, true, null);
            checks = handler.Checks;
            await disabled.CheckAsync(false);
            Check(!disabled.Enabled && checks == handler.Checks);
            await disabled.CheckAsync(true);
            Check(!disabled.Ready && handler.Downloads == 2);
            disabled.OnExit();
            var portable = new UpdateService(settings, feed, false, null) { Enabled = true };
            await portable.CheckAsync(true);
            Check(!portable.Ready && handler.Downloads == 2 && File.ReadAllText(settings) == "original history");
            portable.OnExit();
        }
        finally { root.Delete(true); }
        Console.WriteLine("Update checks passed: signed versions, three platforms, downgrade, redirect, tampering, preferences, portable mode.");
    }

    private static void Check(bool valid)
    {
        if (!valid) throw new InvalidDataException("Update test failed");
    }
}
