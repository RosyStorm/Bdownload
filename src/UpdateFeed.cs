using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Bdownload;

internal sealed record UpdatePackage(Version Version, string Name, long Size, string Sha256);

// The transport is untrusted. Only a manifest signed by this publisher can authorize
// an exact file name, platform, version, byte count and digest. Never run a supplied URL.
internal sealed class UpdateFeed(HttpClient client, string publicKey)
{
    private const string Releases = "https://github.com/RosyStorm/Bdownload/releases/";
    private sealed record Envelope(string Data, string Signature);
    private sealed record Entry(string Name, long Size, string Sha256);
    private sealed record Manifest(string Product, string Version, Entry[] Files);

    internal static HttpClient Client { get; } = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(12), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private async Task<HttpResponseMessage> OpenAsync(string resource, CancellationToken token)
    {
        var uri = new Uri(Releases + resource);
        for (int i = 0; i < 5; i++)
        {
            if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                !(uri.Host == "github.com" && uri.AbsolutePath.StartsWith("/RosyStorm/Bdownload/releases/", StringComparison.Ordinal)
                  || uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com"))
                throw new InvalidDataException("Unexpected download host.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("Bdownload-Updater/1.0");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not { } location)
                    throw new HttpRequestException("Release asset unavailable.");
                uri = new Uri(uri, location);
            }
        }
        throw new InvalidDataException("Too many redirects.");
    }

    internal async Task<UpdatePackage> LatestAsync(string rid, CancellationToken token)
    {
        using var response = await OpenAsync("latest/download/Bdownload-update.json", token);
        var buffer = new byte[32 * 1024 + 1];
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        int count = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, token);
        if (count == buffer.Length) throw new InvalidDataException("Release metadata too large.");
        return Verify(buffer[..count], publicKey, rid);
    }

    internal static UpdatePackage Verify(byte[] bytes, string key, string rid)
    {
        var envelope = JsonSerializer.Deserialize<Envelope>(bytes) ?? throw new InvalidDataException();
        var data = Convert.FromBase64String(envelope.Data);
        var signature = Convert.FromBase64String(envelope.Signature);
        using var signer = ECDsa.Create();
        signer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
        if (!signer.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("Invalid release signature.");
        var manifest = JsonSerializer.Deserialize<Manifest>(data) ?? throw new InvalidDataException();
        if (manifest.Product != "RosyStorm/Bdownload" || manifest.Files is not { Length: 3 } ||
            !Version.TryParse(manifest.Version, out var v) || v.Build < 0 || v.Revision != -1 || v.ToString(3) != manifest.Version)
            throw new InvalidDataException("Invalid release metadata.");
        var name = rid switch
        {
            "win-x64" => $"Bdownload-Setup-{v}-x64.exe",
            "osx-arm64" or "osx-x64" => $"Bdownload-{v}-{rid}.dmg",
            _ => throw new PlatformNotSupportedException()
        };
        var files = manifest.Files.Where(f => f?.Name == name).ToArray();
        if (files.Length != 1 || files[0].Size is < 1_048_576 or > 536_870_912 ||
            files[0].Sha256 is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit))
            throw new InvalidDataException("Missing or ambiguous package.");
        return new(v, name, files[0].Size, digest);
    }

    internal async Task<string> DownloadAsync(UpdatePackage package, string directory, Action<int> report, CancellationToken token)
    {
        using var response = await OpenAsync($"download/v{package.Version}/{package.Name}", token);
        if (response.Content.Headers.ContentLength is { } length && length != package.Size)
            throw new InvalidDataException("Invalid package size.");
        Directory.CreateDirectory(directory);
        if (new DirectoryInfo(directory).LinkTarget != null) throw new IOException();
        string path = Path.Combine(directory, package.Name);
        string temp = path + ".part";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            await using (var content = await response.Content.ReadAsStreamAsync(token))
            {
                var buffer = new byte[131072];
                int previous = -1;
                long total = 0;
                while (true)
                {
                    int count = await content.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                    if (count == 0) break;
                    total += count;
                    if (total > package.Size) throw new InvalidDataException();
                    hash.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    int percent = (int)(total * 100 / package.Size);
                    if (percent != previous) { previous = percent; report(percent); }
                }
                if (total != package.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(package.Sha256)))
                    throw new InvalidDataException("Package integrity check failed.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path);
            return path;
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
        }
    }
}
