# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Hand to Agent" feature of 1.8's showcase (website/Site/Showcase.cs): two TODO comments of the Task List become two
# tasks of the Agents window, their prompts read first. The CLI is eng/showcase/agent-task-stand-in.py with the answers
# below: nothing reaches a model. eng/showcase/record.sh plays it.

source "$root/eng/showcase/agent-tasks.sh"   # its Store solution and its agent

prepare() {
  _agent_prepare
  local app="$WORK/src/Store"
  python3 -I - "$app/src/Store/Cart.cs" << 'EOF'
import sys
path = sys.argv[1]
text = open(path, encoding="utf-8").read()
text = text.replace("    public void Add(", "    // TODO: refuse a quantity below 1\n    public void Add(")
text = text.replace("    public decimal Total", "    // TODO: round to cents\n    public decimal Total")
open(path, "w", encoding="utf-8").write(text)
EOF
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qam "Notes for later"
}

answers() {
  cat << 'EOF'
[
  { "when": "quantity below 1", "steps": [
    { "read": "src/Store/Cart.cs" }, { "wait": 2 },
    { "edit": "src/Store/Cart.cs", "old": "    // TODO: refuse a quantity below 1\n    public void Add(string product, decimal price, int quantity = 1) =>\n        _lines.Add(new CartLine(product, price, quantity));\n",
      "new": "    public void Add(string product, decimal price, int quantity = 1)\n    {\n        ArgumentOutOfRangeException.ThrowIfLessThan(quantity, 1);\n        _lines.Add(new CartLine(product, price, quantity));\n    }\n" },
    { "say": "Add refuses a quantity below 1." } ] },
  { "when": "round to cents", "steps": [
    { "read": "src/Store/Cart.cs" }, { "wait": 1 },
    { "edit": "src/Store/Cart.cs", "old": "    // TODO: round to cents\n    public decimal Total => _lines.Sum(l => l.Price * l.Quantity);\n",
      "new": "    public decimal Total => decimal.Round(_lines.Sum(l => l.Price * l.Quantity), 2);\n" },
    { "say": "Total is rounded to cents." } ] }
]
EOF
}

setup() {
  xdotool key ctrl+shift+p; sleep 0.8; typed 15 "View: Task List"; sleep 1.2; xdotool key Return; sleep 4
  xdotool mousemove --sync 500 574; xdotool mousedown 1; sleep 0.2; glide 500 574 500 400; xdotool mouseup 1; sleep 1
  xdotool mousemove 300 494; xdotool click --repeat 2 --delay 80 1; sleep 4   # Cart.cs opens
}

story() {
  mark start
  sleep 1.2
  glide 700 330 200 494 14; xdotool click 1; sleep 0.5
  glide 200 494 200 512 4; xdotool keydown shift click 1 keyup shift; sleep 0.8
  xdotool click 3; sleep 1; glide 200 512 280 560 8; sleep 0.4; xdotool click 1; sleep 2.5
  sleep 1; mark still; sleep 1
  glide 280 560 296 502 8; xdotool click 1; sleep 2                    # the second prompt
  glide 296 502 681 721 12; sleep 0.3; xdotool click 1; sleep 3
  sleep 5
  sleep 2
  mark end
}
