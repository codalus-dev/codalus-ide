# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "F# in the debugger" feature of 1.9's showcase (website/Site/Showcase.cs): a paused F# program's list, records and
# unions in Locals, and F# expressions in the Debug Console: a pipeline, a private function and a match.
# eng/showcase/record.sh plays it.

prepare() {
  local app="$WORK/src/Shop"
  mkdir -p "$app/Shop"
  for file in Directory.Build.props Directory.Build.targets Directory.Packages.props; do echo '<Project />' > "$WORK/src/$file"; done
  echo '<Solution><Project Path="Shop/Shop.fsproj" /></Solution>' > "$app/Shop.slnx"
  cat > "$app/Shop/Shop.fsproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Program.fs" />
  </ItemGroup>
</Project>
EOF
  cat > "$app/Shop/Program.fs" << 'EOF'
module Shop.Program

type Size =
    | Small
    | Boxed of width: int * height: int

type Item = { Name: string; Price: float; Size: Size }

let private discounted rate item = item.Price * (1.0 - rate)

let total (items: Item list) (coupon: string option) =
    let rate = if coupon.IsSome then 0.1 else 0.0
    let sum = items |> List.sumBy (discounted rate)
    printfn "Total: %.2f" sum
    sum

let cart =
    [ { Name = "Tea"; Price = 4.0; Size = Small }
      { Name = "Teapot"; Price = 32.0; Size = Boxed(30, 20) }
      { Name = "Rack"; Price = 20.0; Size = Boxed(60, 40) } ]

total cart (Some "WINTER") |> ignore
EOF
  OPEN=("$app/Shop.slnx" --open "$app/Shop/Program.fs")
  SETTINGS='  "debug.recording": false'
  LOAD=50
}

rest() { xdotool mousemove 700 420; }

# More room for the windows below the editor: the splitter goes up.
_room() {
  glide 500 540 500 571 6; sleep 0.5; xdotool mousedown 1; sleep 0.2
  glide 500 571 500 445 10; sleep 0.2; xdotool mouseup 1; sleep 1
}

setup() {
  xdotool key ctrl+g; sleep 0.8; typed 30 "14"; xdotool key Return; sleep 0.5; xdotool key F9; sleep 1
  xdotool key F5; debugging 90; sleep 8
  _room
}

story() {
  mark start
  sleep 1.5
  # Locals: the list with its records, and the option, as F# writes them.
  glide 700 420 21 635 20; sleep 0.3; xdotool click 1; sleep 2
  # The Debug Console: a pipeline, one that calls the file's private function, and a match.
  glide 21 635 181 757 10; sleep 0.3; xdotool click 1; sleep 0.8
  glide 181 757 500 724 8; sleep 0.2; xdotool click 1; sleep 0.4
  typed 45 "items |> List.filter (fun i -> i.Price > 10.0)"; sleep 0.3; xdotool key Return; sleep 2.6
  typed 45 "items |> List.map (discounted rate)"; sleep 0.3; xdotool key Return; sleep 2.6
  typed 45 'match coupon with Some c -> c.ToLower() | None -> "none"'; sleep 0.3; xdotool key Return; sleep 2.2
  mark still
  sleep 2
  mark end
}
