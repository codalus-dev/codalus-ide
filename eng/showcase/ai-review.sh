# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Review Changes with AI" feature of 1.7's showcase (website/Site/Showcase.cs): two changed files are reviewed from
# Git Changes, a comment is opened in its diff, and Fix with AI fixes it. The model is eng/showcase/model-stand-in.py
# with the answers below: nothing reaches a model. eng/showcase/record.sh plays it.

source "$root/eng/showcase/agent-activity.sh"   # its Store solution
port=5318

prepare() {
  local app="$WORK/src/Store"
  _store_prepare
  cat > "$app/AGENTS.md" << 'EOF'
# Store

- Public methods check their arguments.
- Money is `decimal`.
EOF
  _cart | sed '/_discount;/d; /Takes a percentage/,/ApplyDiscount/d; s/ \* (1 - _discount)//' | cat -s > "$app/src/Store/Cart.cs"
  git -C "$app" add .
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qm "Rules for agents, and IsEmpty"
  # What's about to be committed: a discount that isn't checked, and a file that's never closed.
  _cart > "$app/src/Store/Cart.cs"
  cat > "$app/src/Store/Receipt.cs" << 'EOF'
namespace Store;

/// <summary>What the customer takes home.</summary>
public static class Receipt
{
    public static void Save(Cart cart, string path)
    {
        var file = File.CreateText(path);
        file.WriteLine($"Total: {cart.Total:0.00}");
    }
}
EOF
  OPEN=("$app/Store.slnx")
  SETTINGS="  \"ai.enabled\": true,
  \"ai.provider\": \"openai\",
  \"ai.openai.endpoint\": \"http://127.0.0.1:$port/v1\",
  \"ai.model\": \"local-model\",
  \"git.diff.layout\": \"inline\",
  \"editor.minimap.enabled\": false"
  LOAD=35
  answers > "$WORK/answers.json"
  python3 -I "$root/eng/showcase/model-stand-in.py" "$port" "$WORK/answers.json" > "$WORK/model.log" 2>&1 &
  MODEL_PID=$!
}

teardown() { kill "$MODEL_PID" 2> /dev/null; }

# Cart.cs with a discount.
_cart() {
  cat << 'EOF'
namespace Store;

/// <summary>What a customer is about to buy.</summary>
public sealed class Cart
{
    private readonly List<CartLine> _lines = [];
    private decimal _discount;

    public void Add(string product, decimal price, int quantity = 1) =>
        _lines.Add(new CartLine(product, price, quantity));

    /// <summary>Takes a percentage off the total.</summary>
    public void ApplyDiscount(decimal percent) => _discount = percent / 100;

    public decimal Total => _lines.Sum(l => l.Total) * (1 - _discount);

    public bool IsEmpty => _lines.Count == 0;
}

public sealed record CartLine(string Product, decimal Price, int Quantity)
{
    public decimal Total => Price * Quantity;
}

/// <summary>What the cart is paid with.</summary>
public enum Payment
{
    Card,
    Invoice,
}
EOF
}

# The stand-in model's answers (eng/showcase/model-stand-in.py): the review, and the fix, which is what Fix with AI asks
# for: the lines it sent, from 12 above the comment's to 12 below it, corrected.
answers() {
  python3 -I - "$WORK/src/Store/src/Store/Cart.cs" << 'EOF'
import json, sys
with open(sys.argv[1], encoding="utf-8") as cart:
    lines = cart.read().split("\n")[:25]
lines[12:13] = """\
    public void ApplyDiscount(decimal percent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        _discount = percent / 100;
    }""".split("\n")
review = [
    {"path": "src/Store/Cart.cs", "line": 13, "severity": "high",
     "comment": "A discount over 100 makes the total negative, and AGENTS.md asks public methods to check their arguments. Refuse a percentage that isn't from 0 to 100."},
    {"path": "src/Store/Receipt.cs", "line": 8, "severity": "high",
     "comment": "The file is never closed, so the receipt can stay empty on disk. Declare it with using."},
    {"path": "src/Store/Cart.cs", "line": 15, "severity": "low",
     "comment": "No test covers a total with a discount. CartTests has the one without."},
]
print(json.dumps([
    {"when": "Review this change", "say": json.dumps(review)},
    {"when": "at line 13", "say": "```csharp\n" + "\n".join(lines) + "\n```"},
]))
EOF
}

rest() { xdotool mousemove 940 640; }

setup() {
  for _ in 1 2 3; do click 973 589; sleep 1; done   # the Error List and Output close
  xdotool key ctrl+shift+p; sleep 0.8; typed 15 "View: Git Changes"; sleep 1.2; xdotool key Return; sleep 3
  shot setup-1
}

story() {
  mark start
  sleep 1
  # The review button beside Generate Commit Message.
  glide 940 640 1197 252 22; sleep 0.3; xdotool click 1; sleep 0.5
  pace 2; sleep 4.5; pace 1
  glide 1197 252 700 182 18; sleep 2.2
  # A comment opens its diff, and says all of it.
  xdotool click --repeat 2 --delay 80 1; sleep 2.5
  glide 700 182 400 455 14; sleep 0.8; xdotool click 1; sleep 1
  mark still
  sleep 2.2
  # Fix with AI, previewed and applied.
  glide 400 455 441 534 6; sleep 0.3; xdotool click 1; sleep 0.8
  pace 3; sleep 7; pace 1
  sleep 2.6
  glide 441 534 970 660 14; sleep 0.3; xdotool click 1; sleep 0.5
  glide 970 660 940 640 4; sleep 1
  xdotool key ctrl+s; sleep 2
  mark end
}
