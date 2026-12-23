#!/usr/bin/env bash
# Points installed nightly builds at a nightly release (ADR 0029): latest.txt, in the prerelease tagged "nightly", holds
# its tag. The IDE reads that file as a plain download, since GitHub has no "latest" address for prereleases and its API
# allows 60 requests an hour for everyone behind an IP address.
# The pipeline runs it for each nightly it publishes; run it by hand with an earlier nightly's tag to pull a bad one
# (docs/release/releasing.md, "Pulling a release").
# Usage: eng/nightly-pointer.sh <tag, e.g. v1.5.0-nightly.20261221.2198>
# Needs: gh (GH_TOKEN, contents: write).
set -euo pipefail

tag="${1:?usage: eng/nightly-pointer.sh <nightly tag>}"
repo="${GITHUB_REPOSITORY:-codalus-dev/codalus-ide}"
if ! [[ "$tag" =~ ^v[0-9]+\.[0-9]+\.[0-9]+-nightly\.[0-9.]+$ ]]; then
  echo "error: $tag isn't a nightly's tag" >&2
  exit 2
fi
gh release view "$tag" --repo "$repo" > /dev/null || { echo "error: there's no release $tag" >&2; exit 1; }

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
echo "$tag" > "$work/latest.txt"

if ! gh release view nightly --repo "$repo" > /dev/null 2>&1; then
  # Its tag never moves: only the file changes. --latest=false and --prerelease keep it from being the latest release.
  gh release create nightly "$work/latest.txt" --repo "$repo" --target "$(gh api "repos/$repo/commits/$tag" -q .sha)" \
    --prerelease --latest=false --title "Nightly update pointer" \
    --notes "Installed nightly builds of Codalus IDE read here which nightly is the newest. There's nothing to install in this release: the builds are in the nightly releases."
else
  # Replacing the file leaves a moment without one; the IDE asks the API then.
  gh release upload nightly "$work/latest.txt" --repo "$repo" --clobber
fi
echo "Nightly builds update to $tag."
