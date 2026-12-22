#!/bin/sh
# Builds and publishes the Windows desktop app (docs/00 D69): self-contained win-x64, zipped, with its signed manifest.
#   scripts/desktop-release.sh <version> <https://chat.example.com/desktop/> [key file] [output dir]
# The key defaults to %APPDATA%/BlueChat-release/release-key.private.pem (the owner's; never committed).
set -eu
version="$1"
base_url="$2"
key="${3:-$APPDATA/BlueChat-release/release-key.private.pem}"
out="${4:-deploy/desktop}"
cd "$(dirname "$0")/.."
work="$(mktemp -d)"
dotnet publish src/BlueChat.Desktop.Windows -c Release -r win-x64 --self-contained -p:Version="$version" -o "$work/app"
# The server the app opens without asking (T-901): the origin of the releases' address.
printf '%s' "$base_url" | sed -E 's#^(https://[^/]+).*#\1/#' > "$work/app/server.txt"
(cd "$work/app" && powershell -NoProfile -Command "Compress-Archive -Path * -DestinationPath '$(cygpath -w "$work")\app.zip' -Force")
# The installer (T-904) holds the same package.
dotnet build src/BlueChat.Desktop.Setup -c Release -p:Version="$version" -p:AppPackage="$(cygpath -w "$work")\app.zip" -o "$work/setup"
dotnet run --project tools/DesktopRelease -- --package "$work/app.zip" --setup "$work/setup/BlueChat-setup.exe" --version "$version" --base-url "$base_url" --key "$key" --out "$out"
rm -rf "$work"
