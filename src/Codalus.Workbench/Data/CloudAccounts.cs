namespace Codalus.Workbench.Data;

/// <summary>
/// The cloud sign-ins this machine has (M70c), for the Database Explorer's Azure and AWS nodes: the Azure CLI's
/// configuration folder, and the AWS CLI's profiles from its config and credentials files. Only names are read; the
/// credentials stay the CLIs' own, used by the data host through the vendors' SDKs.
/// </summary>
public static class CloudAccounts
{
    /// <summary>Whether the Azure CLI has signed in here, or is installed (its folder: <c>AZURE_CONFIG_DIR</c>, else <c>~/.azure</c>).</summary>
    public static bool HasAzureCli(string? home = null) =>
        Directory.Exists(Environment.GetEnvironmentVariable("AZURE_CONFIG_DIR") is { Length: > 0 } dir ? dir : Path.Combine(home ?? Home, ".azure"));

    /// <summary>
    /// The AWS CLI's profiles, <c>default</c> first: the sections of its config file (<c>[profile dev]</c>, <c>[default]</c>)
    /// and of its credentials file (<c>[dev]</c>), where <c>AWS_CONFIG_FILE</c> and <c>AWS_SHARED_CREDENTIALS_FILE</c> put them.
    /// </summary>
    public static IReadOnlyList<string> AwsProfiles(string? home = null)
    {
        var folder = Path.Combine(home ?? Home, ".aws");
        var config = Environment.GetEnvironmentVariable("AWS_CONFIG_FILE") is { Length: > 0 } c ? c : Path.Combine(folder, "config");
        var credentials = Environment.GetEnvironmentVariable("AWS_SHARED_CREDENTIALS_FILE") is { Length: > 0 } k ? k : Path.Combine(folder, "credentials");
        var profiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, inConfig) in new[] { (config, true), (credentials, false) })
        {
            foreach (var section in Sections(file))
            {
                // The config file names profiles "profile dev" (and "sso-session x", "services y", which aren't profiles).
                var name = !inConfig || section == "default" ? section
                    : section.StartsWith("profile ", StringComparison.Ordinal) ? section["profile ".Length..].Trim()
                    : null;
                if (name is { Length: > 0 })
                {
                    profiles.Add(name);
                }
            }
        }

        return [.. profiles.OrderBy(p => p == "default" ? 0 : 1).ThenBy(p => p, StringComparer.OrdinalIgnoreCase)];
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static IEnumerable<string> Sections(string file)
    {
        string[] lines;
        try
        {
            lines = File.Exists(file) ? File.ReadAllLines(file) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                yield return trimmed[1..^1].Trim();
            }
        }
    }
}
