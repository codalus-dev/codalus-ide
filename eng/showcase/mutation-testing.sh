# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Mutation testing" feature of 1.9's showcase (website/Site/Showcase.cs): tests that pass and cover every line, and
# the changes to the code that none of them notices, in the Mutation Results window and beside the code. Stryker.NET is
# the real one, in the solution's tool manifest. eng/showcase/record.sh plays it.

prepare() {
  local app="$WORK/src/Shop"
  mkdir -p "$app/Shop" "$app/Shop.Tests" "$app/.config"
  for file in Directory.Build.props Directory.Build.targets Directory.Packages.props; do echo '<Project />' > "$WORK/src/$file"; done
  printf 'bin/\nobj/\n.codalus/\nStrykerOutput/\n' > "$app/.gitignore"
  cat > "$app/Shop.slnx" << 'EOF'
<Solution>
  <Project Path="Shop/Shop.csproj" />
  <Project Path="Shop.Tests/Shop.Tests.csproj" />
</Solution>
EOF
  cat > "$app/Shop/Shop.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
EOF
  cat > "$app/Shop/Discount.cs" << 'EOF'
namespace Shop;

public static class Discount
{
    /// <summary>5 % from 100 on, and 10 % for members.</summary>
    public static decimal For(decimal total, bool member)
    {
        if (member)
        {
            return total * 0.10m;
        }

        return total >= 100 ? total * 0.05m : 0;
    }

    public static bool FreeShipping(decimal total, bool member) =>
        member || total > 50;
}
EOF
  cat > "$app/Shop.Tests/Shop.Tests.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
    <ProjectReference Include="..\Shop\Shop.csproj" />
    <Using Include="Xunit" />
  </ItemGroup>
</Project>
EOF
  cat > "$app/Shop.Tests/DiscountTests.cs" << 'EOF'
namespace Shop.Tests;

public class DiscountTests
{
    [Fact]
    public void Members_get_10_percent() => Assert.Equal(20, Discount.For(200, member: true));

    [Fact]
    public void A_large_order_gets_5_percent() => Assert.Equal(10, Discount.For(200, member: false));

    [Fact]
    public void A_small_order_gets_nothing() => Assert.Equal(0, Discount.For(40, member: false));

    [Fact]
    public void Members_get_free_shipping() => Assert.True(Discount.FreeShipping(80, member: true));
}
EOF
  (cd "$app" && dotnet new tool-manifest > /dev/null 2>&1; cd "$app" && dotnet tool install dotnet-stryker > /dev/null 2>&1) || true
  git -C "$app" init -q -b main
  git -C "$app" add .
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qm "Shop"
  OPEN=("$app/Shop.slnx" --open "$app/Shop/Discount.cs")
  LOAD=50
}

rest() { xdotool mousemove 700 300; }

# More room for the windows below the editor: Solution Explorer closes, and the splitter goes up.
_room() {
  click 1257 82; sleep 1
  xdotool mousemove --sync 500 571; xdotool mousedown 1; sleep 0.2
  glide 500 571 500 400 10; sleep 0.2; xdotool mouseup 1; sleep 1
}

setup() {
  xdotool key ctrl+shift+b; sleep 20
  _room
}

story() {
  mark start
  sleep 1
  xdotool key ctrl+q; sleep 0.6; typed 50 "Mutation Tests on All"; sleep 1; xdotool key Return; sleep 1.5
  pace 0; sleep 40; pace 1
  sleep 1.5
  # A change no test noticed: 100 itself is in no test.
  glide 700 300 170 564 20; sleep 0.3; xdotool click 1; sleep 3
  glide 170 564 828 589 18; sleep 0.3; xdotool click 1; sleep 3
  glide 828 589 170 589 18; sleep 0.3; xdotool click 1; sleep 3
  mark still
  sleep 0.5
  mark end
}
