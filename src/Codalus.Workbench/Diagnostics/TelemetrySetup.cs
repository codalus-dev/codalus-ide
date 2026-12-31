using System.Text.RegularExpressions;

namespace Codalus.Workbench.Diagnostics;

/// <summary>Text to insert before a line (0-based) of a file.</summary>
public sealed record TelemetryInsertion(int Line, string Text);

/// <summary>What sets OpenTelemetry up: the packages the project needs, and the text the file that starts the app gets.</summary>
public sealed record TelemetrySetupPlan(IReadOnlyList<string> Packages, IReadOnlyList<TelemetryInsertion> Insertions);

/// <summary>
/// Adds OpenTelemetry to an app that doesn't use it (M80, ADR 0166): the packages, and the lines in the file that creates
/// the app's builder, as Aspire's service defaults write them. The app exports only when
/// <see cref="TelemetryReceiver.EndpointVariable"/> says where to, so it sends nothing when it runs without the IDE.
/// </summary>
public static partial class TelemetrySetup
{
    public const string ExporterPackage = "OpenTelemetry.Exporter.OpenTelemetryProtocol";

    private static IReadOnlyList<string> Packages(bool web) =>
    [
        ExporterPackage,
        "OpenTelemetry.Extensions.Hosting",
        .. web ? ["OpenTelemetry.Instrumentation.AspNetCore"] : Array.Empty<string>(),
        "OpenTelemetry.Instrumentation.Http",
        "OpenTelemetry.Instrumentation.Runtime",
    ];

    /// <summary>
    /// The lines for <paramref name="program"/>, after the statement that creates its builder; null when it creates none
    /// that is known (<c>WebApplication.CreateBuilder</c>, <c>Host.CreateApplicationBuilder</c>), or sets OpenTelemetry up already.
    /// </summary>
    public static TelemetrySetupPlan? Plan(string program)
    {
        if (program.Contains("AddOpenTelemetry(", StringComparison.Ordinal) || Builder().Match(program) is not { Success: true } builder || StatementEnd(program, builder.Index + builder.Length) is not { } end)
        {
            return null;
        }

        var newLine = program.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var name = builder.Groups["name"].Value;
        var indent = builder.Groups["indent"].Value;
        var web = builder.Groups["web"].Success;
        var source = web ? "AddAspNetCoreInstrumentation()." : string.Empty;
        string[] lines =
        [
            string.Empty,
            $"// OpenTelemetry: sent to the address in {TelemetryReceiver.EndpointVariable}, and nowhere without one.",
            $"{name}.Logging.AddOpenTelemetry(logging =>",
            "{",
            "    logging.IncludeFormattedMessage = true;",
            "    logging.IncludeScopes = true;",
            "});",
            $"var openTelemetry = {name}.Services.AddOpenTelemetry()",
            $"    .WithTracing(tracing => tracing.AddSource({name}.Environment.ApplicationName).{source}AddHttpClientInstrumentation())",
            $"    .WithMetrics(metrics => metrics.{source}AddHttpClientInstrumentation().AddRuntimeInstrumentation());",
            $"if ({name}.Configuration[\"{TelemetryReceiver.EndpointVariable}\"] is {{ Length: > 0 }})",
            "{",
            "    openTelemetry.UseOtlpExporter();",
            "}",
        ];
        var after = LineOf(program, end) + 1;
        var code = string.Concat(lines.Select(l => (l.Length == 0 ? l : indent + l) + newLine));

        // The builder's line is the file's last, without a line break of its own.
        var isLast = program.IndexOf('\n', end) < 0;
        var usings = Usings(program, builder.Index, web, newLine);
        return new TelemetrySetupPlan(Packages(web), [.. usings is null ? [] : new[] { usings }, new TelemetryInsertion(after, isLast ? newLine + code : code)]);
    }

    /// <summary>The namespaces the file doesn't have yet, after its last using or before its first line of code.</summary>
    private static TelemetryInsertion? Usings(string program, int before, bool web, string newLine)
    {
        var present = UsingDirective().Matches(program[..before]);
        string[] needed = [.. web ? [] : new[] { "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Logging" }, "OpenTelemetry", "OpenTelemetry.Metrics", "OpenTelemetry.Trace"];
        var missing = needed.Where(n => present.All(p => p.Groups["name"].Value != n)).ToList();
        if (missing.Count == 0)
        {
            return null;
        }

        var text = string.Concat(missing.Select(n => $"using {n};{newLine}"));
        if (present.Count > 0)
        {
            return new TelemetryInsertion(LineOf(program, present[^1].Index) + 1, text);
        }

        var lines = program.Split('\n');
        var line = 0;
        while (line < lines.Length && lines[line].TrimStart('\uFEFF', ' ', '\t') is var start && (start.StartsWith("//", StringComparison.Ordinal) || start.StartsWith('#')))
        {
            line++;
        }

        return new TelemetryInsertion(line, line < lines.Length && lines[line].Trim().Length == 0 ? text : text + newLine);
    }

    /// <summary>The end of the statement whose arguments start at <paramref name="at"/> (after the opening parenthesis).</summary>
    private static int? StatementEnd(string text, int at)
    {
        var depth = 1;
        for (var i = at; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(' or '{' or '[':
                    depth++;
                    break;
                case ')' or '}' or ']':
                    depth--;
                    break;
                case ';' when depth == 0:
                    return i;
                default:
                    break;
            }

            if (depth < 0)
            {
                return null;
            }
        }

        return null;
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n');

    [GeneratedRegex(@"^(?<indent>[ \t]*)(?:var|WebApplicationBuilder|HostApplicationBuilder)[ \t]+(?<name>\w+)\s*=\s*(?:(?<web>WebApplication)\.Create(?:Slim)?Builder|Host\.CreateApplicationBuilder)\s*\(", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Builder();

    [GeneratedRegex(@"^(?:global[ \t]+)?using[ \t]+(?<name>[A-Z][\w.]*)[ \t]*;", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex UsingDirective();
}
