# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "F# from a fresh clone" feature of 1.6's showcase (website/Site/Showcase.cs): a solution that was never built opens
# with its Expecto tests listed, the C# project its F# needs is built in the background, and the tests run and pass. The
# F# language service is installed first (setup), so the video doesn't wait for its download.
# eng/showcase/record.sh plays it.

prepare() {
  local app="$WORK/src/FSharp"
  cp -r "$root/samples/FSharp" "$app"
  cp "$root"/samples/Directory.*.props "$WORK/src/"
  printf 'bin/\nobj/\n.codalus/\n' > "$app/.gitignore"
  _unbuilt
  git -C "$app" init -q -b main
  git -C "$app" add .
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qm "F# and C#"
  OPEN=("$app/FSharp.slnx" --open "$app/FsConsole/Program.fs")
  SETTINGS='  "fsharp.languageService": "install"'
  LOAD=60
}

# As cloned: nothing built, nothing kept from a session.
_unbuilt() { find "$WORK/src/FSharp" \( -name bin -o -name obj -o -name .codalus \) -prune -exec rm -rf {} +; }

rest() { xdotool mousemove 620 330; }

setup() {
  xdotool key ctrl+F4; sleep 0.5
  xdotool key ctrl+e t; sleep 3                  # the Test Explorer, open the next time too
  shot setup-1
  quit
  _unbuilt
  OPEN=("$WORK/src/FSharp/FSharp.slnx")
  launch
  until_pixel 60 200 796 'b > 150 && r < 60'     # the status bar: the window is there
}

story() {
  mark start
  sleep 5
  # The tests, listed before any build, and one of them.
  glide 620 330 46 234; xdotool click 1; sleep 1
  glide 46 234 170 258 8; xdotool click --repeat 2 --delay 80 1; sleep 3.5
  mark still
  # An F# file that uses the C# project, which is built in the background.
  glide 170 258 1086 218 25; xdotool click 1; sleep 0.8
  glide 1086 218 1175 266 8; xdotool click --repeat 2 --delay 80 1; sleep 0.5
  glide 1175 266 700 420; sleep 4.5
  pace 0; sleep 10; pace 1
  sleep 1
  # Run All: the tests' build is sped up.
  glide 700 420 24 111 22; sleep 0.3; xdotool click 1; sleep 0.8
  pace 3; sleep 6; pace 1
  sleep 6
  mark end
}
