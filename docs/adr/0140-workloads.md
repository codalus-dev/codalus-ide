# 0140. Workloads: parts of the IDE picked at setup and downloaded on demand

- **Status:** accepted (2026-12-20; issue #821 and the maintainer's answers, D68: ADR 0119's components as the mechanism; a feature of a workload that isn't here stays visible and asks at its first use; none picked by default at setup; six workloads; the offline routes ADR 0119 already has; an upgrade from 1.4 offers every workload, checked (2026-12-21, after the first nightly downloaded them all without asking); a version that adds workloads offers them, marked New, with "Don't show this again" (2026-12-21); Tools → Components becomes Workloads and Components)
- **Date:** 2026-12-20
- **Deciders:** maintainer
- **Builds on:** ADR 0119 (components downloaded on first use), ADR 0061 (components and offline layouts), ADR 0029 (self-update), ADR 0028 (the pipeline)
- **Amends:** ADR 0119 (its components were the parts of other platforms and remote machines; a package now leaves out parts of its own platform too)

## Context

ADR 0119 moved what only remote and device work needs out of the packages. What's left is the IDE every user installs, and a third of it serves features only some users have: in 1.4.0's Linux x64 package, unpacked,

| Folder | MB | What uses it |
|---|---|---|
| `datahost/` | 81 | the Database Explorer, query editors, table data, schema compare, the SQL language server |
| `mauipreviewer/` | 46 | the .NET MAUI XAML Previewer, and the live agent in MAUI apps (`liveagent/`) |
| `t4host/` | 29 | running T4 text templates |
| `diaghost/` | 20 | the Performance Profiler, Diagnostic Tools, counters, memory snapshots, dumps, the Requests window |
| `gdscripthost/` | 6 | GDScript editing |

182 of about 516 MB. On Windows, `wpfpreviewer/` (with the live agent for Windows Forms and WinUI 3 apps) and `winformsdesigner/` are another such group. The rest (the shell, the build, C#, markup, debug, plugin and C# Interactive hosts, the built-in plugins) is what a .NET developer needs on the first day.

## Decision

**A workload** is one of these groups: an id stable across versions, the host folders it takes out of the package, a name, a one-line description and what its question says it is for (`Workloads.All`, `src/Codalus.Workbench/Components/Workloads.cs`).

| Id | Name | Folders | Platforms |
|---|---|---|---|
| `data` | Data | `datahost/` | all |
| `data-cloud` | Cloud and NoSQL databases | `datahost-cloud/` | all (added 2026-12-21: see below) |
| `maui` | .NET MAUI | `mauipreviewer/` | all |
| `profiling` | Profiling and diagnostics | `diaghost/` | all |
| `godot` | Godot | `gdscripthost/` | all |
| ~~`t4`~~ | ~~T4 text templates~~ | ~~`t4host/`~~ | ~~all~~ (back in the packages, in `lshost/`, 2026-12-21: see below) |
| ~~`desktop`~~ | ~~Windows desktop designers~~ | ~~`wpfpreviewer/`, `winformsdesigner/`~~ | ~~Windows~~ (back in the Windows packages, 2026-12-21: see below) |

C# Interactive (`replhost/`, 32 MB) stays: the maintainer's choice, as it's part of the C# experience. (Since 2026-12-21 it is in `lshost/`, below.)

**Each workload is an ADR 0119 component of its platform**: `workload-<id>` in `components.json`, the asset `codalus-workload-<id>-<version>-<rid>.tar.gz` with one top folder, `codalus-workload-<id>/`, holding the host folders as they are next to the shell. `eng/package.sh` moves them out of the published app into that asset, with its SHA-256 and size in the package's index, for a release's packages only (`CODALUS_COMPONENTS` set): a source build, `dotnet publish`, a local package and the update test's packages carry every workload, as before. The release publishes the assets next to the packages, so an installed IDE downloads its own version's, checked against the SHA-256 it was packaged with, into `<cache>/codalus-components/` like any other part. An update fetches the downloaded ones for the new version before its restart (ADR 0119's prefetch), and the old version's are removed.

**Where a host is.** Each host's lookup (`DataHostLaunch`, `DiagnosticsHostLaunch`, `GDScriptHostLaunch`, `TextTemplatingHostLaunch`, `PreviewService`, `WinFormsDesignerService`) asks `Workloads.HostFolder(folder)`: next to the shell when it is there, else the downloaded workload's folder. An environment variable that names a host (`CODALUS_WPF_PREVIEWER`, `CODALUS_MAUI_PREVIEWER`…) still comes first.

**A feature of a workload that isn't here stays visible** (its menus, commands and windows), and its first use asks once: "*Feature* needs the *Name* workload (*N* MB), which this installation downloads once from its release. Download now?" with Download, Always Download and Cancel, ADR 0119's question and its `components.download` setting. Before a service starts its host, it calls `Workloads.EnsureAsync`; a language server's descriptor has a `Prepare` step (`LanguageServiceDescriptor.Prepare`) that does the same for GDScript. Cancel isn't asked again until the next start, and the feature says the workload isn't downloaded and where to get it (`Workloads.MissingMessage`). A lookup that can't wait (the live agent a run puts into a MAUI, WPF, Windows Forms or WinUI app) starts the question and the download in the background, for the next run. Two features that need one workload share its download.

**The choices are kept** in the state folder's `workloads.json` (`WorkloadChoices`): the workloads picked at setup, downloaded from Tools → Workloads and Components or agreed to at a question. One of them that isn't in the cache (a cleared cache, a new version whose prefetch failed) is downloaded again without a question; Remove takes it off the list.

**The setup** (M46) gets a Workloads page: each workload a card with its icon, name, size and description, none checked, under two headings with their counts (apps and games: MAUI, Godot, the desktop designers; data and tools: Data, Profiling, T4), with a details pane at the right that lists what's checked and the total download (the maintainer's design, after an installer's workloads screen), so a new user downloads what they pick at the end of the setup, or nothing. A package that carries every workload (a build from source) has no such page.

**An upgrade from 1.4** offers every workload, checked. 1.4's update can't prefetch them (it doesn't know they exist), so 1.5's first start, for a user data folder used before and with no `workloads.json`, opens **Choose Workloads** before the start window: the setup's cards (`WorkloadPickerView`) with every workload the package offers checked, since the user had them all, the total download, **Download** and **Skip**. Download agrees to the checked ones and downloads them in the background; Skip, or closing the window, agrees to none, so each feature asks at its first use. Either records the choice, so it isn't asked again. A start that opens something (a solution, git's merge tool, `--wait`), automation and `--skip-setup` don't show it: the next start that opens nothing does. A new folder agrees to none, and its setup has the Workloads step. *(Amended 2026-12-21: the first version downloaded every workload in the background without asking, which left a user who wanted few with nothing to choose until Tools → Workloads and Components.)*

**A version that adds workloads** offers them the same way. `workloads.json` also lists the workloads the user has been offered (`seen`): the setup, Choose Workloads and its own creation record every workload the package offers. A file without the list (written by a 1.5 nightly before it existed) was offered 1.5's first six (`WorkloadChoices.FirstWorkloads`). At a start, a workload offered that isn't in `seen` and isn't here opens Choose Workloads before the start window, with the workloads agreed to checked and the new ones clear and marked **New** (a badge on the card, and in its name for a screen reader), headed "New workloads". Download agrees to what's checked; Skip, or closing, leaves what was agreed to. Either records them all as seen, so each is offered once. The window's **Don't show this again** turns off `workloads.offerNew` (Options → Environment → Components, on by default): new workloads are then left to their features' questions. The same starts as above wait for one that opens nothing. *(Added 2026-12-21, the maintainer's ask.)*

**The Windows desktop designers are back in the Windows packages** (2026-12-21, the maintainer's choice). Their asset was 0.3 MB compressed: the WPF previewer and the Windows Forms designer are framework-dependent hosts on the Windows Desktop runtime the user already has, so a download question cost more than it saved. `desktop` is no longer a workload (`Workloads.All`, `eng/package.sh`, the size gate's list); a `workloads.json` that agreed to it keeps the id, which nothing reads, and `WorkloadChoices.FirstWorkloads` still lists it as offered.

**One copy of the C# compiler** (2026-12-21, the maintainer's choice). `lshost/`, `replhost/` and `t4host/` each carried Roslyn (about 27 MB apiece), at the same versions. C# Interactive and the T4 host are now published into `lshost/` (`HelperProcess` `Folder="lshost"`), next to the language service, so they share its assemblies; `SharedLibrariesTests` checks that the three take the same version of every library they share, since the last one copied would win. What's left of T4 without Roslyn is about 2 MB, so `t4` is no longer a workload either: T4 templates run without a download, as before 1.5, and `t4` stays in `WorkloadChoices.FirstWorkloads` as offered, like `desktop`. A package is about 27 MB smaller unpacked than with `replhost/`, and a user who wanted T4 downloads 12 MB less.

**Data is split in two** (2026-12-21, the maintainer's choice). About 37 of Data's 81 MB were the NoSQL drivers and the cloud's SDKs (AWS, Azure Identity and Cosmos DB, MongoDB, Redis, Cassandra, Snowflake's own), which most users of the Database Explorer, who use SQL Server, PostgreSQL, MySQL or SQLite, never load. **Data** keeps the SQL engines (SQL Server, PostgreSQL, MySQL and MariaDB, SQLite, DuckDB, ClickHouse); **Cloud and NoSQL databases** (`data-cloud`) has MongoDB, Redis, Cassandra, Cosmos DB, DynamoDB, Snowflake and Redshift (`DataEngines.IsCloud`), the Azure and AWS sign-ins (an Entra ID token for Azure SQL, an RDS token for PostgreSQL and MySQL on AWS) and the explorer's Azure and AWS nodes (`data/cloudDiscover`). It isn't a process of its own: `src/Codalus.Data.Cloud` is a library the data host loads (`Cloud/CloudPart.cs`, the `ICloudPart` it implements), built against the host and published into `datahost-cloud/` with only the files `datahost/` doesn't have (`CodalusDataCloudOwnFiles`), so the two share one copy of the protocol and of what both use, and `SharedLibrariesTests` checks that they take the same versions. The host loads it into its own context, its dependencies resolved from its folder by its `deps.json` (`AssemblyDependencyResolver`), when a request first needs it; the shell sends the folder (`data/cloudPart`) after asking for the workload (`DataService`, "Connecting to cloud and NoSQL databases needs…"). A new user picks it at setup like the others; a user who had Data before is offered it as **New** (above). `CODALUS_DATAHOST_CLOUD` points a development data host at its build.

**Offline**, a workload goes the ways ADR 0119's parts go: the offline layout (Export), Import Downloaded Component, and `CODALUS_COMPONENTS_SOURCE`. Nothing new.

**Tools → Components becomes Tools → Workloads and Components**, with two tabs. **Workloads** has the setup's cards (`WorkloadPickerView`, one view for both), each with its state; checking one downloads it and clearing one removes it (frees its folder in the cache); the details pane lists each change with the total download and the space freed, and **Apply Changes** applies them together, asking before it removes anything. **Individual components** has the other parts and the offline routes.

**The size gate** (ADR 0002) measures the package without the workloads: `binary-size` leaves their folders out of `shell_mb` and `shell_zip_mb`, and reports each as `workload_<id>_mb`.

## Consequences

- A new install on Linux x64 is about 180 MB smaller unpacked; a Windows one more, with the desktop designers.
- A feature of a workload that isn't downloaded takes one question and a download the first time, and needs the release's host (GitHub) or an offline route. A machine without either has the features of the workloads it was given only.
- A workload's host runs from the cache folder instead of the install folder. On macOS it is outside the signed app bundle: the hosts are framework-dependent .NET hosts with an apphost signed by `dotnet publish`, and a file the IDE downloads itself isn't quarantined, so Gatekeeper doesn't check it. The SHA-256 in the signed package is what vouches for it, as for ADR 0119's parts.
- The packages' smoke test downloads the workloads it uses from the package's own assets (`CODALUS_COMPONENTS_SOURCE`), so every release proves the split.
- More workloads can follow the same way (a candidate: the web language servers, already downloaded on first use by ADR 0061).
