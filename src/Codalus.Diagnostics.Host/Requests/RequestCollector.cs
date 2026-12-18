using System.Globalization;
using System.Text.RegularExpressions;
using Codalus.Diagnostics.Protocol;

namespace Codalus.Diagnostics.Host.Requests;

/// <summary>
/// One event a requests session reads (M73): a DiagnosticSource event (<see cref="Source"/> is its listener's name,
/// <see cref="Name"/> its event's), an <c>Activity</c>'s stop (<see cref="RequestCollector.ActivityStop"/>), or a log
/// message of EF Core's (<see cref="RequestCollector.Log"/>), with the arguments the session's specs ask for, when it
/// was written and on which thread.
/// </summary>
internal sealed record RequestEvent(string Source, string Name, IReadOnlyDictionary<string, string> Arguments, DateTimeOffset Time, int Thread);

/// <summary>
/// Puts a requests session's events together into requests (M73, ADR 0137): ASP.NET Core's hosting start and stop
/// events open and close a request; EF Core's and SqlClient's command events, unhandled exceptions and other
/// <c>Activity</c> stops belong to the open request whose trace id their current <c>Activity</c> has (the app's own spans
/// in a request share it). A request is handed out a moment after its stop (<see cref="Settle"/>), so that what the
/// stream delivers just after it still lands; what arrives later, or outside any request, is dropped. Not thread-safe:
/// one session's events arrive on one thread, and its flushes take <see cref="Drain"/> under the session's lock.
/// </summary>
internal sealed partial class RequestCollector
{
    public const string AspNetCore = "Microsoft.AspNetCore";
    public const string EntityFramework = "Microsoft.EntityFrameworkCore";
    public const string SqlClient = "SqlClientDiagnosticListener";

    /// <summary>The <see cref="RequestEvent.Name"/> of an <c>Activity</c>'s stop; its source is the ActivitySource's name.</summary>
    public const string ActivityStop = "Activity/Stop";

    /// <summary>The <see cref="RequestEvent.Source"/> of a log message (EF Core's <c>CommandExecuted</c>, event 20101).</summary>
    public const string Log = "log";

    /// <summary>The most requests open at once; past it the oldest is dropped (one that never stops: a stream, a socket).</summary>
    public const int MaxOpen = 1000;

    /// <summary>How long a stopped request waits for what the stream delivers after its stop.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(100);

    private readonly List<OpenRequest> _open = [];
    private readonly Dictionary<string, OpenCommand> _commands = new(StringComparer.Ordinal);
    private readonly Dictionary<int, (DateTimeOffset At, IReadOnlyList<AppParameter> Parameters)> _logged = [];
    private readonly Dictionary<int, (DateTimeOffset At, OpenCommand Command)> _executed = [];
    private readonly List<(OpenRequest Request, long Stopped)> _stopped = [];

    /// <summary>The DiagnosticSource bridge's <c>FilterAndPayloadSpecs</c> for a requests session.</summary>
    public static readonly string Specs = string.Join("\r\n",
        AspNetCore + "/Microsoft.AspNetCore.Hosting.HttpRequestIn.Start:-Method=Request.Method;Path=Request.Path;PathBase=Request.PathBase;Query=Request.QueryString;TraceId=*Activity.TraceId;SpanId=*Activity.SpanId",
        AspNetCore + "/Microsoft.AspNetCore.Hosting.HttpRequestIn.Stop:-Status=Response.StatusCode;TraceId=*Activity.TraceId;SpanId=*Activity.SpanId;Duration=*Activity.Duration",
        AspNetCore + "/Microsoft.AspNetCore.Hosting.UnhandledException:-Exception=exception;TraceId=*Activity.TraceId",
        AspNetCore + "/Microsoft.AspNetCore.Diagnostics.UnhandledException:-Exception=exception;TraceId=*Activity.TraceId",
        AspNetCore + "/Microsoft.AspNetCore.Diagnostics.HandledException:-Exception=exception;TraceId=*Activity.TraceId",
        EntityFramework + "/Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting:-Id=CommandId;Text=Command.CommandText;Database=Command.Connection.Database;TraceId=*Activity.TraceId",
        EntityFramework + "/Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted:-Id=CommandId;Duration=Duration;Result=Result;Method=ExecuteMethod",
        EntityFramework + "/Microsoft.EntityFrameworkCore.Database.Command.CommandError:-Id=CommandId;Duration=Duration;Error=Exception.Message",
        EntityFramework + "/Microsoft.EntityFrameworkCore.Database.Command.DataReaderDisposing:-Id=CommandId;Reads=ReadCount",
        SqlClient + "/Microsoft.Data.SqlClient.WriteCommandBefore:-Id=OperationId;Text=Command.CommandText;Database=Command.Connection.Database;TraceId=*Activity.TraceId",
        SqlClient + "/Microsoft.Data.SqlClient.WriteCommandAfter:-Id=OperationId",
        SqlClient + "/Microsoft.Data.SqlClient.WriteCommandError:-Id=OperationId;Error=Exception.Message",
        SqlClient + "/System.Data.SqlClient.WriteCommandBefore:-Id=OperationId;Text=Command.CommandText;Database=Command.Connection.Database;TraceId=*Activity.TraceId",
        SqlClient + "/System.Data.SqlClient.WriteCommandAfter:-Id=OperationId",
        SqlClient + "/System.Data.SqlClient.WriteCommandError:-Id=OperationId;Error=Exception.Message",
        "[AS]*/Stop:-TraceId;SpanId;Kind;DisplayName;Duration;Status;Tags=TagObjects.*Enumerate");

