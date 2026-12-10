#!/usr/bin/env bash
# Publishes a GitHub release from the packages the workflows' build jobs uploaded (M31, ADR 0028): every platform's
# installers and Velopack update files, one SHA256SUMS.txt, the winget manifests of both Windows installers (stable),
# and notes generated from the commits since the previous release of the same kind. Nightlies are prereleases; a stable
# release becomes the latest.
# Usage: eng/publish-release.sh stable|nightly <version> <commit> <downloaded artifacts folder>
# Needs: gh (GH_TOKEN), the .NET SDK, zip. Prints tag=<tag> to $GITHUB_OUTPUT when it is set.
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
kind="${1:?usage: eng/publish-release.sh stable|nightly <version> <commit> <artifacts>}"
version="${2:?}" ref="${3:?}" downloaded="${4:?}"
tag="v$version"
work="$(mktemp -d)"
assets="$work/assets"
mkdir -p "$assets"

# Every platform's files in one folder: the names carry the platform (or the channel) and don't collide.
# components*.jsonl are the components jobs' indexes for the packages (ADR 0119), already inside each package.
find "$downloaded" -type f ! -name 'SHA256SUMS-*' ! -name '*.jsonl' -exec cp {} "$assets/" \;
cat "$downloaded"/*/SHA256SUMS-*.txt | sort -k2 > "$assets/SHA256SUMS.txt"
# The winget manifests of a stable release (eng/packaging/winget): both Windows installers, x64 and arm64, with their
# SHA-256 from the checksums above. The pipeline's winget job submits each stable release with wingetcreate; the first
# version is submitted from this zip by hand (docs/release/releasing.md, "WinGet").
if [ "$kind" = stable ]; then
  winget="$work/winget"
  mkdir -p "$winget"
  checksum() { awk -v name="$1" '$2 == name { print $1 }' "$assets/SHA256SUMS.txt"; }
  x64="$(checksum "codalus-$version-win-x64-setup.exe")"
  arm64="$(checksum "codalus-$version-win-arm64-setup.exe")"
  if [ -z "$x64" ] || [ -z "$arm64" ]; then
    echo "error: the release has no win-x64 or win-arm64 Setup.exe for the winget manifests" >&2
    exit 1
  fi
  for template in "$repo/eng/packaging/winget/"*.yaml; do
    sed -e "s/{{VERSION}}/$version/g" -e "s/{{SHA256_X64}}/$x64/g" -e "s/{{SHA256_ARM64}}/$arm64/g" "$template" > "$winget/$(basename "$template")"
  done
  (cd "$winget" && zip -q "$assets/winget-manifests-$version.zip" ./*.yaml)
fi
# The AUR package (PKGBUILD and .SRCINFO) of a stable release with both Linux builds: pipeline.yml pushes it to the
# AUR, and Arch users can build it from the release page meanwhile.
if [ "$kind" = stable ] && [ -f "$assets/codalus-$version-linux-x64.tar.gz" ] && [ -f "$assets/codalus-$version-linux-arm64.tar.gz" ]; then
  bash "$repo/eng/aur.sh" "$version" "$assets" "$work/aur"
  (cd "$work/aur" && zip -q "$assets/aur-codalus-bin-$version.zip" PKGBUILD .SRCINFO)
fi

dotnet run --project "$repo/eng/Codalus.Release" -- notes "$kind" "$version" --repo "${GITHUB_REPOSITORY:-codalus-dev/codalus-ide}" --to "$ref" > "$work/notes.md"
# The workflow tagged the commit when it started (see pipeline.yml): the release goes on that tag.
flags=(--verify-tag --title "Codalus IDE $version" --notes-file "$work/notes.md")
if [ "$kind" = nightly ]; then flags+=(--prerelease); else flags+=(--latest); fi

echo "== Publishing $tag ($kind) from $ref with $(find "$assets" -type f | wc -l) assets"
gh release create "$tag" "${flags[@]}" "$assets"/*
echo "tag=$tag" >> "${GITHUB_OUTPUT:-/dev/null}"
