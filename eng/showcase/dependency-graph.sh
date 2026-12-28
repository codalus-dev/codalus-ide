# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Dependency graph" feature of 1.7's showcase (website/Site/Showcase.cs): a solution's projects and packages drawn
# without a build, then with the packages that others bring in, and the path that leads to one of them.
# eng/showcase/record.sh plays it.

source "$root/eng/showcase/dependency-audit.sh"   # its Shop solution

prepare() {
  _shop_prepare
  # A smaller package than the audit's, so that the whole graph can be read.
  sed -i 's/"Serilog.AspNetCore" Version="8.0.1"/"Serilog.Extensions.Hosting" Version="8.0.0"/' "$WORK/src/Shop/Shop.Web/Shop.Web.csproj"
  git -C "$WORK/src/Shop" -c user.name=Demo -c user.email=demo@example.com commit -qam "Serilog's hosting only"
  OPEN=("$WORK/src/Shop/Shop.slnx")
  LOAD=35
}

rest() { xdotool mousemove 860 640; }

setup() {
  for _ in 1 2 3; do click 973 589; sleep 1; done   # the Error List and Output close
  shot setup-1
}

story() {
  mark start
  sleep 1
  glide 860 640 242 16 26; sleep 0.2; xdotool click 1; sleep 0.7
  glide 242 16 317 423 18; sleep 0.3; xdotool click 1; sleep 0.5
  glide 317 423 330 640 8; sleep 3.2
  # The packages that others bring in, and why one of them is here.
  glide 330 640 415 117 20; sleep 0.2; xdotool click 1; sleep 0.5
  glide 415 117 640 640 16; sleep 1
  mark still
  sleep 2
  glide 640 640 640 514 8; sleep 0.4; xdotool click 3; sleep 0.8
  glide 640 514 725 531 6; sleep 0.4; xdotool click 1; sleep 0.4
  glide 725 531 860 640 8; sleep 3.2
  mark end
}
