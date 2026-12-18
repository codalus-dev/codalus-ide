using Codalus.Workbench.WinForms;

namespace Codalus.Workbench.Tests;

/// <summary>
/// M72c (ADR 0136), every OS: Go to XAML in a running Windows Forms app finds the line of <c>InitializeComponent</c>
/// that creates the control, in samples/WindowsDesktop's C# and Visual Basic forms.
/// </summary>
public sealed class WinFormsSourceLocatorTests
{
    private static readonly string s_samples = Path.Combine(DiagnosticsFixture.Metadata("CodalusRepoRoot"), "samples", "WindowsDesktop");

    private static List<(string Path, string Text)> Files(string project) =>
        [.. Directory.EnumerateFiles(Path.Combine(s_samples, project), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".vb", StringComparison.Ordinal))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(f => (f, File.ReadAllText(f)))];

    private static string LineAt((string Path, int Line) location) => File.ReadAllLines(location.Path)[location.Line - 1].Trim();

    [Fact]
    public void A_control_is_found_where_its_containers_initialize_component_creates_it()
    {
        var files = Files("WinFormsApp");

        var reset = WinFormsSourceLocator.Find(files, "WinFormsApp.MainForm", "resetButton");
        Assert.NotNull(reset);
        Assert.Equal("MainForm.Designer.cs", Path.GetFileName(reset.Value.Path));
        Assert.Equal("resetButton = new Button();", LineAt(reset.Value));

        // A user control's own control: its own designer file, not the form's.
        var increment = WinFormsSourceLocator.Find(files, "WinFormsApp.Controls.CounterControl", "incrementButton");
        Assert.NotNull(increment);
        Assert.Equal("CounterControl.Designer.cs", Path.GetFileName(increment.Value.Path));
        Assert.Equal("incrementButton = new Button();", LineAt(increment.Value));

        // The form itself, or a name the method doesn't create: the method.
        var form = WinFormsSourceLocator.Find(files, "WinFormsApp.MainForm", null);
        Assert.NotNull(form);
        Assert.Contains("void InitializeComponent()", LineAt(form.Value), StringComparison.Ordinal);
        Assert.Equal(form, WinFormsSourceLocator.Find(files, "WinFormsApp.MainForm", "noSuchControl"));

        Assert.Null(WinFormsSourceLocator.Find(files, "WinFormsApp.NoSuchForm", "resetButton"));
    }

    [Fact]
    public void A_visual_basic_form_is_found_by_me_dot_name_equals_new()
    {
        var files = Files("WinFormsVbApp");
        var designer = files.First(f => Path.GetFileName(f.Path) == "AboutForm.Designer.vb");
        var name = System.Text.RegularExpressions.Regex.Match(designer.Text, @"Me\.(\w+) = New ").Groups[1].Value;
        Assert.NotEmpty(name);

        var found = WinFormsSourceLocator.Find(files, "WinFormsVbApp.AboutForm", name);
        Assert.NotNull(found);
        Assert.Equal("AboutForm.Designer.vb", Path.GetFileName(found.Value.Path));
        Assert.StartsWith("Me." + name + " = New ", LineAt(found.Value), StringComparison.Ordinal);
    }
}
