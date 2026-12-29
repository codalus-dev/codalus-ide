# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Send to Agent" feature of 1.8's showcase (website/Site/Showcase.cs): an error of the Error List goes to the agent's
# CLI in AI Console, where its prompt is typed and waits for Enter, and the agent fixes it. The CLI is
# eng/showcase/agent-task-stand-in.py with the answers below: nothing reaches a model. eng/showcase/record.sh plays it.

source "$root/eng/showcase/agent-tasks.sh"   # its Store solution and its agent

prepare() {
  _agent_prepare
  cat > "$WORK/src/Store/src/Store/Receipt.cs" << 'EOF'
namespace Store;

/// <summary>A cart as text, for the customer.</summary>
public static class Receipt
{
    public static string Print(Cart cart) =>
        $"Total: {cart.Totl:0.00}";
}
EOF
  OPEN+=(--open "$WORK/src/Store/src/Store/Receipt.cs")
}

answers() {
  cat << 'EOF'
[
  { "when": "", "steps": [
    { "context": 5 },
    { "edit": "src/Store/Receipt.cs", "old": "cart.Totl", "new": "cart.Total" },
    { "say": "Cart's property is Total: Receipt compiles again." } ] }
]
EOF
}

setup() {
  xdotool key ctrl+shift+p; sleep 0.8; typed 15 "AI Console"; sleep 1.2; xdotool key Return; sleep 5
  xdotool mousemove --sync 500 574; xdotool mousedown 1; sleep 0.2; glide 500 574 500 400; xdotool mouseup 1; sleep 1
  xdotool key ctrl+shift+p; sleep 0.8; typed 15 "Error List"; sleep 1.2; xdotool key Return; sleep 3
}

story() {
  mark start
  sleep 1.2
  glide 700 330 300 493 14; xdotool click 1; sleep 0.5; xdotool click 3; sleep 0.9
  glide 300 493 376 612 8; sleep 0.4; xdotool click 1; sleep 1.2
  glide 376 612 700 640 8; sleep 1.8    # the prompt waits in the console
  xdotool key Return; sleep 4
  sleep 4
  mark still
  sleep 2.5
  mark end
}
