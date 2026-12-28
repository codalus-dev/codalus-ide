# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Start New Instance" feature of 1.1's showcase (website/Site/Showcase.cs): a kitchen is
# being debugged, and a waiter joins it from its project's menu. eng/showcase/record.sh plays it, with 1.1.0's shell.

# Two programs that talk: a kitchen that cooks what waiters order.
_kitchen_prepare() {
  local app="$WORK/src/Restaurant" name
  mkdir -p "$app"
  printf 'bin/\nobj/\n.codalus/\n' > "$app/.gitignore"
  cat > "$app/Restaurant.slnx" << 'EOF'
<Solution>
  <Project Path="Kitchen/Kitchen.csproj" />
  <Project Path="Waiter/Waiter.csproj" />
</Solution>
EOF
  for name in Kitchen Waiter; do
    mkdir -p "$app/$name"
    cat > "$app/$name/$name.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
EOF
  done
  cat > "$app/Kitchen/Program.cs" << 'EOF'
Console.WriteLine("The kitchen is open");

for (var dish = 1; dish <= 200; dish++)
{
    await Task.Delay(900);
    Console.WriteLine($"Dish {dish} is ready");
}
EOF
  cat > "$app/Waiter/Program.cs" << 'EOF'
Console.WriteLine("A waiter starts the shift");

for (var table = 1; table <= 200; table++)
{
    await Task.Delay(1300);
    Console.WriteLine($"An order from table {table}");
}
EOF
  git -C "$app" init -q -b main
  git -C "$app" add .
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qm "A restaurant"
}

# _launch_profile <name>: a launch profile that starts both.
_launch_profile() {
  local app="$WORK/src/Restaurant"
  cat > "$app/Restaurant.slnxLaunch" << EOF
[
  {
    "Name": "$1",
    "Projects": [
      { "Path": "Kitchen/Kitchen.csproj", "Action": "Start" },
      { "Path": "Waiter/Waiter.csproj", "Action": "Start" }
    ]
  }
]
EOF
  git -C "$app" add .
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qm "A launch profile"
}

prepare() {
  _kitchen_prepare
  OPEN=("$WORK/src/Restaurant/Restaurant.slnx" --open "$WORK/src/Restaurant/Waiter/Program.cs")
  SETTINGS='  "debug.console": "internalConsole"'
  LOAD=35
}

setup() {
  click 973 589; sleep 0.5; click 973 589; sleep 0.5   # the Error List and Output close
  xdotool key F5; sleep 13                             # built, and the Debug Console in place
  xdotool mousemove 500 583; sleep 0.2; xdotool mousedown 1; sleep 0.2
  glide 500 583 500 420 12; xdotool mouseup 1; sleep 0.8
}

rest() { xdotool mousemove 560 330; }

story() {
  mark start
  sleep 1.8
  # The waiter's menu: Debug, Start New Instance.
  glide 560 330 1087 218 24; sleep 0.3; xdotool click 3; sleep 0.9
  glide 1087 218 900 460 14; sleep 0.9
  glide 900 460 678 465 14; sleep 0.6
  mark still
  xdotool click 1
  glide 678 465 560 330 12; sleep 8
  mark end
}
