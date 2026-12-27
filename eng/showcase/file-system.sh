# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Solution and File System" feature of 1.7's showcase (website/Site/Showcase.cs): Solution Explorer goes from the
# projects to every file in the solution's folder, a file that's in no project is opened there, one that appears on disk
# shows by itself, and the switch goes back to the projects. eng/showcase/record.sh plays it.

source "$root/eng/showcase/agent-activity.sh"   # its Store solution

prepare() {
  local app="$WORK/src/Store"
  _store_prepare
  mkdir -p "$app/.github/workflows" "$app/docs" "$app/deploy"
  cat > "$app/README.md" << 'EOF'
# Store

A cart, and what's in it. How it's deployed is in `deploy/`.
EOF
  cat > "$app/docs/discounts.md" << 'EOF'
# Discounts

- A discount is a percentage of the cart's total.
- It is from 0 to 100, and a cart has one at most.
EOF
  cat > "$app/deploy/compose.yaml" << 'EOF'
services:
  store:
    build: ..
    ports:
      - "8080:8080"
  cache:
    image: redis:8
    volumes:
      - cache:/data

volumes:
  cache:
EOF
  cat > "$app/.github/workflows/ci.yml" << 'EOF'
name: CI
on: [push]
jobs:
  test:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v6
      - run: dotnet test Store.slnx
EOF
  git -C "$app" add .
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qm "Docs, deployment and CI"
  OPEN=("$app/Store.slnx")
  LOAD=30
}

rest() { xdotool mousemove 560 560; }

setup() {
  for _ in 1 2 3; do click 973 589; sleep 1; done   # the Error List and Output close
  xdotool mousemove --sync 993 300; xdotool mousedown 1; sleep 0.2; glide 993 300 830 300; xdotool mouseup 1; sleep 1
  click 1024 218; xdotool key Right; sleep 0.6; click 1024 194; xdotool key Right; sleep 1   # both projects expanded
  shot setup-1
}

story() {
  mark start
  sleep 1.2
  glide 560 560 955 111 22; sleep 0.3; xdotool click 1; sleep 1.8
  # A file that no project has.
  glide 955 111 862 242 10; sleep 0.2; xdotool click 1; sleep 0.8
  glide 862 242 945 266 6; sleep 0.2; xdotool click --repeat 2 --delay 80 1; sleep 1.8
  # One that another program writes shows by itself.
  glide 945 266 862 290 6; sleep 0.2; xdotool click 1; sleep 1.2
  glide 862 290 1100 560 14; sleep 0.4
  printf '# Returns\n\nWithin 30 days, with the receipt.\n' > "$WORK/src/Store/docs/returns.md"
  sleep 1.8
  mark still
  sleep 1.6
  # And back to the projects.
  glide 1100 560 876 111 18; sleep 0.3; xdotool click 1; sleep 0.5
  glide 876 111 560 560 12; sleep 1.5
  mark end
}
