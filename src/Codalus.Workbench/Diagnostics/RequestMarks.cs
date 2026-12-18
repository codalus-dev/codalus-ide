using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Codalus.Diagnostics.Protocol;

namespace Codalus.Workbench.Diagnostics;

/// <summary>What the Requests window marks (M73, D65): settings, read when a request is shown.</summary>
public sealed record RequestThresholds(int RepeatedCommands = RequestThresholds.DefaultRepeatedCommands, double SlowCommandMilliseconds = RequestThresholds.DefaultSlowCommandMilliseconds, double SlowRequestMilliseconds = RequestThresholds.DefaultSlowRequestMilliseconds)
{
    public const string RepeatedCommandsSetting = "requests.repeatedCommands";
    public const string SlowCommandSetting = "requests.slowCommandMilliseconds";
    public const string SlowRequestSetting = "requests.slowRequestMilliseconds";

    public const int DefaultRepeatedCommands = 5;
    public const double DefaultSlowCommandMilliseconds = 100;
    public const double DefaultSlowRequestMilliseconds = 1000;
}

/// <summary>Why a command is marked.</summary>
[Flags]
public enum CommandMarks
{
    None = 0,

    /// <summary>The same command (its literals aside) ran <see cref="RequestThresholds.RepeatedCommands"/> times or more in the request: an N+1.</summary>
    Repeated = 1,

    Slow = 2,

    Failed = 4,
}

/// <summary>
/// A request's marks: slow (<see cref="RequestThresholds.SlowRequestMilliseconds"/>), failed (a 5xx status or an
/// unhandled exception), its repeated commands (N+1: how many groups, how many commands), and each command's marks.
/// </summary>
public sealed record RequestAnalysis(bool Slow, bool Failed, int RepeatedGroups, int RepeatedCommands, int SlowCommands, int FailedCommands, double CommandMilliseconds, IReadOnlyList<CommandMarks> Commands)
{
    public bool HasRepeated => RepeatedGroups > 0;
}

/// <summary>The Requests window's marks (M73, D65): N+1, slow commands and requests, failures.</summary>
public static partial class RequestMarks
{
    public static RequestAnalysis Analyze(AppRequest request, RequestThresholds thresholds)
    {
        var marks = new CommandMarks[request.Commands.Count];
        var groups = 0;
        var repeated = 0;
        foreach (var group in request.Commands.Select((c, i) => (Key: Normalize(c.Text), Index: i)).GroupBy(c => c.Key, StringComparer.Ordinal))
        {
            var indexes = group.Select(g => g.Index).ToList();
            if (indexes.Count >= Math.Max(2, thresholds.RepeatedCommands))
            {
                groups++;
                repeated += indexes.Count;
                foreach (var index in indexes)
                {
                    marks[index] |= CommandMarks.Repeated;
                }
            }
        }

        var slow = 0;
        var failed = 0;
        var total = 0d;
        for (var i = 0; i < marks.Length; i++)
        {
            var command = request.Commands[i];
            total += command.DurationMilliseconds ?? 0;
            if (command.DurationMilliseconds >= thresholds.SlowCommandMilliseconds)
            {
                marks[i] |= CommandMarks.Slow;
                slow++;
            }

            if (command.Error is not null)
            {
                marks[i] |= CommandMarks.Failed;
                failed++;
            }
        }

        return new RequestAnalysis(
            request.DurationMilliseconds >= thresholds.SlowRequestMilliseconds,
            request.Status >= 500 || request.Exceptions.Count > 0,
            groups,
            repeated,
            slow,
            failed,
            total,
            marks);
    }

    /// <summary>
    /// A command's text with its literals as <c>?</c> (strings, numbers, a list of them as one), and its white space
    /// collapsed: the same query run for different values reads the same.
    /// </summary>
    public static string Normalize(string text)
    {
        var result = StringLiteral().Replace(text, "?");
        result = NumberLiteral().Replace(result, "?");
        result = ValueList().Replace(result, "(?)");
        return Whitespace().Replace(result, " ").Trim();
    }

    /// <summary>
    /// The rows a command's reads found: EF Core counts every read of the results, the one that found their end too,
    /// so <c>n</c> reads are <c>n - 1</c> rows unless the app stopped reading early; one read is none or one.
    /// </summary>
    public static string? RowsText(AppCommand command) => command switch
    {
        { RowsAffected: { } affected } => affected.ToString(CultureInfo.CurrentCulture),
        { Reads: >= 2 and var reads } => (reads - 1).ToString(CultureInfo.CurrentCulture),
        { Reads: 1 } => "0–1",
        { Reads: 0 } => "0",
        _ => null,
    };

    /// <summary>The request as one line of a <c>.http</c> file at <paramref name="host"/> (<c>http://localhost:5000</c>).</summary>
    public static string HttpRequest(AppRequest request, string host) =>
        $"{request.Method} {host.TrimEnd('/')}{request.Path}{request.Query}\n";

