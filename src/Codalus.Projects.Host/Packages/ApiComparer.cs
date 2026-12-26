using System.Xml;
using System.Xml.Linq;
using Codalus.Projects.Protocol;

namespace Codalus.Projects.Host.Packages;

/// <summary>
/// The .NET SDK's own API comparison (ApiCompat, which its package validation uses), run in a build of the project (M84,
/// ADR 0155). Its messages are translated text, so the differences are read from the suppression files it writes: one of
/// the breaking changes, and one of strict mode's, which has every difference.
/// </summary>
internal static class ApiComparer
{
    public const string Target = "CodalusCompareApi";

    /// <summary>What the target writes when the SDK has no such task.</summary>
    public const string SdkTooOld = "CODALUSAPI001";

    // The task's options are the ones Microsoft.NET.ApiCompat.targets gives it from the project's properties.
    private const string Options = """
        NoWarn="$(NoWarn)" RespectInternals="$(ApiCompatRespectInternals)" EnableRuleAttributesMustMatch="$(ApiCompatEnableRuleAttributesMustMatch)" ExcludeAttributesFiles="@(ApiCompatExcludeAttributesFile)" EnableRuleCannotChangeParameterName="$(ApiCompatEnableRuleCannotChangeParameterName)" RoslynAssembliesPath="$(RoslynAssembliesPath)" GenerateSuppressionFile="true"
        """;

    private const string TargetsText = $"""
        <Project>
          <!-- Written by Codalus IDE's build host: compares the built assembly's public API with a baseline's. -->
          <Target Name="{Target}" DependsOnTargets="CodalusCheckApiCompat;CollectApiCompatInputs;FindReferenceAssembliesForReferences">
            <Microsoft.DotNet.ApiCompat.Task.ValidateAssembliesTask LeftAssemblies="$(CodalusApiBaseline)" RightAssemblies="@(IntermediateAssembly->'%(FullPath)')" LeftAssembliesReferences="@(ReferencePathWithRefAssemblies, ',')" RightAssembliesReferences="@(ReferencePathWithRefAssemblies, ',')" SuppressionOutputFile="$(CodalusApiOutput)breaking.xml" {Options} />
            <Microsoft.DotNet.ApiCompat.Task.ValidateAssembliesTask LeftAssemblies="$(CodalusApiBaseline)" RightAssemblies="@(IntermediateAssembly->'%(FullPath)')" LeftAssembliesReferences="@(ReferencePathWithRefAssemblies, ',')" RightAssembliesReferences="@(ReferencePathWithRefAssemblies, ',')" SuppressionOutputFile="$(CodalusApiOutput)all.xml" EnableStrictMode="true" {Options} />
            <WriteLinesToFile File="$(CodalusApiOutput)assembly.txt" Lines="@(IntermediateAssembly->'%(FullPath)')" Overwrite="true" />
          </Target>
          <Target Name="CodalusCheckApiCompat">
            <Error Code="{SdkTooOld}" Text="This .NET SDK has no API comparison." Condition="'$(DotNetApiCompatTaskAssembly)' == ''" />
          </Target>
        </Project>
        """;

    /// <summary>The arguments of the <c>dotnet</c> that builds one framework and compares it; the results go into <paramref name="output"/>.</summary>
    public static IReadOnlyList<string> Arguments(string project, string framework, bool multiTargeted, string baseline, string output, IReadOnlyDictionary<string, string> properties)
    {
        var targets = Path.Combine(output, "Codalus.CompareApi.targets");
        File.WriteAllText(targets, TargetsText);
        var arguments = new List<string> { "build", project, $"-t:Build;{Target}", "-nologo", "-v:minimal" };
        if (multiTargeted)
        {
            arguments.Add("-p:TargetFramework=" + framework);
        }

        arguments.AddRange(properties.Select(p => $"-p:{p.Key}={Escape(p.Value)}"));
        arguments.Add("-p:CustomAfterMicrosoftCommonTargets=" + Escape(targets));
        arguments.Add("-p:CodalusApiBaseline=" + Escape(baseline));
        arguments.Add("-p:CodalusApiOutput=" + Escape(output + Path.DirectorySeparatorChar));
        return arguments;
    }

    private static string Escape(string value) => value.Replace("%", "%25", StringComparison.Ordinal).Replace(";", "%3B", StringComparison.Ordinal).Replace(",", "%2C", StringComparison.Ordinal);

    public static (string? Assembly, ApiChange[] Changes) Read(string output)
    {
        var assembly = Path.Combine(output, "assembly.txt");
        return (File.Exists(assembly) ? File.ReadAllText(assembly).Trim() : null, Changes(Differences(Path.Combine(output, "breaking.xml")), Differences(Path.Combine(output, "all.xml"))));
    }

    /// <summary>
    /// The changes, from the breaking differences and strict mode's. Strict mode reports a missing type or member
    /// (CP0001, CP0002) of either side alike, so one that doesn't break is one the project added.
    /// </summary>
    internal static ApiChange[] Changes(IReadOnlyCollection<(string Rule, string Target)> breaking, IReadOnlyCollection<(string Rule, string Target)> all)
    {
        var changes = breaking.Distinct().Select(d => new ApiChange(d.Rule, d.Target, Kind(d.Rule), Breaking: true)).ToList();
        var known = changes.Select(c => c.Target).ToHashSet(StringComparer.Ordinal);
        changes.AddRange(all.Distinct().Except(breaking)
            // An interface's new member breaks as CP0006, and strict mode has it as missing too.
            .Where(d => !IsMissing(d.Rule) || !known.Contains(d.Target))
            .Select(d => new ApiChange(d.Rule, d.Target, IsMissing(d.Rule) ? ApiChange.Added : Kind(d.Rule), Breaking: false)));
        return [.. changes.OrderBy(c => c.Target.Length > 2 ? c.Target[2..] : c.Target, StringComparer.Ordinal).ThenBy(c => c.Rule, StringComparer.Ordinal)];
    }

    private static bool IsMissing(string rule) => rule is "CP0001" or "CP0002";

    private static string Kind(string rule) => rule switch
    {
        "CP0001" or "CP0002" => ApiChange.Removed,
        "CP0005" or "CP0006" => ApiChange.Added, // an abstract member, an interface's member
        _ => ApiChange.Changed,
    };

    /// <summary>The rules and targets of a suppression file. The task writes none when there is no difference.</summary>
    private static List<(string Rule, string Target)> Differences(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return [.. XDocument.Load(reader).Descendants("Suppression")
            .Select(s => (Rule: s.Element("DiagnosticId")?.Value ?? string.Empty, Target: s.Element("Target")?.Value ?? string.Empty))
            // CP0003 is the assembly's own identity: a new version of a library has a new version.
            .Where(d => d.Rule.Length > 0 && d.Target.Length > 0 && d.Rule != "CP0003")];
    }
}