    /// <summary>Requests open now (tests).</summary>
    internal int OpenCount => _open.Count;

    public void Add(RequestEvent e, long now)
    {
        var args = e.Arguments;
        switch (e.Source)
        {
            case AspNetCore when e.Name.EndsWith(".HttpRequestIn.Start", StringComparison.Ordinal):
                Start(e);
                break;
            case AspNetCore when e.Name.EndsWith(".HttpRequestIn.Stop", StringComparison.Ordinal):
                Stop(e, now);
                break;
            case AspNetCore when e.Name.EndsWith("Exception", StringComparison.Ordinal):
                if (RequestOf(args) is { } failed && FirstLines(Value(args, "Exception")) is { } exception && !failed.Exceptions.Contains(exception))
                {
                    failed.Exceptions.Add(exception);
                }

                break;
            case EntityFramework or SqlClient when e.Name.EndsWith(".CommandExecuting", StringComparison.Ordinal) || e.Name.EndsWith(".WriteCommandBefore", StringComparison.Ordinal):
                CommandStart(e);
                break;
            case EntityFramework or SqlClient:
                CommandEnd(e);
                break;
            case Log:
                if (Value(args, "Message") is { } message && ParametersOf(message) is { } parameters)
                {
                    // EF Core logs a command just before its CommandExecuted event, on the same thread.
                    if (_executed.Remove(e.Thread, out var executed) && executed.Command.Parameters is null && e.Time - executed.At < TimeSpan.FromSeconds(1))
                    {
                        executed.Command.Parameters = parameters;
                    }
                    else
                    {
                        _logged[e.Thread] = (e.Time, parameters);
                    }
                }

                break;
            default:
                if (e.Name == ActivityStop)
                {
                    Span(e);
                }

                break;
        }
    }

    /// <summary>The requests that stopped at least <see cref="Settle"/> ago (by <paramref name="now"/>, in ticks of <see cref="Environment.TickCount64"/>); all of them with <paramref name="all"/>.</summary>
    public IReadOnlyList<AppRequest> Drain(long now, bool all = false)
    {
        var result = new List<AppRequest>();
        var settle = (long)Settle.TotalMilliseconds;
        _stopped.RemoveAll(s =>
        {
            if (!all && now - s.Stopped < settle)
            {
                return false;
            }

            result.Add(s.Request.ToRecord());
            foreach (var command in s.Request.Commands)
            {
                if (command.Id is { } id)
                {
                    _commands.Remove(id);
                }
            }

            return true;
        });
        return result;
    }

    private void Start(RequestEvent e)
    {
        var args = e.Arguments;
        if (Value(args, "TraceId") is not { } trace || Value(args, "SpanId") is not { } span)
        {
            return;
        }

        if (_open.Count >= MaxOpen)
        {
            _open.RemoveAt(0);
        }

        var path = (Value(args, "PathBase") ?? string.Empty) + (Value(args, "Path") ?? "/");
        _open.Add(new OpenRequest(trace, span, e.Time, Value(args, "Method") ?? "?", path, Value(args, "Query")));
    }

