using System.Text.Json;
using Codalus.LanguageServices.Protocol;

namespace Codalus.Workbench.Testing;

/// <summary>What came of one change of the code (a mutant), as the report format names it.</summary>
public enum MutantStatus
{
    /// <summary>A test failed with it.</summary>
    Killed,

    /// <summary>The tests ran into their time limit with it: noticed too.</summary>
    Timeout,

    /// <summary>Every test passed with it.</summary>
    Survived,

    /// <summary>No test runs the code.</summary>
    NoCoverage,

    /// <summary>The code didn't compile with it.</summary>
    CompileError,

    /// <summary>The tests couldn't run with it.</summary>
    RuntimeError,

    /// <summary>Left out: by the configuration, a comment, or because the file didn't change.</summary>
    Ignored,

    /// <summary>The run ended before it.</summary>
    Pending,
}

/// <summary>A change of the code the tests were run with. Lines and columns are zero-based; the end is exclusive.</summary>
public sealed record Mutant(string Id, string Path, string Mutator, Position Start, Position End, string Original, string? Replacement, MutantStatus Status, string? Reason)
{
    /// <summary>The names of the tests that run the code.</summary>
    public IReadOnlyList<string> CoveredBy { get; init; } = [];

    public IReadOnlyList<string> KilledBy { get; init; } = [];

    /// <summary>Whether every test that runs the code already fails without the change: that it survived says nothing then.</summary>
    public bool OnlyFailingTests { get; init; }

    /// <summary>What the user has to look at: no test noticed it.</summary>
    public bool IsUndetected => Status is MutantStatus.Survived or MutantStatus.NoCoverage;

    /// <summary>Whether a test noticed it.</summary>
    public bool IsDetected => Status is MutantStatus.Killed or MutantStatus.Timeout;

    /// <summary>The file's text with this change made; null when its code isn't there any more, or the report doesn't say what it became.</summary>
    public string? ApplyTo(string text)
    {
        return Replacement is null || Find(text) is not var (from, to) ? null : string.Concat(text.AsSpan(0, from), Replacement, text.AsSpan(to));
    }

    /// <summary>Where its code is in the file's text; null when it isn't there any more.</summary>
    public (int Start, int End)? Find(string text) =>
        Offset(text, Start) is { } from && Offset(text, End) is { } to && to >= from
            && string.Equals(text[from..to].ReplaceLineEndings("\n"), Original, StringComparison.Ordinal)
            ? (from, to)
            : null;

    private static int? Offset(string text, Position position)
    {
        var start = 0;
        for (var line = 0; line < position.Line; line++)
        {
            start = text.IndexOf('\n', start) + 1;
            if (start == 0)
            {
                return null;
            }
        }

        return start + position.Character <= text.Length ? start + position.Character : null;
    }
}

/// <summary>The mutants of a file, or of several, counted.</summary>
public readonly record struct MutationCounts(int Detected, int Survived, int NoCoverage)
{
    public int Total => Detected + Survived + NoCoverage;

    /// <summary>The mutation score in percent; null when nothing was tested. Mutants that couldn't be tested don't count.</summary>
    public double? Score => Total == 0 ? null : 100.0 * Detected / Total;

    public static MutationCounts operator +(MutationCounts a, MutationCounts b) => new(a.Detected + b.Detected, a.Survived + b.Survived, a.NoCoverage + b.NoCoverage);

    public static MutationCounts Of(IEnumerable<Mutant> mutants)
    {
        var (detected, survived, uncovered) = (0, 0, 0);
        foreach (var mutant in mutants)
        {
            detected += mutant.IsDetected ? 1 : 0;
            survived += mutant.Status == MutantStatus.Survived ? 1 : 0;
            uncovered += mutant.Status == MutantStatus.NoCoverage ? 1 : 0;
        }

        return new(detected, survived, uncovered);
    }
}

public sealed record MutatedFile(string Path, IReadOnlyList<Mutant> Mutants)
{
    public MutationCounts Counts { get; } = MutationCounts.Of(Mutants);
}

/// <summary>
/// A mutation testing report (M81): the JSON of the mutation-testing-elements schema, version 1 or 2, which Stryker.NET
/// writes. Unknown members are skipped, an unknown status is left out of the score.
/// </summary>
public sealed record MutationReport(IReadOnlyList<MutatedFile> Files)
{
    /// <summary>What Stryker.NET gives as the reason of a mutant that only failing tests run.</summary>
    private const string OnlyFailingTestsReason = "Only covered by already failing tests.";

