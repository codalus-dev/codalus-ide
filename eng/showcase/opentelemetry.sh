# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "OpenTelemetry window" feature of 1.9's showcase (website/Site/Showcase.cs): a running shop and the stock service it
# calls, whose requests show as traces: one across both services, and a failed one that leads to the line that threw.
# eng/showcase/record.sh plays it.

prepare() {
  local app="$WORK/src/Shop"
  mkdir -p "$app/Shop/Properties"
  for file in Directory.Build.props Directory.Build.targets Directory.Packages.props; do echo '<Project />' > "$WORK/src/$file"; done
  echo '<Solution><Project Path="Shop/Shop.csproj" /></Solution>' > "$app/Shop.slnx"
  cat > "$app/Shop/Shop.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="OpenTelemetry.Exporter.OpenTelemetryProtocol" Version="1.22.0" />
    <PackageReference Include="OpenTelemetry.Extensions.Hosting" Version="1.22.0" />
    <PackageReference Include="OpenTelemetry.Instrumentation.AspNetCore" Version="1.22.0" />
    <PackageReference Include="OpenTelemetry.Instrumentation.Http" Version="1.22.0" />
  </ItemGroup>
</Project>
EOF
  cat > "$app/Shop/Properties/launchSettings.json" << 'EOF'
{ "profiles": { "Shop": { "commandName": "Project", "applicationUrl": "http://localhost:5310", "environmentVariables": { "OTEL_BSP_SCHEDULE_DELAY": "200", "OTEL_BLRP_SCHEDULE_DELAY": "200" } } } }
EOF
  cat > "$app/Shop/Checkout.cs" << 'EOF'
using System.Diagnostics;

namespace Shop;

/// <summary>Takes an order: prices the cart, then asks the stock service.</summary>
public static class Checkout
{
    public static readonly ActivitySource Source = new("Shop");

    public static async Task<string> Place(HttpClient http, ILogger<Program> log, int items)
    {
        using (Source.StartActivity("price the cart"))
        {
            await Task.Delay(18);
        }

        if (items == 0)
        {
            throw new InvalidOperationException("The cart is empty.");
        }

        var left = await http.GetStringAsync("http://localhost:5311/stock");
        log.LogInformation("Order placed for {Items} items, {Left} left", items, left);
        return "Thank you!";
    }
}
EOF
  cat > "$app/Shop/Program.cs" << 'EOF'
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Shop;

if (args is ["stock"])
{
    var stock = Service("stock", "http://localhost:5311");
    stock.MapGet("/stock", async (ILogger<Program> log) =>
    {
        await Task.Delay(35);
        log.LogWarning("Stock is low: {Left}", 7);
        return "7";
    });
    stock.Run();
    return;
}

using var other = System.Diagnostics.Process.Start(Environment.ProcessPath!, "stock"); // a service of its own
var shop = Service("shop", "http://localhost:5310");
shop.MapGet("/checkout/{items:int}", Checkout.Place);
shop.Run();
other.Kill();

static WebApplication Service(string name, string url)
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls(url);
    builder.Logging.AddOpenTelemetry();
    builder.Services.AddHttpClient();
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(r => r.AddService(name))
        .WithTracing(t => t.AddSource("Shop").AddAspNetCoreInstrumentation(o => o.RecordException = true).AddHttpClientInstrumentation())
        .UseOtlpExporter();
    return builder.Build();
}
EOF
  OPEN=("$app/Shop.slnx" --open "$app/Shop/Checkout.cs")
  LOAD=50
}

rest() { xdotool mousemove 700 300; }

# A request to the shop, as a browser sends it.
order() { curl -s -o /dev/null "http://localhost:5310/checkout/$1" || true; }

# More room for the windows below the editor: Solution Explorer closes, and the splitter goes up.
_room() {
  click 1257 82; sleep 1
  xdotool mousemove --sync 500 571; xdotool mousedown 1; sleep 0.2
  glide 500 571 500 400 10; sleep 0.2; xdotool mouseup 1; sleep 1
}

setup() {
  _room
  xdotool key ctrl+q; sleep 0.8; typed 30 "OpenTelemetry"; sleep 1.5; xdotool key Return; sleep 4
  xdotool key ctrl+F5; sleep 40
  click 197 757; sleep 1                         # the OpenTelemetry tab, over the app's Output
}

story() {
  mark start
  sleep 1
  order 3; sleep 1; order 2; sleep 0.8; order 0; sleep 2
  # An order: its spans, in the shop and in the stock service it calls.
  glide 700 300 160 532 20; sleep 0.2; xdotool click 1; sleep 3
  mark still
  # The failed one, and the line that threw.
  glide 160 532 160 513 6; sleep 0.2; xdotool click 1; sleep 2.2
  glide 160 513 626 508 16; sleep 0.3; xdotool click 1; sleep 3
  mark end
}
