# Profiling and diagnostics

Codalus IDE profiles .NET programs with the runtime's own **EventPipe**, on Windows, macOS and Linux. The work happens in a separate process, `codalus-diaghost`, started the first time you use a profiling tool: a trace being read never slows the IDE down, and a large trace stays there while you look at it a view at a time. It's the **Profiling and diagnostics** [workload](settings.md#workloads): from 1.5 it's downloaded the first time you use one of these tools, after a question.

What you can profile: programs on .NET Core 3.0 or later (profiling from launch needs .NET 5 or later) running on this machine, and on Linux the .NET services of a compose app the IDE runs in fast mode, in their containers ([Containers](containers.md#compose)). Other programs in containers, in WSL or over SSH aren't reachable yet.

## The Performance Profiler

**Debug → Performance Profiler…** (`Alt+F2`) opens the profiler's page.

1. Choose the **tools**:
   - **CPU Usage**: where the time goes, sampled every millisecond on every managed thread.
   - **.NET Counters**: CPU, memory, garbage collections and exceptions over time.
   - **.NET Object Allocation**: the types allocated and the stacks that allocate them (the runtime samples an allocation about every 100 KB).
   - **Memory Usage**: heap snapshots you take while collecting (**Take Snapshot**), and a full dump to inspect objects (**Create Full Dump**).
   - **.NET Async**: async methods and tasks over time, the longest first.
   - **Threads and Contention**: who waits for which lock, the thread pool's injections, each thread's state over time.
   - **Exceptions**: first-chance exceptions over time, grouped by type and where they were thrown.
   - **File I/O**: bytes (and, except on macOS, operations) read and written over time.
   - **Activities**: HTTP requests, database commands and `Activity` spans.
2. Choose the **target**:
   - **The startup project**: it is built and started with its launch profile, and waits before its first line until the tools are attached, so its startup is in the profile too. It stops when you stop collecting.
   - **A running .NET process**: pick it from the list (type part of its name or its process id to filter). On Linux, the list starts with the .NET services of the compose app the IDE runs in fast mode (**back (compose service)**): the profiler reaches each one in its container through its diagnostic port, attached while it runs. File I/O and the full dump aren't available for a service. **Debug → Other Debug Targets → Profile Compose Service…** starts CPU Usage and .NET Counters on one directly.
3. **Start**. While collecting, the status bar says so; click it, or **Stop Collection** on the page or the Debug menu, to stop. A program that ends stops the collection too.

The session is saved in your solution's `.codalus/profiler` folder (one folder per session: `session.json`, `trace.nettrace` with the tools' events, `counters.json`, `heap-1.nettrace`… for snapshots, `full.dmp`), and its report opens. The page lists the saved sessions to open again or delete, and **Compare** shows the selected session against another one (the functions whose share changed most, and the heap's growth when both have snapshots); **Debug → Open Profiling Session…** opens one from anywhere, any `.nettrace` file recorded by another tool (such as `dotnet-trace`), a `.gcdump` file from `dotnet-gcdump`, or a dump with its heap (`.dmp`, or a Linux or macOS core dump), each of the last two in a report with only its Memory tab ([the Memory tab](#the-memory-tab)). Opening a `.gcdump` file anywhere else (File → Open, the Solution Explorer) does the same. You may want to add `.codalus/profiler/` to your `.gitignore`.

## The report

At the top, the **timeline** shows the CPU samples over the session: drag across it to look at part of the time only (Escape or **Clear Range** shows all of it). Choose a **thread**, or include **native code and waiting** (EventPipe can't tell a thread waiting from one running native code, so these samples are left out unless you ask). Every view follows these filters.

- **Call Tree**: the calls from the top down, each with its **total** (the samples with the call on the stack) and **self** (the samples running in it) shares. The hot path is expanded for you.
- **Bottom-Up**: the functions that use the CPU themselves, the hottest first; expand one to see who called it.
- **Functions**: every function by self time, with a search box. Select one to see **who calls it** and **what it calls**; double-click a caller or callee to move to it. **Go to Source** (or double-click, or Enter) opens the function at its hottest line.
- **Flame Graph**: each call is a bar as wide as its time, its callees below it. Hover a bar for its numbers, scroll the mouse wheel to zoom and drag to pan (Shift+wheel pans too). Double-click a bar (or select it and press Enter) to show only its calls; **Back** (Backspace) returns. With the keyboard: the arrow keys move between a bar's caller, its first callee and its neighbours; `+` and `-` zoom; Home shows it all. Your code is drawn in warm colours, the framework's in cool ones.
- **Hot Files**: the source files with samples; open one to see its **hot lines**.
- **Counters**: each counter's average, minimum, maximum and last value over the session.

When the session recorded allocations, contention or exceptions, **Stacks of** above the views switches all of them to those: the call tree, bottom-up view, functions and flame graph then count kilobytes allocated (with the allocated type as the last frame), microseconds waited for locks, or exceptions thrown (with their type as the last frame). The other tools have their own tabs:

- **Allocations**: the allocated types by kilobytes; expand one for the stacks that allocate it.
- **Memory**: a snapshot's types, the objects created and freed since another one, what each object keeps alive and why it's alive ([the Memory tab](#the-memory-tab)).
- **.NET Async**: tasks and async methods (named after the method, such as `Worker.FetchAsync`) with their duration on the session's time axis; select one for the stack that started it. Search by name.
- **Threads**: each thread over time (green: running managed code, grey: waiting or in native code, red: blocked on a lock), the stacks that waited for locks, and the thread pool's injections (in bold when it was starved or blocked).
- **Exceptions**: exceptions over time, then grouped by type and throw site with a message; double-click (or Enter) opens the line that threw.
- **File I/O**: read and write rates over the session. What the numbers count depends on the OS: on Windows all of the process's I/O (files, network, devices) with operation counts; on Linux the bytes through read and write calls (files, pipes and sockets) and the calls; on macOS the bytes read from and written to disk (cached reads don't count). Per-file detail needs kernel tracing, which isn't available.
- **Activities**: HTTP requests (the URL, status and time), database commands (from SqlClient, Entity Framework Core, and libraries that tag spans with `db.*`), or `Activity` spans nested under their parents, the longest first or in time order.
- **Events**: every event in the trace by provider and name (double-click one to list those), and the events themselves with their payloads, filtered by provider, name, text and the timeline's range. **Export for Speedscope** and **Export Chromium Trace** write the current stack profile for [speedscope.app](https://www.speedscope.app) or Perfetto and the browsers' trace viewers (the Chromium export includes the spans, requests and commands); **Save Trace As** copies the `.nettrace`.

### The Memory tab

Pick a snapshot and what to compare it with (**Compare with**). With a baseline (by default the snapshot before), the two are compared object by object: each type shows how many of its objects are **new** (created since the baseline and still alive) and how many of the baseline's were **freed**, the most new bytes first, and the line above the list sums up the objects created, freed and kept. Without one, they are listed by size, with two numbers each: **Size**, the bytes of the type's own objects, and **Retained**, what its objects keep alive together, which is what a garbage collection would free if they were gone. **Sort by retained size** (on by default) puts the types that keep the most alive first. Each row starts with the type's name; a long one ends in "…", with the whole name in its tooltip, and a narrow list scrolls sideways to the numbers.

The retained sizes come from the heap's **dominator tree**, computed in the diagnostics host when a snapshot opens; the line next to the view says how many objects a root reaches and how long it took. Choose **Dominator tree** instead of **Types** to see it: at the top the objects that keep the most alive on their own, each expandable to the objects only it keeps alive, with the share of the heap it retains. A large cache, an event that holds every subscriber, a list that is never cleared: each one is a single node near the top.

How objects are told apart: while Memory Usage collects, Codalus IDE records where each garbage collection moves the objects it keeps (**Debugging → Record Object Moves for Comparing Snapshots**, on by default; the session keeps them in `moves.nettrace`), and follows each object of the earlier snapshot to its address in the later one. So an object that survived is never counted as new, even when the collector moved it, and a new object at a freed one's address is new. When the moves aren't there (the setting is off, the snapshots aren't the session's own, such as the full dump's heap, or events were lost), the objects are matched instead, by type, size and the objects that reference them, and the summary says that it's a match and why.

**What holds the new objects** (with a baseline, once the snapshot is analyzed) lists, for the new objects that are still alive, the nearest object above them in the dominator tree that was already in the baseline: the one older object that keeps them alive, with how many new objects and bytes it keeps, the most first. That is usually the leak's owner, the cache, list or event the new objects were added to. Select one for its shortest paths to roots. New objects held by more than one older object together, or by roots only, are counted on the line **the roots, or more than one older object**.

Select a type for:
- **who holds it**: the types whose objects reference its objects, up to the root (a static, a stack, a GC handle…) that keeps them alive;
- **its objects**, the most retained first (their address, size and retained size); with a baseline, only its new objects;
- for the selected object, or a node selected in the dominator tree, **its shortest paths to roots**: one path through each of its referrers (up to ten), each step an object, ending at its root. Snapshots don't record fields; a dump does, so its paths name the field that holds each object (`Dictionary._entries`, `EventHandler._invocationList`), and a `.gcdump` ends each path at the static, local or handle that roots it.

A large heap needs memory to analyze: about 80 bytes for each object, on top of the snapshot. Above **Debugging → Heap Analysis Memory Limit (MB)** (a quarter of this machine's memory when it's 0, the default), the tab asks first: the types are listed by size, and **Analyze Anyway** computes the rest.

When the session has a full dump, **Retained Sizes of the Full Dump** opens its heap as another snapshot, with field names on its paths; **Inspect Objects in the Full Dump** opens the dump to look at objects and their fields, and its Heap tab's **Retained Sizes and Paths to Roots** brings you back here. The **memory_snapshot** tool of AI Chat answers with the same analysis: the types and the single objects that keep the most alive, each object with its path to a root. It also keeps its snapshot and records the moves after it, so **memory_compare**, called after the program has done the work that leaks, answers with the objects created and freed since, by type, and what holds the new ones, each with its path to a root ([AI](ai.md)).

**Send to Agent**, above the views, asks your coding agent to make the hot path faster, with the top functions of the time range and thread you selected ([Send to Agent](ai.md#send-to-agent)).

**Hot lines**: while a report is open, the editor shows, in the gutter of each file with samples, the share of the samples with that line on the stack, over a bar that is redder the more of them ran on the line itself. Hover it for the numbers. **Debug → Show Hot Lines in the Editor** (or the report's check box) hides or shows them; closing the report removes them. Lines come from the program's symbols (`.pdb`) next to it, so they match the build you profiled.

## The Diagnostic Tools window

**Debug → Windows → Diagnostic Tools** (`Ctrl+Alt+F2`). While it is open, it follows the program you run (`Ctrl+F5`) or debug (`F5`):
- **CPU**, **GC Heap** and **Working Set** over the last minute, with exceptions marked on the CPU chart and garbage collections on the heap chart;
- **Events**: each garbage collection (its generation, reason and duration) and each exception (type and message), the newest first;
- **Counters**: the runtime's counters, live.

**Record CPU Profile** records a CPU profile of the program until you press it again (or the program ends), then opens its report. To have the window open when debugging starts, turn on **Debugging → Show Diagnostic Tools When Debugging Starts**.

## The .NET Counters window

**View → Other Windows → .NET Counters** watches the counters of any .NET process, like `dotnet-counters`:
1. Choose the process in the box at the toolbar's start: type its id or (part of) its name, or open the box and pick one of the running .NET processes, which shows as its name and id (`WebApi (48213)`). The box lists them the first time it opens; the refresh button next to it lists them again.
2. Name the **EventSources** whose counters to watch (`System.Runtime` by default), and any **meters** (`System.Diagnostics.Metrics`), comma-separated. `Name[a;b]` watches only the counters or instruments `a` and `b`, as in `System.Runtime[cpu-usage;working-set], MyApp[orders.placed]`.
3. Set the interval in seconds (the **Every … s** box) and **Start**; the stop button ends it.

Meters show counters as their change per interval, gauges as their value, and histograms as their 50th, 95th and 99th percentiles. The export button writes **CSV**, one row per value (seconds, provider, counter, tags, unit, kind, value); its arrow offers **Export JSON** too, each counter's values.

## The Requests window

**Debug → Windows → Requests** lists each request your ASP.NET Core app serves, the newest first, with the database commands it ran. While the window is open it follows the app you run (`Ctrl+F5`), debug (`F5`) or profile on this machine, the app **Start with Hot Reload** runs under `dotnet watch` (**App (dotnet watch, 4242)**: the app's process, not the watcher's, from the .NET 11 SDK on; after a restart for an edit, the new process), an Aspire AppHost's project resources (**Contoso.Api (Aspire resource, 4242)**: by the project's name, where the Aspire window shows the resource's; run or debugged with the AppHost), and on Linux the .NET services of the compose app the IDE runs in fast mode (**web (compose service)**: through the diagnostic port its runtime connects to, as the [profiler reaches a service](containers.md); debugged or not); when several run, a box at the toolbar's start picks one. Nothing is added to the app or its project: the window reads the events the app already raises (ASP.NET Core's hosting events, EF Core's and SqlClient's commands through .NET's diagnostic events, and the database spans of `ActivitySource`s such as Npgsql's) over a diagnostics session that starts when the window opens and stops when you close it or the app ends. Requests served before the window opened aren't known.

Each request shows its time, method, path and query, the route template of the endpoint that handled it (the [Endpoints Explorer](web.md#the-endpoints-explorer)'s), its status, its duration, its commands' count and total time, and its marks:
- **N+1**: the same command (its values and literals aside) run five times or more in one request, as a loop that queries once per row does;
- **slow commands** (100 ms or more) and **slow** requests (1 s or more);
- **failed commands**, and an **exception** that ended the request (a 500, say).

The thresholds are settings: **Debugging → Requests: Repeated Commands Marked as N+1**, **Requests: Slow Command (ms)** and **Requests: Slow Request (ms)**. Filter by path, route, method or status, or tick **Marked only**.

Select a request to see its commands in order: when each started in the request, how long it took, its rows (the rows changed, or those read where the provider counts them), its marks and its text; the first marked one is selected. The selected command shows its full text and its parameters. Their values show when the app logs them, as EF Core does with `EnableSensitiveDataLogging()` (usually in Development only); otherwise each shows as `?`. Double-click a command, or **Open in Query Editor**, to run it against one of your connections. **Go to Endpoint** (or double-click the request) opens the endpoint's handler, **Copy as .http** copies the request for a [`.http` file](web.md#http-files), on the address the app listens on, and **Copy** copies the request and its commands as text. The window keeps the latest 1,000 requests of the app it follows: picking another app starts an empty list, and the same app restarting (after an edit under Hot Reload, say) keeps it.

Agents read the same list with the `app_requests` tool ([ai.md](ai.md#the-ides-tools)). To hand one request to your agent, choose **Send to Agent** in its menu or its details ([Send to Agent](ai.md#send-to-agent)); the menu also goes to the endpoint and copies the request.

Not available yet: apps on a remote machine, apps the IDE didn't start, compose services on macOS and Windows or on an engine in WSL (Docker Desktop's file sharing doesn't carry the diagnostic port's socket), and apps `dotnet watch` runs with the .NET 10 SDK (its Hot Reload agent doesn't say the app's process id) or in a console window or the integrated terminal (`run.console`, where the agent's word doesn't reach the IDE).

## The OpenTelemetry window

**Debug → Windows → OpenTelemetry** (from 1.9) shows the traces, logs and metrics that your app exports with [OpenTelemetry](https://opentelemetry.io/docs/languages/dotnet/), as Aspire's dashboard does for an Aspire app. No collector or container is needed, and nothing leaves your machine.

Open the window, then run (`Ctrl+F5`), debug (`F5`) or **Start with Hot Reload**. Codalus IDE gives the app the window's address, so an app that uses the OTLP exporter needs no change. When nothing can arrive, the window says why:

- **The app started before the window opened**: **Restart** starts it again.
- **It doesn't use OpenTelemetry**: **Set Up OpenTelemetry…** adds the packages and a few lines after your `Program.cs` creates its builder (`WebApplication.CreateBuilder` or `Host.CreateApplicationBuilder`). You see all of it before it's applied. The app then exports only when it's given an address, so it sends nothing when it runs elsewhere.
- **It has an address of its own** (`OTEL_EXPORTER_OTLP_ENDPOINT`, in its launch profile or your environment): it keeps it. Remove it to see the telemetry here.
- **It's an Aspire app**: its telemetry goes to Aspire's dashboard.

The window has three lists. Search looks in names, messages and attributes, and the box beside the list's name picks one service.

- **Traces**: the newest first, each with its services, duration, spans and errors. Select one to see its spans as bars over time, also across the services it called, and a span's attributes and events. The error button leaves only the traces with errors.
- **Logs**: from a level up, each with its category, its values and the exception's stack trace.
- **Metrics**: each instrument's latest value, a counter's rate a second, a histogram's average and 95th percentile, and a chart of the selected one.

**Go to Source** opens the line that threw the exception, the endpoint that served the request, or the class that wrote the log. **Show Logs** lists a trace's logs, and **Show Trace** goes from a log to its trace. **Copy as .http** copies a request for a [`.http` file](web.md#http-files).

The window keeps the latest 10,000 spans and 10,000 logs, up to 200 MB together, and says when older ones were left out. Closing it ends the receiver and forgets them. Agents read the same lists with the `app_telemetry` tool ([ai.md](ai.md#the-ides-tools)).

Not available yet: apps in containers or on a remote machine, and apps the IDE didn't start.

## Good to know

- Profiling the startup project builds it, so it needs a trusted solution; attaching to a running process doesn't.
- The Requests window lists a request within about a second and a half of its end: the runtime hands its events over in batches, and the window waits for the next one.
- Stacks are managed code only: time spent in the runtime itself or in native libraries shows up under the managed code that called it.
- A heap snapshot runs a full garbage collection that pauses the program while the heap is walked.
- Snapshots are kept as `.nettrace` files of the runtime's heap events. `dotnet-gcdump`'s `.gcdump` files open too; neither records fields, so their paths name the objects without the fields that hold them (a dump's name both).
- Recording the moves makes each garbage collection a little longer while Memory Usage collects. Without them (the setting off, a `.gcdump`, a dump, snapshots of different sessions), snapshots are compared by matching: objects of the same type and size under matching referrers are paired, which is a likely pairing, not proof, and a list of identical objects whose members were swapped reads as kept.
- **What holds the new objects** names one older object only when it alone keeps them: new objects reachable through two older objects (an object in a list and in an event, say) are counted on the roots' line.

## Benchmarks

Projects that reference **BenchmarkDotNet** get a stopwatch in the gutter of each `[Benchmark]` method and of each class with benchmarks. Click it to run that benchmark (or the class's): the project is built in Release by the IDE's build (after a restore or build in progress, its errors in the **Error List**) and run with BenchmarkDotNet, its output goes to the **Benchmarks** output, and the results open in **View → Other Windows → Benchmarks**, a page among the documents (mean, error, standard deviation, allocations). The window lists the solution's benchmarks (double-click one to open it), runs all of them or the selected one, chooses BenchmarkDotNet's **job** (Dry for a quick check, Short by default, Medium or Default for numbers to trust) and whether to run **in process** (faster, no separate build). Select a result for its **history**: every earlier run of that benchmark, with the change from the run before, kept in `.codalus/benchmarks/history.json`. Running benchmarks builds and runs your code, so it needs a trusted solution.