    public MutationCounts Counts { get; } = Files.Aggregate(default(MutationCounts), (sum, file) => sum + file.Counts);

    /// <summary>How many tests failed before any change was made.</summary>
    public int FailingTests { get; init; }

    /// <param name="onlyFailingTests">The ids of the mutants that only failing tests run, where the tool told: a run on what changed leaves it out of its report.</param>
    /// <exception cref="JsonException">It isn't a report.</exception>
    public static MutationReport Parse(string json, IReadOnlySet<string>? onlyFailingTests = null)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("The file isn't a mutation testing report: it has no \"files\".");
        }

        var projectRoot = Text(root, "projectRoot");
        var tests = TestNames(root);
        return new([.. files.EnumerateObject().Select(f => File(f, projectRoot, tests, onlyFailingTests)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)]);
    }

    private static MutatedFile File(JsonProperty file, string? projectRoot, Dictionary<string, string> tests, IReadOnlySet<string>? onlyFailingTests)
    {
        var path = System.IO.Path.IsPathRooted(file.Name) || projectRoot is null ? file.Name : System.IO.Path.GetFullPath(System.IO.Path.Combine(projectRoot, file.Name));
        var lines = (Text(file.Value, "source") ?? string.Empty).Split('\n');
        if (!file.Value.TryGetProperty("mutants", out var mutants) || mutants.ValueKind != JsonValueKind.Array)
        {
            return new(path, []);
        }

        return new(path, [.. mutants.EnumerateArray().Select(m =>
        {
            var location = m.GetProperty("location");
            var (start, end) = (At(location.GetProperty("start")), At(location.GetProperty("end")));
            var (id, status, reason) = (Text(m, "id") ?? string.Empty, Status(Text(m, "status")), Text(m, "statusReason"));
            return new Mutant(id, path, Text(m, "mutatorName") ?? string.Empty, start, end, Slice(lines, start, end), Text(m, "replacement"), status, reason)
            {
                OnlyFailingTests = status == MutantStatus.Survived && (reason == OnlyFailingTestsReason || onlyFailingTests?.Contains(id) == true),
                CoveredBy = Names(m, "coveredBy", tests),
                KilledBy = Names(m, "killedBy", tests),
            };
        }).OrderBy(m => m.Start.Line).ThenBy(m => m.Start.Character).ThenBy(m => m.End.Line).ThenBy(m => m.End.Character)]);
    }

    /// <summary>The names of the report's tests by their id (<c>testFiles</c>, schema 2).</summary>
    private static Dictionary<string, string> TestNames(JsonElement root)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("testFiles", out var files) && files.ValueKind == JsonValueKind.Object)
        {
            foreach (var test in files.EnumerateObject().Where(f => f.Value.TryGetProperty("tests", out _)).SelectMany(f => f.Value.GetProperty("tests").EnumerateArray()))
            {
                if (Text(test, "id") is { } id && Text(test, "name") is { } name)
                {
                    names[id] = name;
                }
            }
        }

        return names;
    }

    private static List<string> Names(JsonElement mutant, string member, Dictionary<string, string> tests) =>
        mutant.TryGetProperty(member, out var ids) && ids.ValueKind == JsonValueKind.Array
            ? [.. ids.EnumerateArray().Select(i => i.GetString()).OfType<string>().Select(i => tests.GetValueOrDefault(i, i)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]
            : [];

    private static MutantStatus Status(string? status) => Enum.TryParse<MutantStatus>(status, out var known) ? known : MutantStatus.Ignored;

    private static Position At(JsonElement position) => new(Math.Max(0, position.GetProperty("line").GetInt32() - 1), Math.Max(0, position.GetProperty("column").GetInt32() - 1));

    private static string? Text(JsonElement element, string member) => element.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Slice(string[] lines, Position start, Position end)
    {
        if (start.Line >= lines.Length || end.Line >= lines.Length || end.Line < start.Line)
        {
            return string.Empty;
        }

        string Part(int line)
        {
            var text = lines[line].TrimEnd('\r');
            var to = line == end.Line ? Math.Min(end.Character, text.Length) : text.Length;
            var from = line == start.Line ? Math.Min(start.Character, to) : 0;
            return text[from..to];
        }

        return string.Join('\n', Enumerable.Range(start.Line, end.Line - start.Line + 1).Select(Part));
    }
}
