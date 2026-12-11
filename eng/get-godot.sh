#!/usr/bin/env bash
# Downloads Godot's .NET build (the Godot Engine, MIT; ADR 0121), verifies its SHA-256 and unpacks it, for the tests that
# run and debug samples/Godot. Codalus never downloads Godot for its users: they run the Godot they have.
# Usage: eng/get-godot.sh [destination]   (default: .work/godot)
# Godot's executable ends up in <destination>, its path relative to it in <destination>/.executable; point CODALUS_GODOT
# at it (eng/validate.sh does; the tests also look there in a source checkout). The SHA-256 values are of the release's
# own assets, checked against its SHA512-SUMS.txt when they were pinned.
set -euo pipefail
. "$(dirname "${BASH_SOURCE[0]}")/machine.sh" # machine_arch: the real processor, under Windows on Arm's x64 emulation too

version="4.7.2-stable"
repo="$(cd "$(dirname "$0")/.." && pwd)"
destination="${1:-$repo/.work/godot}"

case "$(uname -s)-$(machine_arch)" in
  MINGW*-x86_64 | MSYS*-x86_64 | CYGWIN*-x86_64)
    asset="Godot_v${version}_mono_win64.zip"; sha="a2a48473a7414c5f19fab690518caebb738c09ef9601f6bd2388676a7f53b3c0" ;;
  MINGW*-aarch64 | MSYS*-aarch64 | MINGW*-arm64 | MSYS*-arm64)
    asset="Godot_v${version}_mono_windows_arm64.zip"; sha="8c02d8c5cb459535ef2595f52ff3feb99744c7efff79d7c09855c267bbe91979" ;;
  Linux-x86_64)
    asset="Godot_v${version}_mono_linux_x86_64.zip"; sha="129f82db7bafd54ae14bb5bb284041c73860e8c7a009a3a026ca5e946cbff247" ;;
  Linux-aarch64)
    asset="Godot_v${version}_mono_linux_arm64.zip"; sha="0dc8ad63feacc6c19d7cb5c89ae828085b0ac3fa8039bc816a08a0537744e523" ;;
  Darwin-*)
    asset="Godot_v${version}_mono_macos.universal.zip"; sha="8af3977b60d2c59802f7c8ff1914b3ca02a5e294f7381fc1104ee777e33cbbd8" ;;
  *)
    echo "Godot $version has no .NET build for $(uname -s) $(machine_arch)." >&2
    exit 2 ;;
esac

if [ -f "$destination/.version" ] && [ "$(cat "$destination/.version")" = "$version" ] && [ -f "$destination/.executable" ]; then
  echo "Godot $version is already in $destination"
  exit 0
fi

# Unpacks a zip: unzip where there is one; on Windows, whose Git Bash has none, Windows' own tar (bsdtar reads zips).
unpack_zip() {
  if command -v unzip > /dev/null; then
    unzip -q "$1" -d "$2"
  else
    mkdir -p "$2"
    "${SYSTEMROOT:-C:/Windows}/System32/tar.exe" -xf "$(cygpath -w "$1")" -C "$(cygpath -w "$2")"
  fi
}

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
curl -sSfL --retry 3 --retry-all-errors -o "$work/$asset" "https://github.com/godotengine/godot-builds/releases/download/$version/$asset"
actual="$( (sha256sum < "$work/$asset" 2>/dev/null || shasum -a 256 < "$work/$asset") | cut -d' ' -f1)" # stdin: a path with a backslash starts sha256sum's line with one
if [ "$actual" != "$sha" ]; then
  echo "SHA-256 mismatch for $asset: expected $sha, got $actual" >&2
  exit 1
fi

mkdir -p "$work/unpacked"
unpack_zip "$work/$asset" "$work/unpacked"

# The archive holds one folder (Linux, Windows: the executable with GodotSharp beside it) or the app (macOS).
rm -rf "$destination"
mkdir -p "$(dirname "$destination")"
top=("$work/unpacked"/*)
if [ "${#top[@]}" -eq 1 ] && [ -d "${top[0]}" ] && [[ "${top[0]}" != *.app ]]; then
  mv "${top[0]}" "$destination"
else
  mv "$work/unpacked" "$destination"
fi

cd "$destination"
case "$asset" in
  *macos*) executable="$(ls -d ./*.app | head -n 1)/Contents/MacOS/Godot" ;;
  *win64* | *windows*) executable="$(ls Godot_v*.exe | grep -v _console | head -n 1)" ;;
  *) executable="$(ls Godot_v* | grep -v '\.zip$' | head -n 1)"; chmod +x "$executable" ;;
esac
executable="${executable#./}"
[ -f "$executable" ] || { echo "Godot's executable wasn't found in $asset." >&2; exit 1; }
echo "$executable" > .executable
echo "$version" > .version
echo "Godot $version -> $destination/$executable"
