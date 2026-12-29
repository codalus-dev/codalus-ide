using System.Text;

namespace Codalus.Website.Site;

/// <summary>
/// <c>/llms.txt</c>: the site for AI agents, in the Markdown layout of llmstxt.org. A title, what Codalus IDE is, then
/// lists of links, each with a line on what is behind it. Written from the site's own pages and the user guide, so a
/// new page is in it without anyone remembering to add it.
/// </summary>
internal static class LlmsTxt
{
    public const string Url = "llms.txt";

    public static string Write(SiteOptions site, UserGuide guide)
    {
        var text = new StringBuilder()
            .Append("# Codalus IDE\n\n")
            .Append("> A free, open-source IDE for C# and .NET on Windows, macOS and Linux: Roslyn editor, debugger, tests, profiler, Git and designers. MIT licensed, no telemetry.\n\n")
            .Append("Codalus IDE is a desktop app. Coding agents can use it through MCP: `codalus mcp` is a server on standard input and output ")
            .Append("that runs on the user's machine and offers the IDE's compiler, tests, debugger, profiler and Git. ")
            .Append("It reaches a running IDE once the user turns on MCP Server in its options; `codalus mcp --folder <path>` starts an IDE without a window on a folder the user trusts. ")
            .Append("This website has no MCP endpoint. Setup: ").Append(site.BaseUrl).Append(GuidePage.GuideUrl("ai")).Append("#codalus-as-an-mcp-server\n");

        Section("Pages");
        foreach (var page in SiteHost.MainPages)
        {
            Link(page.Title, site.BaseUrl + page.Url, page.About);
        }

        Section("User guide");
        foreach (var page in guide.Pages)
        {
            var (title, description) = GuideMeta.Of(page);
            Link(title, site.BaseUrl + page.Url, description);
        }

        Section("Source");
        Link("Repository", site.GitHub, "The source code, issues and releases.");
        Link("User guide in Markdown", site.Tree(UserGuide.Folder), "The files the user guide's pages are made from.");
        Link("Writing plugins", site.Blob("docs/plugins.md"), "How to write, test and publish a plugin in C#.");
        return text.ToString();

        void Section(string name) => text.Append("\n## ").Append(name).Append("\n\n");
        void Link(string title, string url, string about) =>
            text.Append("- [").Append(title).Append("](").Append(url).Append("): ").Append(about).Append('\n');
    }
}
