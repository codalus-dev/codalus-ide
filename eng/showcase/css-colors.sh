# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "CSS colors" feature of 1.6's showcase (website/Site/Showcase.cs): the picker opens on a color's square, the code
# changes as the hue and the shade are dragged, the format becomes OKLCH, and Shift+click takes another color through its
# formats. The video shows the editor's part of the window. eng/showcase/record.sh plays it.

prepare() {
  local app="$WORK/src/Blazor"
  cp -r "$root/samples/Blazor" "$app"
  cp "$root"/samples/Directory.*.props "$WORK/src/"
  _css_theme > "$app/BlazorApp/wwwroot/theme.css"
  OPEN=("$app/Blazor.slnx" --open "$app/BlazorApp/wwwroot/theme.css")
  LOAD=40
  CROP="880:550:0:64"
}

_css_theme() {
  cat << 'EOF'
:root {
    --brand: #2f7ef7;
    --brand-soft: rgb(47 126 247 / 18%);
    --accent: oklch(0.72 0.17 55);
    --success: hsl(152 60% 40%);
    --danger: crimson;
    --surface: #f6f8fb;
    --ink: #1c2433;
}

body {
    color: var(--ink);
    background: linear-gradient(180deg, white, #e8effc);
}

.button {
    color: white;
    background: #2f7ef7;
    border: 1px solid rgba(20, 60, 140, 0.4);
}

.button:hover {
    background: #1f66d1;
}

.badge.warning {
    color: #5b3a00;
    background: #ffd88a;
}
EOF
}

rest() { xdotool mousemove 640 560; }

setup() {
  click 973 589; sleep 0.5; click 973 589        # the Error List and Output close
}

story() {
  mark start
  sleep 1.2
  glide 640 560 191 131; sleep 0.4; xdotool click 1; sleep 1.6
  # The hue, then the shade.
  glide 191 131 375 311; xdotool mousedown 1; sleep 0.2
  glide 375 311 440 311 25; glide 440 311 258 311 60; xdotool mouseup 1; sleep 0.8
  glide 258 311 412 158; xdotool mousedown 1; sleep 0.2
  glide 412 158 450 180 25; glide 450 180 430 165; xdotool mouseup 1; sleep 0.8
  mark still
  # The same color as OKLCH.
  glide 430 165 330 367; xdotool click 1; sleep 1.2
  glide 330 367 320 567; sleep 0.3; xdotool click 1; sleep 1.8
  glide 320 567 640 560; xdotool click 1; sleep 0.8      # a click beside the picker keeps the color (Escape undoes it)
  # Another color, through its formats without the picker.
  glide 640 560 194 167; sleep 0.4
  xdotool keydown shift
  for _ in 1 2 3; do xdotool click 1; sleep 0.9; done
  xdotool keyup shift
  glide 194 167 640 560; sleep 0.8
  mark end
}
