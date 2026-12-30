namespace Codalus.Workbench.Tunnels;

/// <summary>What a line of a tunnel tool's log says: its message, and the public address once the tunnel is connected.</summary>
/// <param name="Address">The public address, when the line names it.</param>
/// <param name="IsConnected">The tunnel is up from then on.</param>
public sealed record TunnelToolLine(string Message, bool IsError, Uri? Address, bool IsConnected)
{
    /// <summary>
    /// How surely an error says why the tool ended: only the surest ones are shown. ngrok writes its help text around its
    /// reason, on another stream, so the lines come in any order.
    /// </summary>
    public int Weight { get; init; }
}

/// <summary>
/// A service tunnels go through (ADR 0148) and the user's own tool for it: how it's asked for one tunnel, kept open by
/// one process, and how its log is read.
/// </summary>
public abstract class TunnelProvider
{
    /// <summary>What a tunnel's definition is kept with.</summary>
    public abstract string Id { get; }

    /// <summary>The service's name for the user.</summary>
    public abstract string Name { get; }

    /// <summary>The tool's command on the search path.</summary>
    public abstract string Tool { get; }

    /// <summary>The setting that names another tool.</summary>
    public abstract string ToolSetting { get; }

    /// <summary>The start of the names of inherited variables that would change the tunnel asked for, or null.</summary>
    public virtual string? OverridingVariables => null;

    /// <summary>Its addresses are new names, which may reach DNS only some time after the tunnel is connected.</summary>
    public virtual bool PublishesNames => false;

    /// <summary>What the file given to <see cref="Arguments"/> contains.</summary>
    public abstract string FileContent(IReadOnlyList<string> emails);

    /// <summary>The command line of a tunnel to <paramref name="local"/>, open to <paramref name="emails"/> or, when empty, to anyone.</summary>
    public abstract IReadOnlyList<string> Arguments(Uri local, IReadOnlyList<string> emails, string file);

    public abstract TunnelToolLine Read(string line);

    /// <summary>The tool's last words, or what they mean for the user.</summary>
    /// <param name="words">Its surest errors.</param>
    /// <param name="all">Everything it wrote as an error.</param>
    public virtual string Explain(string words, string all) => words;

    /// <summary>Whether the tool's last words say that it's too old for the service, and its own <c>update</c> command gets a newer one.</summary>
    public virtual bool IsOutdated(string words) => false;

    public static IReadOnlyList<TunnelProvider> All { get; } = [new CloudflareProvider(), new NgrokProvider()];

    /// <summary>The provider with an id (none: Cloudflare), or null: one a newer Codalus IDE knows isn't replaced by another service.</summary>
    public static TunnelProvider? Find(string? id) => All.FirstOrDefault(p => p.Id == (id ?? Cloudflared.ProviderId));

    private sealed class CloudflareProvider : TunnelProvider
    {
        public override string Id => Cloudflared.ProviderId;

        public override string Name => "Cloudflare";

        public override string Tool => "cloudflared";

        public override string ToolSetting => Cloudflared.ToolSetting;

        // cloudflared reads its options from these too: a token or an address of the user's own tunnel would win.
        public override string OverridingVariables => "TUNNEL_";

        public override bool PublishesNames => true;

        public override string FileContent(IReadOnlyList<string> emails) => string.Empty;

        public override IReadOnlyList<string> Arguments(Uri local, IReadOnlyList<string> emails, string file) => Cloudflared.Arguments(local, emails, file);

        public override TunnelToolLine Read(string line)
        {
            var (message, isError) = Cloudflared.Read(line);
            return new TunnelToolLine(message, isError, isError ? null : Cloudflared.PublicUrl(message), !isError && Cloudflared.IsConnected(message));
        }
    }

    private sealed class NgrokProvider : TunnelProvider
    {
        public override string Id => Ngrok.ProviderId;

        public override string Name => "ngrok";

        public override string Tool => "ngrok";

        public override string ToolSetting => Ngrok.ToolSetting;

        public override string FileContent(IReadOnlyList<string> emails) => Ngrok.Policy(emails);

        public override IReadOnlyList<string> Arguments(Uri local, IReadOnlyList<string> emails, string file) => Ngrok.Arguments(local, emails, file);

        public override TunnelToolLine Read(string line) => Ngrok.Read(line);

        public override string Explain(string words, string all) => Ngrok.Explain(words, all);

        public override bool IsOutdated(string words) => Ngrok.IsOutdated(words);
    }
}
