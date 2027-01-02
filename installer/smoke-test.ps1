# Only called by build-installer.ps1 -SmokeTest. Never exercise a release
# installer on the developer's machine.
param(
    [Parameter(Mandatory)][string]$Work,
    [Parameter(Mandatory)][hashtable]$Expected,
    [Parameter(Mandatory)][string]$Version
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$files = @($Expected.Keys)
$id = Split-Path -Leaf $Work
if ($id -notmatch '^[a-f0-9]{32}$' -or $Work -ne "$root\.check\installer\$id") {
    throw 'Expected an isolated installer build directory.'
}
$key = "HKCU:\Software\Bdownload.SetupTest.$id"
$folder = Join-Path $Work '中文 & 空格'
New-Item -ItemType Directory -Path $folder | Out-Null
$target = Join-Path $folder '试装 Bdownload'
$name = "Bdownload-Setup-$Version-x64.exe"
$setup = Join-Path $folder $name
Move-Item -LiteralPath (Join-Path $Work $name) -Destination $setup
if ((Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $target)) {
    throw 'Test directory or key already exists.'
}
function Invoke-SilentSetup([string]$Path) {
    $p = Start-Process -FilePath $Path -ArgumentList '/S' -WindowStyle Hidden -Wait -PassThru
    if ($p.ExitCode) { throw "$Path returned $($p.ExitCode)." }
}
try {
    Invoke-SilentSetup $setup
    $entry = Get-ItemProperty -LiteralPath $key
    if ($entry.InstallLocation -ne $target -or $entry.DisplayVersion -ne $Version) {
        throw 'Unexpected uninstall metadata.'
    }
    foreach ($file in $Files) {
        if ((Get-FileHash -LiteralPath "$target\$file").Hash -ne $Expected[$file]) {
            throw "Installed file differs from source: $file"
        }
    }
    $extras = @('自选位置.mp4', 'settings.json', 'tools\licenses\user-notes.txt')
    foreach ($file in $extras) { [IO.File]::WriteAllText("$target\$file", $id) }
    dotnet run --project "$PSScriptRoot\update-checks\UpdateChecks.csproj" -c Release -- $setup $Version
    if ($LASTEXITCODE -ne 0) { throw 'Updater smoke test failed.' }
    foreach ($file in $Files) {
        if ((Get-FileHash -LiteralPath "$target\$file").Hash -ne $Expected[$file]) {
            throw "Updated file differs from source: $file"
        }
    }
    Invoke-SilentSetup "$target\Uninstall.exe"
    if (Test-Path -LiteralPath $key) { throw 'Uninstall entry was not removed.' }
    foreach ($file in $Files + 'Uninstall.exe') {
        if (Test-Path -LiteralPath "$target\$file") { throw "File left after uninstall: $file" }
    }
    foreach ($file in $extras) {
        if ([IO.File]::ReadAllText("$target\$file") -ne $id) { throw "User file changed: $file" }
    }
    Write-Host "Smoke test passed. Verified $($Files.Count) files, reinstall, uninstall and preservation of user files."
} finally {
    if ((Test-Path -LiteralPath $key) -and (Get-Item -LiteralPath $key).SubKeyCount -eq 0) {
        Remove-Item -LiteralPath $key
    }
}
