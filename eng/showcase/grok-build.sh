# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Grok Build" feature of 1.7's showcase (website/Site/Showcase.cs): AI Chat's Grok Build button, the dialog
# that says what will run and tests it, then a question that it answers after reading a file. Grok Build is the real one, from npm,
# with a configuration of its own whose model is eng/showcase/model-stand-in.py with the answers below: nobody signs in,
# and nothing reaches a model. eng/showcase/record.sh plays it.

source "$root/eng/showcase/ai-agent.sh"   # its solution and AI Chat's layout
port=5319

prepare() {
  _greet_prepare
  OPEN=("$WORK/src/HelloApp/HelloApp.slnx" --open "$WORK/src/HelloApp/src/Greetings/Greeter.cs")
  mkdir -p "$WORK/grok"
  cat > "$WORK/grok/config.toml" << EOF
[models]
default = "grok-build"

[model.grok-build]
name = "Grok Build"
base_url = "http://127.0.0.1:$port/v1"
api_key = "made-up"
context_window = 256000
EOF
  export GROK_HOME="$WORK/grok" GROK_XAI_API_BASE_URL="http://127.0.0.1:$port/v1" GROK_TELEMETRY_ENABLED=0 GROK_DISABLE_AUTOUPDATER=1
  # Installed before the recording, in the version the IDE runs: npx has it, and AI Console finds its CLI.
  local package
  package="$(grep -o '@xai-official/grok@[0-9.]*' "$root/docs/user-guide/ai.md" | head -1)"
  (cd "$WORK" && npx -y "$package" --version && npm install --silent --prefix "$WORK/npm" "$package") > "$WORK/npm.log" 2>&1
  export PATH="$WORK/npm/node_modules/.bin:$PATH"
  answers > "$WORK/answers.json"
  python3 -I "$root/eng/showcase/model-stand-in.py" "$port" "$WORK/answers.json" > "$WORK/model.log" 2>&1 &
  MODEL_PID=$!
}

teardown() { kill "$MODEL_PID" 2> /dev/null; }

# The stand-in model's answers (eng/showcase/model-stand-in.py), with Grok Build's own tool.
answers() {
  cat << 'EOF'
[
  { "when": "empty name", "say": "", "tool": "read_file", "args": { "target_file": "src/Greetings/Greeter.cs" } },
  { "when": "tool", "say": "Not yet: an empty name gives `Hello, !`. Check it first:\n\n```csharp\npublic static string Greet(string name) =>\n    string.IsNullOrWhiteSpace(name)\n        ? \"Hello!\"\n        : $\"Hello, {name}!\";\n```\n\nThe callers in `Program.cs` keep working." }
]
EOF
}

rest() { xdotool mousemove 380 640; }

story() {
  mark start
  sleep 1
  glide 380 640 1061 507 24; sleep 0.3; xdotool click 1; sleep 2.8
  # The dialog: signed in already, the consent, Connect, and its test.
  glide 1061 507 317 402 18; sleep 0.3; xdotool click 1; sleep 1
  glide 317 402 320 543 8; sleep 0.3; xdotool click 1; sleep 0.8
  glide 320 543 851 664 14; sleep 0.3; xdotool click 1; sleep 0.8
  pace 2; sleep 6; pace 1
  sleep 1.8
  glide 851 664 843 531 6; sleep 0.3; xdotool click 1; sleep 0.8
  # AI Console opened with Grok's own CLI: it gets more room while the video waits.
  pace 0; sleep 6
  xdotool mousemove --sync 380 544; xdotool mousedown 1; sleep 0.2; glide 380 544 380 330; xdotool mouseup 1; sleep 2
  xdotool mousemove 843 531; sleep 0.3; pace 1
  sleep 1.2
  glide 843 531 1000 662 10; xdotool click 1; sleep 0.3
  typed 55 "Does Greeter handle an empty name?"; sleep 0.6; xdotool key Return
  glide 1000 662 1000 560 6
  sleep 8.5
  mark still
  sleep 2
  mark end
}
