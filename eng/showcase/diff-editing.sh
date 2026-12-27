# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Edit in the diff" feature of 1.3's showcase (website/Site/Showcase.cs): in a working tree's diff, a line of the file is
# written again with completion and another is added, the sides line up, and it's saved from the diff.
# eng/showcase/record.sh plays it, with 1.3.0's shell.
source "$root/eng/showcase/editor.sh"   # its HelloApp

prepare() {
  _hello_prepare
  local app="$WORK/src/HelloApp"
  cat > "$app/src/Hello/Program.cs" << 'EOF'
using Greetings;

string[] names = ["Ada", "Grace", "Linus"];

foreach (var name in names)
{
    Console.WriteLine(Greeter.Greet(name));
}

Console.WriteLine("Done.");
EOF
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qam "Greet everyone"
  cat > "$app/src/Greetings/Greeter.cs" << 'EOF'
namespace Greetings;

public static class Greeter
{
    public static string Greet(string name)
    {
        var part = "morning";
        return $"Good {part}, {name}!";
    }

    public static int Count(string name) => name.Length;
}
EOF
  OPEN=("$app/HelloApp.slnx" --open "$app/src/Greetings/Greeter.cs")
  SETTINGS='  "editor.codeLens": false,
  "editor.minimap.enabled": false'
  LOAD=35
}

setup() {
  click 973 589; sleep 0.5; click 973 589        # the Error List and Output close
  click 1257 83; sleep 0.8                       # and Solution Explorer: the diff has the window
  xdotool mousemove 500 420 click 3; sleep 1     # the editor's menu, Git, Compare with Unmodified
  click 545 680; sleep 1; xdotool mousemove 870 680; sleep 0.2; click 975 517; sleep 3
}

rest() { xdotool mousemove 900 560; }

story() {
  mark start
  sleep 1.2
  # The working tree's side is an editor: the line is written again, with completion.
  glide 900 560 1000 296; xdotool click 1; sleep 0.5
  xdotool key Home; xdotool key shift+End; sleep 0.6
  typed 95 'var part = DateTime.No'; sleep 1.5
  mark still
  xdotool key Tab; sleep 0.4
  typed 80 '.Hour < 12 ? "morning" : "day";'; sleep 0.4; xdotool key Escape
  glide 1000 296 900 560; sleep 1.6
  # A line more, and the sides line up again; then it's saved from the diff.
  xdotool key End Return; sleep 0.3
  typed 80 'name = name.Trim();'; sleep 0.4; xdotool key Escape; sleep 2
  xdotool key ctrl+s; sleep 2
  mark end
}
