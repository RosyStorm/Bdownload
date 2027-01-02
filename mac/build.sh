#!/bin/bash
# Build and exercise a self-contained app on the target Mac, without Homebrew.
set -euo pipefail
cd "$(dirname "$0")/.."
[ "$(uname -s)" = Darwin ] || { echo 'Build this package on macOS.' >&2; exit 1; }
cpu=$(uname -m)
case "$cpu" in
    arm64)  rid=osx-arm64; ff=macarm64; sha=351dd6c83ddf1645faf00e837160ee8f63f64b34722baf593aa10c84c6471d7f ;;
    x86_64) rid=osx-x64; ff=mac64; sha=e91cdda8946919856b37df984298dedd7ef5ee41ab1f763236179af131e23cb5 ;;
    *) echo "Unsupported CPU: $cpu" >&2; exit 1 ;;
esac
version=$(dotnet msbuild mac/Bdownload.Mac.csproj -nologo -getProperty:Version)
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Unexpected version $version"; exit 1; }
mkdir -p mac/out
out="$PWD/mac/out"
# Keep the bundle (and especially its /Applications alias) out of MSBuild's file globs.
scratch=${TMPDIR:-/tmp}
work=$(mktemp -d "$scratch/Bdownload.XXXXXXXX")
mount="$work/mounted"
cleanup() {
    if mount | grep -Fq " on $mount "; then hdiutil detach "$mount" || return; fi
    [[ "$work" == "$scratch"/Bdownload.* ]] && rm -rf -- "$work"
}
trap cleanup EXIT
app="$work/image/Bdownload.app/Contents"
bin="$app/MacOS"
tools="$app/Helpers"
licenses="$app/Resources/licenses"
mkdir -p "$tools" "$licenses" "$work/Bdownload.iconset"

fetch() {
    curl --proto '=https' --proto-redir '=https' --fail --show-error --silent --location \
        --retry 4 --max-time 300 "$1" -o "$2"
    printf '%s  %s\n' "$3" "$2" | shasum -a 256 --check
}

fetch "https://github.com/jellyfin/jellyfin-ffmpeg/releases/download/v8.1.4-1/jellyfin-ffmpeg_8.1.4-1_portable_$ff-gpl.tar.xz" "$work/ffmpeg.tar.xz" "$sha"
tar -xf "$work/ffmpeg.tar.xz" -C "$tools" ffmpeg ffprobe
fetch 'https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp_macos' \
    "$tools/yt-dlp" 1f5896e8d8f6a29c97ce1b9831923284cbe852d086a52b9d7286065e5bbed619

# The SDK tries to sign incomplete .app trees. Stage the host separately, then
# sign the completed bundle once the libraries, metadata and resources are final.
dotnet publish mac/Bdownload.Mac.csproj -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=true -p:EnableMacOSCodeSign=false --disable-build-servers -o "$work/native"
mv "$work/native" "$bin"
sed "s/@VERSION@/$version/g" mac/Info.plist > "$app/Info.plist"
plutil -lint "$app/Info.plist"
swiftc -O mac/BiliPage.swift -o "$tools/bili-page"
swift mac/icon.swift "$work/Bdownload.iconset"
iconutil -c icns "$work/Bdownload.iconset" -o "$app/Resources/Bdownload.icns"
cp mac/{NOTICE,Avalonia-LICENSE}.txt tools/licenses/{GPL-3.0,NET-LICENSE,NET-THIRD-PARTY-NOTICES,yt-dlp-LICENSE,yt-dlp-THIRD_PARTY_LICENSES}.txt "$licenses/"
python3 mac/notices.py mac/obj/project.assets.json "$licenses/packages"

# Preserve valid upstream signatures. Sign any unsigned nested code before the bundle.
chmod 755 "$bin/Bdownload" "$tools/"*
lipo "$bin/Bdownload" -verify_arch "$cpu"
# Signing Contents/MacOS/Bdownload also signs the enclosing app, so defer it
# until all helpers and libraries have a valid signature.
for f in "$bin/"*.dylib "$tools/"*; do
    [ -f "$f" ] || continue
    lipo "$f" -verify_arch "$cpu"
    codesign --verify --strict "$f" 2>/dev/null || codesign --force --timestamp=none --sign - "$f"
done
"$tools/yt-dlp" --version
"$tools/ffmpeg" -version | tee "$licenses/ffmpeg-version.txt"
"$tools/ffprobe" -version > "$licenses/ffprobe-version.txt"
codesign --force --timestamp=none --sign - "$work/image/Bdownload.app"
codesign --verify --deep --strict --verbose=2 "$work/image/Bdownload.app"

image="Bdownload-$version-$rid.dmg"
ln -s /Applications "$work/image/Applications"
hdiutil create -fs HFS+ -format UDZO -volname Bdownload -srcfolder "$work/image" "$work/$image"
hdiutil verify "$work/$image"
hdiutil attach -readonly -nobrowse -mountpoint "$mount" "$work/$image"
test "$(readlink "$mount/Applications")" = /Applications
# Emulate dragging the app into a directory containing spaces and non-ASCII characters.
installed="$work/测试 Applications/Bdownload.app"
mkdir -p "$(dirname "$installed")"
ditto "$mount/Bdownload.app" "$installed"
hdiutil detach "$mount"
codesign --verify --deep --strict "$installed"
python3 - "$installed/Contents/MacOS/Bdownload" <<'PY'
import subprocess, sys
result = subprocess.run([sys.argv[1], "--smoke-test"], stdout=subprocess.PIPE,
                        text=True, timeout=60, check=True)
print(result.stdout)
if "Bdownload macOS UI OK" not in result.stdout:
    sys.exit("Application closed before GUI checks completed")
PY
dotnet run --project mac-tests/MacChecks.csproj -c Release -- "$installed/Contents/Helpers"
dotnet run --project installer/update-checks/UpdateChecks.csproj -c Release -- "$work/$image" "$version"
if [[ -n "${BDOWNLOAD_BILI_LIVE:-}" ]]; then
    dotnet mac-tests/bin/Release/net8.0/MacChecks.dll "$installed/Contents/Helpers" --bili-live
fi
mv "$work/$image" "$out/$image"
shasum -a 256 "$out/$image"
