#!/usr/bin/env bash
# Drives the real Codalus IDE for a QA pass (skill `qa`, .claude/skills/qa/): starts it on a virtual display with a fresh
# user-data folder, then takes one action per call (a key, typed text, a click, a resize) and screenshots that you look
# at. Each call returns at once, so an agent can look at a screenshot, decide, and act again.
#
# Usage:
#   eng/qa.sh start [options] [path]   start the IDE; a path (a folder, .sln, .slnx or project, e.g. samples/Testing) is
#                                      copied into the session first, trusted and opened, so the fixture never changes
#     --codalus <exe>     the shell to run (default: the Debug build, then the Release build, of src/Codalus.Shell)
#     --theme <id>        the color theme (default: harbor.dark): blue, light, dark, highContrast, harbor.light, …
#     --locale <name>     the display language (de, ja, qps-ploc for the pseudo-language's long strings, …)
#     --scale <factor>    the UI scale (AVALONIA_GLOBAL_SCALE_FACTOR, e.g. 1.5 or 2)
#     --size <w>x<h>      the virtual screen (default 1600x1000); the window is maximized to it
#     --first-run         a new user: no settings, and the first-run setup shows (it's marked done otherwise);
#                         --theme and --setting don't apply
#     --setting <k>=<json>  a line of settings.json, e.g. --setting 'ai.enabled=true'. Repeatable.
#     --plugin-dir <dir>  load a plugin from its build folder (the folder with its codalus-plugin.json), as
#                         codalus --plugin-dir does: a plugin you're working on. Repeatable; give it again with --keep.
#     --wait <seconds>    how long to let it load after its window shows (default 15; a solution's restore takes longer)
#     --keep              restart on the last session's user data, copy and shots, to check what a restart keeps
#                         (its settings and trusted folders stay as they were: --theme, --setting and --first-run don't
#                         apply, nor a path: it reopens the last one); its first shot is restart.png
#   eng/qa.sh shot <name>              a screenshot of the whole screen: prints its path (.work/qa/shots/<name>.png)
#   eng/qa.sh key <key>…               keys, xdotool's names: ctrl+shift+p, Escape, Return, Tab, F5, alt+Down
#   eng/qa.sh type <text>              types text a key at a time, as a person does
#   eng/qa.sh click <x> <y> [right|double]   a click at screen pixels (as in the screenshot)
#   eng/qa.sh hover <x> <y>            moves the pointer there and waits for a tooltip
#   eng/qa.sh drag <x1> <y1> <x2> <y2> drags with the left button (a splitter, a tab, a tool window)
#   eng/qa.sh scroll <x> <y> up|down [n]
#   eng/qa.sh resize <w> <h>           resizes the IDE's window (narrow it to see what folds, wraps or trims)
#   eng/qa.sh wait <seconds>           waits (for a build, a restore, a language service)
#   eng/qa.sh log [lines]              the end of the app's output and of the IDE's own log
#   eng/qa.sh stop                     ends the IDE and the display; the shots stay in .work/qa/shots
#
# Linux, with Xvfb, xdotool and ffmpeg (apt-get install xvfb xdotool ffmpeg). The session is .work/qa (gitignored);
# a new start ends the last one and clears it. Sign-ins stay in memory, and the app gets none of this machine's agent,
# cloud, token or key variables.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
QA="$root/.work/qa"
display="${CODALUS_QA_DISPLAY:-:98}"
export DISPLAY="$display"

die() { echo "qa: $*" >&2; exit 2; }
need() { for tool in "$@"; do command -v "$tool" > /dev/null || die "$tool isn't installed (apt-get install xvfb xdotool ffmpeg)"; done; }
running() { [ -f "$QA/app.pid" ] && kill -0 "$(cat "$QA/app.pid")" 2> /dev/null; }
window() {
  local id
  id="$(xdotool search --onlyvisible --pid "$(cat "$QA/app.pid")" 2> /dev/null | sort -n | head -1)" # the main window: made before its floating ones
  [ -n "$id" ] || die "the IDE has no window (eng/qa.sh log)"
  echo "$id"
}
alive() { running || die "the IDE isn't running (eng/qa.sh start; eng/qa.sh log says why it ended)"; }
settle() { sleep "${1:-0.6}"; }

stop() {
  if [ -f "$QA/app.pid" ]; then
    local pid
    pid="$(cat "$QA/app.pid")"
    pkill -TERM -s "$pid" 2> /dev/null || true
    for _ in 1 2 3 4 5 6 7 8 9 10; do kill -0 "$pid" 2> /dev/null || break; sleep 0.5; done
    pkill -KILL -s "$pid" 2> /dev/null || true
    rm -f "$QA/app.pid"
  fi
  if [ -f "$QA/xvfb.pid" ]; then
    kill "$(cat "$QA/xvfb.pid")" 2> /dev/null || true
    rm -f "$QA/xvfb.pid"
  fi
}

