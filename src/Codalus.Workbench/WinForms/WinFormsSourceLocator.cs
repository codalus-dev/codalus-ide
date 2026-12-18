using System.Text.RegularExpressions;

namespace Codalus.Workbench.WinForms;

/// <summary>
/// Go to XAML for a running Windows Forms app (M72c, ADR 0136): the line of a form's or user control's
/// <c>InitializeComponent</c> that creates a control, which is where the designer declares it. The live agent names the
/// class whose <c>InitializeComponent</c> creates the control and the control's name; this finds them in the solution's
/// C# and Visual Basic files, the designer file (<c>Form1.Designer.cs</c>) first.
/// </summary>
public static partial class WinFormsSourceLocator
{
    /// <summary>
    /// The file and 1-based line where <paramref name="classFullName"/>'s <c>InitializeComponent</c> creates
    /// <paramref name="name"/> (<c>this.okButton = new …</c>, <c>okButton = new …</c>, <c>Me.okButton = New …</c>), or
    /// the method's own line when there's no name or no such line; null when no file declares the class with the method.
    /// </summary>
    public static (string Path, int Line)? Find(IEnumerable<(string Path, string Text)> files, string classFullName, string? name)
    {
        var dot = classFullName.LastIndexOf('.');
        var shortName = dot < 0 ? classFullName : classFullName[(dot + 1)..];
        var space = dot < 0 ? null : classFullName[..dot];
        var declares = new Regex(@"\b[Cc]lass\s+" + Regex.Escape(shortName) + @"\b", RegexOptions.CultureInvariant);
        var candidates = files
            .Where(f => (f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.Path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
                && f.Text.Contains("InitializeComponent", StringComparison.Ordinal) && declares.IsMatch(f.Text))
            .OrderByDescending(f => space is not null && f.Text.Contains(space, StringComparison.Ordinal))
            .ThenByDescending(f => Path.GetFileNameWithoutExtension(f.Path).EndsWith(".Designer", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (name is { Length: > 0 })
        {
            var creates = new Regex(@"^[ \t]*(?:this\.|Me\.)?" + Regex.Escape(name) + @"[ \t]*=[ \t]*(?:new|New)\b", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            foreach (var (path, text) in candidates)
            {
                if (creates.Match(text) is { Success: true } match)
                {
                    return (path, LineOf(text, match.Index));
                }
            }
        }

        foreach (var (path, text) in candidates)
        {
            if (InitializeComponentRegex().Match(text) is { Success: true } method)
            {
                return (path, LineOf(text, method.Index));
            }
        }

        return null;
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    [GeneratedRegex(@"\b(?:void|Sub)\s+InitializeComponent\b", RegexOptions.CultureInvariant)]
    private static partial Regex InitializeComponentRegex();
}
