# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Agent History" feature of 1.8's showcase (website/Site/Showcase.cs): blame marks the lines that an agent wrote
# before the video, and a click on its icon opens the prompt that wrote them, with its steps and its commit. The CLI is
# eng/showcase/agent-task-stand-in.py with the answers of the Agents story: nothing reaches a model.
# eng/showcase/record.sh plays it.

source "$root/eng/showcase/agent-tasks.sh"   # its Store solution, its agent and what the agent does

prepare() {
  _agent_prepare
  OPEN+=(--open "$WORK/src/Store/src/Store/Cart.cs")
}

setup() {
  local app="$WORK/src/Store"
  xdotool key ctrl+shift+p; sleep 0.8; typed 15 "AI Console"; sleep 1.2; xdotool key Return; sleep 5
  typed 15 "Add a percentage discount to Cart, with a test: the sale starts on Friday"; xdotool key Return; sleep 14
  click 781 141; sleep 1                         # Keep All: the review bar goes
  git -C "$app" -c user.name=Ada -c user.email=ada@example.com commit -qam "Discounts for the Friday sale"; sleep 6
  xdotool key ctrl+shift+p; sleep 0.8; typed 15 "Close the AI Console"; sleep 1.2; xdotool key Return; sleep 1
  for _ in 1 2 3; do click 973 589; sleep 0.8; done   # the tool windows under the editor close
  click 700 300
}

story() {
  mark start
  sleep 1.5
  xdotool key ctrl+alt+shift+b; sleep 1.8
  glide 700 330 20 354 18; sleep 2
  xdotool click 1; sleep 3
  mark still
  sleep 2.5
  glide 20 354 466 685 16; sleep 0.3; xdotool click --repeat 2 --delay 80 1; sleep 3   # what that prompt changed
  mark end
}
