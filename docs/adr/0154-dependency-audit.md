# 0154. The dependency audit: NuGet in the build host, fixes at the package that brings a vulnerable one in

- **Status:** accepted (2026-12-24; the maintainer's answers to D75)
- **Date:** 2026-12-24
- **Deciders:** maintainer
- **Builds on:** ADR 0012 (packages through the SDK's NuGet in the build host), ADR 0004 (trusted folders)

## Context

The NuGet Package Manager marks a vulnerable, deprecated or outdated package one project at a time. Most vulnerable packages are ones the user never asked for: another package brings them in, and nothing said which one to update. The licences of the whole graph weren't shown anywhere, and nothing wrote a bill of materials.

What was found:
- `dotnet list package` answers one question per process (`--vulnerable`, `--deprecated` and `--outdated` exclude each other), says neither which package brings a transitive one in nor its licence, and reads the same assets files and the same vulnerability database that the build host's NuGet reads.
- NuGet publishes its known vulnerabilities as one database per source (`VulnerabilityInfo`), so checking every package costs one download, not one request per package.
- Of the vulnerable packages of a small web solution, all but one were transitive, and three updates of direct references removed them all.

## Decision

**The audit runs in the build host**, with the SDK's NuGet client, as the package manager does: same sources, sign-ins, source mapping and offline setting. `packages/audit` reads each project's `project.assets.json` for the packages and who uses them, the vulnerability databases of the audit sources (`auditSources` when NuGet.Config has them, else the package sources), the versions and deprecations from the sources, and licences from the `.nuspec` files in the package folders. A project that was never restored is named, not guessed at. When no source publishes vulnerabilities, the window says that they weren't checked rather than that there are none.

**A vulnerable package is fixed where it comes from.** `packages/planFixes` works out, for each project, the smallest change of a reference:
1. a direct reference goes to its lowest newer version without a known vulnerability;
2. for a package that others bring in, the reference that brings it in goes to its lowest newer version that brings in a safe one;
3. when no version of it does, the package gets a reference of its own at its lowest safe version (a pin).

Projects are planned in the order of their references, and a project that gets the fixed version through a referenced project needs no change of its own. The plan is shown before anything is written; then the package manager's edits write it, central package management included, followed by one restore.

**The lowest safe version, not the latest**: a fix for a vulnerability shouldn't also be a major upgrade. Updating to the latest is a separate command.

**Licences are checked against a list the solution keeps.** `nuget.allowedLicenses` has the allowed SPDX identifiers, in the solution's settings, and without it nothing is marked. The expression is evaluated (`OR` needs one side, `AND` both). A package with a licence file, only a link, or no licence at all is marked for somebody to read it: `nuget.acceptedLicensePackages` records that it was, by version, because a package's licence can change with one. The window writes both.

**The bill of materials is CycloneDX 1.6 or SPDX 2.3**, both JSON, picked in the Save dialog and written by our own code from the audit: SPDX 2.3 rather than 3.0, since it's the version other tools read. It has no vulnerabilities, which change after it's written.

**NuGet's own warnings lead there.** The Error List's `NU1901` to `NU1904` have **Show in Dependency Audit** in their menu.

**Agents get `audit_packages`** (Read): the same findings as text, without the projects excluded from AI. They fix with `update_package`, which asks as before.

## Options

| Question | Options | Verdict |
|---|---|---|
| Where the data comes from | `dotnet list package`, one process per question; the build host's NuGet | **The build host**: one pass, and it says what brings a package in |
| A vulnerable transitive package | Update its parent, else pin it; always pin it; only show who brings it in | **Update its parent, else pin** (the maintainer): a pin stays behind when the parent moves on |
| Licences | A list per solution; one list per user; only show them | **Per solution** (the maintainer): what's allowed depends on the product, and the team shares it |
| The bill of materials | CycloneDX and SPDX; CycloneDX only | **Both** (the maintainer) |
| To which version | The lowest safe one; the latest | **The lowest safe one**; the latest on request |

## Consequences

- Planning asks the sources about a parent's versions one after another, until one does: seconds for a parent with many versions.
- A package the .NET SDK adds can't be moved by a reference; the preview says so.
- `outdated` is said only of packages the projects ask for: a transitive one follows its parent.
- `packages.config` projects aren't in the audit, as they have no assets file.
