# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Stage or undo from the editor" feature of 1.2's showcase (website/Site/Showcase.cs): a click on a change's
# marker opens its diff between the lines, one change is undone there and the other staged.
# eng/showcase/record.sh plays it, with 1.2.0's shell.
source "$root/eng/showcase/agent-activity.sh"   # its Store solution

prepare() {
  _store_prepare
  local app="$WORK/src/Store"
  python3 - "$app/src/Store/Cart.cs" << 'EOF'
import sys
path = sys.argv[1]
text = open(path).read()
text = text.replace("int quantity = 1) =>", "int quantity = 2) =>")
text = text.replace("_lines.Sum(l => l.Price * l.Quantity);", "_lines.Sum(l => l.Price * l.Quantity);\n\n    public int Count => _lines.Sum(l => l.Quantity);\n\n    public bool IsEmpty => _lines.Count == 0;")
open(path, "w").write(text)
EOF
  OPEN=("$app/Store.slnx" --open "$app/src/Store/Cart.cs")
  SETTINGS='  "editor.codeLens": false'
  LOAD=35
}

setup() {
  click 973 589; sleep 0.5; click 973 589        # the Error List and Output close
  click 1257 83; sleep 0.8                       # and Solution Explorer: the diff has the window
}

rest() { xdotool mousemove 700 640; }

story() {
  mark start
  sleep 1.2
  # The first change's marker: its diff opens under it, and Undo Lines puts the line back.
  glide 700 640 64 262 24; sleep 0.4; xdotool click 1; sleep 2.2
  mark still
  glide 64 262 400 316; sleep 0.5; xdotool click 1; sleep 1.6
  # The second one's: Stage Lines.
  glide 400 316 64 350; sleep 0.4; xdotool click 1; sleep 2
  glide 64 350 298 438; sleep 0.5; xdotool click 1; sleep 1
  glide 298 438 700 640; sleep 2
  mark end
}
