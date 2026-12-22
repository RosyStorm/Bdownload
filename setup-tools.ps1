#requires -Version 5.1
# Windows x64. Run .\setup-tools.ps1 before .\build.ps1 on a fresh clone.
# -VerifyOnly checks local files without downloading or changing anything.
param([switch]$VerifyOnly)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$tools = Join-Path $PSScriptRoot 'tools'
$hashes = [ordered]@{
    'yt-dlp.exe'  = '4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6'
    'ffmpeg.exe'  = 'ed8f66cb877087a96f5bbb40a2944f0e764f2ad8870d5cb647360d912e62bc07'
    'ffprobe.exe' = 'df0199f606faa88e9ad192732a7c3987acfb647663534c297772e17730611a08'
}
$bundle = 'ffmpeg-9.1-essentials_build'
$archiveHash = '835b9a733445ba7a56a37a26cf7bde84e2f3ce7da2a8ec984276bb2abb1b922c'

function Assert-ToolHash([string]$File, [string]$Expected) {
    if (!(Test-Path -LiteralPath $File -PathType Leaf) -or
        (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Expected) {
        throw "SHA-256 check failed for $File. No existing tool will be overwritten."
    }
    Write-Host "Verified $(Split-Path -Leaf $File)"
}

$missing = @(foreach ($name in $hashes.Keys) {
    $file = Join-Path $tools $name
    if (Test-Path -LiteralPath $file) { Assert-ToolHash $file $hashes[$name] }
    else { $name }
})
if (!$missing.Count) { return }
if ($VerifyOnly) { throw "Missing tools: $($missing -join ', ')" }

# Stage downloads separately. Only publish files once all hashes match.
$stage = Join-Path $PSScriptRoot ('.setup-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    if ($missing -contains 'ffmpeg.exe' -or $missing -contains 'ffprobe.exe') {
        $sevenZip = Join-Path $env:ProgramFiles '7-Zip\7z.exe'
        $tar = Join-Path $env:SystemRoot 'System32\tar.exe'
        $help = 'Extraction requires Windows tar.exe with 7z support or 7-Zip in Program Files\7-Zip.'
        if (!(Test-Path -LiteralPath $sevenZip) -and !(Test-Path -LiteralPath $tar)) { throw $help }

        Write-Host 'Downloading FFmpeg and FFprobe 9.1...'
        $archive = Join-Path $stage "$bundle.7z"
        Invoke-WebRequest -UseBasicParsing -Uri "https://www.gyan.dev/ffmpeg/builds/packages/$bundle.7z" -OutFile $archive
        Assert-ToolHash $archive $archiveHash
        if (Test-Path -LiteralPath $sevenZip) {
            & $sevenZip x $archive "-o$stage" "$bundle/bin/ffmpeg.exe" "$bundle/bin/ffprobe.exe"
        } else {
            & $tar -xf $archive -C $stage "$bundle/bin/ffmpeg.exe" "$bundle/bin/ffprobe.exe"
        }
        if ($LASTEXITCODE -ne 0) { throw $help }
    }
    if ($missing -contains 'yt-dlp.exe') {
        Write-Host 'Downloading yt-dlp 2026.12.12...'
        Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe' -OutFile (Join-Path $stage 'yt-dlp.exe')
    }
    $sources = @{}
    foreach ($name in $missing) {
        $sources[$name] = if ($name -eq 'yt-dlp.exe') { Join-Path $stage $name } else { Join-Path $stage "$bundle\bin\$name" }
        Assert-ToolHash $sources[$name] $hashes[$name]
    }
    [IO.Directory]::CreateDirectory($tools) | Out-Null
    foreach ($name in $missing) {
        # The two-argument overload refuses to replace a file that appeared during setup.
        [IO.File]::Move($sources[$name], (Join-Path $tools $name))
    }
} finally {
    if ((Resolve-Path -LiteralPath $stage).Path -eq $stage -and
        !((Get-Item -LiteralPath $stage).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
