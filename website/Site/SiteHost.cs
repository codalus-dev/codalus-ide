using System.Text;
using Codalus.Website.Components;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Codalus.Website.Site;

/// <summary>
/// The website as an ASP.NET Core app: Razor components rendered on the server (static SSR, no interactivity), the
/// files in <c>wwwroot</c>, and the docs search index, sitemap, robots.txt and llms.txt. <c>--export &lt;dir&gt;</c> starts it on
/// a loopback port, writes every page to static files for GitHub Pages (<see cref="SiteExporter"/>) and stops.
/// </summary>
internal static class SiteHost
{
    private static readonly Dictionary<string, string> s_switches = new(StringComparer.Ordinal)
    {
        ["--export"] = "Export",
        ["--stable"] = "Site:Stable",
        ["--nightly"] = "Site:Nightly",
        ["--ref"] = "Site:Ref",
        ["--base-url"] = "Site:BaseUrl",
        ["--repo"] = "Site:Repository",
    };

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            var config = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args, s_switches).Build();
            var options = config.GetSection("Site").Get<SiteOptions>() ?? new SiteOptions();
            if (config["Export"] is not { Length: > 0 } exportDir)
            {
                await using var app = Create(options.Resolved(), args, quiet: false);
                await app.RunAsync();
                return 0;
            }

            options = (options with { BasePath = new Uri(options.BaseUrl).AbsolutePath }).Resolved();

            // dotnet run starts a web app in its project folder, so a relative path is taken from the repository root.
            var outDir = Path.GetFullPath(exportDir, options.RepoRoot);
            var written = await ExportAsync(options, outDir);
            Console.WriteLine($"Exported {written.Count} files to {outDir} (downloads: {options.Stable ?? options.Nightly ?? "the releases page"}).");
            return 0;
        }
        catch (SiteException e)
        {
            Console.Error.WriteLine($"error: {e.Message}");
            return 1;
        }
    }

    public static WebApplication Create(SiteOptions options, string[] args, bool quiet)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = Path.Combine(options.RepoRoot, "website"),
            WebRootPath = options.WebRoot,
        });
        if (quiet)
        {
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
        }

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<Releases>();
        builder.Services.AddSingleton<UserGuide>();
        builder.Services.AddSingleton<ReleaseNotes>();
        builder.Services.AddSingleton<PageDates>();
        builder.Services.AddRazorComponents();

        var app = builder.Build();
        app.UseStatusCodePagesWithReExecute("/404.html");
        app.UseStaticFiles();
        app.UseAntiforgery();
        MapData(app);
        app.MapRazorComponents<App>();
        return app;
    }

    /// <summary>Starts the site on a loopback port and exports it into <paramref name="outDir"/>.</summary>
    public static async Task<IReadOnlyList<string>> ExportAsync(SiteOptions options, string outDir)
    {
        await using var app = Create(options, [], quiet: true);
        app.Urls.Clear();
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            var exporter = new SiteExporter(
                app.Services.GetRequiredService<UserGuide>(), app.Services.GetRequiredService<ReleaseNotes>(), app.Services.GetRequiredService<EndpointDataSource>());
            return await exporter.ExportAsync(new Uri(address.TrimEnd('/') + "/"), outDir);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>The pages a sitemap lists, relative to the site's base, with the file each is written in.</summary>
    public static IEnumerable<(string Url, string Source)> Pages(UserGuide guide, ReleaseNotes notes) =>
        MainPages.Select(p => (p.Url, p.Source))
            .Concat(notes.All.Where(n => n != notes.Latest).Select(n => (notes.PageOf(n.Version), "CHANGELOG.md")))
            .Concat(guide.Pages.Select(p => (p.Url, p.Source)));

    /// <summary>The pages beside the user guide and the older releases, with the file each is written in and what
    /// <c>llms.txt</c> says about it.</summary>
    internal static readonly IReadOnlyList<(string Url, string Source, string Title, string About)> MainPages =
    [
        ("", "website/Components/Pages/Home.razor", "Home", "What Codalus IDE is and the kinds of .NET app it builds."),
        ("features/", "website/Components/Pages/Features.razor", "Features", "Everything the IDE does, area by area."),
        ("download/", "website/Components/Pages/Download.razor", "Download", "Installers and package manager commands for Windows, macOS and Linux, x64 and arm64."),
        ("compare/", "website/Components/Pages/Compare.razor", "Compare", "Codalus IDE next to Visual Studio, JetBrains Rider and VS Code, and when to choose each."),
        ("csharp-ide-linux/", "website/Components/Pages/LinuxIde.razor", "C# IDE on Linux", "What works on Linux and how to install it on each distribution."),
        (ReleaseNotes.Url, "CHANGELOG.md", "What's new", "The newest release: its features, fixes and changes."),
        (ReleaseHistory.Url, "CHANGELOG.md", "Release history", "Every release, newest first, with links to its full notes."),
    ];

    private static void MapData(WebApplication app)
    {
        app.MapGet("/docs/search-index.json", (UserGuide guide) =>
            Results.Json(guide.Pages.Select(p => new { title = p.Title, url = p.Url, sections = p.Sections })));

        app.MapGet("/sitemap.xml", (UserGuide guide, ReleaseNotes notes, SiteOptions site, PageDates dates) =>
        {
            var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");
            foreach (var (url, source) in Pages(guide, notes))
            {
                xml.Append("  <url><loc>").Append(site.BaseUrl).Append(url).Append("</loc>");
                if (dates.Of(source) is { } day)
                {
                    xml.Append("<lastmod>").Append(day).Append("</lastmod>");
                }

                xml.Append("</url>\n");
            }

            return Results.Text(xml.Append("</urlset>\n").ToString(), "application/xml", Encoding.UTF8);
        });

        app.MapGet("/robots.txt", (SiteOptions site) => Results.Text($"User-agent: *\nAllow: /\nSitemap: {site.BaseUrl}sitemap.xml\n"));

        app.MapGet("/" + LlmsTxt.Url, (UserGuide guide, SiteOptions site) => Results.Text(LlmsTxt.Write(site, guide), "text/plain", Encoding.UTF8));
    }
}
