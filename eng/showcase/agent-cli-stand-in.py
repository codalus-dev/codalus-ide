#!/usr/bin/env python3
"""A stand-in for an agent's CLI, for eng/showcase/agent-activity.sh: a script with fixed steps that says it is one.

It reads the hook commands the IDE passes in the --settings file and runs them as the real CLI does, so what the IDE
shows (the marks, the lit lines, the plan, the status) is the IDE's own. Its edits of the story's Store solution and its
test run are real; nothing reaches a model.
"""
import json
import os
import subprocess
import sys
import time

BOLD, DIM, GREEN, YELLOW, PURPLE, RESET = "\033[1m", "\033[2m", "\033[32m", "\033[33m", "\033[35m", "\033[0m"
STEPS = ["Read Cart and its tests", "Add ApplyDiscount to Cart", "Test the discount", "Run the tests"]

CART_BEFORE = "    public decimal Total => _lines.Sum(l => l.Price * l.Quantity);\n"
CART_AFTER = """\
    /// <summary>Takes a percentage off the total, from 0 to 100.</summary>
    public void ApplyDiscount(decimal percent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        _discount = percent / 100;
    }

    public decimal Total => _lines.Sum(l => l.Price * l.Quantity) * (1 - _discount);

    private decimal _discount;
"""
TEST_BEFORE = "        Assert.Equal(18.00m, cart.Total);\n    }\n"
TEST_AFTER = TEST_BEFORE + """
    [Fact]
    public void A_discount_comes_off_the_total()
    {
        var cart = new Cart();
        cart.Add("Mug", 10.00m);
        cart.ApplyDiscount(20);

        Assert.Equal(8.00m, cart.Total);
    }
"""

args = sys.argv[1:]
if "--version" in args:
    print("2.1.0 (stand-in)")
    sys.exit()

hooks = {}
if "--settings" in args:
    with open(args[args.index("--settings") + 1], encoding="utf-8") as settings:
        hooks = json.load(settings)["hooks"]
cwd = os.getcwd()
cart = cwd + "/src/Store/Cart.cs"
tests = cwd + "/tests/Store.Tests/CartTests.cs"


def say(text):
    print(text, flush=True)


def fire(event, **details):
    """Runs the IDE's hooks for an event, its JSON on their input."""
    message = json.dumps({"hook_event_name": event, "session_id": "stand-in", "cwd": cwd, **details})
    for group in hooks.get(event, []):
        for hook in group["hooks"]:
            subprocess.run(hook["command"], shell=True, input=message, text=True, capture_output=True, check=False)


def tool(name, details, response=None, seconds=1.0, do=None):
    fire("PreToolUse", tool_name=name, tool_input=details)
    time.sleep(seconds)
    if do:
        do()
    fire("PostToolUse", tool_name=name, tool_input=details, tool_response=response or {})


def plan(done):
    states = ["completed" if i < done else "in_progress" if i == done else "pending" for i in range(len(STEPS))]
    tool("TodoWrite", {"todos": [{"content": s, "status": state} for s, state in zip(STEPS, states)]}, seconds=0)


def replace(path, old, new):
    with open(path, encoding="utf-8") as file:
        text = file.read()
    if old not in text:
        raise SystemExit(f"{path} isn't as the story made it")
    with open(path, "w", encoding="utf-8") as file:
        file.write(text.replace(old, new, 1))


def run_tests():
    run = subprocess.run(["dotnet", "test", "Store.slnx", "-v", "q", "--nologo"], capture_output=True, text=True, check=False)
    results = [line.strip() for line in run.stdout.splitlines() if "assed!" in line or "ailed" in line]
    say("  " + (results[-1][:90] if results else run.stdout[-200:]))


say(f"{PURPLE}{BOLD}claude{RESET} {DIM}(stand-in script, no model){RESET}")
while True:
    try:
        prompt = input("> ")
    except EOFError:
        break
    if not prompt.strip():
        continue
    fire("UserPromptSubmit", prompt=prompt)
    time.sleep(0.6)
    plan(0)
    say(f"{GREEN}●{RESET} Read  src/Store/Cart.cs")
    tool("Read", {"file_path": cart}, seconds=1.6)
    say(f"{GREEN}●{RESET} Read  tests/Store.Tests/CartTests.cs")
    tool("Read", {"file_path": tests}, seconds=1.6)
    plan(1)
    time.sleep(0.6)
    say(f"{GREEN}●{RESET} Edit  src/Store/Cart.cs")
    tool("Edit", {"file_path": cart}, {"structuredPatch": [{"newStart": 11}]}, 1.2, lambda: replace(cart, CART_BEFORE, CART_AFTER))
    time.sleep(3)
    plan(2)
    say(f"{GREEN}●{RESET} Edit  tests/Store.Tests/CartTests.cs")
    tool("Edit", {"file_path": tests}, {"structuredPatch": [{"newStart": 14}]}, 1.0, lambda: replace(tests, TEST_BEFORE, TEST_AFTER))
    time.sleep(3)
    plan(3)
    say(f"{YELLOW}●{RESET} Run   dotnet test Store.slnx   {YELLOW}Allow? Enter = yes{RESET}")
    fire("Notification", notification_type="permission_prompt", message="Needs your permission to run dotnet test")
    input()
    tool("Bash", {"command": "dotnet test Store.slnx"}, seconds=0.2, do=run_tests)
    plan(4)
    say("Cart has ApplyDiscount, with a test.")
    fire("Stop")
