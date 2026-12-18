using Codalus.LanguageServices.Protocol;

namespace Codalus.GDScript.Host.Features;

/// <summary>
/// A script's errors and warnings as Godot reports them, worded as Godot words them (in English, as Godot doesn't
/// translate them: ADR 0121). A warning's code is its name (<c>UNUSED_VARIABLE</c>), as <c>@warning_ignore</c> takes it.
/// </summary>
internal static class DiagnosticsFeature
{
    public const string Source = "GDScript";

    public static Diagnostic[] Of(ScriptAnalysis script)
    {
        var text = script.Text;
        var diagnostics = new List<Diagnostic>();
        foreach (var error in script.Errors)
        {
            diagnostics.Add(new Diagnostic(Range(text, error.StartOffset, error.EndOffset), DiagnosticSeverity.Error, null, Source, error.Message));
        }

        foreach (var warning in script.Warnings)
        {
            var unused = warning.WarningCode is GDScriptWarning.Code.UnusedVariable or GDScriptWarning.Code.UnusedLocalConstant or GDScriptWarning.Code.UnusedPrivateClassVariable
                or GDScriptWarning.Code.UnusedParameter or GDScriptWarning.Code.UnusedSignal or GDScriptWarning.Code.UnreachableCode or GDScriptWarning.Code.UnreachablePattern;
            diagnostics.Add(new Diagnostic(Range(text, warning.StartOffset, warning.EndOffset), DiagnosticSeverity.Warning, warning.GetName(), Source, warning.GetMessage())
            {
                Tags = unused ? [DiagnosticTag.Unnecessary] : null,
            });
        }

        return [.. diagnostics];
    }

    // Godot's range of a problem; at least the character it starts at, so the editor can underline it.
    private static LanguageServices.Protocol.Range Range(SourceText text, int start, int end)
    {
        start = Math.Clamp(start, 0, text.Length);
        end = Math.Clamp(end, start, text.Length);
        if (end == start)
        {
            if (start < text.Length && text.Text[start] is not ('\n' or '\r'))
            {
                end = start + 1;
            }
            else if (start > 0 && text.Text[start - 1] is not ('\n' or '\r'))
            {
                start--;
            }
        }

        return text.RangeOf(start, end);
    }
}
