# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "Dependency Audit" feature of 1.7's showcase (website/Site/Showcase.cs): a solution whose packages have known
# vulnerabilities, one of them brought in by another package, fixed from the audit after the preview. The packages and
# their advisories are nuget.org's own. eng/showcase/record.sh plays it.

# A shop with a web app, a worker and two libraries. Its packages are real, old enough to have advisories: Newtonsoft.Json
# 12.0.3 (GHSA-5crp-9r3c-p9vr) and Microsoft.Extensions.Caching.Memory 8.0.0 (GHSA-qj66-m88j-hmgj), which Entity
# Framework Core 8.0.8 brings in.
_shop_prepare() {
  local app="$WORK/src/Shop"
  mkdir -p "$app/Shop.Core" "$app/Shop.Data" "$app/Shop.Web" "$app/Shop.Worker"
  printf 'bin/\nobj/\n.codalus/\n' > "$app/.gitignore"
  cat > "$app/Shop.slnx" << 'EOF'
<Solution>
  <Project Path="Shop.Core/Shop.Core.csproj" />
  <Project Path="Shop.Data/Shop.Data.csproj" />
  <Project Path="Shop.Web/Shop.Web.csproj" />
  <Project Path="Shop.Worker/Shop.Worker.csproj" />
</Solution>
EOF
  cat > "$app/Directory.Build.props" << 'EOF'
<Project>
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
EOF
  cat > "$app/Shop.Core/Shop.Core.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Newtonsoft.Json" Version="12.0.3" />
  </ItemGroup>
</Project>
EOF
  cat > "$app/Shop.Core/Order.cs" << 'EOF'
namespace Shop.Core;

/// <summary>An order: its number, and what it comes to.</summary>
public sealed record Order(int Id, string Customer, decimal Total);
EOF
  cat > "$app/Shop.Data/Shop.Data.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore.InMemory" Version="8.0.8" />
    <ProjectReference Include="..\Shop.Core\Shop.Core.csproj" />
  </ItemGroup>
</Project>
EOF
  cat > "$app/Shop.Data/ShopContext.cs" << 'EOF'
using Microsoft.EntityFrameworkCore;
using Shop.Core;

namespace Shop.Data;

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
}
EOF
  cat > "$app/Shop.Web/Shop.Web.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk.Web">
  <ItemGroup>
    <PackageReference Include="Serilog.AspNetCore" Version="8.0.1" />
    <ProjectReference Include="..\Shop.Data\Shop.Data.csproj" />
  </ItemGroup>
</Project>
EOF
  cat > "$app/Shop.Web/Program.cs" << 'EOF'
using Microsoft.EntityFrameworkCore;
using Shop.Data;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(o => o.UseInMemoryDatabase("shop"));

var app = builder.Build();
app.MapGet("/orders", (ShopContext shop) => shop.Orders.ToListAsync());
app.Run();
EOF
  cat > "$app/Shop.Worker/Shop.Worker.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
    <ProjectReference Include="..\Shop.Core\Shop.Core.csproj" />
  </ItemGroup>
</Project>
EOF
  cat > "$app/Shop.Worker/Program.cs" << 'EOF'
using Newtonsoft.Json;
using Shop.Core;

Console.WriteLine(JsonConvert.SerializeObject(new Order(1, "Ada", 18.00m)));
EOF
  git -C "$app" init -q -b main
  git -C "$app" add .
  git -C "$app" -c user.name=Demo -c user.email=demo@example.com commit -qm "Shop"
}

prepare() {
  _shop_prepare
  OPEN=("$WORK/src/Shop/Shop.slnx")
  LOAD=35
}

rest() { xdotool mousemove 780 640; }

setup() {
  for _ in 1 2 3; do click 973 589; sleep 1; done   # the Error List and Output close
  shot setup-1
}

story() {
  mark start
  sleep 1
  glide 780 640 242 16 26; sleep 0.2; xdotool click 1; sleep 0.7
  glide 242 16 304 375 16; sleep 0.3; xdotool click 1; sleep 0.4
  pace 2; sleep 4; pace 1
  sleep 1
  # A package that another one brings in, with its advisory.
  glide 304 375 135 274 12; sleep 0.2; xdotool click 1; sleep 2.4
  mark still
  sleep 0.6
  # Fixed, after the preview.
  glide 135 274 246 218 8; sleep 0.3; xdotool click 1; sleep 3.4
  glide 246 218 825 519 18; sleep 0.4; xdotool click 1; sleep 0.8
  glide 825 519 780 640 6
  pace 2; sleep 8; pace 1
  sleep 2.5
  mark end
}
