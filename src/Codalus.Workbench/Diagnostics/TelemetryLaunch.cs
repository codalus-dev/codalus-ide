using Codalus.Workbench.Build;

namespace Codalus.Workbench.Diagnostics;

/// <summary>What a run that is about to start sends its OpenTelemetry to (M80, ADR 0166).</summary>
/// <param name="Plan">The plan, with the receiver's address when the app has none of its own.</param>
/// <param name="OwnEndpoint">The address the app is set to already, which it keeps; null when it got the IDE's.</param>
public sealed record TelemetryLaunch(LaunchPlan Plan, string? OwnEndpoint)
{
    private const string ResourceVariable = "OTEL_RESOURCE_ATTRIBUTES";

    /// <summary>The variables that name an exporter's address: one for everything, or one for a signal.</summary>
    private static readonly string[] s_endpoints = [TelemetryReceiver.EndpointVariable, "OTEL_EXPORTER_OTLP_TRACES_ENDPOINT", "OTEL_EXPORTER_OTLP_LOGS_ENDPOINT", "OTEL_EXPORTER_OTLP_METRICS_ENDPOINT"];

    /// <summary>
    /// How often the exporters send, in milliseconds: every second, as Aspire sets it for its dashboard, instead of five
    /// seconds for spans and logs and a minute for metrics.
    /// </summary>
    private static readonly (string Name, string Value)[] s_intervals = [("OTEL_BSP_SCHEDULE_DELAY", "1000"), ("OTEL_BLRP_SCHEDULE_DELAY", "1000"), ("OTEL_METRIC_EXPORT_INTERVAL", "1000")];

    /// <summary>
    /// Points the run at <paramref name="endpoint"/> through the variables every OpenTelemetry SDK reads, so an app that
    /// already exports needs no change. What the launch profile, or the environment the IDE itself runs in, sets stays.
    /// </summary>
    public static TelemetryLaunch Apply(LaunchPlan plan, string endpoint, string service, Func<string, string?>? inherited = null)
    {
        inherited ??= Environment.GetEnvironmentVariable;
        string? Set(string name) => (plan.Environment.TryGetValue(name, out var value) ? value : inherited(name)) is { Length: > 0 } set ? set : null;
        if (s_endpoints.Select(Set).FirstOrDefault(e => e is not null) is { } own)
        {
            return new TelemetryLaunch(plan, own);
        }

        var variables = new Dictionary<string, string>(plan.Environment, StringComparer.Ordinal) { [TelemetryReceiver.EndpointVariable] = endpoint };
        if (Set(TelemetryReceiver.ServiceNameVariable) is null && Set(ResourceVariable)?.Contains("service.name=", StringComparison.Ordinal) != true)
        {
            variables[TelemetryReceiver.ServiceNameVariable] = service;
        }

        foreach (var (name, value) in s_intervals)
        {
            if (Set(name) is null)
            {
                variables[name] = value;
            }
        }

        return new TelemetryLaunch(plan with { Environment = variables }, null);
    }
}