start() {
  need Xvfb xdotool ffmpeg
  local codalus="" theme="harbor.dark" locale="" scale="" size="1600x1000" first_run=0 wait=15 path="" keep=0
  local settings=() plugin_dirs=()
  while [ $# -gt 0 ]; do
    case "$1" in
      --codalus) codalus="$2"; shift 2 ;;
      --theme) theme="$2"; shift 2 ;;
      --locale) locale="$2"; shift 2 ;;
      --scale) scale="$2"; shift 2 ;;
      --size) size="$2"; shift 2 ;;
      --first-run) first_run=1; shift ;;
      --setting) settings+=("$2"); shift 2 ;;
      --plugin-dir)
        [ -f "$2/codalus-plugin.json" ] || die "no codalus-plugin.json in $2 (build the plugin first)"
        plugin_dirs+=("$(cd "$2" && pwd)")
        shift 2 ;;
      --wait) wait="$2"; shift 2 ;;
      --keep) keep=1; shift ;;
      -*) die "unknown option: $1" ;;
      *) path="$1"; shift ;;
    esac
  done
  if [ -z "$codalus" ]; then
    for config in Debug Release; do
      [ -x "$root/src/Codalus.Shell/bin/$config/net11.0/codalus" ] && { codalus="$root/src/Codalus.Shell/bin/$config/net11.0/codalus"; break; }
    done
  fi
  if [ -z "$codalus" ] || [ ! -x "$codalus" ]; then die "no shell to run: dotnet build src/Codalus.Shell (or --codalus <exe>)"; fi
  [[ "$size" =~ ^[0-9]+x[0-9]+$ ]] || die "--size is <width>x<height>"

  stop
  local open=() trusted=""
  if [ "$keep" = 1 ]; then
    [ -d "$QA/ud" ] || die "no session to keep: start one first"
    [ -f "$QA/opened" ] && open=("$(cat "$QA/opened")")
  else
    rm -rf "$QA"
  fi
  mkdir -p "$QA/shots" "$QA/src" "$QA/ud/config" "$QA/ud/state"
  echo "$size" > "$QA/size"

  if [ "$keep" = 0 ] && [ -n "$path" ]; then
    [ -e "$path" ] || die "no such path: $path"
    path="$(cd "$(dirname "$path")" && pwd)/$(basename "$path")"
    # The folder to copy: the path itself, or the folder of a solution or project file.
    local folder="$path" file=""
    if [ -f "$path" ]; then folder="$(dirname "$path")"; file="$(basename "$path")"; fi
    local name
    name="$(basename "$folder")"
    cp -R "$folder" "$QA/src/$name"
    # A sample inherits samples/Directory.*.props (they don't take the repository's build settings): copy those too.
    for props in "$(dirname "$folder")"/Directory.*.props; do [ -f "$props" ] && cp "$props" "$QA/src/"; done
    open=("$QA/src/$name${file:+/$file}")
    echo "${open[0]}" > "$QA/opened"
    trusted="\"$QA/src/$name\""
  fi

  # A new user (--first-run) has no settings at all: a folder whose settings.json holds one counts as used before, and
  # the setup doesn't show for it (SetupDecision.UsedBefore), so --theme and --setting don't apply then.
  [ "$keep" = 1 ] || if [ "$first_run" = 1 ]; then echo "{}"; else
    echo "{"
    echo "  \"workbench.colorTheme\": \"$theme\""
    echo "  ,\"workbench.setupCompleted\": true"
    for line in "${settings[@]}"; do echo "  ,\"${line%%=*}\": ${line#*=}"; done
    echo "}"
  fi > "$QA/ud/config/settings.json"
  [ "$keep" = 1 ] || echo "{\"folders\":[$trusted]}" > "$QA/ud/state/trusted-folders.json"

  Xvfb "$display" -screen 0 "${size}x24" -nolisten tcp > "$QA/xvfb.log" 2>&1 &
  echo $! > "$QA/xvfb.pid"
  for _ in $(seq 1 20); do xdpyinfo > /dev/null 2>&1 && break; sleep 0.25; done 2> /dev/null || sleep 2

  # GIT_CONFIG_* goes whole: without its GIT_CONFIG_KEY_<n> (a *_KEY_* below), every git command fails on the count.
  local hidden=() args=(--user-data-dir "$QA/ud")
  while IFS='=' read -r var _; do
    case "$var" in
      AI_AGENT* | ANTHROPIC_* | AWS_* | AZURE_* | CLAUDE* | GH_* | GIT_CONFIG_* | GITHUB_* | *TOKEN* | *SECRET* | *PASSWORD* | *_KEY | *_KEY_* | \
        NO_BROWSER | SSH_CONNECTION | SSH_CLIENT | SSH_TTY) hidden+=(-u "$var") ;;
    esac
  done < <(env)
  [ -n "$locale" ] && args+=(--locale "$locale")
  for dir in "${plugin_dirs[@]}"; do args+=(--plugin-dir "$dir"); done
  [ "$first_run" = 1 ] || args+=(--skip-setup)
  local vars=(CODALUS_CREDENTIAL_STORE=memory)
  [ -n "$scale" ] && vars+=("AVALONIA_GLOBAL_SCALE_FACTOR=$scale")
  setsid env "${hidden[@]}" "${vars[@]}" "$codalus" "${args[@]}" "${open[@]}" > "$QA/app.log" 2>&1 < /dev/null &
  echo $! > "$QA/app.pid"

  local id="" deadline=$((SECONDS + 120))
  while [ -z "$id" ] && [ $SECONDS -lt $deadline ]; do
    running || { tail -20 "$QA/app.log" >&2; die "the IDE ended before its window showed"; }
    id="$(xdotool search --onlyvisible --pid "$(cat "$QA/app.pid")" 2> /dev/null | sort -n | head -1 || true)"
    [ -n "$id" ] || sleep 0.5
  done
  [ -n "$id" ] || die "no window after two minutes (eng/qa.sh log)"
  xdotool windowmove "$id" 0 0 windowsize "$id" "${size%x*}" "${size#*x}" 2> /dev/null || true
  sleep "$wait"
  echo "user data: $QA/ud (settings: $QA/ud/config/settings.json, logs: $QA/ud/logs)"
  [ ${#open[@]} -eq 0 ] || echo "opened: ${open[0]}"
  if [ "$keep" = 1 ]; then shot restart; else shot start; fi
}

shot() {
  local name="${1:?usage: eng/qa.sh shot <name>}" size
  size="$(cat "$QA/size")"
  ffmpeg -y -loglevel error -f x11grab -video_size "$size" -i "$display" -vframes 1 "$QA/shots/$name.png"
  echo "$QA/shots/$name.png"
}

command="${1:-}"
[ $# -gt 0 ] && shift
case "$command" in
  start) start "$@" ;;
  stop) stop; echo "stopped; shots in $QA/shots" ;;
  shot) alive; shot "$@" ;;
  key) alive; [ $# -gt 0 ] || die "usage: eng/qa.sh key <key>…"; xdotool key --delay 80 "$@"; settle ;;
  type) alive; xdotool type --delay 40 -- "${1:?usage: eng/qa.sh type <text>}"; settle ;;
  click)
    alive
    xdotool mousemove --sync "${1:?usage: eng/qa.sh click <x> <y> [right|double]}" "${2:?}"
    settle 0.2
    case "${3:-}" in
      right) xdotool click 3 ;;
      double) xdotool click --repeat 2 --delay 80 1 ;;
      "") xdotool click 1 ;;
      *) die "click takes right or double" ;;
    esac
    settle ;;
  hover) alive; xdotool mousemove --sync "${1:?usage: eng/qa.sh hover <x> <y>}" "${2:?}"; settle 1.5 ;;
  drag)
    alive
    xdotool mousemove --sync "${1:?usage: eng/qa.sh drag <x1> <y1> <x2> <y2>}" "${2:?}" mousedown 1
    settle 0.2
    xdotool mousemove --sync "$(((${1} + ${3:?}) / 2))" "$(((${2} + ${4:?}) / 2))"
    settle 0.1
    xdotool mousemove --sync "$3" "$4" mouseup 1
    settle ;;
  scroll)
    alive
    xdotool mousemove --sync "${1:?usage: eng/qa.sh scroll <x> <y> up|down [n]}" "${2:?}"
    case "${3:?}" in up) button=4 ;; down) button=5 ;; *) die "scroll takes up or down" ;; esac
    xdotool click --repeat "${4:-3}" --delay 50 "$button"
    settle ;;
  resize) alive; xdotool windowsize "$(window)" "${1:?usage: eng/qa.sh resize <w> <h>}" "${2:?}"; settle 1 ;;
  wait) sleep "${1:?usage: eng/qa.sh wait <seconds>}" ;;
  log)
    lines="${1:-40}"
    echo "== $QA/app.log"
    tail -n "$lines" "$QA/app.log" 2> /dev/null || true
    latest="$(find "$QA/ud/logs" -maxdepth 1 -name '*.log' -printf '%T@ %p\n' 2> /dev/null | sort -rn | head -1 | cut -d' ' -f2- || true)"
    [ -z "$latest" ] || { echo "== $latest"; tail -n "$lines" "$latest"; } ;;
  *) sed -n '2,/^set -euo/p' "$0" | sed '$d; s/^# \{0,1\}//'; [ -z "$command" ] || exit 2 ;;
esac
