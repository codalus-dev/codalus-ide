using Codalus.Workbench.Build;
using Codalus.Workbench.Diagnostics;

namespace Codalus.Workbench.Tests;

/// <summary>M80: the variables a run gets from the open OpenTelemetry window, and the lines Set Up OpenTelemetry adds.</summary>
public sealed class TelemetryLaunchTests
{
    private const string Endpoint = "http://127.0.0.1:4711";

    private static LaunchPlan Plan(params (string Name, string Value)[] environment) =>
        new("dotnet", "app.dll", "/work", environment.ToDictionary(e => e.Name, e => e.Value), null);

    private static TelemetryLaunch Apply(LaunchPlan plan, params (string Name, string Value)[] inherited) =>
        TelemetryLaunch.Apply(plan, Endpoint, "Shop", name => inherited.FirstOrDefault(i => i.Name == name).Value);

    [Fact]
    public void A_run_gets_the_address_its_name_and_short_intervals()
    {
        var launch = Apply(Plan(("A", "1")));
        Assert.Null(launch.OwnEndpoint);
        Assert.Equal("1", launch.Plan.Environment["A"]);
        Assert.Equal(Endpoint, launch.Plan.Environment["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        Assert.Equal("Shop", launch.Plan.Environment["OTEL_SERVICE_NAME"]);
        Assert.Equal("1000", launch.Plan.Environment["OTEL_METRIC_EXPORT_INTERVAL"]);
    }

    [Theory]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT")]
    [InlineData("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT")]
    public void An_app_with_an_address_of_its_own_keeps_it(string variable)
    {
        var plan = Plan((variable, "http://collector:4317"));
        Assert.Equal(new TelemetryLaunch(plan, "http://collector:4317"), Apply(plan));
        Assert.Equal("http://collector:4317", Apply(Plan(), (variable, "http://collector:4317")).OwnEndpoint);
    }

    [Fact]
    public void What_the_launch_profile_says_stays()
    {
        var launch = Apply(Plan(("OTEL_SERVICE_NAME", "stock"), ("OTEL_BSP_SCHEDULE_DELAY", "50"))).Plan.Environment;
        Assert.Equal("stock", launch["OTEL_SERVICE_NAME"]);
        Assert.Equal("50", launch["OTEL_BSP_SCHEDULE_DELAY"]);
        Assert.False(Apply(Plan(("OTEL_RESOURCE_ATTRIBUTES", "a=b,service.name=stock"))).Plan.Environment.ContainsKey("OTEL_SERVICE_NAME"));
    }

    private static string Insert(string text, TelemetrySetupPlan plan)
    {
        var lines = text.Split('\n').Select((l, i) => i < text.Count(c => c == '\n') ? l + "\n" : l).ToList();
        foreach (var insertion in plan.Insertions.OrderByDescending(i => i.Line))
        {
            lines.Insert(Math.Min(insertion.Line, lines.Count), insertion.Text);
        }

        return string.Concat(lines);
    }

    [Fact]
    public void A_web_app_gets_its_usings_and_the_lines_after_its_builder()
    {
        const string program = """
            using Contoso.Web;

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = args,
            });
            builder.Services.AddCart();
            """;
        var plan = TelemetrySetup.Plan(program)!;
        Assert.Contains("OpenTelemetry.Instrumentation.AspNetCore", plan.Packages);
        Assert.Equal("""
            using Contoso.Web;
            using OpenTelemetry;
            using OpenTelemetry.Metrics;
            using OpenTelemetry.Trace;

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = args,
            });

            // OpenTelemetry: sent to the address in OTEL_EXPORTER_OTLP_ENDPOINT, and nowhere without one.
            builder.Logging.AddOpenTelemetry(logging =>
            {
                logging.IncludeFormattedMessage = true;
                logging.IncludeScopes = true;
            });
            var openTelemetry = builder.Services.AddOpenTelemetry()
                .WithTracing(tracing => tracing.AddSource(builder.Environment.ApplicationName).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation())
                .WithMetrics(metrics => metrics.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeInstrumentation());
            if (builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] is { Length: > 0 })
            {
                openTelemetry.UseOtlpExporter();
            }
            builder.Services.AddCart();
            """, Insert(program, plan));
    }

    [Fact]
    public void A_worker_in_a_class_keeps_its_indentation_and_line_breaks()
    {
        const string program = "// The worker.\r\nnamespace Contoso.Worker;\r\n\r\nclass Program\r\n{\r\n    static void Main(string[] args)\r\n    {\r\n        HostApplicationBuilder host = Host.CreateApplicationBuilder(args);\r\n        host.Build().Run();\r\n    }\r\n}\r\n";
        var plan = TelemetrySetup.Plan(program)!;
        Assert.DoesNotContain("OpenTelemetry.Instrumentation.AspNetCore", plan.Packages);
        var text = Insert(program, plan);
        Assert.StartsWith("// The worker.\r\nusing Microsoft.Extensions.DependencyInjection;\r\n", text, StringComparison.Ordinal);
        Assert.Contains("using OpenTelemetry.Trace;\r\n\r\nnamespace Contoso.Worker;", text, StringComparison.Ordinal);
        Assert.Contains("\r\n        host.Logging.AddOpenTelemetry(logging =>\r\n        {\r\n            logging.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AspNetCore", text, StringComparison.Ordinal);
        Assert.Equal(text.Count(c => c == '\n'), text.Split("\r\n").Length - 1);
    }

    [Theory]
    [InlineData("var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddOpenTelemetry();\n")]
    [InlineData("Host.CreateDefaultBuilder(args).Build().Run();\n")]
    [InlineData("var builder = WebApplication.CreateBuilder(args")]
    [InlineData("")]
    public void A_file_that_is_set_up_or_has_no_builder_gets_nothing(string program) => Assert.Null(TelemetrySetup.Plan(program));
}
