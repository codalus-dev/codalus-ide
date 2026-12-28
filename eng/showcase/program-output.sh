# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Each program's output" feature of 1.2's showcase (website/Site/Showcase.cs): two programs started together, their
# lines in the Debug Console under their names, and one program's alone. eng/showcase/record.sh plays it, with 1.2.0's shell.
source "$root/eng/showcase/new-instance.sh"   # its Restaurant

prepare() {
  _kitchen_prepare
  _launch_profile "Dinner service"
  OPEN=("$WORK/src/Restaurant/Restaurant.slnx" --open "$WORK/src/Restaurant/Waiter/Program.cs")
  SETTINGS='  "debug.console": "internalConsole"'
  LOAD=35
}

setup() {
  click 483 47; sleep 1; click 493 125; sleep 1   # the launch profile that starts both
  xdotool key F5; sleep 14                        # built, and the Debug Console in place
  xdotool mousemove 500 572; sleep 0.2; xdotool mousedown 1; sleep 0.2
  glide 500 572 500 400 12; xdotool mouseup 1; sleep 0.8
  xdotool key shift+F5; sleep 3
}

rest() { xdotool mousemove 700 300; }

story() {
  mark start
  sleep 0.8
  xdotool key F5; sleep 8.5
  mark still
  # Only the waiter's lines, then everyone's again.
  glide 700 300 120 451 24; sleep 0.3; xdotool click 1; sleep 1
  glide 120 451 62 531 10; sleep 0.3; xdotool click 1; sleep 3
  glide 62 531 120 451 10; sleep 0.3; xdotool click 1; sleep 1
  glide 120 451 62 483 10; sleep 0.3; xdotool click 1; sleep 2.5
  mark end
}
