#!/usr/bin/env bash
# Puts a published release into the Homebrew tap, codalus-dev/homebrew-tap: renders the cask from
# eng/packaging/homebrew/Casks (codalus.rb for a stable release, codalus@nightly.rb for a nightly) with the release's
# version and the SHA-256 of its two macOS app zips (codalus-<version>-osx-arm64.app.zip and -osx-x64.app.zip, from the
# release's SHA256SUMS.txt), and commits it to the tap's default branch. The pipeline's homebrew job runs it once the
# release is out.
# Usage: eng/update-homebrew-tap.sh [--dry-run] [--sums <SHA256SUMS.txt>] [--out <folder>] [--tap <owner/repo>]
#          stable|nightly <version>
#   --dry-run  render the cask into --out (a temporary folder if not given) and print it; nothing is pushed
#   --sums     the release's checksums (default: downloaded from the release with gh)
#   --tap      the tap's repository (default: codalus-dev/homebrew-tap)
# Pushing needs CODALUS_TAP_TOKEN, a token that can push to the tap (docs/release/releasing.md, "Homebrew").
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
usage="usage: eng/update-homebrew-tap.sh [--dry-run] [--sums <file>] [--out <folder>] [--tap <owner/repo>] stable|nightly <version>"
dry_run=0 sums="" out="" tap="codalus-dev/homebrew-tap"
while [ $# -gt 0 ]; do
  case "$1" in
    --dry-run) dry_run=1; shift ;;
    --sums) sums="${2:?$usage}"; shift 2 ;;
    --out) out="${2:?$usage}"; shift 2 ;;
    --tap) tap="${2:?$usage}"; shift 2 ;;
    -*) echo "$usage" >&2; exit 2 ;;
    *) break ;;
  esac
done
kind="${1:?$usage}" version="${2:?$usage}"
case "$kind" in
  stable)
    cask=codalus
    case "$version" in *-*) echo "error: $version is a prerelease; the stable cask is for stable releases" >&2; exit 2 ;; esac ;;
  nightly)
    cask=codalus@nightly
    case "$version" in *-nightly.*) ;; *) echo "error: $version isn't a nightly version" >&2; exit 2 ;; esac ;;
  *) echo "$usage" >&2; exit 2 ;;
esac

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
if [ -z "$sums" ]; then
  gh release download "v$version" --repo "${GITHUB_REPOSITORY:-codalus-dev/codalus-ide}" -p SHA256SUMS.txt -D "$work"
  sums="$work/SHA256SUMS.txt"
fi
[ -f "$sums" ] || { echo "error: $sums is missing" >&2; exit 1; }
checksum() {
  local name="codalus-$version-$1.app.zip" value
  value="$(awk -v name="$name" '$2 == name || $2 == "*" name { print $1 }' "$sums")"
  if ! [[ "$value" =~ ^[0-9a-f]{64}$ ]]; then
    echo "error: $sums has no SHA-256 for $name" >&2
    exit 1
  fi
  printf '%s' "$value"
}
arm64="$(checksum osx-arm64)"
x64="$(checksum osx-x64)"

[ -n "$out" ] || out="$work/out"
mkdir -p "$out/Casks"
rendered="$out/Casks/$cask.rb"
sed -e "s/{{VERSION}}/$version/g" -e "s/{{SHA256_ARM64}}/$arm64/" -e "s/{{SHA256_X64}}/$x64/" \
  "$repo/eng/packaging/homebrew/Casks/$cask.rb" > "$rendered"
if grep -q '{{' "$rendered"; then
  echo "error: $rendered still has a placeholder:" >&2
  grep -n '{{' "$rendered" >&2
  exit 1
fi
# A cask is Ruby: a syntax error would break `brew install` for everyone, so it's checked where Ruby is (hosted runners).
if command -v ruby > /dev/null; then
  ruby -c "$rendered" > /dev/null
fi

if [ "$dry_run" = 1 ]; then
  cat "$rendered"
  echo "== $cask $version rendered (dry run, nothing pushed)" >&2
  [ "$out" != "$work/out" ] || echo "   (the folder is removed on exit; pass --out to keep it)" >&2
  exit 0
fi

if [ -z "${CODALUS_TAP_TOKEN:-}" ]; then
  echo "error: CODALUS_TAP_TOKEN isn't set: it's the token that pushes to $tap" >&2
  exit 1
fi
# The token goes to git through its environment (not the command line, which other processes can read).
export GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0="http.https://github.com/.extraheader"
GIT_CONFIG_VALUE_0="AUTHORIZATION: basic $(printf 'x-access-token:%s' "$CODALUS_TAP_TOKEN" | base64 | tr -d '\n')"
export GIT_CONFIG_VALUE_0
git clone -q "https://github.com/$tap.git" "$work/tap"
cd "$work/tap"
# The default branch, or main for a tap that has no commit yet.
branch="$(git ls-remote --symref origin HEAD | sed -n 's|^ref: refs/heads/\([^[:space:]]*\)[[:space:]]*HEAD$|\1|p')"
if [ -z "$branch" ]; then
  branch=main
  git symbolic-ref HEAD "refs/heads/$branch"
fi
git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
mkdir -p Casks
cp "$rendered" "Casks/$cask.rb"
git add "Casks/$cask.rb"
if git diff --cached --quiet; then
  echo "== $tap already has $cask $version"
  exit 0
fi
git commit -q -m "$cask $version"
# Another release's job may push in between (a nightly and a stable one): take it in and push again.
for attempt in 1 2 3; do
  if git push -q origin "HEAD:$branch"; then
    echo "== $cask $version pushed to $tap ($branch)"
    exit 0
  fi
  [ "$attempt" = 3 ] || git pull -q --rebase origin "$branch"
done
echo "error: couldn't push $cask $version to $tap" >&2
exit 1