    private void Stop(RequestEvent e, long now)
    {
        var args = e.Arguments;
        var span = Value(args, "SpanId");
        var index = _open.FindLastIndex(r => r.SpanId == span);
        if (index < 0)
        {
            return;
        }

        var request = _open[index];
        _open.RemoveAt(index);
        request.Status = int.TryParse(Value(args, "Status"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var status) ? status : null;
        request.Duration = Milliseconds(Value(args, "Duration")) ?? (e.Time - request.StartedAt).TotalMilliseconds;
        _stopped.Add((request, now));
    }

    private void CommandStart(RequestEvent e)
    {
        var args = e.Arguments;
        if (RequestOf(args) is not { } request || Value(args, "Text") is not { } text)
        {
            return;
        }

        var command = new OpenCommand(Value(args, "Id"), e.Time, (e.Time - request.StartedAt).TotalMilliseconds, text.Trim(), Value(args, "Database"), e.Source == EntityFramework ? "EF Core" : "SqlClient");
        request.Commands.Add(command);
        if (command.Id is { } id)
        {
            _commands[id] = command;
        }
    }

    private void CommandEnd(RequestEvent e)
    {
        var args = e.Arguments;
        if (Value(args, "Id") is not { } id || !_commands.TryGetValue(id, out var command))
        {
            return;
        }

        if (e.Name.EndsWith(".DataReaderDisposing", StringComparison.Ordinal))
        {
            command.Reads = int.TryParse(Value(args, "Reads"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var reads) ? reads : null;
            return;
        }

        command.Duration = Milliseconds(Value(args, "Duration")) ?? (e.Time - command.Started).TotalMilliseconds;
        if (Value(args, "Error") is { } error)
        {
            command.Error = error;
        }

        if (Value(args, "Method") == "ExecuteNonQuery" && int.TryParse(Value(args, "Result"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var affected) && affected >= 0)
        {
            command.RowsAffected = affected;
        }

        if (e.Source == EntityFramework && e.Name.EndsWith(".CommandExecuted", StringComparison.Ordinal))
        {
            if (_logged.Remove(e.Thread, out var logged) && e.Time - logged.At < TimeSpan.FromSeconds(1))
            {
                command.Parameters = logged.Parameters;
            }
            else
            {
                _executed[e.Thread] = (e.Time, command);
            }
        }
    }

    private void Span(RequestEvent e)
    {
        var args = e.Arguments;
        if (RequestOf(args) is not { } request || Value(args, "SpanId") == request.SpanId)
        {
            return; // the request's own Activity
        }

        var duration = Milliseconds(Value(args, "Duration")) ?? 0;
        var start = (e.Time - request.StartedAt).TotalMilliseconds - duration;
        var tags = Tags(Value(args, "Tags"));
        var statement = tags.FirstOrDefault(t => t.Key is "db.query.text" or "db.statement").Value;
        if (statement is { Length: > 0 })
        {
            // A provider's own command span (Npgsql's): a command, unless EF Core or SqlClient reported the same one.
            if (!request.Commands.Any(c => c.Source is "EF Core" or "SqlClient" && string.Equals(c.Text, statement.Trim(), StringComparison.Ordinal) && Math.Abs(c.Offset - start) < Math.Max(5, duration)))
            {
                var status = Value(args, "Status");
                request.Commands.Add(new OpenCommand(null, e.Time, start, statement.Trim(), tags.FirstOrDefault(t => t.Key is "db.namespace" or "db.name").Value, e.Source)
                {
                    Duration = duration,
                    Error = status == "Error" ? tags.FirstOrDefault(t => t.Key is "error.type" or "exception.message").Value ?? status : null,
                });
            }

            return;
        }

        request.Spans.Add(new AppSpan(
            start,
            duration,
            Value(args, "DisplayName") ?? e.Source,
            e.Source.Length > 0 ? e.Source : null,
            Value(args, "Kind"),
            Value(args, "Status") is { } st && st != "Unset" ? st : null,
            tags.Count == 0 ? null : string.Join(", ", tags.Select(t => t.Key + "=" + t.Value))));
    }

    private OpenRequest? RequestOf(IReadOnlyDictionary<string, string> args) =>
        Value(args, "TraceId") is { } trace ? _open.FindLast(r => r.TraceId == trace) : null;

    private static string? Value(IReadOnlyDictionary<string, string> args, string key) =>
        args.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

    /// <summary>A <see cref="TimeSpan"/> as the bridge writes it (<c>00:00:00.0031498</c>), in milliseconds.</summary>
    internal static double? Milliseconds(string? text) =>
        TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span) ? span.TotalMilliseconds : null;

    /// <summary>An exception's <c>ToString()</c> up to its stack: its type and message.</summary>
    internal static string? FirstLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var stack = text.IndexOf("\n   at ", StringComparison.Ordinal);
        var head = (stack < 0 ? text : text[..stack]).TrimEnd('\r', '\n', ' ');
        return head.Length > 2000 ? head[..2000] + "…" : head;
    }

    /// <summary>
    /// <c>TagObjects.*Enumerate</c>: the tags' <c>KeyValuePair.ToString()</c>s joined by commas,
    /// <c>[db.system, sqlite],[db.statement, SELECT a, b FROM t]</c>.
    /// </summary>
    internal static IReadOnlyList<KeyValuePair<string, string>> Tags(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        return [.. TagPattern().Matches(text).Select(m => new KeyValuePair<string, string>(m.Groups["k"].Value, m.Groups["v"].Value))];
    }

    /// <summary>
    /// The parameters in EF Core's <c>Executed DbCommand</c> log message:
    /// <c>[Parameters=[@p0='1', @p1='a' (Size = 1)], CommandType=…</c>. A value of <c>?</c> is one the app doesn't log
    /// (EF Core without <c>EnableSensitiveDataLogging</c>): its name only. Null when the message has no parameter list.
    /// </summary>
    internal static IReadOnlyList<AppParameter>? ParametersOf(string message)
    {
        const string Marker = "[Parameters=[";
        var start = message.IndexOf(Marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += Marker.Length;
        var end = message.IndexOf("], CommandType=", start, StringComparison.Ordinal);
        var list = end < 0 ? message[start..] : message[start..end];
        var parameters = new List<AppParameter>();
        foreach (Match match in ParameterPattern().Matches(list))
        {
            var value = match.Groups["value"].Value.Replace("''", "'", StringComparison.Ordinal);
            var details = match.Groups["details"].Value.Trim();
            parameters.Add(new AppParameter(match.Groups["name"].Value, match.Groups["null"].Success ? "NULL" : value == "?" ? null : value, details.Length == 0 ? null : details));
        }

        return parameters;
    }

    [GeneratedRegex(@"\[(?<k>[^,\[\]]+), (?<v>.*?)\](?=,\[|$)", RegexOptions.Singleline)]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"(?<name>[^\s=,\[\]]+)=(?:'(?<value>(?:[^']|'')*)'|(?<null>NULL))(?<details>(?: \([^)]*\))*)")]
    private static partial Regex ParameterPattern();

