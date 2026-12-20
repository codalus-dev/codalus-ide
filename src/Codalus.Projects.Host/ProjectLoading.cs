using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;

namespace Codalus.Projects.Host;

/// <summary>
/// How the build host loads MSBuild's <see cref="Project"/>, the evaluation model it reads and edits projects through.
/// Unlike a <c>ProjectInstance</c> (the CLI's and a build's), a <see cref="Project"/> also expands, by default, the item
/// elements whose condition is false, to fill <see cref="Project.ItemsIgnoringCondition"/>; their patterns often name a
/// property that is empty where the condition is false. The Android workload, imported into every project once installed,
/// has <c>$(MonoAndroidResourcePrefix)\*\*.xml</c> under <c>'$(MonoAndroidResourcePrefix)' != ''</c>: outside Android
/// projects that is <c>/*/*.xml</c>, so every evaluation listed the root folder and opened each folder in it. On macOS that
/// opens <c>/home</c>, an automount the privacy system treats as a network volume: the first evaluation under a newly
/// installed or rebuilt app waited on its prompt, and the solution stayed at "Loading project 1 of 2" until it was
/// answered. Codalus never reads items ignoring their conditions, so none are evaluated.
/// </summary>
internal static class ProjectLoading
{
    /// <summary>The settings every <see cref="Project"/> the host loads has (with any others it needs).</summary>
    public const ProjectLoadSettings Default = ProjectLoadSettings.DoNotEvaluateElementsWithFalseCondition;

    /// <summary><see cref="Default"/>, and a missing, invalid or empty import skipped instead of failing the project.</summary>
    public const ProjectLoadSettings IgnoringImports = Default
        | ProjectLoadSettings.IgnoreMissingImports | ProjectLoadSettings.IgnoreInvalidImports | ProjectLoadSettings.IgnoreEmptyImports;

    /// <summary>
    /// Evaluates <paramref name="path"/> in <paramref name="collection"/> with its global properties and
    /// <paramref name="globalProperties"/> (as <see cref="ProjectCollection.LoadProject(string)"/>, with <see cref="Default"/>).
    /// </summary>
    public static Project Load(ProjectCollection collection, string path, IDictionary<string, string>? globalProperties = null) =>
        new(path, globalProperties, null, collection, Default);

    /// <summary>Evaluates <paramref name="xml"/> (an open project file, edited or not) with <see cref="Default"/>.</summary>
    public static Project Load(ProjectCollection collection, ProjectRootElement xml, IDictionary<string, string> globalProperties) =>
        new(xml, globalProperties, null, collection, Default);
}
