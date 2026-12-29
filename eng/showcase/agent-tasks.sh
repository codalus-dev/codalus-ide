# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Agents, side by side" feature of 1.8's showcase (website/Site/Showcase.cs): two tasks given one after the other,
# the first ready while the second still works, its diff, and its merge. The CLI is eng/showcase/agent-task-stand-in.py
# with the answers below: nothing reaches a model, but its edits, the worktrees and the merge are real.
# eng/showcase/record.sh plays it.

source "$root/eng/showcase/agent-activity.sh"   # its Store solution

prepare() {
  _agent_prepare
}

# The Store solution, and the stand-in as Claude's CLI with the story's answers.
_agent_prepare() {
  _store_prepare
  mkdir -p "$WORK/bin"
  install -m 755 "$root/eng/showcase/agent-task-stand-in.py" "$WORK/bin/claude"
  export PATH="$WORK/bin:$PATH" SHOWCASE_AGENT="$WORK/agent.json"
  answers > "$SHOWCASE_AGENT"
  dotnet build "$WORK/src/Store/Store.slnx" -v q --nologo > "$WORK/build.log"
  OPEN=("$WORK/src/Store/Store.slnx")
  SETTINGS='  "ai.enabled": true,
  "ai.agents": { "claude": { "command": "npx", "args": ["-y", "@agentclientprotocol/claude-agent-acp@0.94.0"], "template": "claude@0.94.0" } }'
  LOAD=35
}
# What the stand-in CLI does for each task (eng/showcase/agent-task-stand-in.py).
answers() {
  cat << 'EOF'
[
  { "when": "discount", "steps": [
    { "read": "src/Store/Cart.cs" }, { "wait": 6 },
    { "edit": "src/Store/Cart.cs", "old": "    public decimal Total => _lines.Sum(l => l.Price * l.Quantity);\n",
      "new": "    /// <summary>A percentage off the total, from 0 to 100.</summary>\n    public decimal Discount { get; set; }\n\n    public decimal Total => _lines.Sum(l => l.Price * l.Quantity) * (1 - Discount / 100);\n" },
    { "edit": "tests/Store.Tests/CartTests.cs", "old": "        Assert.Equal(18.00m, cart.Total);\n    }\n",
      "new": "        Assert.Equal(18.00m, cart.Total);\n    }\n\n    [Fact]\n    public void A_discount_comes_off_the_total()\n    {\n        var cart = new Cart { Discount = 20 };\n        cart.Add(\"Mug\", 10.00m);\n\n        Assert.Equal(8.00m, cart.Total);\n    }\n" },
    { "say": "Cart has a Discount, with a test." } ] },
  { "when": "receipt", "steps": [
    { "read": "src/Store/Cart.cs" }, { "wait": 3 },
    { "write": "src/Store/Receipt.cs", "text": "namespace Store;\n\n/// <summary>A cart as text, a line for each product.</summary>\npublic static class Receipt\n{\n    public static string Print(Cart cart) => $\"Total: {cart.Total:0.00}\";\n}\n" },
    { "wait": 25 }, { "say": "Receipt prints a cart." } ] }
]
EOF
}

rest() { xdotool mousemove 700 330; }

setup() {
  xdotool key ctrl+shift+p; sleep 0.8; typed 15 "View: Agents"; sleep 1.2; xdotool key Return; sleep 3
  xdotool mousemove --sync 500 574; xdotool mousedown 1; sleep 0.2; glide 500 574 500 400; xdotool mouseup 1; sleep 1
}

# task <text>: New Task, its prompt, and Ctrl+Enter starts it.
task() {
  glide 700 330 52 444 12; sleep 0.3; xdotool click 1; sleep 0.9
  rest; typed 40 "$1"; sleep 0.6; xdotool key ctrl+Return; sleep 1.6
}

story() {
  mark start
  sleep 0.8
  task "Add a percentage discount to Cart, with a test"
  task "Print a cart as a receipt"
  sleep 5.5                             # the discount is ready, the receipt still in the works
  glide 700 330 1225 736 16; sleep 0.4; xdotool click 1; sleep 1.6     # Show, in the notification
  glide 1225 736 775 512 16; sleep 0.3; xdotool click --repeat 2 --delay 80 1; sleep 2.5
  glide 775 512 640 380 8; sleep 0.8
  mark still
  sleep 1.8
  glide 640 380 176 444 14; sleep 0.3; xdotool click 1; sleep 1.6
  glide 176 444 257 726 14; sleep 0.3; xdotool click 1; rest; sleep 3
  mark end
}