    private sealed class OpenRequest(string traceId, string spanId, DateTimeOffset startedAt, string method, string path, string? query)
    {
        public string TraceId { get; } = traceId;

        public string SpanId { get; } = spanId;

        public DateTimeOffset StartedAt { get; } = startedAt;

        public int? Status { get; set; }

        public double Duration { get; set; }

        public List<OpenCommand> Commands { get; } = [];

        public List<AppSpan> Spans { get; } = [];

        public List<string> Exceptions { get; } = [];

        public AppRequest ToRecord() => new(
            TraceId + "-" + SpanId,
            StartedAt,
            method,
            path,
            query,
            Status,
            Duration,
            [.. Commands.OrderBy(c => c.Offset).Select(c => c.ToRecord())],
            [.. Spans.OrderBy(s => s.OffsetMilliseconds)],
            [.. Exceptions]);
    }

    private sealed class OpenCommand(string? id, DateTimeOffset started, double offset, string text, string? database, string source)
    {
        public string? Id { get; } = id;

        public DateTimeOffset Started { get; } = started;

        public double Offset { get; } = offset;

        public string Text { get; } = text;

        public string Source { get; } = source;

        public double? Duration { get; set; }

        public int? Reads { get; set; }

        public int? RowsAffected { get; set; }

        public string? Error { get; set; }

        public IReadOnlyList<AppParameter>? Parameters { get; set; }

        public AppCommand ToRecord() => new(Offset, Duration, Text, database, Source, Reads, RowsAffected, Error, Parameters);
    }
}
