param([switch]$Package)
$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
try {
    foreach ($tool in "yt-dlp", "ffmpeg", "ffprobe") {
        if (!(Test-Path -LiteralPath "tools\$tool.exe" -PathType Leaf)) { throw "Missing tools\$tool.exe" }
    }
    dotnet publish .\src\Bdownload.csproj -c Release -r win-x64 --self-contained true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\src\bin\portable --nologo
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }
    Copy-Item -LiteralPath .\src\bin\portable\Bdownload.exe -Destination .\Bdownload.exe -Force
    Write-Host "Built $PSScriptRoot\Bdownload.exe"
    if ($Package) {
        Compress-Archive -LiteralPath '.\Bdownload.exe', '.\tools', '.\README.md' -DestinationPath '.\Bdownload-win-x64.zip' -CompressionLevel Optimal -Force
        Write-Host "Packaged $PSScriptRoot\Bdownload-win-x64.zip"
    }
}
finally {
    Pop-Location
}
