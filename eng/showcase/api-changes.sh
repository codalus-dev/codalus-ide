# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Compare API with a release" feature of 1.7's showcase (website/Site/Showcase.cs): a library whose 1.4.0 is on a
# package source is compared with it, a breaking change is looked at, and an intended one is accepted with a reason.
# eng/showcase/record.sh plays it.

# Contoso.Pricing 1.4.0, packed into a folder that is its solution's package source, and the changes made since.
_pricing_prepare() {
  local app="$WORK/src/Pricing"
  local library="$app/Contoso.Pricing"
  mkdir -p "$library" "$WORK/releases"
  printf 'bin/\nobj/\n.codalus/\n' > "$app/.gitignore"
  cat > "$app/Pricing.slnx" << 'EOF'
<Solution>
  <Project Path="Contoso.Pricing/Contoso.Pricing.csproj" />
</Solution>
EOF
  cat > "$app/nuget.config" << EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="Releases" value="$WORK/releases" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="Releases"><package pattern="Contoso.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
EOF
  cat > "$library/Contoso.Pricing.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <Version>1.4.0</Version>
    <Authors>Contoso</Authors>
    <Description>Prices and discounts.</Description>
  </PropertyGroup>
</Project>
EOF
  cat > "$library/PriceList.cs" << 'EOF'
namespace Contoso.Pricing;

/// <summary>What each product costs.</summary>
public class PriceList
{
    private readonly Dictionary<string, decimal> _prices = [];

    public void Set(string product, decimal price) => _prices[product] = price;

    public decimal PriceOf(string product) => _prices[product];

    public decimal PriceOf(string product, int quantity) => _prices[product] * quantity;
}
EOF
  cat > "$library/Discount.cs" << 'EOF'
namespace Contoso.Pricing;

/// <summary>A percentage off a price.</summary>
public class Discount
{
    public Discount(int percent) => Percent = percent;

    public int Percent { get; }

    public decimal Apply(decimal price) => price * (100 - Percent) / 100;
}
EOF
  printf 'namespace Contoso.Pricing;\n\n/// <summary>Rounds prices the old way.</summary>\npublic static class LegacyRounding\n{\n    public static decimal Round(decimal price) => decimal.Round(price, 2);\n}\n' > "$library/LegacyRounding.cs"
  dotnet pack "$library/Contoso.Pricing.csproj" -v q --nologo -o "$WORK/releases" > "$WORK/pack.log"
  git -C "$app" init -q -b main
  git -C "$app" add .
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qm "Contoso.Pricing 1.4.0"

  # Since then: a type gone, a method that takes something else, and new members.
  rm "$library/LegacyRounding.cs"
  sed -i 's/1\.4\.0/1.5.0/' "$library/Contoso.Pricing.csproj"
  sed -i 's/int percent/decimal percent/; s/public int Percent/public decimal Percent/' "$library/Discount.cs"
  cat > "$library/PriceList.cs" << 'EOF'
namespace Contoso.Pricing;

/// <summary>What each product costs.</summary>
public class PriceList
{
    private readonly Dictionary<string, decimal> _prices = [];

    public void Set(string product, decimal price) => _prices[product] = price;

    public decimal PriceOf(string product, int quantity = 1) => _prices[product] * quantity;

    public bool TryGetPrice(string product, out decimal price) => _prices.TryGetValue(product, out price);
}
EOF
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qam "Decimal discounts, TryGetPrice"
}

prepare() {
  _pricing_prepare
  OPEN=("$WORK/src/Pricing/Pricing.slnx")
  LOAD=35
}

rest() { xdotool mousemove 780 500; }

setup() {
  click 1115 194                                 # the project, which the command compares
  shot setup-1
}

story() {
  mark start
  sleep 1
  glide 780 500 242 16 26; sleep 0.2; xdotool click 1; sleep 0.7
  glide 242 16 348 399 16; sleep 0.3; xdotool click 1; sleep 0.8
  glide 348 399 420 470 6
  pace 4; sleep 12; pace 1
  sleep 1.5
  # A change that breaks the library's users, with both declarations.
  glide 420 470 300 322 10; sleep 0.2; xdotool click 1; sleep 1
  mark still
  sleep 2.5
  # One that's intended, accepted with its reason.
  glide 300 322 290 346 4; sleep 0.2; xdotool click 1; sleep 1.2
  glide 290 346 658 395 14; sleep 0.3; xdotool click 1; sleep 0.8
  typed 45 "Replaced by decimal.Round"; sleep 0.8; xdotool key Return; sleep 0.5
  glide 658 395 780 500 8; sleep 3
  mark end
}
