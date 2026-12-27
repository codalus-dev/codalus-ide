# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "See what an agent does" feature of 1.6's showcase (website/Site/Showcase.cs): an agent's CLI in AI Console reads
# two files, changes them, asks before it runs the tests and finishes, while the IDE marks its files, lights the lines it
# writes and shows its plan, with Follow Agent on. The CLI is eng/showcase/agent-cli-stand-in.py: no model answers, but
# it runs the hooks the IDE gave it, and its edits and its test run are real. eng/showcase/record.sh plays it.

prepare() {
  _store_prepare
  mkdir -p "$WORK/bin"
  install -m 755 "$root/eng/showcase/agent-cli-stand-in.py" "$WORK/bin/claude"
  export PATH="$WORK/bin:$PATH"
  dotnet build "$WORK/src/Store/Store.slnx" -v q --nologo > "$WORK/build.log"
  OPEN=("$WORK/src/Store/Store.slnx")
  SETTINGS='  "ai.enabled": true,
  "ai.followAgent": true,
  "ai.agents": { "claude": { "command": "npx", "args": ["-y", "@agentclientprotocol/claude-agent-acp@0.94.0"], "template": "claude@0.94.0" } }'
  LOAD=35
}

# A solution with a cart and its test, in Git.
_store_prepare() {
  local app="$WORK/src/Store"
  mkdir -p "$app/src/Store" "$app/tests/Store.Tests"
  cat > "$app/.gitignore" << 'EOF'
bin/
obj/
.codalus/
EOF
  cat > "$app/Store.slnx" << 'EOF'
<Solution>
  <Project Path="src/Store/Store.csproj" />
  <Project Path="tests/Store.Tests/Store.Tests.csproj" />
</Solution>
EOF
  cat > "$app/src/Store/Store.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
EOF
  cat > "$app/src/Store/Cart.cs" << 'EOF'
namespace Store;

/// <summary>What a customer is about to buy.</summary>
public sealed class Cart
{
    private readonly List<CartLine> _lines = [];

    public void Add(string product, decimal price, int quantity = 1) =>
        _lines.Add(new CartLine(product, price, quantity));

    public decimal Total => _lines.Sum(l => l.Price * l.Quantity);
}

public sealed record CartLine(string Product, decimal Price, int Quantity);
EOF
  cat > "$app/tests/Store.Tests/Store.Tests.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.0" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
    <Using Include="Xunit" />
    <ProjectReference Include="..\..\src\Store\Store.csproj" />
  </ItemGroup>
</Project>
EOF
  cat > "$app/tests/Store.Tests/CartTests.cs" << 'EOF'
namespace Store.Tests;

public class CartTests
{
    [Fact]
    public void Total_adds_up_the_lines()
    {
        var cart = new Cart();
        cart.Add("Tea", 4.50m, 2);
        cart.Add("Mug", 9.00m);

        Assert.Equal(18.00m, cart.Total);
    }
}
EOF
  git -C "$app" init -q -b main
  git -C "$app" add .
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qm "Store"
}

rest() { xdotool mousemove 900 430; }

setup() {
  for _ in 1 2 3; do click 973 589; sleep 1; done   # the Error List and Output close
  # Both projects expanded, Cart.cs open, and AI Console under it, a little higher than it opens.
  click 1090 194; xdotool key Right; sleep 0.6
  click 1090 266; xdotool key Right; sleep 0.6
  click 1090 242; xdotool click --repeat 2 --delay 80 1; sleep 5
  xdotool key ctrl+shift+p; sleep 0.8; typed 15 "AI Console"; sleep 1.2; xdotool key Return; sleep 5
  xdotool mousemove --sync 500 583; xdotool mousedown 1; sleep 0.2; glide 500 583 500 500; xdotool mouseup 1; sleep 0.8
  shot setup-1
}

story() {
  click 400 680; rest; sleep 1
  mark start
  sleep 1
  typed 60 "Add a percentage discount to Cart and test it"; sleep 0.8
  xdotool key Return
  sleep 9; mark still                            # it has read both files, and its edit of Cart.cs is lit
  sleep 9.5
  xdotool key Return                             # its question answered: the tests may run
  sleep 1
  pace 2; sleep 3; pace 1
  sleep 4.5
  mark end
}
