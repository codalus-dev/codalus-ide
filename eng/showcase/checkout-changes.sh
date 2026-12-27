# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Checkout with changes" feature of 1.2's showcase (website/Site/Showcase.cs): a branch is checked out with an
# edit that isn't committed, and the edit comes along. eng/showcase/record.sh plays it, with 1.2.0's shell.
source "$root/eng/showcase/editor.sh"   # its HelloApp

prepare() {
  _hello_prepare
  local app="$WORK/src/HelloApp"
  git -C "$app" switch -q -c feature/farewell
  cat > "$app/src/Greetings/Farewell.cs" << 'EOF'
namespace Greetings;

public static class Farewell
{
    public static string Say(string name) => $"Goodbye, {name}!";
}
EOF
  git -C "$app" add .
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qm "Say goodbye"
  git -C "$app" switch -q main
  git -C "$app" branch feature/languages
  sed -i 's/Hello, {name}!/Good morning, {name}!/' "$app/src/Greetings/Greeter.cs"
  OPEN=("$app/HelloApp.slnx" --open "$app/src/Greetings/Greeter.cs")
  SETTINGS='  "editor.codeLens": false'
  LOAD=35
}

setup() {
  click 973 589; sleep 0.5; click 973 589        # the Error List and Output close
  click 1024 194; sleep 0.8                      # Solution Explorer: the Greetings project's files
}

rest() { xdotool mousemove 700 640; }

story() {
  mark start
  sleep 1.2
  # The branch in the status bar, then the branch to check out.
  glide 700 640 1215 789 24; sleep 0.3; xdotool click 1; sleep 1.2
  glide 1215 789 384 149 24; sleep 0.3; xdotool click 1; sleep 2
  # What to do with the edit that isn't committed: it comes along.
  glide 384 149 321 422 12; sleep 1.2
  mark still
  glide 321 422 811 554 18; sleep 0.6; xdotool click 1; sleep 1.5
  glide 811 554 700 640; sleep 3
  mark end
}
