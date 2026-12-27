# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The ".NET SDK manager" feature of 1.1's showcase (website/Site/Showcase.cs): the .NET SDKs on this machine, an update
# with the command it runs, and what a removal deletes. eng/showcase/record.sh plays it, with 1.1.0's shell.

prepare() {
  LOAD=20
}

setup() {
  click 507 16; sleep 1; click 552 245; sleep 8   # Tools, .NET SDKs, and Microsoft's release information
  click 1063 717; sleep 1.5                       # the start window: Continue without code
  click 973 589; sleep 0.5; click 973 589; sleep 0.5; click 1257 83   # the other windows close
  sleep 1
}

rest() { xdotool mousemove 330 560; }

story() {
  mark start
  sleep 1.5
  # An SDK with a security update, and the command the update runs.
  glide 330 560 200 225 24; sleep 0.3; xdotool click 1; sleep 1.2
  glide 200 225 790 450; sleep 1.5
  mark still
  # What a removal deletes.
  glide 790 450 790 507 8; sleep 0.3; xdotool click 1; sleep 2.5
  # Everything that has an update.
  glide 790 507 155 119; sleep 0.3; xdotool click 1; sleep 3
  mark end
}
