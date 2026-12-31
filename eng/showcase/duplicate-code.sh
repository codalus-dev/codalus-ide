# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Find Duplicate Code" feature of 1.9's showcase (website/Site/Showcase.cs): two methods that were copied and renamed
# in a small shop, found, compared side by side and made one with Extract Method, after its preview.
# eng/showcase/record.sh plays it.

prepare() {
  local app="$WORK/src/Shop"
  mkdir -p "$app/Shop"
  for file in Directory.Build.props Directory.Build.targets Directory.Packages.props; do echo '<Project />' > "$WORK/src/$file"; done
  echo '<Solution><Project Path="Shop/Shop.csproj" /></Solution>' > "$app/Shop.slnx"
  cat > "$app/Shop/Shop.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
EOF
  cat > "$app/Shop/Cart.cs" << 'EOF'
namespace Shop;

public sealed record Line(string Name, decimal Price, int Count);

public sealed class Cart(List<Line> lines, decimal taxRate)
{
    public string Receipt(string customer)
    {
        decimal net = 0;
        foreach (var line in lines)
        {
            net += line.Price * line.Count;
        }

        if (net > 100)
        {
            net -= net * 0.05m;
        }

        net += Math.Round(net * taxRate, 2);
        return $"{customer}: {net:0.00}";
    }

    public string Invoice(string company)
    {
        decimal amount = 0;
        foreach (var item in lines)
        {
            amount += item.Price * item.Count;
        }

        if (amount > 100)
        {
            amount -= amount * 0.05m;
        }

        amount += Math.Round(amount * taxRate, 2);
        return $"Invoice to {company}, due in 30 days: {amount:0.00}";
    }
}
EOF
  OPEN=("$app/Shop.slnx" --open "$app/Shop/Cart.cs")
  LOAD=40
}

rest() { xdotool mousemove 700 300; }

# More room for the windows below the editor: Solution Explorer closes, and the splitter goes up.
_room() {
  click 1257 82; sleep 1
  xdotool mousemove --sync 500 571; xdotool mousedown 1; sleep 0.2
  glide 500 571 500 400 10; sleep 0.2; xdotool mouseup 1; sleep 1
}

setup() {
  _room
}

story() {
  mark start
  sleep 1
  xdotool key ctrl+q; sleep 0.6; typed 50 "Find Duplicate Code"; sleep 1; xdotool key Return
  pace 2; sleep 5; pace 1
  sleep 1.5
  # The two places, side by side.
  glide 700 300 881 530 20; sleep 0.3; xdotool click 1; sleep 3.5
  mark still
  glide 881 530 966 530 6; sleep 0.3; xdotool click 1; sleep 3
  # One method, called from both.
  typed 90 "Total"; sleep 0.6; xdotool key Return; sleep 3.5
  glide 966 530 970 660 10; sleep 0.8; xdotool click 1; sleep 3
  mark end
}