    /// <summary>A request, its marks and its commands as text (the <c>app_requests</c> tool, Copy).</summary>
    public static string Describe(AppRequest request, RequestThresholds thresholds, bool commands)
    {
        var analysis = Analyze(request, thresholds);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{request.Method} {request.Path}{request.Query} → {request.Status?.ToString(CultureInfo.InvariantCulture) ?? "?"} in {request.DurationMilliseconds:0.#} ms, {request.Commands.Count} commands ({analysis.CommandMilliseconds:0.#} ms)");
        var marks = new List<string>();
        if (analysis.HasRepeated)
        {
            marks.Add($"N+1: {analysis.RepeatedCommands} repeated commands in {analysis.RepeatedGroups} group(s)");
        }

        if (analysis.Slow)
        {
            marks.Add("slow");
        }

        if (analysis.Failed)
        {
            marks.Add("failed");
        }

        if (analysis.SlowCommands > 0)
        {
            marks.Add($"{analysis.SlowCommands} slow command(s)");
        }

        if (analysis.FailedCommands > 0)
        {
            marks.Add($"{analysis.FailedCommands} failed command(s)");
        }

        if (marks.Count > 0)
        {
            text.Append(" [").Append(string.Join("; ", marks)).Append(']');
        }

        text.Append('\n');
        foreach (var exception in request.Exceptions)
        {
            text.Append("  exception: ").Append(exception.ReplaceLineEndings(" ")).Append('\n');
        }

        if (commands)
        {
            for (var i = 0; i < request.Commands.Count; i++)
            {
                var command = request.Commands[i];
                text.Append(CultureInfo.InvariantCulture, $"  {i + 1}. +{command.OffsetMilliseconds:0.#} ms, {command.DurationMilliseconds?.ToString("0.##", CultureInfo.InvariantCulture) ?? "?"} ms, {command.Source}");
                if (RowsText(command) is { } rows)
                {
                    text.Append(", rows ").Append(rows);
                }

                if (analysis.Commands[i] != CommandMarks.None)
                {
                    text.Append(" [").Append(analysis.Commands[i].ToString().ToLowerInvariant()).Append(']');
                }

                text.Append(": ").Append(Whitespace().Replace(command.Text, " ").Trim());
                if (command.Parameters is { Count: > 0 } parameters)
                {
                    text.Append(" (").Append(string.Join(", ", parameters.Select(p => p.Name + "=" + (p.Value ?? "?")))).Append(')');
                }

                if (command.Error is { } error)
                {
                    text.Append(" error: ").Append(error);
                }

                text.Append('\n');
            }
        }

        return text.ToString();
    }

    [GeneratedRegex(@"N?'(?:[^']|'')*'")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"(?<![\w@:$.])-?\d+(?:\.\d+)?(?![\w.])")]
    private static partial Regex NumberLiteral();

    [GeneratedRegex(@"\(\s*\?(?:\s*,\s*\?)+\s*\)")]
    private static partial Regex ValueList();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

/// <summary>Which of the solution's endpoints (the Endpoints Explorer's) served a request: its route template, for Go to Endpoint.</summary>
public static class RouteTemplates
{
    /// <summary>
    /// The index of the endpoint in <paramref name="endpoints"/> (its HTTP methods, <c>*</c> for any, and its route
    /// template) that best matches <paramref name="method"/> <paramref name="path"/>: the one with the most literal
    /// segments, then the fewest catch-alls; null when none matches.
    /// </summary>
    public static int? Match(string method, string path, IReadOnlyList<(string Methods, string Route)> endpoints)
    {
        int? best = null;
        var bestScore = int.MinValue;
        for (var i = 0; i < endpoints.Count; i++)
        {
            var (methods, route) = endpoints[i];
            if (!AcceptsMethod(methods, method) || Score(route, path) is not { } score)
            {
                continue;
            }

            if (score > bestScore)
            {
                (best, bestScore) = (i, score);
            }
        }

        return best;
    }

    private static bool AcceptsMethod(string methods, string method) =>
        methods is "*" or "" || methods.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(method, StringComparer.OrdinalIgnoreCase);

    /// <summary>How well <paramref name="route"/> matches <paramref name="path"/> (null: not at all).</summary>
    internal static int? Score(string route, string path)
    {
        var template = route.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var segments = Uri.UnescapeDataString(path).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var score = 0;
        var s = 0;
        for (var t = 0; t < template.Length; t++)
        {
            var part = template[t];
            if (part.StartsWith("{*", StringComparison.Ordinal))
            {
                return score - 1; // a catch-all takes the rest
            }

            if (s >= segments.Length)
            {
                // What's left must be optional parameters (or ones with a default).
                return template.Skip(t).All(p => p.StartsWith('{') && (p.Contains("?}", StringComparison.Ordinal) || p.Contains('=', StringComparison.Ordinal))) ? score : null;
            }

            if (part.Contains('{', StringComparison.Ordinal))
            {
                if (!SegmentMatches(part, segments[s]))
                {
                    return null;
                }
            }
            else if (string.Equals(part, segments[s], StringComparison.OrdinalIgnoreCase))
            {
                score += 2;
            }
            else
            {
                return null;
            }

            s++;
        }

        return s == segments.Length ? score : null;
    }

    /// <summary>A segment with parameters (<c>{id:int}</c>, <c>{name}.{ext}</c>) against a path segment; only the <c>int</c>, <c>long</c>, <c>guid</c>, <c>bool</c>, <c>alpha</c> constraints are checked.</summary>
    private static bool SegmentMatches(string part, string segment)
    {
        var pattern = new StringBuilder("^");
        var at = 0;
        while (at < part.Length)
        {
            var open = part.IndexOf('{', at);
            if (open < 0)
            {
                pattern.Append(Regex.Escape(part[at..]));
                break;
            }

            pattern.Append(Regex.Escape(part[at..open]));
            var close = part.IndexOf('}', open);
            if (close < 0)
            {
                return false;
            }

            var body = part[(open + 1)..close];
            var constraint = body.Split(':').Skip(1).FirstOrDefault()?.Split('(')[0].TrimEnd('?');
            pattern.Append(constraint switch
            {
                "int" or "long" => @"-?\d+",
                "guid" => "[0-9A-Fa-f-]{32,36}",
                "bool" => "(?i:true|false)",
                "alpha" => "[A-Za-z]+",
                _ => ".+?",
            });
            at = close + 1;
        }

        return Regex.IsMatch(segment, pattern.Append('$').ToString(), RegexOptions.None, TimeSpan.FromMilliseconds(100));
    }
}
