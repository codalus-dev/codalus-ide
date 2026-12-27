# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Agent rules" feature of 1.6's showcase (website/Site/Showcase.cs): Generate Agent Rules writes an AGENTS.md from
# the solution, a link to a file that doesn't exist is typed into it, and the Error List says so once it's saved.
# eng/showcase/record.sh plays it.

source "$root/eng/showcase/agent-activity.sh"   # its Store solution

prepare() {
  _store_prepare
  OPEN=("$WORK/src/Store/Store.slnx")
  LOAD=35
}

setup() { :; }

rest() { xdotool mousemove 700 420; }

story() {
  mark start
  sleep 1
  glide 700 420 629 16; xdotool click 1; sleep 0.8
  glide 629 16 640 128 12; xdotool click 1; sleep 0.8
  glide 640 128 800 128 8; glide 800 128 1080 236 14; sleep 0.3; xdotool click 1; sleep 2.5
  glide 1080 236 700 420; sleep 0.8
  xdotool key ctrl+End; sleep 0.4
  typed 45 '- Follow [the coding rules](docs/coding-rules.md).'; sleep 0.6
  xdotool key ctrl+s; sleep 2
  glide 700 420 1012 242; xdotool click 1; sleep 1.2
  mark still
  glide 1012 242 700 420; sleep 1.5
  mark end
}
