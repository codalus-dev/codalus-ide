namespace Codalus.Setup;

/// <summary>Setup's command line, which is Velopack's: everything given is passed on as it is.</summary>
internal static class SetupArguments
{
    private static readonly string[] s_withoutWindow = ["--silent", "-s", "--installto", "-t", "--help", "-h"];

    /// <summary>
    /// Whether to ask for the folder: not in a silent install (winget, scripts), when the folder is given or for the
    /// help. What follows <c>--</c> is for the app.
    /// </summary>
    public static bool AsksForFolder(IEnumerable<string> arguments) =>
        !arguments.TakeWhile(a => a != "--").Any(a =>
            s_withoutWindow.Contains(a, StringComparer.Ordinal) || a.StartsWith("--installto=", StringComparison.Ordinal));

    /// <summary>The folder given with <c>--installto</c>.</summary>
    public static string? FolderIn(IReadOnlyList<string> arguments)
    {
        for (var i = 0; i < arguments.Count && arguments[i] != "--"; i++)
        {
            if (arguments[i] is "--installto" or "-t")
            {
                return i + 1 < arguments.Count ? arguments[i + 1] : null;
            }

            if (arguments[i].StartsWith("--installto=", StringComparison.Ordinal))
            {
                return arguments[i]["--installto=".Length..];
            }
        }

        return null;
    }

    /// <summary>Velopack's arguments with the folder chosen.</summary>
    public static IReadOnlyList<string> WithFolder(IEnumerable<string> arguments, string folder) => ["--installto", folder, .. arguments];
}
