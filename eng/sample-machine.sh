#!/usr/bin/env bash
# Writes the machine's free memory, room in the temporary folder, load and largest processes to a file, one line every
# <seconds>, until it is killed. For a CI job's live output (.github/actions/live-output): what a runner that went silent
# was short of, and, as the file grows, when it went silent (the uploader sends only what changed).
# Usage: eng/sample-machine.sh <file> [seconds, 30 by default] &
set -uo pipefail

file="$1"
seconds="${2:-30}"
mkdir -p "$(dirname "$file")"
os="${RUNNER_OS:-$(uname -s)}"
while sleep "$seconds"; do
  room="room=$(df -Pk "${TMPDIR:-/tmp}" 2> /dev/null | awk 'NR == 2 { printf "%.1fG", $4 / 1048576 }')"
  case "$os" in
    macOS | Darwin) sample="free=$(sysctl -n kern.memorystatus_level)% $room load=$(sysctl -n vm.loadavg | tr -d '{}' | awk '{ print $1 }') largest: $(ps -A -o rss=,comm= | sort -rn | head -3 | awk '{ printf "%dM %s  ", $1 / 1024, $2 }')" ;;
    Windows) sample="$(powershell -NoProfile -NonInteractive -Command '$f = [int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1024); $p = (Get-Process | Sort-Object WorkingSet64 -Descending | Select-Object -First 3 | ForEach-Object { "{0}M {1}" -f [int]($_.WorkingSet64 / 1MB), $_.ProcessName }) -join "  "; "available=${f}M largest: $p"' 2>&1 | tr -d '\r') $room" ;;
    *) sample="$(awk '/^MemAvailable:/ { print "available=" int($2 / 1024) "M" }' /proc/meminfo) $room load=$(cut -d ' ' -f 1 /proc/loadavg) largest: $(ps -A -o rss=,comm= | sort -rn | head -3 | awk '{ printf "%dM %s  ", $1 / 1024, $2 }')" ;;
  esac
  echo "$(date +%H:%M:%S) $sample" >> "$file"
done
