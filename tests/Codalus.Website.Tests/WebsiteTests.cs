using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Codalus.Website.Site;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Codalus.Website.Tests;

public sealed class WebsiteTests : IDisposable
{
    private static readonly string s_repoRoot = typeof(WebsiteTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "CodalusRepoRoot").Value!;

    private readonly string _temp = Directory.CreateTempSubdirectory("codalus-website-").FullName;

    public void Dispose()
    {
        // git's objects are read-only, which Windows won't delete.
        foreach (var file in Directory.EnumerateFiles(_temp, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_temp, recursive: true);
    }

    [Fact]
    public async Task The_site_exports_every_page_with_every_link_and_anchor_resolved()
    {
        var outDir = Path.Combine(_temp, "site");
        var files = await SiteHost.ExportAsync(Options(stable: "v0.1.0", nightly: "v0.2.0-nightly.20261020.1", basePath: "/codalus/"), outDir);

        foreach (var page in new[] { "index.html", "features/index.html", "download/index.html", "compare/index.html", "csharp-ide-linux/index.html", "docs/index.html", "docs/getting-started/index.html", "404.html" })
        {
            Assert.Contains(page, files);
        }

        Assert.Equal(
            Directory.GetFiles(Path.Combine(s_repoRoot, "docs", "user-guide"), "*.md").Length,
            files.Count(f => f.StartsWith("docs/", StringComparison.Ordinal) && f.EndsWith("index.html", StringComparison.Ordinal)));
        Assert.Contains("docs/search-index.json", files);
        Assert.Contains("sitemap.xml", files);
        Assert.Contains("llms.txt", files);
        Assert.Contains("assets/site.css", files);
        Assert.Contains("assets/fonts/schibsted-grotesk.woff2", files);
        Assert.Contains("assets/fonts/OFL-schibsted-grotesk.txt", files);
        Assert.True(File.Exists(Path.Combine(outDir, ".nojekyll")));

        // The Arch Linux install script, as `curl … | bash` downloads it: the same bytes (line endings too).
        Assert.Contains("install-arch.sh", files);
        Assert.Equal(File.ReadAllBytes(Path.Combine(s_repoRoot, "website", "wwwroot", "install-arch.sh")), File.ReadAllBytes(Path.Combine(outDir, "install-arch.sh")));
        Assert.Contains("<base href=\"/codalus/\"", File.ReadAllText(Path.Combine(outDir, "docs", "git", "index.html")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_page_carries_the_products_name_and_never_the_old_one()
    {
        var outDir = Path.Combine(_temp, "site");
        var files = await SiteHost.ExportAsync(Options(), outDir);

        foreach (var page in files.Where(f => f.EndsWith(".html", StringComparison.Ordinal)))
        {
            var html = File.ReadAllText(Path.Combine(outDir, page));
            Assert.Contains("<span>Codalus <span class=\"brand-sub\">IDE</span></span>", html, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"(?i)(Codalus|Daedalus)(\s|<[^>]*>)*Studio", html);
        }
    }

    [Fact]
    public async Task The_export_leaves_the_linux_repositories_alone()
    {
        var outDir = Path.Combine(_temp, "site");
        Directory.CreateDirectory(Path.Combine(outDir, "apt", "dists"));
        File.WriteAllText(Path.Combine(outDir, "codalus-packages.asc"), "key");

        await SiteHost.ExportAsync(Options(), outDir);

        Assert.True(Directory.Exists(Path.Combine(outDir, "apt", "dists")));
        Assert.Equal("key", File.ReadAllText(Path.Combine(outDir, "codalus-packages.asc")));
    }

    [Fact]
    public async Task The_download_page_offers_the_stable_release_and_mentions_a_nightly()
    {
        var html = await Get(Options(stable: "v0.1.0", nightly: "v0.2.0-nightly.20261020.1"), "download/");

        Assert.Contains("https://github.com/codalus-dev/codalus-ide/releases/download/v0.1.0/codalus-0.1.0-win-x64-setup.exe", html, StringComparison.Ordinal);
        Assert.Contains("releases/download/v0.1.0/codalus-0.1.0-linux-arm64.AppImage", html, StringComparison.Ordinal);
        // Windows on Arm and Intel Macs, next to each file of the platform's first architecture.
        Assert.Contains("releases/download/v0.1.0/codalus-0.1.0-win-arm64-setup.exe", html, StringComparison.Ordinal);
        Assert.Contains("releases/download/v0.1.0/codalus-0.1.0-osx-x64.pkg\">Intel Mac</a>", html, StringComparison.Ordinal);
        Assert.Contains("releases/download/v0.1.0/codalus-0.1.0-osx-x64.app.zip", html, StringComparison.Ordinal);
        Assert.Contains("winget install Codalus.Codalus", html, StringComparison.Ordinal);
        Assert.Contains("brew install --cask codalus-dev/tap/codalus", html, StringComparison.Ordinal);
        Assert.Contains("releases/tag/v0.2.0-nightly.20261020.1", html, StringComparison.Ordinal);
        Assert.DoesNotContain("No stable release yet", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_home_pages_download_buttons_carry_each_platforms_file()
    {
        var html = await Get(Options(stable: "v0.2.0"), "");

        // site.js points the buttons at the visitor's file; without script they lead to the Download page.
        Assert.Contains("data-windows=\"https://github.com/codalus-dev/codalus-ide/releases/download/v0.2.0/codalus-0.2.0-win-x64-setup.exe\"", html, StringComparison.Ordinal);
        Assert.Contains("data-macos=\"https://github.com/codalus-dev/codalus-ide/releases/download/v0.2.0/codalus-0.2.0-osx-arm64.pkg\"", html, StringComparison.Ordinal);
        // The other architecture's, where the browser says the machine is one.
        Assert.Contains("data-windows-arm=\"https://github.com/codalus-dev/codalus-ide/releases/download/v0.2.0/codalus-0.2.0-win-arm64-setup.exe\"", html, StringComparison.Ordinal);
        Assert.Contains("data-macos-x86=\"https://github.com/codalus-dev/codalus-ide/releases/download/v0.2.0/codalus-0.2.0-osx-x64.pkg\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"download/\" data-download-os", html, StringComparison.Ordinal);

        // Linux has no one file: the button leads to the Download page's Linux tab, which asks for the distribution.
        Assert.DoesNotContain("data-linux", html, StringComparison.Ordinal);

        var none = await Get(Options(), "");
        Assert.DoesNotContain("data-windows=", none, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_home_and_download_pages_name_no_version_link_the_1x_promise_and_get_past_smartscreen()
    {
        var home = await Get(Options(stable: "v1.0.0"), "");
        // The headline names no version: it said "now 1.0" through 1.1.0.
        Assert.Contains("A real .NET IDE.<br", home, StringComparison.Ordinal);
        Assert.DoesNotContain("now 1.0", home, StringComparison.Ordinal);
        // The hero says what the IDE does (from 1.2.0); the 1.x promise is the Download page's.
        Assert.Contains("editing, debugging, Hot Reload, tests, Git and profiling for every .NET app", home, StringComparison.Ordinal);

        var download = await Get(Options(stable: "v1.0.0"), "download/");
        // Nor does the Download page's heading: it said "Install Codalus IDE 1.0" through 1.1.0.
        Assert.Contains("Install Codalus IDE</h1>", download, StringComparison.Ordinal);
        Assert.Contains("href=\"docs/compatibility/\"", download, StringComparison.Ordinal);
        Assert.Contains("href=\"docs/whats-new/\"", download, StringComparison.Ordinal);
        // Until Windows signing lands in a 1.x update (M65), the page says how to get past SmartScreen.
        Assert.Contains("More info, then Run anyway", download, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_linux_downloads_recommend_each_distributions_package_and_the_appimage_for_the_others()
    {
        var html = await Get(Options(stable: "v0.2.0"), "download/");
        var linux = html[html.IndexOf("id=\"linux-panel\"", StringComparison.Ordinal)..];

        // A tab per distribution, and its panel; the repositories keep their anchors (the user guide links #zypper).
        var tabs = Regex.Matches(linux, "role=\"tab\" id=\"tab-(?<key>[a-z]+)\" aria-controls=\"\\k<key>-panel\"").Select(m => m.Groups["key"].Value).ToList();
        Assert.Equal(["debian", "fedora", "opensuse", "arch", "other"], tabs);
        foreach (var (key, anchor) in new[] { ("debian", "apt"), ("fedora", "dnf"), ("opensuse", "zypper"), ("arch", "aur"), ("other", "appimage") })
        {
            Assert.Matches($"id=\"{key}-panel\"[^>]*>\\s*<div class=\"distro-repo\">\\s*<h2 id=\"{anchor}\">", linux);
        }

        // Each package says what it adds; the AppImage is recommended only among the files for the other distributions.
        Assert.Equal(4, Regex.Count(linux, "Adds Codalus IDE to the applications menu"));
        // Each says where nightly builds come from: the repositories' own nightly channel lags behind the stable one.
        Assert.Equal(4, Regex.Count(linux, "<a href=\"download/#nightly\">Stable and nightly</a>"));
        Assert.Contains("<h2 id=\"nightly\">Stable and nightly</h2>", linux, StringComparison.Ordinal);
        var otherAt = linux.IndexOf("id=\"other-panel\"", StringComparison.Ordinal);
        Assert.DoesNotContain("AppImage", linux[..otherAt], StringComparison.Ordinal);
        var other = WebUtility.HtmlDecode(linux[otherAt..]); // commands are encoded ("chmod &#x2B;x")
        Assert.Contains("releases/download/v0.2.0/codalus-0.2.0-linux-arm64.AppImage", other, StringComparison.Ordinal);

        // Arch Linux: the install command (the one the IDE gives to update), the script it runs, and the PKGBUILD by hand.
        var arch = WebUtility.HtmlDecode(linux[linux.IndexOf("id=\"arch-panel\"", StringComparison.Ordinal)..otherAt]);
        Assert.Contains("curl -fsSL https://codalus.dev/install-arch.sh | bash", arch, StringComparison.Ordinal);
        Assert.Contains("href=\"install-arch.sh\"", arch, StringComparison.Ordinal);
        Assert.Contains("releases/download/v0.2.0/aur-codalus-bin-0.2.0.zip", arch, StringComparison.Ordinal);
        Assert.DoesNotContain("aur.archlinux.org", arch, StringComparison.Ordinal);

        // How to run it: a file manager's switch, the terminal's commands, and what to do without FUSE.
        Assert.Contains("Executable as Program", other, StringComparison.Ordinal);
        Assert.Contains("chmod +x codalus-0.2.0-linux-x64.AppImage", other, StringComparison.Ordinal);
        Assert.Contains("./codalus-0.2.0-linux-x64.AppImage", other, StringComparison.Ordinal);
        Assert.Contains("--appimage-extract-and-run", other, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_stable_release_the_download_page_offers_the_nightly()
    {
        var html = await Get(Options(nightly: "v0.1.0-nightly.20261013.8"), "download/");

        Assert.Contains("/releases/download/v0.1.0-nightly.20261013.8/codalus-0.1.0-nightly.20261013.8-osx-arm64.pkg", html, StringComparison.Ordinal);
        Assert.Contains("No stable release yet", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_any_release_the_downloads_lead_to_the_releases_page()
    {
        var html = await Get(Options(), "download/");

        Assert.Contains("href=\"https://github.com/codalus-dev/codalus-ide/releases\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("/releases/download/", html, StringComparison.Ordinal);
        Assert.Contains("codalus-&lt;version&gt;-win-x64-setup.exe", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Guide_links_stay_on_the_site_and_other_files_go_to_github()
    {
        var html = await Get(Options() with { Ref = "develop" }, "docs/");

        Assert.Contains("href=\"docs/getting-started/\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://github.com/codalus-dev/codalus-ide/blob/develop/docs/plugins.md\"", html, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"href=""(?!https?:)[^""]*\.md(#[^""]*)?""", html);
    }

    [Fact]
    public async Task An_unknown_guide_page_is_not_found()
    {
        using var site = await RunningSite.StartAsync(Options());

        using var response = await site.Http.GetAsync(new Uri("docs/no-such-page/", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("This page isn't here.", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_broken_link_in_the_guide_fails_the_export()
    {
        var options = Options() with { RepoRoot = FakeRepository("See [the missing page](missing.md).") };

        var error = await Assert.ThrowsAsync<SiteException>(() => SiteHost.ExportAsync(options, Path.Combine(_temp, "site")));

        Assert.Contains("missing.md", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_link_to_a_heading_that_does_not_exist_fails_the_export()
    {
        var options = Options() with { RepoRoot = FakeRepository("See [a part](getting-started.md#no-such-heading).") };

        var error = await Assert.ThrowsAsync<SiteException>(() => SiteHost.ExportAsync(options, Path.Combine(_temp, "site")));

        Assert.Contains("docs/getting-started/#no-such-heading", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Headings_get_github_style_ids_and_links_within_a_page_carry_its_address()
    {
        var options = Options() with
        {
            RepoRoot = FakeRepository("## Debugging the server and the page together\n\nText.\n\nSee [it](#debugging-the-server-and-the-page-together)."),
        };

        await SiteHost.ExportAsync(options, Path.Combine(_temp, "site"));

        var html = File.ReadAllText(Path.Combine(_temp, "site", "docs", "index.html"));
        Assert.Contains("id=\"debugging-the-server-and-the-page-together\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"docs/#debugging-the-server-and-the-page-together\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_home_page_shows_the_latest_releases_headlines_and_its_pill_leads_to_their_page()
    {
        var html = await Get(WithoutAShowcase(), "");

        Assert.Contains("<a class=\"pill rise\" href=\"whats-new/\">", html, StringComparison.Ordinal);
        var band = Regex.Match(html, @"<section class=""section"" aria-labelledby=""new"">.*?</section>", RegexOptions.Singleline).Value;
        Assert.Contains("Codalus IDE 9.9.0 is out.", band, StringComparison.Ordinal);
        Assert.Contains("href=\"whats-new/\"", band, StringComparison.Ordinal);
        Assert.Contains("<h3>Edit in the diff, as in the classic IDE</h3>", band, StringComparison.Ordinal);
        Assert.Contains("<p>A side whose text is a file of your working tree is a full editor on that file.</p>", band, StringComparison.Ordinal);
        Assert.Contains("href=\"docs/git/#editing-in-a-diff\"", band, StringComparison.Ordinal);
        Assert.Contains("href=\"https://github.com/codalus-dev/codalus-ide/blob/master/docs/plugins.md#dialogs\"", band, StringComparison.Ordinal);
        Assert.Equal(5, Regex.Count(band, "<h3>"));
        Assert.DoesNotContain("Fixed:", band, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_whats_new_page_has_the_whole_release_with_its_links_on_the_site()
    {
        var html = await Get(Options(stable: "v1.3.0"), "whats-new/");

        Assert.Contains("<title>What&#x27;s new in 1.3.0 &#xB7; Codalus IDE</title>", html, StringComparison.Ordinal);
        Assert.Contains("<h2 id=\"new-since-120\">New since 1.2.0</h2>", html, StringComparison.Ordinal);
        Assert.Contains("<h2 id=\"fixed-and-changed-since-120\">Fixed and changed since 1.2.0</h2>", html, StringComparison.Ordinal);
        Assert.Contains("Copy and Paste of a file in Solution Explorer", html, StringComparison.Ordinal);
        Assert.Contains("href=\"docs/git/#editing-in-a-diff\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://github.com/codalus-dev/codalus-ide/issues/663\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://github.com/codalus-dev/codalus-ide/releases/tag/v1.3.0\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("New since 1.1.1", html, StringComparison.Ordinal);
        Assert.DoesNotContain("New since 1.3.0", html, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"href=""(?!https?:)[^""]*\.md(#[^""]*)?""", html);
    }

    [Fact]
    public async Task Each_older_release_has_a_page_of_its_own_listed_under_every_release()
    {
        var options = Options(stable: "v1.3.0");

        var latest = await Get(options, "whats-new/");
        var older = await Get(options, "whats-new/1.2.0/");

        // The newest release's page lists every released version, itself first and marked, each other on its own page.
        var list = latest[latest.IndexOf("<nav class=\"release-list\"", StringComparison.Ordinal)..];
        Assert.Contains("<span aria-current=\"page\">1.3.0</span>", list, StringComparison.Ordinal);
        Assert.Contains("<a href=\"whats-new/1.2.0/\">1.2.0</a>", list, StringComparison.Ordinal);
        Assert.Contains("<a href=\"whats-new/0.1.0/\">0.1.0</a>", list, StringComparison.Ordinal);
        Assert.DoesNotContain(">1.4.0<", list, StringComparison.Ordinal);

        // An older release's page: its own section, its links on the site, the newest release linked, and the list.
        Assert.Contains("<title>What&#x27;s new in 1.2.0 &#xB7; Codalus IDE</title>", older, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"display display-l\">What&#x27;s new in Codalus IDE 1.2.0</h1>", older, StringComparison.Ordinal);
        Assert.Contains("href=\"https://github.com/codalus-dev/codalus-ide/releases/tag/v1.2.0\"", older, StringComparison.Ordinal);
        Assert.Contains("<a href=\"whats-new/\">Codalus IDE 1.3.0</a>", older, StringComparison.Ordinal);
        Assert.Contains("<span aria-current=\"page\">1.2.0</span>", older, StringComparison.Ordinal);
        Assert.Contains("<a href=\"whats-new/\">1.3.0</a>", older, StringComparison.Ordinal);
        Assert.DoesNotContain("New since 1.2.0", older, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"href=""(?!https?:)[^""]*\.md(#[^""]*)?""", older);

        // The sitemap has each older release's page.
        var sitemap = await Get(options, "sitemap.xml");
        Assert.Contains("<loc>https://codalus.dev/whats-new/1.2.0/</loc>", sitemap, StringComparison.Ordinal);
        Assert.DoesNotContain("<loc>https://codalus.dev/whats-new/1.3.0/</loc>", sitemap, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_release_history_in_the_menu_has_every_version_with_its_showcase_or_its_news_in_words()
    {
        var options = Options(stable: "v1.6.0");
        using var site = await RunningSite.StartAsync(options);
        async Task<string> Page(string path) => await site.Http.GetStringAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);
        var html = await Page("release-history/");

        // In the menu of every page, and marked on its own.
        var menu = Regex.Match(await Page("features/"), "<nav class=\"site-nav.*?</nav>", RegexOptions.Singleline).Value;
        Assert.Contains("<a href=\"release-history/\">Release history</a>", menu, StringComparison.Ordinal);
        Assert.Contains("<a href=\"release-history/\" aria-current=\"page\">Release history</a>", html, StringComparison.Ordinal);

        // Every released version is linked, to its own page; 1.7.0, which isn't out, isn't there.
        var versions = Regex.Matches(File.ReadAllText(Path.Combine(s_repoRoot, "CHANGELOG.md")), @"^## (?<version>\d+\.\d+\.\d+)\s*$", RegexOptions.Multiline)
            .Select(m => m.Groups["version"].Value).Where(v => Version.Parse(v) <= new Version(1, 6, 0)).ToList();
        Assert.True(versions.Count >= 25, $"{versions.Count} versions");
        var main = html[html.IndexOf("<main", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)];
        Assert.All(versions, v => Assert.Contains(v == "1.6.0" ? "href=\"whats-new/\"" : $"href=\"whats-new/{v}/\"", main, StringComparison.Ordinal));
        Assert.DoesNotContain("1.7", main, StringComparison.Ordinal);

        // Newest first, each minor version once with its updates.
        Assert.Equal(
            ["v1.6", "v1.5", "v1.4", "v1.3", "v1.2", "v1.1", "v1.0", "before-1.0"],
            Regex.Matches(main, "<section class=\"history-release\" id=\"(?<id>[^\"]+)\"").Select(m => m.Groups["id"].Value));
        string Section(string id) => Regex.Match(main, $"<section class=\"history-release\" id=\"{Regex.Escape(id)}\".*?</section>", RegexOptions.Singleline).Value;
        Assert.Contains("<a href=\"whats-new/1.5.1/\">1.5.1</a>", Section("v1.5"), StringComparison.Ordinal);

        // A version with a showcase has all of it, each feature leading to its place on the version's page.
        foreach (var (version, features) in Showcases.Releases.Where(r => Version.Parse(r.Key) <= new Version(1, 6, 0)))
        {
            var section = Section("v" + version[..^2]);
            var page = version == "1.6.0" ? "whats-new/" : $"whats-new/{version}/";
            var target = await Page(page);
            Assert.Equal(features.Length, Regex.Count(section, "<article "));
            Assert.All(features, f =>
            {
                Assert.Matches($"<div class=\"shot\">\\s*<figure><img src=\"{Regex.Escape(f.PictureUrl)}\"[^>]*loading=\"lazy\"[^>]*></figure>", section);
                Assert.Contains($"href=\"{page}#new-{f.Key}\"", section, StringComparison.Ordinal);
                Assert.Contains($"id=\"new-{f.Key}\"", target, StringComparison.Ordinal);
            });
        }

        Assert.Contains("href=\"whats-new/#smaller\"", Section("v1.6"), StringComparison.Ordinal);

        // The ones without have their new features in words, never their fixes.
        Assert.Contains("Manage Branches", Section("before-1.0"), StringComparison.Ordinal);
        Assert.DoesNotContain("Fixed", main, StringComparison.Ordinal);
        Assert.DoesNotContain("<p></p>", main, StringComparison.Ordinal);

        Assert.Contains("<loc>https://codalus.dev/release-history/</loc>", await Page("sitemap.xml"), StringComparison.Ordinal);

        // Before the first release there's nothing to list.
        Assert.Contains("The first release isn&#x27;t out yet.", await Get(Options(), "release-history/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_release_history_says_the_month_of_a_release_from_its_tag()
    {
        var repo = FakeRepository("The guide.", changelog: "# Changelog\n\n## 9.9.0\n\n**New since 9.8.0:**\n- **A thing**: it does it.\n\n## 9.8.0\n\n- **Fixed: a bug**: gone.\n");
        var options = Options(stable: "v9.9.0") with { RepoRoot = repo };
        Assert.DoesNotContain("2026", await Get(options, "release-history/"), StringComparison.Ordinal);

        Git(repo, null, "init", "-q");
        Git(repo, "2026-10-31T12:00:00Z", "add", "CHANGELOG.md");
        Git(repo, "2026-10-31T12:00:00Z", "commit", "-q", "-m", "Release");
        Git(repo, null, "tag", "v9.9.0");

        var html = await Get(options, "release-history/");
        Assert.Matches("<p class=\"eyebrow\">October 2026</p>\\s*<h2 class=\"heading\" id=\"v9.9-title\">Codalus IDE 9.9</h2>", html);
        Assert.Contains("<strong>A thing</strong>", html, StringComparison.Ordinal); // no showcase: its news in words
        Assert.Single(Regex.Matches(html, "October 2026")); // 9.8.0 has no tag here
    }

    [Theory]
    [InlineData("1.4.0")]
    [InlineData("9.9.9")]
    [InlineData("latest")]
    public async Task A_version_that_is_not_released_has_no_page(string version)
    {
        // 1.4.0 has a section, but the stable release is 1.3.0.
        using var site = await RunningSite.StartAsync(Options(stable: "v1.3.0"));

        using var response = await site.Http.GetAsync(new Uri($"whats-new/{version}/", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public void Every_minor_release_once_it_is_out_showcases_its_major_features_with_pictures()
    {
        // docs/release/releasing.md, "Before": each minor release from 1.0.0 on has a showcase (Showcase.cs). The
        // changelog's sections older than VERSION, the next version, are out.
        var next = Version.Parse(File.ReadAllText(Path.Combine(s_repoRoot, "VERSION")).Trim());
        var released = Regex.Matches(File.ReadAllText(Path.Combine(s_repoRoot, "CHANGELOG.md")), @"^## (?<version>\d+\.\d+\.0)\s*$", RegexOptions.Multiline)
            .Select(m => Version.Parse(m.Groups["version"].Value))
            .Where(v => v >= new Version(1, 0, 0) && v < next)
            .ToList();
        Assert.Contains(new Version(1, 0, 0), released);
        Assert.All(released, v => Assert.True(Showcases.Releases.ContainsKey(v.ToString()), $"{v} has no showcase in website/Site/Showcase.cs"));

        var listed = File.ReadLines(Path.Combine(s_repoRoot, "website", "screenshots.txt"))
            .Where(line => line.Trim().Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0])
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (version, features) in Showcases.Releases)
        {
            Assert.NotEmpty(features);
            Assert.Equal(features.Length, features.Select(f => f.Key).Distinct(StringComparer.Ordinal).Count());
            Assert.All(features, f =>
            {
                Assert.Matches("^[a-z]+(-[a-z]+)*$", f.Key);
                Assert.True(listed.Contains(f.Picture), $"{version}'s {f.Picture} isn't in website/screenshots.txt");
                Assert.True(f.Video is null || listed.Contains(f.Video), $"{version}'s {f.Video} isn't in website/screenshots.txt");
                Assert.NotEmpty(f.Points);
                Assert.StartsWith("docs/", f.Guide, StringComparison.Ordinal);
            });

            // From 1.6 on, each is a recording of the IDE, and says where the feature is.
            if (Version.Parse(version) >= new Version(1, 6, 0))
            {
                Assert.All(features, f => Assert.True(f is { Video: not null, Try: not null }, $"{version}'s {f.Key} has no video, or doesn't say how to try it"));
            }
        }

        // A patch release shows its minor release's; a release without one, nothing.
        Assert.Equal("1.4", Showcases.For("1.4.1")?.Version);
        Assert.Same(Showcases.For("1.4.0")!.Features, Showcases.For("1.4.2")!.Features);
        Assert.Null(Showcases.For("0.14.0"));
        Assert.Null(Showcases.For(null));
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.1")]
    [InlineData("1.2")]
    [InlineData("1.3")]
    [InlineData("1.4")]
    [InlineData("1.5")]
    [InlineData("1.6")]
    [InlineData("1.7")]
    public async Task The_releases_showcase_is_on_the_whats_new_home_and_features_pages_with_its_pictures_and_guide_sections(string release)
    {
        var options = Options(stable: $"v{release}.0");
        var features = Showcases.For(release + ".0")!.Features;
        var whatsNew = await Get(options, "whats-new/");
        var home = await Get(options, "");
        var featuresPage = await Get(options, "features/");

        // What's new: every feature with its picture, above the release notes.
        Assert.InRange(whatsNew.IndexOf("id=\"headlines\"", StringComparison.Ordinal), 0, whatsNew.IndexOf("<article class=\"whats-new", StringComparison.Ordinal));
        Assert.Equal(
            features.Select(f => f.Key),
            Regex.Matches(whatsNew, "<article class=\"showcase-item\" id=\"new-(?<key>[a-z-]+)\"[^>]*>\\s*<div class=\"showcase-media reveal\">\\s*<div class=\"shot\">").Select(m => m.Groups["key"].Value));

        // Home: the New in X.Y spotlight in place of the changelog's first entries, the first feature shown as it loads.
        Assert.Equal(
            features.Select(f => f.Key),
            Regex.Matches(home, "role=\"tab\" id=\"newtab-(?<key>[a-z-]+)\" aria-controls=\"new-\\k<key>\"").Select(m => m.Groups["key"].Value));
        Assert.Contains($"<p class=\"eyebrow\">New in {release}</p>", home, StringComparison.Ordinal);
        Assert.DoesNotMatch("<div class=\"card lift reveal\">\\s*<h3>", home);
        Assert.Single(Regex.Matches(home, "role=\"tabpanel\" id=\"new-[a-z-]+\" aria-labelledby=\"newtab-[a-z-]+\">"));
        // Under the app models (above them, its first picture was fetched with the page: Lighthouse's performance 94).
        Assert.InRange(home.IndexOf("id=\"new\"", StringComparison.Ordinal), home.IndexOf("id=\"app-models\"", StringComparison.Ordinal), home.IndexOf("id=\"ai\"", StringComparison.Ordinal));

        // Features: a card for each, under the screenshot tour.
        Assert.Equal(
            features.Select(f => f.Key),
            Regex.Matches(featuresPage, "<article class=\"card showcase-card lift reveal\" id=\"new-(?<key>[a-z-]+)\"").Select(m => m.Groups["key"].Value));

        foreach (var feature in features)
        {
            foreach (var html in new[] { whatsNew, home, featuresPage })
            {
                // Each picture lazy in a frame of its own (site.css renders it as it nears the viewport), and its guide link.
                Assert.Matches($"<div class=\"shot[^\"]*\"[^>]*>\\s*<figure><img src=\"{Regex.Escape(feature.PictureUrl)}\"[^>]*loading=\"lazy\"[^>]*></figure>", html);
                Assert.Contains($"href=\"{feature.Guide}\"", html, StringComparison.Ordinal);
            }

            Assert.True(File.Exists(Path.Combine(s_repoRoot, "website", "wwwroot", feature.PictureUrl)), $"{feature.PictureUrl} doesn't exist");
            var (page, anchor) = feature.Guide.Split('#') is [var p, var a] ? (p, a) : (feature.Guide, null);
            if (anchor is not null)
            {
                Assert.Contains($"id=\"{anchor}\"", await Get(options, page), StringComparison.Ordinal);
            }
        }

        // A release without a showcase keeps the changelog's headlines on the home page, and nothing on the others.
        var older = WithoutAShowcase();
        Assert.DoesNotContain("newtab-", await Get(older, ""), StringComparison.Ordinal);
        Assert.Matches("<div class=\"card lift reveal\">\\s*<h3>", await Get(older, ""));
        Assert.DoesNotContain("showcase-item", await Get(older, "whats-new/"), StringComparison.Ordinal);
        Assert.DoesNotContain("showcase-card", await Get(older, "features/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_whats_new_page_shows_how_to_try_each_feature_what_got_faster_and_the_smaller_changes()
    {
        var html = await Get(Options(stable: "v1.6.0"), "whats-new/");
        var showcase = Showcases.For("1.6.0")!;

        // Every band has its link at the top, which carries the page's path, and nothing keeps the text's own marks.
        var section = html[html.IndexOf("<section class=\"showcase\"", StringComparison.Ordinal)..html.IndexOf("<article class=\"whats-new", StringComparison.Ordinal)];
        Assert.Equal(
            Regex.Matches(section, "<(?:article|div) class=\"showcase-item[^\"]*\" id=\"(?<id>[a-z-]+)\"").Select(m => m.Groups["id"].Value),
            Regex.Matches(section, "<a href=\"whats-new/#(?<id>[a-z-]+)\">").Select(m => m.Groups["id"].Value));
        Assert.DoesNotContain("**", section, StringComparison.Ordinal);
        Assert.DoesNotContain("`", section, StringComparison.Ordinal);
        Assert.Contains("<strong>pencil</strong>", section, StringComparison.Ordinal);
        Assert.Contains("<code>CODALUS_TUNNEL_URL</code>", section, StringComparison.Ordinal);

        // Where each is in the IDE, and what a recording doesn't show as it is.
        Assert.All(showcase.Features, f => Assert.NotNull(f.Try));
        Assert.Equal(showcase.Features.Count + 1, Regex.Count(section, "class=\"showcase-try\""));
        Assert.Equal(showcase.Features.Count(f => f.Note is not null) + 1, Regex.Count(section, "class=\"showcase-note\""));

        // The bars, on one scale, whatever the server's culture; and each time is the changelog's.
        Assert.Contains("style=\"width: 100%\"></span><span>21.2 s before</span>", section, StringComparison.Ordinal);
        Assert.Contains("style=\"width: 3.3%\"></span><span>0.7 s in 1.6</span>", section, StringComparison.Ordinal);
        var changelog = File.ReadAllText(Path.Combine(s_repoRoot, "CHANGELOG.md"));
        Assert.All(showcase.Timings!.Rows, r => Assert.Matches(string.Create(CultureInfo.InvariantCulture, $@"{r.After:0.0} s[^.]* instead of {r.Before:0.0} s"), changelog));
        Assert.Contains($"id=\"{showcase.Timings.Guide.Split('#')[1]}\"", await Get(Options(), showcase.Timings.Guide.Split('#')[0]), StringComparison.Ordinal);
        Assert.All(showcase.Smaller, g => Assert.Contains($"<h4>{g.Title}</h4>", section, StringComparison.Ordinal));

        // A release without them has neither.
        var older = await Get(Options(stable: "v1.4.0"), "whats-new/");
        Assert.DoesNotContain("class=\"timings\"", older, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"smaller\"", older, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("v9.9.9")]
    public async Task Without_a_releases_notes_the_home_page_has_no_headlines_and_its_page_says_so(string? stable)
    {
        var options = Options(stable: stable);

        var home = await Get(options, "");
        var page = await Get(options, "whats-new/");

        Assert.DoesNotContain("aria-labelledby=\"new\"", home, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"display display-l\">What&#x27;s new in Codalus IDE</h1>", page, StringComparison.Ordinal);
        if (stable is not null)
        {
            Assert.Contains("<a class=\"pill rise\" href=\"https://github.com/codalus-dev/codalus-ide/releases/tag/v9.9.9\">", home, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_broken_link_in_the_releases_notes_fails_the_export()
    {
        var options = Options(stable: "v9.9.0") with
        {
            RepoRoot = FakeRepository(
                "The guide.",
                changelog: "# Changelog\n\n## 9.9.0\n\n**New since 9.8.0:**\n- **A thing** ([user guide](docs/user-guide/missing.md)): it does it.\n\n## 9.8.0\n\n- Older.\n"),
        };

        var error = await Assert.ThrowsAsync<SiteException>(() => SiteHost.ExportAsync(options, Path.Combine(_temp, "site")));

        Assert.Contains("CHANGELOG.md: the link docs/user-guide/missing.md", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a side (the right one) is an editor — of a file, as it was — now. Type in it.", "A side is an editor now.")]
    [InlineData("in Ctrl+F mode, it finds. 2 more.", "In Ctrl+F mode, it finds.")]
    [InlineData("no full stop at the end", "No full stop at the end")]
    public void A_headlines_summary_is_its_first_sentence_without_asides(string text, string summary) =>
        Assert.Equal(summary, ReleaseNotes.Summary(text));

    [Fact]
    public void A_long_summary_is_cut_at_a_word()
    {
        var summary = ReleaseNotes.Summary(string.Join(' ', Enumerable.Repeat("words", 100)) + ".");

        Assert.True(summary.Length <= ReleaseNotes.SummaryLength + 1, summary);
        Assert.EndsWith("words…", summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_home_and_download_pages_describe_the_product_to_search_engines()
    {
        var options = Options(stable: "v0.6.0");
        foreach (var path in new[] { "", "download/" })
        {
            var html = await Get(options, path);
            var json = Regex.Match(html, "<script type=\"application/ld\\+json\">(?<json>.*?)</script>", RegexOptions.Singleline);
            Assert.True(json.Success, $"no JSON-LD on /{path}");

            var app = JsonElement.Parse(json.Groups["json"].Value);
            Assert.Equal("SoftwareApplication", app.GetProperty("@type").GetString());
            Assert.Equal("Codalus IDE", app.GetProperty("name").GetString());
            Assert.Equal("0.6.0", app.GetProperty("softwareVersion").GetString());
            Assert.Equal("0", app.GetProperty("offers").GetProperty("price").GetString());
            Assert.Equal("https://github.com/codalus-dev/codalus-ide", app.GetProperty("sameAs")[0].GetString());
        }

        Assert.DoesNotContain("application/ld+json", await Get(options, "features/"), StringComparison.Ordinal);
        Assert.DoesNotContain("softwareVersion", await Get(Options(), ""), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_page_in_the_sitemap_has_a_title_and_a_description_of_its_own_that_search_results_show_whole()
    {
        using var site = await RunningSite.StartAsync(Options(stable: "v1.4.0"));
        var sitemap = await site.Http.GetStringAsync(new Uri("sitemap.xml", UriKind.Relative), TestContext.Current.CancellationToken);
        var pages = Regex.Matches(sitemap, "<loc>https://codalus.dev/(?<path>[^<]*)</loc>").Select(m => m.Groups["path"].Value).ToList();
        Assert.Contains("compare/", pages);
        Assert.Contains("csharp-ide-linux/", pages);

        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        var descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in pages)
        {
            var html = await site.Http.GetStringAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);
            var title = WebUtility.HtmlDecode(Regex.Match(html, "<title>(?<text>[^<]*)</title>").Groups["text"].Value);
            var description = WebUtility.HtmlDecode(Regex.Match(html, "<meta name=\"description\" content=\"(?<text>[^\"]*)\"").Groups["text"].Value);
            Assert.True(titles.TryAdd(title, path), $"/{path} has the title of /{titles.GetValueOrDefault(title)}: {title}");
            Assert.True(descriptions.TryAdd(description, path), $"/{path} has the description of /{descriptions.GetValueOrDefault(description)}: {description}");
            Assert.True(description.Length is > 0 and <= GuideMeta.DescriptionLength, $"/{path}'s description has {description.Length} characters: {description}");
        }

        var guide = pages.Where(p => p.StartsWith("docs/", StringComparison.Ordinal)).Select(p => p["docs/".Length..].TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(GuideMeta.All.Keys, slug => !guide.Contains(slug)); // an entry whose page is gone
    }

    [Fact]
    public async Task Llms_txt_lists_the_sites_pages_and_every_link_in_it_works()
    {
        using var site = await RunningSite.StartAsync(Options(stable: "v1.4.0"));
        var text = await site.Http.GetStringAsync(new Uri("llms.txt", UriKind.Relative), TestContext.Current.CancellationToken);

        // The layout of llmstxt.org: a title, a summary, then sections that hold nothing but links with a note each.
        Assert.StartsWith("# Codalus IDE\n\n> ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        var lists = text[text.IndexOf("\n## ", StringComparison.Ordinal)..].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["## Pages", "## User guide", "## Source"], lists.Where(l => l.StartsWith('#')));
        Assert.All(lists.Where(l => !l.StartsWith('#')), l => Assert.Matches(@"^- \[[^\[\]]+\]\(https://[^\s()]+\): \S.*$", l));

        // Every page of the sitemap but the older releases' own, which the release history leads to.
        var links = Regex.Matches(text, @"\]\(https://codalus\.dev/(?<path>[^)]*)\)").Select(m => m.Groups["path"].Value).ToList();
        var sitemap = await site.Http.GetStringAsync(new Uri("sitemap.xml", UriKind.Relative), TestContext.Current.CancellationToken);
        var pages = Regex.Matches(sitemap, "<loc>https://codalus.dev/(?<path>[^<]*)</loc>").Select(m => m.Groups["path"].Value)
            .Where(p => !Regex.IsMatch(p, @"^whats-new/\d"));
        Assert.Equal(pages, links);
        Assert.Contains("release-history/", links);

        // The exporter follows links in pages only, so the ones here are checked here.
        foreach (Match link in Regex.Matches(text, @"https://codalus\.dev/(?<path>[^\s)#]*)(#(?<id>[^\s)]+))?"))
        {
            var html = await site.Http.GetStringAsync(new Uri(link.Groups["path"].Value, UriKind.Relative), TestContext.Current.CancellationToken);
            Assert.True(!link.Groups["id"].Success || html.Contains($"id=\"{link.Groups["id"].Value}\"", StringComparison.Ordinal), $"{link.Value} has no such heading");
        }

        foreach (Match link in Regex.Matches(text, @"https://github\.com/codalus-dev/codalus-ide/(?:blob|tree)/master/(?<path>[^\s)]+)"))
        {
            Assert.True(Path.Exists(Path.Combine(s_repoRoot, link.Groups["path"].Value)), $"{link.Value} isn't in the repository");
        }
    }

    [Fact]
    public async Task The_home_page_names_the_site_and_says_what_people_search_for()
    {
        var html = await Get(Options(), "");
        var title = WebUtility.HtmlDecode(Regex.Match(html, "<title>(?<text>[^<]*)</title>").Groups["text"].Value);
        foreach (var words in new[] { "open-source", "cross-platform", "C#", ".NET IDE" })
        {
            Assert.Contains(words, title, StringComparison.Ordinal);
        }

        var names = Regex.Matches(html, "<script type=\"application/ld\\+json\">(?<json>.*?)</script>", RegexOptions.Singleline)
            .Select(m => JsonElement.Parse(m.Groups["json"].Value)).Where(j => j.GetProperty("@type").GetString() == "WebSite").ToList();
        Assert.Equal("Codalus IDE", Assert.Single(names).GetProperty("name").GetString());
        Assert.Contains("href=\"compare/\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"csharp-ide-linux/\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_page_has_its_own_preview_image_and_the_docs_their_breadcrumbs()
    {
        var options = Options();
        var images = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in new[] { "", "features/", "download/", "docs/", "docs/debugging/", "docs/data/" })
        {
            var html = await Get(options, path);
            var og = Regex.Match(html, "<meta property=\"og:image\" content=\"https://codalus.dev/(?<file>assets/screenshots/[^\"]+)\"");
            Assert.True(og.Success, $"no og:image on /{path}");
            Assert.True(File.Exists(Path.Combine(s_repoRoot, "website", "wwwroot", og.Groups["file"].Value)), $"/{path}'s preview {og.Groups["file"].Value} doesn't exist");
            Assert.Contains($"<meta name=\"twitter:image\" content=\"https://codalus.dev/{og.Groups["file"].Value}\"", html, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(html, "property=\"og:image\""));
            images.Add(og.Groups["file"].Value);
        }

        Assert.True(images.Count >= 4, string.Join(", ", images)); // not one image for every page

        var debugging = await Get(options, "docs/debugging/");
        var crumbs = Regex.Matches(debugging, "<script type=\"application/ld\\+json\">(?<json>.*?)</script>", RegexOptions.Singleline)
            .Select(m => JsonElement.Parse(m.Groups["json"].Value)).Single(j => j.GetProperty("@type").GetString() == "BreadcrumbList");
        Assert.Equal(
            ["https://codalus.dev/", "https://codalus.dev/docs/", "https://codalus.dev/docs/debugging/"],
            crumbs.GetProperty("itemListElement").EnumerateArray().Select(i => i.GetProperty("item").GetString()));
    }

    [Fact]
    public async Task The_home_page_shows_each_app_model_with_its_picture()
    {
        var html = await Get(Options(), "");

        var tabs = Regex.Matches(html, "role=\"tab\" id=\"tab-(?<key>[a-z]+)\" aria-controls=\"model-\\k<key>\"").Select(m => m.Groups["key"].Value).ToList();
        Assert.Equal(["console", "blazor", "aspnet", "maui", "wpf", "winforms", "winui", "avalonia", "aspire", "wcf", "netfx"], tabs);
        foreach (var key in tabs)
        {
            var panel = Regex.Match(html, $"<div class=\"shot model\" role=\"tabpanel\" id=\"model-{key}\"[^>]*>\\s*<figure><img src=\"(?<file>assets/screenshots/[^\"]+)\"");
            Assert.True(panel.Success, $"no panel with a picture for {key}");
            Assert.True(File.Exists(Path.Combine(s_repoRoot, "website", "wwwroot", panel.Groups["file"].Value)), $"{key}'s {panel.Groups["file"].Value} doesn't exist");
        }

        // The first panel shows as the page loads, the others hidden until site.js selects one.
        Assert.Single(Regex.Matches(html, "role=\"tabpanel\" id=\"model-[a-z]+\" aria-labelledby=\"tab-[a-z]+\">"));

        // The main screenshot sits above them, the one picture the page loads at once.
        var main = html.IndexOf("<img src=\"assets/screenshots/editor-dark.png\"", StringComparison.Ordinal);
        Assert.InRange(main, 0, html.IndexOf("id=\"app-models\"", StringComparison.Ordinal));
        Assert.DoesNotContain("loading=\"eager\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_home_page_fetches_one_screenshot_as_it_loads_and_the_rest_when_they_near_the_viewport()
    {
        // Lighthouse's throttled model counts every picture fetched before the headline's paint against the largest
        // contentful paint: with the two spotlights' first pictures fetched at load (loading="lazy" alone fetches a
        // picture a screen or two below the fold), the home page's was 3.1 s and its performance 94, under the 95 that
        // eng/lighthouse.sh needs. So only the main screenshot is fetched with the page; every other one is lazy, inside
        // the frame (.shot > figure, the picture its only child) that site.css doesn't render until it nears the viewport,
        // which site.js does early.
        var html = await Get(Options(), "");
        var pictures = Regex.Matches(html, "<img src=\"assets/screenshots/(?<file>[^\"]+)\"(?<rest>[^>]*)>").ToList();
        Assert.True(pictures.Count > 10, $"{pictures.Count} screenshots on the home page");
        Assert.Equal(["editor-dark.png"], pictures.Where(p => !p.Groups["rest"].Value.Contains("loading=\"lazy\"", StringComparison.Ordinal)).Select(p => p.Groups["file"].Value));
        var framed = Regex.Count(html, "<div class=\"shot[^\"]*\"[^>]*>\\s*<figure><img src=\"assets/screenshots/[^\"]+\"[^>]*loading=\"lazy\"[^>]*></figure>");
        Assert.Equal(pictures.Count - 1, framed);

        var css = await File.ReadAllTextAsync(Path.Combine(s_repoRoot, "website", "wwwroot", "assets", "site.css"), TestContext.Current.CancellationToken);
        Assert.Matches(@"\.shot > figure:has\(> img\[loading=""lazy""\]:only-child\) \{[^}]*content-visibility: auto;[^}]*aspect-ratio: 1280 / 800;", css);
        var script = await File.ReadAllTextAsync(Path.Combine(s_repoRoot, "website", "wwwroot", "assets", "site.js"), TestContext.Current.CancellationToken);
        Assert.Contains("'.shot > figure > img[loading=\"lazy\"]:only-child'", script, StringComparison.Ordinal);
        Assert.Contains("contentVisibility = \"visible\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_home_page_shows_the_ai_features_with_their_pictures_and_guide_sections()
    {
        var html = await Get(Options(), "");

        // A spotlight of its own under the app models', AI Console first.
        var tabs = Regex.Matches(html, "role=\"tab\" id=\"aitab-(?<key>[a-z]+)\" aria-controls=\"ai-\\k<key>\"").Select(m => m.Groups["key"].Value).ToList();
        Assert.Equal(["console", "agent", "chat", "connect"], tabs);
        Assert.InRange(html.IndexOf("id=\"ai\"", StringComparison.Ordinal), html.IndexOf("id=\"app-models\"", StringComparison.Ordinal), html.IndexOf("id=\"everything\"", StringComparison.Ordinal));
        var guide = await Get(Options(), "docs/ai/");
        foreach (var key in tabs)
        {
            var panel = Regex.Match(html, $"<div class=\"shot model\" role=\"tabpanel\" id=\"ai-{key}\"[^>]*>\\s*<figure><img src=\"(?<file>assets/screenshots/[^\"]+)\"(?<rest>.*?)href=\"docs/ai/#(?<anchor>[a-z-]+)\"", RegexOptions.Singleline);
            Assert.True(panel.Success, $"no panel with a picture and a guide link for {key}");
            Assert.True(File.Exists(Path.Combine(s_repoRoot, "website", "wwwroot", panel.Groups["file"].Value)), $"{key}'s {panel.Groups["file"].Value} doesn't exist");
            Assert.Contains("loading=\"lazy\"", panel.Groups["rest"].Value, StringComparison.Ordinal);

            // The section of the guide each one links to exists.
            Assert.Contains($"id=\"{panel.Groups["anchor"].Value}\"", guide, StringComparison.Ordinal);
        }

        // Only the first shows as the page loads.
        Assert.Single(Regex.Matches(html, "role=\"tabpanel\" id=\"ai-[a-z]+\" aria-labelledby=\"aitab-[a-z]+\">"));
    }

    [Fact]
    public void Every_screenshot_on_the_site_is_a_picture_the_smoke_test_saves()
    {
        // website/screenshots.txt: <picture on the site> <runner> <the smoke test's picture> (eng/update-screenshots.sh).
        var entries = File.ReadLines(Path.Combine(s_repoRoot, "website", "screenshots.txt"))
            .Where(line => line.Trim().Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToList();
        Assert.All(entries, e => Assert.True(e.Length == 3 && e[1] is "Linux" or "Windows" or "macOS", string.Join(' ', e)));

        var onSite = Directory.GetFiles(Path.Combine(s_repoRoot, "website", "wwwroot", "assets", "screenshots"))
            .Select(Path.GetFileName).Order(StringComparer.Ordinal);
        Assert.Equal(onSite, entries.Select(e => e[0]).Order(StringComparer.Ordinal));

        // The names in SmokeTest's Screenshot and WebsiteScreenshotAsync calls, an interpolation's holes matching anything;
        // not a failed step's picture (smoke-test-{id}.png), which would match every name.
        var source = string.Concat(Directory.GetFiles(Path.Combine(s_repoRoot, "src", "Codalus.Shell", "Infrastructure"), "SmokeTest*.cs").Select(File.ReadAllText));
        var saved = Regex.Matches(source, @"Screenshot(?:Async)?\(\$?""(?<name>[^""]+\.png)""")
            .Select(m => m.Groups["name"].Value)
            .Where(name => name != "smoke-test-{id}.png")
            .Select(name => new Regex("^" + Regex.Replace(Regex.Escape(name), @"\\\{[^}]*\}", ".+") + "$"))
            .ToList();
        Assert.True(saved.Count > 50, $"only {saved.Count} Screenshot calls found");
        Assert.All(entries.Where(e => e[0].EndsWith(".png", StringComparison.Ordinal)), e => Assert.True(saved.Any(r => r.IsMatch(e[2])), $"{e[0]}: the smoke test saves no {e[2]}"));

        // A video comes from the story of the same name: a .sh recorded on Linux (eng/showcase/record.sh), or a .ps1 on
        // Windows (eng/showcase/record.ps1); nothing else is there.
        Assert.All(entries.Where(e => !e[0].EndsWith(".png", StringComparison.Ordinal)), e =>
        {
            Assert.Matches("\\.(mp4|jpg)$", e[0]);
            // A still is from the recording of the video beside it.
            Assert.True(entries.Any(v => v[0] == Path.ChangeExtension(e[0], ".mp4")), $"{e[0]} has no video");
            var story = $"eng/showcase/{Path.GetFileNameWithoutExtension(e[0])}";
            Assert.True((e[1], e[2]) == ("Linux", story + ".sh") || (e[1], e[2]) == ("Windows", story + ".ps1"), string.Join(' ', e));
            Assert.True(File.Exists(Path.Combine(s_repoRoot, e[2])), $"{e[0]}: there's no {e[2]}");
        });
    }

    [Fact]
    public async Task The_home_pages_videos_go_with_their_pictures_and_stay_small()
    {
        var html = await Get(Options(), "");
        var videos = Regex.Matches(html, "<img src=\"(?<picture>assets/screenshots/[^\"]+\\.(?:png|jpg))\"[^>]*data-video=\"(?<video>[^\"]+)\"")
            .Select(m => (Picture: m.Groups["picture"].Value, Video: m.Groups["video"].Value))
            .ToList();

        // The hero, the app models and the AI features that have one (Home.razor); a picture without a video has no
        // attribute.
        Assert.True(videos.Count >= 10, $"only {videos.Count} videos");
        Assert.Equal(videos.Count, Regex.Count(html, "data-video="));
        Assert.Contains(("assets/screenshots/editor-dark.png", "assets/screenshots/editor.mp4"), videos);
        Assert.All(videos, v =>
        {
            Assert.Matches("^assets/screenshots/[a-z-]+\\.mp4$", v.Video);
            var file = new FileInfo(Path.Combine(s_repoRoot, "website", "wwwroot", v.Video));
            Assert.True(file.Exists, $"{v.Video} doesn't exist");
            // A page's weight: each about the size of a screenshot, all of them well under Lighthouse's budget.
            Assert.True(file.Length < 1_200_000, $"{v.Video} is {file.Length / 1024} KB");
        });
    }

    [Fact]
    public async Task A_video_that_may_not_start_by_itself_gets_a_play_button()
    {
        // Reduced motion (Windows over Remote Desktop), less data and blocked autoplay used to leave the picture alone,
        // with nothing to say it had a video.
        var assets = Path.Combine(s_repoRoot, "website", "wwwroot", "assets");
        var script = await File.ReadAllTextAsync(Path.Combine(assets, "site.js"), TestContext.Current.CancellationToken);
        Assert.Contains("if (pictures.length && \"IntersectionObserver\" in window)", script, StringComparison.Ordinal);
        Assert.Contains("video.preload = autoplay ? \"auto\" : \"none\"", script, StringComparison.Ordinal);
        Assert.Contains("setPaused(frame, !autoplay);", script, StringComparison.Ordinal);
        Assert.Contains("error.name !== \"NotAllowedError\"", script, StringComparison.Ordinal);
        var css = await File.ReadAllTextAsync(Path.Combine(assets, "site.css"), TestContext.Current.CancellationToken);
        Assert.Contains(".motion.is-waiting .motion-toggle {", css, StringComparison.Ordinal);
        // Without it, a contrast theme draws the triangle, made of borders, as a square.
        Assert.Matches(@"\.motion-toggle \{[^}]*forced-color-adjust: none;", css);
    }

    [Fact]
    public async Task The_sitemap_dates_each_page_by_its_sources_last_commit_with_the_whole_history_only()
    {
        var repo = FakeRepository("The guide.");
        var noGit = await Get(Options() with { RepoRoot = repo }, "sitemap.xml");
        Assert.Contains("<loc>https://codalus.dev/docs/</loc>", noGit, StringComparison.Ordinal);
        Assert.DoesNotContain("<lastmod>", noGit, StringComparison.Ordinal);

        Git(repo, null, "init", "-q");
        Git(repo, "2026-10-01T12:00:00Z", "add", "docs/user-guide/README.md");
        Git(repo, "2026-10-01T12:00:00Z", "commit", "-q", "-m", "Guide");
        Git(repo, "2026-10-05T12:00:00Z", "add", ".");
        Git(repo, "2026-10-05T12:00:00Z", "commit", "-q", "-m", "Getting started");
        Git(repo, "2026-10-09T12:00:00Z", "commit", "-q", "--allow-empty", "-m", "Elsewhere");

        var sitemap = await Get(Options() with { RepoRoot = repo }, "sitemap.xml");
        Assert.Contains("<loc>https://codalus.dev/docs/</loc><lastmod>2026-10-01</lastmod>", sitemap, StringComparison.Ordinal);
        Assert.Contains("<loc>https://codalus.dev/docs/getting-started/</loc><lastmod>2026-10-05</lastmod>", sitemap, StringComparison.Ordinal);
        Assert.Contains("<loc>https://codalus.dev/</loc></url>", sitemap, StringComparison.Ordinal);

        // A shallow clone would date every page to its newest commit.
        var shallow = Path.Combine(_temp, "shallow");
        Git(_temp, null, "clone", "-q", "--depth", "1", new Uri(repo).AbsoluteUri, shallow);
        Assert.DoesNotContain("<lastmod>", await Get(Options() with { RepoRoot = shallow }, "sitemap.xml"), StringComparison.Ordinal);
    }

    private static SiteOptions Options(string? stable = null, string? nightly = null, string basePath = "/") =>
        new SiteOptions { RepoRoot = s_repoRoot, Stable = stable, Nightly = nightly, BasePath = basePath }.Resolved();

    private static async Task<string> Get(SiteOptions options, string path)
    {
        using var site = await RunningSite.StartAsync(options);
        return await site.Http.GetStringAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);
    }

    /// <summary>A release that has no showcase: 1.3.0's notes, under a version of their own, and the real guide.</summary>
    private SiteOptions WithoutAShowcase()
    {
        var notes = Regex.Match(File.ReadAllText(Path.Combine(s_repoRoot, "CHANGELOG.md")), @"^## 1\.3\.0\s*$(?<notes>.*?)(?=^## )", RegexOptions.Multiline | RegexOptions.Singleline).Groups["notes"].Value;
        var repo = FakeRepository("The guide.", changelog: "# Changelog\n\n## 9.9.0\n" + notes);
        foreach (var page in Directory.GetFiles(Path.Combine(s_repoRoot, "docs", "user-guide"), "*.md"))
        {
            File.Copy(page, Path.Combine(repo, "docs", "user-guide", Path.GetFileName(page)), overwrite: true); // the notes' links
        }

        File.Copy(Path.Combine(s_repoRoot, "docs", "plugins.md"), Path.Combine(repo, "docs", "plugins.md"));

        return Options(stable: "v9.9.0") with { RepoRoot = repo };
    }

    /// <summary>A repository with the real website files and a two-page guide.</summary>
    private string FakeRepository(string readmeBody, string? changelog = null)
    {
        var repo = Path.Combine(_temp, "repo");
        if (changelog is not null)
        {
            Directory.CreateDirectory(repo);
            File.WriteAllText(Path.Combine(repo, "CHANGELOG.md"), changelog);
        }

        var wwwroot = Path.Combine(s_repoRoot, "website", "wwwroot");
        foreach (var file in Directory.GetFiles(wwwroot, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(repo, "website", "wwwroot", Path.GetRelativePath(wwwroot, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var guide = Path.Combine(repo, "docs", "user-guide");
        Directory.CreateDirectory(guide);
        File.WriteAllText(Path.Combine(guide, "README.md"), "# User guide\n\nThe guide.\n\n" + readmeBody + "\n");
        File.WriteAllText(Path.Combine(guide, "getting-started.md"), "# Installing and first start\n\n## Prerequisites\n\n## First start\n\n### The first-run setup\n");
        // The guide's pages and headings the Home and Download pages' heroes, app models and AI features link to.
        foreach (var (page, body) in new[]
        {
            ("editing.md", "# Editing and navigating code\n"),
            ("web.md", "# Web development\n\n## Razor and Blazor\n"),
            ("maui.md", "# .NET MAUI\n\n## Paired machines\n"),
            ("windows-desktop.md", "# WPF, Windows Forms and WinUI 3\n\n## The WPF XAML Previewer\n\n## The Windows Forms designer\n\n## WinUI 3\n"),
            ("avalonia.md", "# Avalonia\n"),
            ("containers.md", "# Containers, Aspire and publishing\n\n## .NET Aspire\n"),
            ("wcf.md", "# WCF\n"),
            ("net-framework.md", "# .NET Framework\n\n## Not supported\n"),
            ("remote.md", "# Remote development\n"),
            ("ai.md", "# AI assistance\n\n## AI Chat\n\n## The IDE's tools\n\n## Codalus as an MCP server\n\n### Connecting one\n\n## AI Console\n"),
            ("compatibility.md", "# Compatibility: what 1.x keeps stable\n"),
            ("settings.md", "# The window, settings, themes and keyboard shortcuts\n\n## Components\n\n### Workloads\n"),
            ("whats-new.md", "# What's new in 1.0\n\n## Known limits\n"),
            // And those the compare and Linux pages link to.
            ("visual-basic.md", "# Visual Basic\n"),
            ("fsharp.md", "# F#\n"),
            ("debugging.md", "# Debugging\n"),
            ("testing.md", "# Testing\n"),
            ("profiling.md", "# Profiling and diagnostics\n"),
            ("godot.md", "# Godot games\n"),
            ("dotnet-versions.md", "# Older .NET versions\n"),
        })
        {
            File.WriteAllText(Path.Combine(guide, page), body);
        }

        return repo;
    }

    private static void Git(string dir, string? date, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in (string[])["-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", .. args])
        {
            start.ArgumentList.Add(arg);
        }

        if (date is not null)
        {
            start.Environment["GIT_AUTHOR_DATE"] = date;
            start.Environment["GIT_COMMITTER_DATE"] = date;
        }

        using var git = Process.Start(start)!;
        var stderr = git.StandardError.ReadToEndAsync();
        git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, $"git {string.Join(' ', args)}: {stderr.Result}");
    }

    /// <summary>The site served on a loopback port.</summary>
    private sealed class RunningSite : IDisposable
    {
        private readonly WebApplication _app;

        private RunningSite(WebApplication app, HttpClient http)
        {
            _app = app;
            Http = http;
        }

        public HttpClient Http { get; }

        public static async Task<RunningSite> StartAsync(SiteOptions options)
        {
            var app = SiteHost.Create(options, [], quiet: true);
            app.Urls.Add("http://127.0.0.1:0");
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new RunningSite(app, new HttpClient { BaseAddress = new Uri(address.TrimEnd('/') + "/") });
        }

        public void Dispose()
        {
            Http.Dispose();
            _app.StopAsync().GetAwaiter().GetResult();
            ((IDisposable)_app).Dispose();
        }
    }
}
