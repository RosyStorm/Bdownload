#requires -Version 7.0
# The signing identity belongs to the Windows publishing account. Never copy it into a checkout.
[CmdletBinding()]
param([switch]$Initialize)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Use the Windows publishing account that owns the update signing key.' }
$root = Split-Path -Parent $PSScriptRoot
$keyDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'BdownloadPublisher'
$keyPath = Join-Path $keyDir 'release-signing-key.dpapi'
$publicPath = Join-Path $root 'src\UpdateKey.cs'
$scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
$signer = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
$algorithm = [Security.Cryptography.HashAlgorithmName]::SHA256
$format = [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation
try {
    if ($Initialize) {
        if ((Test-Path $publicPath) -or (Test-Path $keyPath)) { throw 'Refusing to replace an existing update signing identity.' }
        [void][IO.Directory]::CreateDirectory($keyDir)
        $private = $signer.ExportPkcs8PrivateKey()
        $protected = [Security.Cryptography.ProtectedData]::Protect($private, $null, $scope)
        $stream = [IO.File]::Open($keyPath, [IO.FileMode]::CreateNew)
        try { $stream.Write($protected, 0, $protected.Length) } finally { $stream.Dispose() }
        $public = [Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo())
        @"
namespace Bdownload;

internal static class UpdateKey
{
    internal const string PublicKey = "$public";
}
"@ | Set-Content -LiteralPath $publicPath -Encoding utf8
        Write-Output "Created the publisher's public verification key. Private key is protected for this Windows account."
        return
    }
    if (!(Test-Path -LiteralPath $keyPath -PathType Leaf)) { throw 'The existing publisher signing key is required.' }
    $private = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyPath), $null, $scope)
    $read = 0
    $signer.ImportPkcs8PrivateKey($private, [ref]$read)
    $public = [Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo())
    if (!(Get-Content -LiteralPath $publicPath -Raw).Contains('"' + $public + '"')) { throw 'Mismatched publisher key.' }

    $version = ([xml](Get-Content -Raw -LiteralPath "$root\src\Bdownload.csproj")).Project.PropertyGroup.Version
    $mac = ([xml](Get-Content -Raw -LiteralPath "$root\mac\Bdownload.Mac.csproj")).Project.PropertyGroup.Version
    if ($version -cne $mac -or $version -notmatch '^\d+\.\d+\.\d+$') { throw 'App versions must match.' }
    $files = foreach ($name in "Bdownload-Setup-$version-x64.exe","Bdownload-$version-osx-arm64.dmg","Bdownload-$version-osx-x64.dmg") {
        $asset = Get-Item -LiteralPath (Join-Path $root $name)
        if ($asset.LinkType -or $asset.Length -lt 1MB -or $asset.Length -gt 512MB) { throw "Invalid package $name." }
        [ordered]@{ Name=$name; Size=$asset.Length; Sha256=(Get-FileHash -Algorithm SHA256 -LiteralPath $asset.FullName).Hash }
    }
    $manifest = [ordered]@{ Product='RosyStorm/Bdownload'; Version=$version; Files=$files }
    $data = [Text.Encoding]::UTF8.GetBytes(($manifest | ConvertTo-Json -Depth 5 -Compress))
    $signature = $signer.SignData($data, $algorithm, $format)
    if (!$signer.VerifyData($data, $signature, $algorithm, $format)) { throw 'Signature check failed.' }
    $target = Join-Path $root 'Bdownload-update.json'
    [ordered]@{ Data=[Convert]::ToBase64String($data); Signature=[Convert]::ToBase64String($signature) } |
        ConvertTo-Json -Compress | Set-Content -LiteralPath $target -Encoding utf8
    "Signed update manifest for v$version"
    Get-FileHash -LiteralPath $target
} finally {
    if ($private) { [Array]::Clear($private, 0, $private.Length) }
    if ($signer) { $signer.Dispose() }
}
