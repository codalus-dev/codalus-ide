using System.Globalization;

namespace Codalus.Windows.LiveAgent;

/// <summary>The live agent's records (ADR 0052): records separated by <see cref="Record"/>, fields by <see cref="Field"/>.</summary>
internal static class LiveRecords
{
    public const char Record = '\u001e';
    public const char Field = '\u001f';

    public static string Clean(string? text) =>
        (text ?? string.Empty).Replace(Record, ' ').Replace(Field, ' ').Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    public static string Join(IEnumerable<IEnumerable<string>> records) =>
        string.Join(Record.ToString(), records.Select(r => string.Join(Field.ToString(), r.Select(Clean))));

    public static string Number(double value) =>
        double.IsFinite(value) ? value.ToString("0.##", CultureInfo.InvariantCulture) : "0";

    public static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>A path step as the IDE reads it (<c>LiveSession.PathAsync</c>): type, ordinal among its siblings of that type, name.</summary>
    public static string Step(string type, int ordinal, string? name) => type + ":" + Text(ordinal) + ":" + (name ?? string.Empty).Replace(':', ' ').Replace('/', ' ');
}
