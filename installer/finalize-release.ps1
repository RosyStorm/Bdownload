#requires -Version 7.0
# Run after the public GitHub release has been published and marked latest.
[CmdletBinding(SupportsShouldProcess)]
param()
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
$project = [xml](Get-Content -LiteralPath "$root\src\Bdownload.csproj" -Raw)
$version = [string]$project.Project.PropertyGroup.Version
$api = 'https://api.github.com/repos/RosyStorm/Bdownload/releases'
$public = 'https://github.com/RosyStorm/Bdownload/releases/download'
$request = @{ MaximumRedirection = 0; TimeoutSec = 30; Headers = @{ 'User-Agent' = 'Bdownload-Release-Check' } }
if ($version -cnotmatch '^[0-9]+\.[0-9]+\.[0-9]+$' -or ([version]$version).ToString() -cne $version -or
    (Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Unexpected project version or root directory.'
}

function Test-PublishedAsset($Release, [string]$Tag, [string]$Name) {
    if ($Release.tag_name -cne $Tag -or $Release.draft -ne $false -or
        $Release.prerelease -ne $false -or !$Release.published_at) { return $false }
    $assets = @($Release.assets | Where-Object { $_.name -ceq $Name })
    if ($assets.Count -ne 1) { return $false }
    $asset = $assets[0]
    if ($asset.state -cne 'uploaded' -or $asset.browser_download_url -cne "$public/$Tag/$Name" -or
        $asset.digest -notmatch '^sha256:[0-9a-f]{64}$') { return $false }
    $file = Get-Item -LiteralPath (Join-Path $root $Name)
    if ($file.PSIsContainer -or $file.LinkType -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $file.DirectoryName -ne $root -or $file.Name -cne $Name -or $file.Length -le 0 -or
        $file.Length -ne $asset.size) { return $false }
    return $asset.digest -eq "sha256:$((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)"
}

# Both current packages must be available on the latest stable release.
$latest = Invoke-RestMethod -Uri "$api/latest" @request
foreach ($name in "Bdownload-Setup-$version-x64.exe", 'Bdownload-win-x64.zip') {
    if (!(Test-PublishedAsset $latest "v$version" $name)) {
        throw "Public release v$version does not match $name. No installers removed."
    }
    Write-Host "Verified v$version $name ($((Get-Item -LiteralPath "$root\$name").Length) bytes)."
}

# Complete all remote checks before touching any file. Leave any unlisted build alone.
$releases = Invoke-RestMethod -Uri ($api + '?per_page=100') @request
$removed = 0L
foreach ($file in Get-ChildItem -LiteralPath $root -File -Filter 'Bdownload-Setup-*-x64.exe') {
    if ($file.Name -cnotmatch '^Bdownload-Setup-([0-9]+\.[0-9]+\.[0-9]+)-x64\.exe$') { continue }
    $old = $null
    if (![version]::TryParse($Matches[1], [ref]$old) -or $old.ToString() -cne $Matches[1] -or
        $old -ge [version]$version) { continue }
    $tag = "v$old"
    $prior = @($releases | Where-Object { $_.tag_name -ceq $tag })
    if ($prior.Count -ne 1 -or !(Test-PublishedAsset $prior[0] $tag $file.Name)) {
        Write-Warning "Kept $($file.Name). No matching public installer."
        continue
    }
    if ($PSCmdlet.ShouldProcess($file.FullName, 'Remove verified older installer')) {
        if (!(Test-PublishedAsset $prior[0] $tag $file.Name)) { throw "Installer changed: $($file.Name)" }
        Remove-Item -LiteralPath $file.FullName -ErrorAction Stop
        $removed += $file.Length
        Write-Host "Removed $($file.Name)."
    }
}
Write-Host "Removed $removed bytes of verified old installers."
