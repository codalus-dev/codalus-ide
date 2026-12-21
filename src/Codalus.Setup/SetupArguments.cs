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

    /// <summary>Velopack's arguments with the folder chosen.</summary>
    public static IReadOnlyList<string> WithFolder(IEnumerable<string> arguments, string folder) => ["--installto", folder, .. arguments];
}
