#!/bin/bash
# 在本机生成自包含的开发版。签名仅用于本地测试。
set -euo pipefail
cd "$(dirname "$0")/../.."
case "$(uname -m)" in
  arm64) rid=osx-arm64 ;;
  x86_64) rid=osx-x64 ;;
  *) printf '%s\n' '请在 macOS 上打包。' >&2; exit 1 ;;
esac
mkdir -p publish
temp="$(mktemp -d "$PWD/publish/.bundle.XXXXXX")"
trap 'rm -rf "$temp"' EXIT
app="$temp/Framora.app"
bin="$app/Contents/MacOS"
mkdir -p "$bin" "$app/Contents/Resources"
cp packaging/macos/Info.plist "$app/Contents/"
cp packaging/macos/Framora.icns "$app/Contents/Resources/"
dotnet publish Framora/Framora.csproj --configuration Release --runtime "$rid" --self-contained true \
  -p:RuntimeFrameworkVersion=9.0.23 -p:DebugType=None --output "$bin" --nologo
for folder in "$bin/FFmpeg/"*; do
  if [[ -d "$folder" && "$(basename "$folder")" != "$rid" ]]; then rm -rf "$folder"; fi
done
if [[ ! -x "$bin/FFmpeg/$rid/ffmpeg" || ! -x "$bin/FFmpeg/$rid/ffprobe" ]]; then
  echo '提示：未内嵌 FFmpeg，运行时需要本机已安装 ffmpeg 和 ffprobe。'
fi
plutil -lint "$app/Contents/Info.plist"
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"
if [[ -e publish/Framora.app ]]; then
  bundle_id="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' publish/Framora.app/Contents/Info.plist)"
  [[ "$bundle_id" == "io.github.orchidhollow.framora" ]] || { echo '已有同名应用，请另存后再打包。'; exit 1; }
  mv publish/Framora.app "$temp/previous.app"
fi
if ! mv "$app" publish/Framora.app; then
  if [[ -d "$temp/previous.app" ]]; then mv "$temp/previous.app" publish/Framora.app; fi
  exit 1
fi
printf '%s\n' "$PWD/publish/Framora.app"
