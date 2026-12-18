# 0137. The Requests window

- **Status:** accepted (M73a, 2026-12-16; D65's defaults, under the maintainer's standing go-ahead for the milestones, pending their review)
- **Date:** 2026-12-16
- **Deciders:** maintainer
- **Builds on:** [ADR 0044](0044-diagnostics-host-and-trace-processing.md) (`codalus-diaghost` and its EventPipe sessions), [ADR 0046](0046-profiler-tools.md) (the Activities tab's HTTP requests and database commands), [ADR 0099](0099-the-ides-tools-for-agents-round-2.md) (the runtime tools for agents)

## Context

M18b's Activities tab lists a recorded session's HTTP requests and database commands after the fact. M73 shows them live, per request, while a web app is being written: which commands a request ran, how long each took, how many rows came back, and whether a loop ran the same query once per row. D65 asked three things: whether parameter values are shown, which events are read, and the marks' defaults.

What an ASP.NET Core app already raises, with nothing added to it:
- **ASP.NET Core's hosting events** through `DiagnosticListener` (`Microsoft.AspNetCore.Hosting.HttpRequestIn.Start`/`Stop`, `UnhandledException`), whose payload is the `HttpContext`; its `Activity` carries the trace and span ids. The runtime's `Microsoft-Diagnostics-DiagnosticSource` EventSource bridges any `DiagnosticListener` event into EventPipe, fetching the properties a filter spec names (`Request.Method`, `*Activity.TraceId`), non-public ones included.
- **EF Core's and SqlClient's command events** on the same bridge (`CommandExecuting`/`Executed`/`Error`, `DataReaderDisposing` with the reads, `WriteCommandBefore`/`After`/`Error`), each in the request's `Activity`.
- **`ActivitySource` spans** (Npgsql's, HttpClient's, the app's own) through the bridge's `[AS]*/Stop`, with their tags; a database span has `db.query.text` (or the older `db.statement`).
- **Parameter values** are nowhere in those events. EF Core puts them in its `Executed DbCommand` log message (event 20101) when the app turns on `EnableSensitiveDataLogging`, and `?` otherwise; `Microsoft-Extensions-Logging` carries the formatted message over EventPipe.

Two findings shaped the session. The runtime writes EventPipe buffers every 100 ms, but TraceEvent's reader hands events on only at a sequence point or at the first event of a thread in a flush, so a quiet app's last request waited for its next one. And ASP.NET Core's `Activity` has no `http.route` tag in .NET 10, so the route template isn't in the events.

## Decisions

1. **The session runs in `codalus-diaghost`** (`diag/requests/start`, `RequestSession`, `RequestCollector`): the bridge with the specs above, `Microsoft-Extensions-Logging`'s formatted messages of `Microsoft.EntityFrameworkCore.Database.Command` at Information, and `Microsoft.AspNetCore.Hosting`'s counters once a second, whose events are the steady tick that hands the reader's events on. One second is the Diagnostic Tools' interval, so the two sessions don't fight over it. The host puts each request together from its start and stop (by span id), adds the commands and spans of its trace, settles 100 ms after its end for late events, and sends the requests that ended every 200 ms. Nothing listens while the window is closed, and nothing is added to the app or its project.
2. **Parameter values are shown when the app logs them** (D65 (1)), paired with their command by thread and order (the log message comes just before `CommandExecuted`, on the same thread). Without the app's logging the values aren't in any event, so the setting D65 proposed for them has nothing to turn on: there is none, and a value the app didn't log reads `?`, saying why.
3. **Both event families** (D65 (2)): EF Core's and SqlClient's diagnostic events, and the `ActivitySource`s' database spans for providers that have no `DiagnosticListener` (Npgsql). A span whose command EF Core already reported (the same text, started together) isn't counted twice; other spans are listed under the request.
4. **The marks** (D65 (3)) are the workbench's (`RequestMarks`), so the window, Copy and the agents' tool agree: N+1 is the same command, its literals and numbers normalized, run five times or more in a request; slow is 100 ms for a command and 1 s for a request; failed is a status of 500 or more, an exception, or a command's error. The thresholds are settings.
5. **The route template comes from the Endpoints Explorer**: the IDE matches the request's method and path against the solution's endpoints (`RouteTemplates`: literal segments first, constraints checked, catch-alls last), the followed app's project first.
6. **The window follows an app as the Diagnostic Tools window does**: while it's open, the newest app debugged, profiled or run on this machine, keeping the one it follows while it runs, with a picker when there are several; closing the window ends the session (a new `LayoutManager.ToolWindowClosed`).
7. **`app_requests` reads** (D52's kinds): it opens the window, which starts listening, and answers with the requests since then; the text is `RequestMarks.Describe`, through the same redaction as every tool's answer.

## Consequences

- A request shows within about a second and a half of its end (the tick, plus the settle), not the 500 ms M73's plan proposed; the budget proposal is updated.
- Requests served before the window opened aren't known; the tool says so.
- Compose services and Aspire resources (through the diagnostic port, as profiling does), apps under `dotnet watch` (whose process is the watcher), remote machines and apps the IDE didn't start are M73b's (`TODO(issue)`).
- M73b (2026-12-16): a target is identified by its diagnostic port or its process id (`RequestTarget.Key`). A compose service in fast mode is followed through the socket its runtime connects to (`DiagnosticsTarget.Socket`, Linux only, as profiling), its title naming no process; an app under `dotnet watch` by the id its Hot Reload agent reports (SDK 11 on), offered while that app runs and replaced by the next process after a restart; an Aspire project resource run without the debugger is labeled as one (with the debugger it is a debugged process already). Remote machines, compose services where the engine can't share a Unix socket, and apps the IDE didn't start stay deferred (`TODO(issue)`).
- The event shapes are .NET 10's ASP.NET Core and EF Core 10's; each newer version gets the fixture's test.
