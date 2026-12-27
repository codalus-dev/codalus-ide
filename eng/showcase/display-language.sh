# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Code messages in your language" feature of 1.3's showcase (website/Site/Showcase.cs): with the IDE in
# French, a compiler error in the Error List and in Quick Info. eng/showcase/record.sh plays it, with 1.3.0's shell.
source "$root/eng/showcase/editor.sh"   # its HelloApp

prepare() {
  _hello_prepare
  OPEN=(--locale fr "$WORK/src/HelloApp/HelloApp.slnx" --open "$WORK/src/HelloApp/src/Hello/Program.cs")
  LOAD=35
}

rest() { xdotool mousemove 640 480; }

story() {
  mark start
  sleep 1
  glide 640 480 500 218; xdotool click 1; sleep 0.4
  glide 500 218 640 480
  typed 70 'string message = Greeter.Count(name)'; sleep 0.3; xdotool key Escape; typed 70 ';'; sleep 2.5
  # The compiler's message, in French.
  glide 640 480 330 219; sleep 3
  mark still
  glide 330 219 640 480; sleep 1.2
  mark end
}
