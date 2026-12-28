# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "AI Requests" feature of 1.8's showcase (website/Site/Showcase.cs): Review Changes with AI runs while AI Requests
# shows its whole prompt, then the reply as it streams in. The model is eng/showcase/model-stand-in.py with ai-review.sh's
# answers: nothing reaches a model. eng/showcase/record.sh plays it.

source "$root/eng/showcase/ai-review.sh"   # its Store solution, its change and its answers
port=5321

rest() { xdotool mousemove 940 300; }

setup() {
  for _ in 1 2 3; do click 973 589; sleep 1; done   # the Error List and Output close
  xdotool key ctrl+shift+p; sleep 0.8; typed 15 "View: Git Changes"; sleep 1.2; xdotool key Return; sleep 3
  xdotool key ctrl+shift+p; sleep 0.8; typed 15 "AI Requests"; sleep 1.2; xdotool key Return; sleep 2
  glide 500 583 500 583 1; xdotool mousedown 1; sleep 0.3; glide 500 583 500 300 20; sleep 0.3; xdotool mouseup 1; sleep 1   # taller
  shot setup-1
}

story() {
  mark start
  sleep 1
  # The review button beside Generate Commit Message: its request is there at once, with the prompt.
  glide 940 300 1197 252 14; sleep 0.3; xdotool click 1; sleep 0.4
  glide 1197 252 390 377 14; sleep 0.9
  # The reply, as it streams in.
  xdotool click 1; sleep 0.5
  glide 390 377 640 560 10; sleep 5
  # The whole prompt: the instructions, the repository's rules and the change.
  glide 640 560 330 377 12; sleep 0.3; xdotool click 1; sleep 1.4
  glide 330 377 640 560 10
  for _ in $(seq 7); do xdotool click 5; sleep 0.4; done
  sleep 0.8
  mark still
  sleep 2.2
  mark end
}
