#requires -Version 7.0
# Run .\build.ps1 -Package before building the installer. -SmokeTest produces
# only a disposable test build, never the public installer.
[CmdletBinding(DefaultParameterSetName='Build')]
param(
    [Parameter(ParameterSetName='Smoke')][switch]$SmokeTest,
    [Parameter(ParameterSetName='Finalize', Mandatory)][switch]$FinalizeRelease,
    [Parameter(ParameterSetName='Finalize')][switch]$Preview
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if ($FinalizeRelease) {
    # A separate post-publication step. Never rebuild files after their hashes were published.
    & "$PSScriptRoot\finalize-release.ps1" -WhatIf:$Preview
    return
}
$root = Split-Path -Parent $PSScriptRoot
$scratch = Join-Path $root '.check\installer'
$id = [guid]::NewGuid().ToString('N')
$work = Join-Path $scratch $id
$app = Get-Item -LiteralPath (Join-Path $root 'Bdownload.exe')
$version = $app.VersionInfo.FileVersionRaw.ToString(3)
$project = [xml](Get-Content -LiteralPath (Join-Path $root 'src\Bdownload.csproj') -Raw)
if (!$SmokeTest -and $version -ne $project.Project.PropertyGroup.Version) {
    throw 'Bdownload.exe is out of date. Run .\build.ps1 -Package before building the installer.'
}
& (Join-Path $root 'setup-tools.ps1') -VerifyOnly

# The archive is the only cached dependency. Verify it again and unpack a
# fresh compiler for each build, ignoring the machine's NSIS configuration.
# SHA-256 published at https://community.chocolatey.org/packages/nsis.portable/3.13.0
$archive = Join-Path $scratch 'nsis-3.13.zip'
$source = 'https://downloads.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip'
$sha256 = 'BA63DFFC4410EE89193E1CB5A41989991BD77C61068DA17E3156D136B7B0B3D8'
[IO.Directory]::CreateDirectory($scratch) | Out-Null
New-Item -ItemType Directory -Path $work | Out-Null
try {
    if (!(Test-Path -LiteralPath $archive)) {
        $part = Join-Path $work 'nsis.zip'
        Invoke-WebRequest -Uri $source -OutFile $part -MaximumRetryCount 2
        if ((Get-FileHash -LiteralPath $part).Hash -ne $sha256) { throw 'NSIS archive checksum mismatch.' }
        [IO.File]::Move($part, $archive)
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $sha256) {
        throw "NSIS archive checksum mismatch. Check the cached archive at $archive."
    }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $work)
    $compiler = Join-Path $work 'nsis-3.13\Bin\makensis.exe'
    & "$PSScriptRoot\wizard-art.ps1" -Destination "$work\wizard.bmp"

    # Only named binaries, documentation and plain-text license files are shipped.
    # The uninstaller uses exactly the same list, never a recursive wildcard.
    $files = @('Bdownload.exe', 'README.md', 'tools\yt-dlp.exe', 'tools\ffmpeg.exe', 'tools\ffprobe.exe')
    $licenses = Get-ChildItem -LiteralPath "$root\tools\licenses" -Filter '*.txt' -File | Sort-Object Name
    if ('NOTICE.txt' -notin $licenses.Name) { throw 'Missing tools\licenses\NOTICE.txt' }
    foreach ($license in $licenses) {
        if ($license.Name -notmatch '^[A-Za-z0-9_.-]+\.txt$') { throw "Unexpected license name $license" }
        $files += "tools\licenses\$($license.Name)"
    }
    $bytes = 0L
    $expected = @{}
    $manifest = foreach ($relative in $files) {
        $bytes += (Get-Item -LiteralPath (Join-Path $root $relative)).Length
        if ($SmokeTest) { $expected[$relative] = (Get-FileHash -LiteralPath "$root\$relative").Hash }
        '!insertmacro ${action} "' + $relative + '"'
    }
    Set-Content -LiteralPath "$work\manifest.nsh" -Value $manifest -Encoding ascii
    $options = @('/NOCONFIG', '/INPUTCHARSET', 'UTF8', '/V2', '/WX', "/DVERSION=$version",
        "/DKBYTES=$([math]::Ceiling($bytes / 1024))", "/DWORK=..\.check\installer\$id")
    if ($SmokeTest) { $options += "/DSMOKE_ID=$id" }
    Write-Host "Compiling Bdownload $version with NSIS 3.13..."
    & $compiler @options "$PSScriptRoot\Bdownload.nsi"
    if ($LASTEXITCODE -ne 0) { throw "makensis exited with $LASTEXITCODE" }
    if ($SmokeTest) {
        & "$PSScriptRoot\smoke-test.ps1" -Work $work -Expected $expected -Version $version
    } else {
        $out = Join-Path $root "Bdownload-Setup-$version-x64.exe"
        [IO.File]::Move("$work\Bdownload-Setup-$version-x64.exe", $out, $true)
        Write-Host "Built $out"
        Write-Host "SHA-256 $((Get-FileHash -LiteralPath $out).Hash)"
    }
} finally {
    # The temporary directory is unique to this run.
    if ((Resolve-Path -LiteralPath $work).Path -eq (Join-Path $root ".check\installer\$id") -and
        !((Get-Item -LiteralPath $work).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
