# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Public tunnels" feature of 1.6's showcase (website/Site/Showcase.cs): a tunnel for one email address is made from
# the Start button's drop-down, the web app starts, and the Tunnels window has its public address. cloudflared is the
# tests' stand-in (tests/Codalus.Cloudflared.Fake), so no tunnel opens and the address leads nowhere.
# eng/showcase/record.sh plays it.

prepare() {
  local app="$WORK/src/Blazor" fake="$root/tests/Codalus.Cloudflared.Fake"
  cp -r "$root/samples/Blazor" "$app"
  cp "$root"/samples/Directory.*.props "$WORK/src/"
  dotnet build "$app/Blazor.slnx" -v q --nologo > "$WORK/build.log"
  dotnet build "$fake" -c Release -v q --nologo >> "$WORK/build.log"
  mkdir -p "$WORK/bin" "$WORK/cloudflared"
  printf '#!/bin/sh\nCODALUS_FAKE_CLOUDFLARED="%s" exec dotnet "%s" "$@"\n' \
    "$WORK/cloudflared" "$fake/bin/Release/net11.0/codalus-fake-cloudflared.dll" > "$WORK/bin/cloudflared"
  chmod +x "$WORK/bin/cloudflared"
  export PATH="$WORK/bin:$PATH"
  OPEN=("$app/Blazor.slnx" --open "$app/BlazorApp/Program.cs")
  LOAD=40
}

rest() { xdotool mousemove 820 730; }

setup() {
  for _ in 1 2 3; do click 973 589; sleep 1; done   # the Error List and Output close
  xdotool key ctrl+Home; sleep 1; shot setup-1
}

story() {
  mark start
  sleep 1
  # Start's drop-down, Tunnel, New Tunnel.
  glide 820 730 642 47 24; sleep 0.2; xdotool click 1; sleep 0.9
  glide 642 47 622 210 12; sleep 0.2; xdotool click 1; sleep 0.7
  glide 622 210 800 212 8; glide 800 212 868 246 8; xdotool click 1; sleep 1.3
  # Its name, who can open it, and their address.
  typed 90 "Demo"; sleep 0.9
  glide 868 246 841 546; xdotool click 1; sleep 1.6
  glide 841 546 386 374; sleep 0.5; xdotool click 1; sleep 0.8
  glide 386 374 841 538; xdotool click 1; sleep 0.9
  typed 70 "ada@contoso.com"; sleep 0.7; xdotool key Return; sleep 1.8
  # The app starts, its build sped up, and the tunnel with it.
  xdotool key F5; sleep 0.6
  pace 4; debugging 90; sleep 4; pace 1
  sleep 1
  glide 841 538 38 757; xdotool click 1; sleep 1.5
  glide 38 757 455 673; sleep 2
  mark still
  sleep 0.6
  mark end
}
