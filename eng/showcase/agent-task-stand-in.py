#!/usr/bin/env python3
"""A stand-in for an agent's CLI, for the stories that give agents tasks (agent-tasks.sh, hand-to-agent.sh,
send-to-agent.sh, agent-history.sh): a script with fixed steps that says it is one.

SHOWCASE_AGENT names a JSON file, a list of {"when": text in the prompt, "steps": [...]}. A step is {"say": text},
{"wait": seconds}, {"read": file}, {"edit": file, "old": text, "new": text}, {"write": file, "text": text} or {"context": lines}. It
runs the hooks that the IDE passes in the --settings file, as the real CLI does, and its edits are real; "context" reads
the prompt's reference (ctx-1) with the IDE's tool get_context, from the server in the --mcp-config file, and shows the
first lines of its answer. Nothing reaches a model.
"""
import json
import os
import re
import subprocess
import sys
import time

BOLD, DIM, GREEN, PURPLE, RESET = "\033[1m", "\033[2m", "\033[32m", "\033[35m", "\033[0m"

args = sys.argv[1:]
if "--version" in args:
    print("2.1.0 (stand-in)")
    sys.exit()

hooks, server, prompt, session = {}, None, None, "stand-in"
while args:
    arg = args.pop(0)
    if arg == "--settings":
        with open(args.pop(0), encoding="utf-8") as settings:
            hooks = json.load(settings).get("hooks", {})
    elif arg == "--mcp-config":
        with open(args.pop(0), encoding="utf-8") as servers:
            server = json.load(servers)["mcpServers"]["codalus"]
    elif arg in ("--session-id", "--resume"):
        session = args.pop(0)
    elif arg.startswith("--"):
        if args and not args[0].startswith("--"):
            args.pop(0)
    else:
        prompt = arg
with open(os.environ["SHOWCASE_AGENT"], encoding="utf-8") as script:
    SCRIPT = json.load(script)
cwd = os.getcwd()


def say(text):
    print(text, flush=True)


def fire(event, **details):
    """Runs the IDE's hooks for an event, its JSON on their input."""
    message = json.dumps({"hook_event_name": event, "session_id": session, "cwd": cwd, **details})
    for group in hooks.get(event, []):
        for hook in group["hooks"]:
            subprocess.run(hook["command"], shell=True, input=message, text=True, capture_output=True, check=False)


def tool(name, shown, details, do=lambda: None, response=None):
    say(f"{GREEN}●{RESET} {name}  {shown}")
    fire("PreToolUse", tool_name=name, tool_input=details)
    time.sleep(0.9)
    do()
    fire("PostToolUse", tool_name=name, tool_input=details, tool_response=response or {})
    time.sleep(0.5)


def write(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as file:
        file.write(text)


def edit(name, old, new):
    path = os.path.join(cwd, name)
    with open(path, encoding="utf-8") as file:
        text = file.read()
    if old not in text:
        raise SystemExit(f"{name} isn't as the story made it")
    line = text[: text.index(old)].count("\n") + 1
    details = {"file_path": path, "old_string": old, "new_string": new}
    tool("Edit", name, details, lambda: write(path, text.replace(old, new, 1)), {"structuredPatch": [{"newStart": line}]})


def context(text, lines):
    """Reads what the prompt's reference stands for, as an agent does: over MCP, with the IDE's get_context."""
    reference = re.search(r"ctx-\d+", text).group()
    calls = [
        {"id": 1, "method": "initialize", "params": {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "stand-in", "version": "1"}}},
        {"method": "notifications/initialized"},
        {"id": 2, "method": "tools/call", "params": {"name": "get_context", "arguments": {"id": reference}}},
    ]
    say(f"{GREEN}●{RESET} codalus  get_context (id: {reference})")
    with subprocess.Popen([server["command"], *server["args"]], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as ide:
        for call in calls:
            ide.stdin.write(json.dumps({"jsonrpc": "2.0", **call}) + "\n")
            ide.stdin.flush()
        for line in ide.stdout:
            answer = json.loads(line)
            if answer.get("id") == 2:
                shown = answer["result"]["content"][0]["text"].splitlines() if "result" in answer else [str(answer["error"])]
                break
        ide.stdin.close()
    for line in [line for line in shown if line.strip()][:lines]:
        say(f"  {DIM}{line[:92]}{RESET}")
    time.sleep(0.8)


def play(text):
    fire("UserPromptSubmit", prompt=text)
    time.sleep(0.6)
    for turn in SCRIPT:
        if turn["when"] not in text:
            continue
        for step in turn["steps"]:
            if "say" in step:
                say(step["say"])
            elif "wait" in step:
                time.sleep(step["wait"])
            elif "read" in step:
                tool("Read", step["read"], {"file_path": os.path.join(cwd, step["read"])})
            elif "edit" in step:
                edit(step["edit"], step["old"], step["new"])
            elif "write" in step:
                path = os.path.join(cwd, step["write"])
                tool("Write", step["write"], {"file_path": path, "content": step["text"]}, lambda p=path, s=step: write(p, s["text"]))
            elif "context" in step:
                context(text, step["context"])
        break
    else:
        say("I can't help with that one.")
    fire("Stop")


say(f"{PURPLE}{BOLD}claude{RESET} {DIM}(stand-in script, no model){RESET}")
if prompt:
    say(f"{BOLD}> {prompt.splitlines()[0]}{RESET}")
    play(prompt)
while True:
    try:
        text = input("> ")
    except EOFError:
        break
    if text.strip():
        play(text)
