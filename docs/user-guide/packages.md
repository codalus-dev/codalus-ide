# NuGet packages and .NET tools

Codalus IDE manages NuGet packages the way the classic IDE's NuGet Package Manager does. It works in trusted solutions. Feeds are searched by the build host with the NuGet that ships in your .NET SDK, so it uses the same `NuGet.Config` files, credentials and caches as `dotnet restore`.

## The NuGet Package Manager

Open it for a project with **Manage NuGet Packages…** (the project's or its Dependencies node's context menu, or the Project menu), or for the whole solution with **Manage NuGet Packages for Solution…** (the solution's context menu). It opens as a tab.

| Tab | Shows |
|---|---|
| **Browse** | Packages from your sources. Type to search; press `Enter` to search at once. Choose a source or *All sources*, and tick **Include prerelease** for previews. |
| **Installed** | The project's top-level packages and, below them, its **transitive packages**: those it gets without referencing them, each with what it comes from ([Where a package comes from](#where-a-package-comes-from)). |
| **Updates** | Packages with a newer version that your projects' [version ranges](#version-ranges) let in. Tick the ones to update and click **Update**. |
| **Consolidate** | (Solution only) Packages used at different versions in different projects. |

Each package in the list shows its version as a badge: the installed version with a check (green), then an available update in the accent color (**↑ 1.1.0**); a package you haven't installed shows its latest version. **prerelease**, **deprecated** and **vulnerable** badges sit under the version, outlined in amber and red. On the selected package the badges take the selection's text color, so they stay readable in every theme.

### Verified owners

A blue badge with a check after a package's ID means **nuget.org reserved the ID's prefix for one of the package's owners** (nuget.org's [ID prefix reservation](https://learn.microsoft.com/nuget/nuget-org/id-prefix-reservation)): only they can publish packages whose IDs start with it. Its tooltip says so; screen readers read it as "verified owner". It vouches for who holds the prefix, not for the **Authors** shown, which are free text, and it stays on a deprecated or vulnerable version (the owner is still verified).

The badge shows only when the package can be nobody else's copy:
- it comes from nuget.org itself (`https://api.nuget.org`). A mirror, a private feed or a feed with nuget.org as its upstream never shows it, even when it passes nuget.org's mark on, so if you reach nuget.org only through such a feed you won't see the badge;
- nuget.org is the only source that could provide it: you chose nuget.org in the source box (or it is your only enabled source), or **package source mapping** maps the ID to nuget.org alone. In *All sources* with several sources and no mapping, restore could take the same ID and version from any of them, so no badge shows.

Browse shows it in the list and in the details. Installed, Updates and Consolidate show no badge in their lists; their details ask nuget.org once, beside the details, and show it in the heading when the answer comes. **Offline**, or when nuget.org doesn't answer, no badge shows.

The **details** pane on the right shows the selected package:
- the version picker (the installed, latest, deprecated and vulnerable versions are marked, and for a project the versions that don't support its target frameworks, from the package's dependency groups; the details open on the newest version that does)
- **Install**, **Update** and **Uninstall** (at solution level, tick the projects first)
- description, authors, licence, publish date, downloads, project link and source
- dependencies per target framework
- deprecation (with the alternative package) and known vulnerabilities (with links to the advisories)
- the package's README

Packages that require **licence acceptance** ask before they are installed. After every change the edited projects are restored; progress and errors show at the top of the tab (**Show Output** opens View → Output → Restore).

The project file is edited exactly as `dotnet add package` and `dotnet remove package` would edit it, with its formatting kept.

To see a package's place in the whole solution, with every path to it, use the [dependency graph](architecture.md#the-dependency-graph).

### Where a package comes from

A project gets more packages than it references: its packages bring theirs, and so do the projects it references. Codalus IDE names the source of each one: the package or project **your project references itself** that brings it in. A package can have more than one.

- **In Solution Explorer**, a project's **Dependencies → Transitive Packages** lists them all by name, each with its version and, at the right, its source. The tooltip names every source. Expand a package to see the way to it, from your project's reference down to the package. A project with several target frameworks has a list under each. Search Solution Explorer for a package to find every project that gets it. The context menu has **Show in NuGet Package Manager** and **Show in Dependency Graph**.
- **In the package manager's Installed tab**, a project's transitive packages say *from …* under their names. **Group by: Source** puts them under each package and project that brings them in; one with several sources is under each. The filter box finds a source's name too: type a referenced project's name to see everything it brings.
- **Why is this package here?** in the details shows every way to the selected package as a tree. **Show in Dependency Graph** draws them for the whole solution, and **Show in Solution Explorer** goes to the package in the project's list.

The list comes from the last restore, so a project that isn't restored doesn't have one. Neither does a .NET Framework project with `packages.config`: that file names every package, whoever needs it.

### Version ranges

A version such as `1.7.0` means that version or later, so every newer one is an update. A range with an upper end, in the project or in `Directory.Packages.props`, holds back what's above it:
- a package pinned with `[1.7.0]` has no update
- one with `[1.0, 2.0)` is offered the newest version below 2.0

An update keeps the range's upper end: 1.5.0 is written as `[1.5.0, 2.0)`. To go past the range, choose the version in the details. A pinned package is then pinned to that one (`[1.8.0]`), and for a range the version is written by itself.

### Central Package Management

When a project manages versions centrally (`ManagePackageVersionsCentrally` in `Directory.Packages.props`):
- installing adds a reference without a version to the project, and the version to `Directory.Packages.props`
- changing a version changes the central `PackageVersion`, which every project using the package follows. Codalus IDE lists those projects and asks first; **Override in This Project** writes a `VersionOverride` instead (also available as a checkbox in the details)
- uninstalling removes the project's reference and keeps the central version, as the CLI does
- `GlobalPackageReference` packages are listed as *global* and are edited in `Directory.Packages.props`

### Offline

Setting **NuGet → Offline** limits the package manager to local sources (folders) and the global packages folder. Restore is not affected.

## Dependency Audit

**Project → Audit Dependencies** (also in the solution's context menu) checks every package of the solution at once, those that other packages bring in too:

| Tab | Shows |
|---|---|
| **All** | Every package and version the projects were restored with. |
| **Vulnerable** | Packages with a **known vulnerability**, and how severe it is. |
| **Deprecated** | Versions their owners deprecated, with the package to use instead when they name one. |
| **Outdated** | Packages your projects ask for that have a newer version supporting the projects' frameworks, within their [version ranges](#version-ranges). |
| **Different versions** | Packages that projects use at different versions. |
| **License** | Packages whose licence the solution doesn't allow, once you say [which ones it does](#allowed-licences). |

Each row has the package's licence and who uses it: the projects that ask for it, or *through* the package that brings it in. Select one for its advisories, the lowest newer version without a known vulnerability, and each project's use of it. The search box looks in packages, licences and projects; a click on a column's header sorts by it.

Known vulnerabilities come from the sources that publish them, as nuget.org does (`auditSources` in `NuGet.Config`, or your package sources). When none does, or you're [offline](#offline), the window says that they weren't checked. A project that hasn't been restored, or asks for a package that no source has, is named, with **Restore Packages**.

### Fixing what it finds

- **Fix Vulnerable Packages…** moves every vulnerable package to the lowest version without a known vulnerability. For one that another package brings in, it updates **the package that brings it in**, to the lowest version that brings in a safe one. When there's no such version, it adds a reference of its own for the vulnerable package.
- **Update Selected…** moves the ticked packages to their latest version, or, from its arrow, **To the Lowest Safe Version…**.

You see the changes first, with the files they're written to (`Directory.Packages.props` under [Central Package Management](#central-package-management)), and can untick any. What can't be updated is listed with the reason. Then the solution is restored and checked again.

### Bill of materials

**Export SBOM…** writes a software bill of materials of the solution, as CycloneDX 1.6 JSON or SPDX 2.3 JSON, whichever type you pick in the Save dialog: its projects and every restored package, with its version, licence, hash, and what depends on what. It holds no vulnerabilities: they change after the file is written, and the tools that read it look them up.

### Allowed licences

On the **License** tab, **Allowed Licenses…** lists the licences your packages have, to tick the ones the solution may use. From then on, packages with any other licence are marked. With an expression such as `MIT OR GPL-3.0-only`, one allowed side is enough; with `AND`, both must be allowed.

Some packages name no standard licence, only a file or a web page. They're marked too, for somebody to read it: then **Accept for This Version**, or tick several and **Accept Selected**. A new version is asked about again, since licences change.

The lists are the settings `nuget.allowedLicenses` and `nuget.acceptedLicensePackages`, kept in the solution's `.codalus/settings.json`, so the team shares them through Git.

### Warnings and agents

NuGet's own warnings about vulnerable packages (`NU1901` to `NU1904`) have **Show in Dependency Audit** in their menu in the Error List.

Agents can ask for the same findings ([tools for agents](ai.md#the-ides-tools)). Projects with a `packages.config` aren't checked, and the window names them ([Convert to SDK-style](net-framework.md#convert-to-sdk-style) moves their packages into the project file, where they are); nor are npm packages.

## Package sources

**Package Sources…** (Project menu, or the gear in the package manager) lists the sources of the solution's `NuGet.Config` files in priority order. You can:
- add, remove, rename, enable and disable sources, and change their order
- map package patterns to a source (**package source mapping**: `Contoso.*` restores only from that source; `*` matches everything)

With package source mapping, the package manager's search, the details' versions and the latest versions that **Installed** and **Updates** show leave out copies from sources an ID isn't mapped to, since restore would refuse them (and those sources aren't asked about it): with `Contoso.*` mapped to nuget.org, a local feed's `Contoso.Verified` build isn't offered.

Saving writes each change to the file that defines the source. New sources and mappings go into the solution folder's `nuget.config`, which is created when there is none, so your user-wide settings and other solutions don't change. Machine-wide sources are read-only.

**Private feeds:** credentials come from your `NuGet.Config` and from NuGet credential providers you installed (for example the Azure Artifacts credential provider).
- **Signing in:** when a feed refuses for want of a sign-in, the package manager shows **Sign In…** next to its error. You can also use Project → Packages and Tools → **Sign In to a Package Source…**.
- **Device codes:** the credential provider runs interactively. When it gives a device code, a notification shows it, and **Copy Code and Open Browser** takes you to the page.
- **After signing in:** the feed answers for the rest of the session. Most providers also keep the sign-in for later sessions and for restore.
- **Restore:** if a restore still can't reach the feed, run `dotnet restore --interactive` once in a terminal.

## Pack

**Pack** (the project's context menu, or Build → Pack Project) runs `dotnet pack` with the active configuration. The output goes to View → Output → Build, and a notification opens the folder with the new `.nupkg`.

Turn on **Validate the package** on the project's **Package** property page and `dotnet pack` checks the package too: that its frameworks fit together and, with a **Baseline version**, that it doesn't break the users of that release. A failed check is in the Error List as `CP0001` and up; double-click it to open its change in [API Changes](#compare-the-api-with-a-release).

## Compare the API with a release

**Project → Compare API with Released Version** (also in the project's context menu) builds a library and lists what changed in its public API since a release of its package, before you pack: every type and member that was added, removed or changed, and which of the changes **break** the code that uses the library.

| Tab | Shows |
|---|---|
| **All** | Every difference. |
| **Breaking** | Changes that stop code written or compiled against the release from working. |
| **Accepted** | Breaking changes you accepted, each with its reason. |
| **Added** | New types and members. One can break too: a class that implements an interface doesn't have its new member. |

Select a change for what it does to the library's users and for its declaration in the release and now, each with **Go to Definition** (the released one opens as read-only source). The breaking changes are also warnings in the Error List while the window is open; double-click one to select it in the window.

**What it compares with** is the version the project names for package validation (**Baseline version**, `PackageValidationBaselineVersion`), else the latest stable version on your package sources. **Change Baseline…** picks another version, or an assembly you built. Each framework of the project is compared with the one of the release that it would replace, and frameworks the project no longer supports are named, since dropping one breaks its users.

### Accepting a breaking change

When a break is intended, **Accept…** asks why and writes the change to the project's `CompatibilitySuppressions.xml`, with the reason above it. It's the .NET SDK's own file, so `dotnet pack` accepts the change too, on your machine and in CI. Tick several and use **Accept Selected…** to give one reason for all. **Undo Accept** takes a change out again. (If you let the SDK write the file again, with `GenerateCompatibilitySuppressionFile`, it leaves out the reasons.)

### Limits

- It needs the .NET 8 SDK or later, and a project that builds.
- The comparison is the SDK's, so it finds what the SDK's rules cover. Changed parameter names and attributes count only when the project turns their rules on (`ApiCompatEnableRuleCannotChangeParameterName`, `ApiCompatEnableRuleAttributesMustMatch`).
- Declarations and Go to Definition are for C# projects.

## .NET tools

**.NET Tools…** (Project menu) lists:
- the **local tools** of the nearest `.config/dotnet-tools.json` (from the solution folder upwards)
- your **global tools**

You can install (`id` or `id@version`), update, uninstall and restore tools, create a manifest, and open the manifest to edit it.

The classic IDE's Package Manager Console is not reproduced: packages are managed here, Entity Framework commands come with the data tooling, and `dotnet` commands run in a terminal.
