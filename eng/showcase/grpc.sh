# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "gRPC requests" feature of 1.9's showcase (website/Site/Showcase.cs): a running gRPC service's methods in the
# Endpoints Explorer, a request generated and sent, and a second one typed with completion that streams its answers.
# eng/showcase/record.sh plays it.

prepare() {
  local app="$WORK/src/Shop"
  cp -r "$root/samples/Grpc" "$app"
  rm -rf "$app/README.md" "$app/Catalog/bin" "$app/Catalog/obj" "$app/Catalog/Catalog.http"
  for file in Directory.Build.props Directory.Build.targets Directory.Packages.props; do echo '<Project />' > "$WORK/src/$file"; done
  OPEN=("$app/Grpc.slnx")
  LOAD=45
}

rest() { xdotool mousemove 700 700; }

setup() {
  xdotool key ctrl+F5; sleep 45                  # the service builds and starts
  xdotool key ctrl+q; sleep 0.8; typed 30 "Endpoints Explorer"; sleep 1.5; xdotool key Return; sleep 8
  for _ in 1 2; do click 976 592; sleep 1; done  # Output and the Error List close
}

story() {
  mark start
  sleep 1
  # A method of the service: its request, with the message filled in.
  glide 700 700 1130 174 24; sleep 0.3; xdotool click 3; sleep 1
  glide 1130 174 1042 215 10; sleep 0.3; xdotool click 1; sleep 1.8
  rest
  xdotool key ctrl+End; sleep 0.2; xdotool key Up Up; xdotool key End; sleep 0.3; xdotool key BackSpace; sleep 0.3; typed 100 "1"; sleep 0.6
  xdotool key ctrl+alt+r; sleep 3.5
  # The next one, typed: its method and an enum's value come from the .proto file.
  xdotool key ctrl+End; xdotool key Return; typed 60 "###"; xdotool key Return Return; sleep 0.3
  typed 45 "GRPC {{Catalog_HostAddress}}/"; sleep 1; typed 110 "Cat"; sleep 0.7; xdotool key Tab; sleep 0.4
  typed 60 "/"; sleep 1.2; typed 130 "Lis"; sleep 0.8; xdotool key Tab; sleep 0.4
  xdotool key Return Return; typed 80 "{ "; typed 130 "cat"; sleep 0.8; xdotool key Tab; sleep 1.4
  xdotool key Down; sleep 0.8; xdotool key Tab; sleep 0.4; typed 80 " }"; sleep 0.6
  xdotool key ctrl+alt+r; sleep 2.5
  mark still
  sleep 2.5
  mark end
}
