#requires -Version 7.0
# Offline. Run copies of the real scripts against tiny files and mock release metadata.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$scratch = Join-Path $root '.check'
[void][IO.Directory]::CreateDirectory($scratch)
if ((Get-Item -LiteralPath $scratch).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Unexpected test directory.'
}
$id = [guid]::NewGuid().ToString('N')
$work = Join-Path $scratch "release-test-$id"
New-Item -ItemType Directory -Path $work | Out-Null

function New-TestAsset([string]$Version, [string]$Name) {
    $path = Join-Path $work $Name
    [IO.File]::WriteAllText($path, "fixture $Name")
    return @{
        name = $Name; size = (Get-Item -LiteralPath $path).Length; state = 'uploaded'
        browser_download_url = "https://github.com/RosyStorm/Bdownload/releases/download/v$Version/$Name"
        digest = "sha256:$((Get-FileHash -LiteralPath $path).Hash)"
    }
}
function New-TestRelease([string]$Version) {
    return @{
        tag_name = "v$Version"; draft = $false; prerelease = $false; published_at = '2024-01-01'
        assets = @(New-TestAsset $Version "Bdownload-Setup-$Version-x64.exe")
    }
}
function Invoke-RestMethod($Uri, $Headers, $MaximumRedirection, $TimeoutSec) {
    if ($Headers.Authorization -or $MaximumRedirection -ne 0) { throw 'Unexpected network options.' }
    switch ($Uri) {
        'https://api.github.com/repos/RosyStorm/Bdownload/releases/latest' { return $current }
        'https://api.github.com/repos/RosyStorm/Bdownload/releases?per_page=100' {
            if ($offline) { throw 'Simulated network failure.' }
            return $listed
        }
        default { throw 'Unexpected release API request.' }
    }
}
function Assert-Installers([int]$Count) {
    if (@(Get-ChildItem -LiteralPath $work -File).Count -ne $Count -or
        !(Test-Path -LiteralPath "$work\src\Bdownload-Setup-1.9.0-x64.exe")) {
        throw 'Unexpected file removal.'
    }
}
function Assert-Refused {
    $failed = $false
    try { & $entry -FinalizeRelease } catch { $failed = $true }
    if (!$failed) { throw 'Release verification should have failed.' }
    Assert-Installers $before
}

try {
    New-Item -ItemType Directory -Path "$work\installer", "$work\src" | Out-Null
    Copy-Item -LiteralPath "$PSScriptRoot\build-installer.ps1", "$PSScriptRoot\finalize-release.ps1" -Destination "$work\installer"
    $entry = "$work\installer\build-installer.ps1"
    Set-Content -LiteralPath "$work\src\Bdownload.csproj" -Value '<Project><PropertyGroup><Version>1.10.0</Version></PropertyGroup></Project>'
    $current = New-TestRelease '1.10.0'
    $current.assets += New-TestAsset '1.10.0' 'Bdownload-win-x64.zip'
    $prior = New-TestRelease '1.9.0'
    $altered = New-TestRelease '1.8.0'
    $preview = New-TestRelease '1.6.0'
    $preview.prerelease = $true
    $future = New-TestRelease '1.11.0'
    $listed = @($current, $prior, $altered, $preview, $future)
    $altered.assets[0].digest = 'sha256:' + ('0' * 64)
    [void](New-TestRelease '1.7.0') # Not publicly listed.
    [void](New-TestAsset '1.9.0' 'Bdownload-Setup-1.9.0-x64-copy.exe')
    [void](New-TestAsset '1.9.0' 'Bdownload.exe')
    $target = Join-Path $work $prior.assets[0].name
    Copy-Item -LiteralPath $target -Destination "$work\src"
    $before = @(Get-ChildItem -LiteralPath $work -File).Count

    $offline = $true
    Assert-Refused
    $offline = $false
    $current.draft = $true
    Assert-Refused
    $current.draft = $false
    $current.tag_name = 'v1.9.0'
    Assert-Refused
    $current.tag_name = 'v1.10.0'
    $current.assets[1].size++
    Assert-Refused
    $current.assets[1].size--
    $digest = $current.assets[0].digest
    $current.assets[0].digest = 'sha256:' + ('f' * 64)
    Assert-Refused
    $current.assets[0].digest = $digest
    & $entry -FinalizeRelease -Preview
    Assert-Installers $before
    & $entry -FinalizeRelease
    if (Test-Path -LiteralPath $target) { throw 'The verified older installer was not removed.' }
    Assert-Installers ($before - 1)
    & $entry -FinalizeRelease
    Assert-Installers ($before - 1)
    Write-Host 'Release cleanup checks passed.'
} finally {
    if ((Resolve-Path -LiteralPath $work).Path -ceq (Join-Path $root ".check\release-test-$id") -and
        !((Get-Item -LiteralPath $work).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
