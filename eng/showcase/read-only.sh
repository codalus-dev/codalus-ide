# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Read-only files" feature of 1.3's showcase (website/Site/Showcase.cs): typing in a read-only file shows the bar
# above the editor, saving asks, and Make Writable ends both. eng/showcase/record.sh plays it, with 1.3.0's shell.
source "$root/eng/showcase/editor.sh"   # its HelloApp

prepare() {
  _hello_prepare
  local app="$WORK/src/HelloApp"
  chmod a-w "$app/src/Greetings/Greeter.cs"
  OPEN=("$app/HelloApp.slnx" --open "$app/src/Greetings/Greeter.cs")
  SETTINGS='  "editor.codeLens": false'
  LOAD=35
  CROP="1000:624:0:0"
}

setup() {
  click 973 589; sleep 0.5; click 973 589        # the Error List and Output close
}

rest() { xdotool mousemove 700 640; }

story() {
  mark start
  sleep 1
  # An edit: the file is read-only, and the bar says so.
  glide 700 640 620 208; xdotool click 1; sleep 0.4
  xdotool key End; sleep 0.3
  xdotool key Left Left Left; sleep 0.3
  typed 110 ', welcome'; sleep 0.3; xdotool key Escape
  glide 620 208 700 640; sleep 1.8
  # Saving asks.
  xdotool key ctrl+s; sleep 2.2
  mark still
  glide 700 640 838 475; sleep 0.3; xdotool click 1; sleep 0.8
  # Made writable, it's saved.
  glide 838 475 938 114; sleep 0.4; xdotool click 1; sleep 1
  glide 938 114 700 640; sleep 0.4
  xdotool key ctrl+s; sleep 2
  mark end
}
