# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Launch profiles" feature of 1.1's showcase (website/Site/Showcase.cs): two projects that start together under a
# name, shared with the team, and picked in the toolbar. eng/showcase/record.sh plays it, with 1.1.0's shell.
source "$root/eng/showcase/new-instance.sh"   # its Restaurant

setup() {
  click 973 589; sleep 0.5; click 973 589; sleep 0.5     # the Error List and Output close
  click 340 16; sleep 1; click 440 595; sleep 1          # Debug, Startup and Launch
  click 805 624; sleep 2                                 # Configure Startup Projects
}

rest() { xdotool mousemove 480 580; }

story() {
  mark start
  sleep 0.8
  glide 480 580 31 257 20; sleep 0.2; xdotool click 1; sleep 0.6
  glide 31 257 394 289 14; sleep 0.2; xdotool click 1; sleep 0.9
  # Its name, and the waiter in it.
  glide 394 289 640 289 10; sleep 0.2; xdotool click --repeat 3 --delay 60 1; sleep 0.3
  typed 45 "Dinner service"; sleep 0.5
  glide 640 289 567 406 10; sleep 0.2; xdotool click 1; sleep 0.7
  glide 567 406 522 462 8; sleep 0.2; xdotool click 1; sleep 0.6
  # Shared: saved beside the solution.
  glide 522 462 748 289 12; sleep 0.2; xdotool click 1; sleep 0.5
  glide 748 289 53 743 20; sleep 0.2; xdotool click 1; sleep 1.2
  glide 53 743 483 47 20; sleep 0.3; xdotool click 1; sleep 1
  mark still
  sleep 2.5
  mark end
}
