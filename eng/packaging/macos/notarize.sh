#!/usr/bin/env bash
# Notarizes a signed file and waits for Apple's verdict on that one submission. `notarytool submit --wait` gives up on
# the first status request that fails: the nightly of 2026-12-16 (run 49789100485) uploaded its .pkg, and one poll of
# appstoreconnect.apple.com timed out ("The request timed out", NSURLErrorDomain -1001) while Apple was still
# processing it, which stopped the release; the nightly of 2026-12-29 (run 52470883226) lost its app to the same. A
# failed poll here asks again about the same submission, never submits again; Apple's verdict decides: Accepted exits 0,
# Invalid or Rejected fails with its log. Bash 3.2 (macOS).
#
# Usage: eng/packaging/macos/notarize.sh <file> --keychain-profile <profile> [--keychain <path>]
# Output: notarytool's last answer about the submission, as JSON (its id and status); everything else goes to stderr.
set -euo pipefail

file="${1:?usage: notarize.sh <file> --keychain-profile <profile> [--keychain <path>]}"
shift
name="$(basename "$file")"
result="$(mktemp)"
trap 'rm -f "$result"' EXIT

xcrun notarytool submit "$file" "$@" --output-format json > "$result"
id="$(plutil -extract id raw -o - "$result")"
echo "Notarization submission $id for $name" >&2
for attempt in 1 2 3 4 5; do
  # Its exit code is the poll's; the verdict is read below either way.
  xcrun notarytool wait "$id" "$@" --timeout 30m >&2 || true
  if xcrun notarytool info "$id" "$@" --output-format json > "$result"; then
    status="$(plutil -extract status raw -o - "$result")"
  else
    status="unknown (the status request failed)"
  fi
  case "$status" in
    Accepted)
      cat "$result"
      exit 0 ;;
    Invalid|Rejected)
      cat "$result"
      echo "::error::Apple's notary service answered $status for submission $id ($name)." >&2
      xcrun notarytool log "$id" "$@" >&2 || true
      exit 1 ;;
  esac
  echo "Submission $id is $status after wait $attempt of 5; asking again." >&2
  [ "$attempt" = 5 ] || sleep 30
done
echo "::error::Apple's notary service gave no verdict for submission $id ($name) in five waits." >&2
exit 1
