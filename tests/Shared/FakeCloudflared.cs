namespace Codalus.Tests;

/// <summary>The stand-in cloudflared, and ngrok when it's given ngrok's command line (tests/Codalus.Cloudflared.Fake, M102) with a folder of its own, which says what it does and logs its command lines.</summary>
internal sealed class FakeCloudflared : IDisposable
{
    public FakeCloudflared()
    {
        Folder = Path.Combine(Path.GetTempPath(), "codalus-cloudflared-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Folder);
    }

    /// <summary>The stand-in's program, built next to this test project's (tests/&lt;project&gt;/bin/&lt;configuration&gt;/&lt;framework&gt;/).</summary>
    public static string Program
    {
        get
        {
            var framework = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var configuration = framework.Parent!;
            var tests = configuration.Parent!.Parent!.Parent!;
            return Path.Combine(tests.FullName, "Codalus.Cloudflared.Fake", "bin", configuration.Name, framework.Name, "codalus-fake-cloudflared.dll");
        }
    }

    public string Folder { get; }

    /// <summary>The value of <c>tunnels.cloudflared</c>: the stand-in's command line.</summary>
    public static string Setting => "dotnet \"" + Program + "\"";

    /// <summary>The variable that points the stand-in at <see cref="Folder"/>.</summary>
    public KeyValuePair<string, string> Variable => new("CODALUS_FAKE_CLOUDFLARED", Folder);

    /// <summary>What it does from the next start on: empty, <c>refuse</c>, <c>old</c> or <c>silent</c>.</summary>
    public string Mode
    {
        set => File.WriteAllText(Path.Combine(Folder, "mode"), value);
    }

    /// <summary>The command lines run so far.</summary>
    public IReadOnlyList<string> Commands => File.Exists(Path.Combine(Folder, "commands.log")) ? File.ReadAllLines(Path.Combine(Folder, "commands.log")) : [];

    /// <summary>Ends the tunnels that are open, as when the service drops them.</summary>
    public void EndTunnels() => File.WriteAllText(Path.Combine(Folder, "end"), string.Empty);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
