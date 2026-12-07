# Product

<!-- impeccable:product-schema 1 -->

This record covers the codalus.dev website (`website/`) only. Codalus IDE's own windows are an Avalonia desktop app with their own rules in [docs/ui-guidelines.md](../docs/ui-guidelines.md), outside Impeccable's scope; so are the mockups in `docs/design/`.

## Platform

web

## Users

.NET developers on any OS who are weighing an IDE, with no one group ahead of the others. They come to find out what Codalus IDE does, whether it fits the .NET apps they build, and to download it. People who already use it come for the user guide (the site's docs), downloads, nightly builds and what's new.

## Product Purpose

The site presents Codalus IDE, a free, open-source (MIT), cross-platform IDE for .NET that runs natively on Windows, macOS and Linux, and gets visitors to a working install. It is also where the user guide is published. Success: a visitor understands what Codalus does for their kind of .NET app, downloads the right build for their OS, and finds the answer to a how-to question in the guide.

## Positioning

What Codalus can say that its neighbors can't truthfully copy, as the repository's README states it:

- the classic IDE's look and feel (layout, themes, keyboard scheme) natively on Windows, macOS and Linux;
- remote development over SSH, in WSL and in Dev Containers, with the build, language services and debugger on the far side;
- an MCP server (`codalus mcp`) that gives coding agents outside the IDE its compiler, tests and debugger;
- open source and MIT-licensed, without telemetry.

## Operating Context

- Pages: Home, Features, Download, Docs (the user guide from `docs/user-guide/`) and Not Found, in `website/Components/Pages/`.
- A static-SSR Blazor app exported to GitHub Pages; `pages.yml` deploys it, and only `master` deploys.
- Visitors reach it from the repository's README, search and release notes; the Download page also offers package repositories (apt, dnf) and nightly builds.
- The release versions shown (stable, nightly) come from the releases at build time.

## Capabilities and Constraints

- Links are relative to the site, never rooted; in-page links carry their path (`docs/git/#stash`); page links end with `/`. The export fails on broken links.
- Every page must score 95 or more in every Lighthouse category (`eng/lighthouse.sh`, run by `pages.yml`).
- Screenshots come from the smoke test's real, running app (`website/wwwroot/assets/screenshots/`, listed in `website/screenshots.txt`); the home page's looping videos are recorded by `eng/showcase/record.sh` / `record.ps1`. Never draw or fake a screenshot of the product.
- The site changes in the same change as the feature it describes, and every page that states a behavior stays true to it (CLAUDE.md, "Keep the docs true").
- The product is "Codalus IDE" ("Codalus" for short, `codalus` on the command line). The other well-known .NET IDE is always "the classic IDE", never its product name or abbreviation (`ProductNameTests` checks every file).
- Examples, code in pictures and sample names use neutral placeholders (`Contoso.Web`, `App.Core`), never real customers' or maintainers' projects.
- `tests/Codalus.Website.Tests` covers the site.

## Brand Commitments

- Name: Codalus IDE, with its logo and wordmark in `assets/logo/` and `website/wwwroot/assets/`.
- The IDE's theme families (Classic, Harbor, Graphite, Daylight, Ember, each in light, dark and high contrast) are real product features the site shows; they are not the website's own palette.

## Evidence on Hand

- Screenshots and looping videos of the real app: `website/wwwroot/assets/screenshots/`.
- The full feature list: the README and `docs/user-guide/`.
- Performance comparisons with other IDEs, measured in CI from the outside: `benchmarks/` (decisive numbers come only from CI).
- Release notes: `CHANGELOG.md` and GitHub releases.
- None on hand, never to be invented: testimonials, user or download counts, customer logos, press quotes, ratings.

## Product Principles

1. Show the real app: the product's own screenshots and recordings are the proof, never mockups or stock imagery.
2. Every claim is true today: what the site says ships in the current release, and limits are stated, not hidden.
3. The path to a working install is short, for every OS.
4. Clarity for any .NET developer before persuasion of a niche: an ASP.NET, desktop, mobile or library developer each finds their kind of app quickly.

## Accessibility & Inclusion

Lighthouse accessibility of 95 or more on every page is a CI gate. Pictures carry alt text that says what the screenshot shows.
