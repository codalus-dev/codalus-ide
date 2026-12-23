#!/usr/bin/env bash
# Runs pipeline jobs again that GitHub never gave a runner (the maintainer's decision, 2026-12-23, ADR 0028): GitHub is
# short of Apple silicon Macs, cancels a job that waited about 15 minutes for one, and one such job holds back a nightly
# or a pull request whose every other job passed. .github/workflows/retry-lost-runners.yml runs this after a pipeline run
# that didn't pass, and every 20 minutes while there is something to wait for.
# A run is retried only when all of this holds; anything else is a failure to investigate (skill ci-failure):
#   - every job of it that didn't pass got no runner and ran no step, and GitHub's annotation says so;
#   - it is the newest run of its branch (an older one would replace the newer run in progress, or publish an older
#     nightly over a newer one), and a pull request's is still open;
#   - it ended between 45 minutes and 12 hours ago, so tries are about an hour apart;
#   - it has had fewer than 6 attempts.
# In a workflow it sets the output pending=true while a run waits for its next try, or is on a later attempt.
# Usage: eng/retry-lost-runners.sh [--dry-run]
# Needs: gh (GH_TOKEN; actions: write, checks: read, pull-requests: read), jq.
set -euo pipefail

dry_run=false
case "${1:-}" in
  "") ;;
  --dry-run) dry_run=true ;;
  *) echo "usage: eng/retry-lost-runners.sh [--dry-run]" >&2; exit 2 ;;
esac
repo="${GITHUB_REPOSITORY:-codalus-dev/codalus-ide}"
max_attempts=6
now="${CODALUS_RETRY_NOW:-$(date +%s)}" # the tests' clock
say() { echo "$1"; [[ -z "${GITHUB_STEP_SUMMARY:-}" ]] || echo "- $1" >> "$GITHUB_STEP_SUMMARY"; }

# GitHub answers 502 now and then: tried three times.
api() {
  local attempt
  for attempt in 1 2 3; do
    gh api "$@" && return 0
    sleep "${CODALUS_RETRY_PAUSE:-$((attempt * 3))}"
  done
  echo "gh api $1 failed three times" >&2
  return 1
}

# True when every job of the run that didn't pass never got a runner. ci only sums the others up, and what a job holds
# back is skipped.
only_lost_runners() {
  local run="$1" jobs lost id
  jobs="$(api "repos/$repo/actions/runs/$run/jobs?per_page=100&filter=latest")" || return 1
  lost="$(jq -r '
    [.jobs[] | select(.name != "ci") | select(.conclusion | IN("success", "skipped", "neutral") | not)]
    | if length > 0 and all(.[]; (.runner_name // "") == "" and ((.steps // []) | length) == 0) then .[].id else empty end' <<< "$jobs")"
  [[ -n "$lost" ]] || return 1
  for id in $lost; do
    api "repos/$repo/check-runs/$id/annotations" | jq -e 'any(.[]; .message | contains("not acquired by Runner"))' > /dev/null || return 1
  done
}

# The newest run of each branch (a fork's branch may have the name of one here, and a pull request's run is another
# one than its branch's), when it failed in the hours above.
runs="$(api "repos/$repo/actions/workflows/pipeline.yml/runs?per_page=100")"
candidates="$(jq -r --argjson now "$now" --argjson max "$max_attempts" '
  [.workflow_runs[]]
  | group_by([.event == "pull_request", .head_repository.full_name, .head_branch])
  | map(max_by([.created_at, .id])) | .[]
  | select(.status == "completed" and (.conclusion | IN("failure", "cancelled")) and .run_attempt < $max)
  | ($now - (.updated_at | fromdateiso8601)) as $ago
  | select($ago <= 12 * 3600)
  | [.id, .run_attempt, .event, .head_repository.owner.login, .head_branch, ($ago >= 45 * 60)] | @tsv' <<< "$runs")"
# A later attempt that is still going: when it ends, nothing says so (the workflow token's re-runs raise no event).
pending="$(jq '[.workflow_runs[] | select(.status != "completed" and .run_attempt > 1)] | length > 0' <<< "$runs")"

retried=0
while IFS=$'\t' read -r run attempt event owner branch due; do
  [[ -n "$run" ]] || continue
  if [[ "$event" == pull_request ]]; then
    open="$(api -X GET "repos/$repo/pulls" -f state=open -f head="$owner:$branch" --jq length < /dev/null)" || continue
    [[ "$open" -gt 0 ]] || continue
  fi
  only_lost_runners "$run" < /dev/null || continue
  pending=true
  if [[ "$due" != true ]]; then
    say "Run $run ($branch) had no runner for its failed jobs: they run again 45 minutes after it ended."
    continue
  fi
  if [[ "$dry_run" == true ]]; then
    say "Would re-run run $run ($branch): GitHub had no runner for its failed jobs (attempt $attempt of $max_attempts)."
  elif api -X POST "repos/$repo/actions/runs/$run/rerun-failed-jobs" < /dev/null > /dev/null; then
    say "Re-running run $run ($branch): GitHub had no runner for its failed jobs (attempt $((attempt + 1)) of $max_attempts)."
  else
    echo "::warning::Run $run ($branch) couldn't be re-run."
    continue
  fi
  retried=$((retried + 1))
done <<< "$candidates"
[[ "$retried" -gt 0 || "$pending" == true ]] || say "No run is waiting for a runner GitHub didn't have."
[[ -z "${GITHUB_OUTPUT:-}" ]] || echo "pending=$pending" >> "$GITHUB_OUTPUT"
