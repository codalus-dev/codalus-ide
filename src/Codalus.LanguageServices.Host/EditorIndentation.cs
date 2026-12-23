using System.Globalization;
using System.Runtime.CompilerServices;
using Codalus.LanguageServices.Host.Features;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Codalus.LanguageServices.Host;

/// <summary>
/// The analyzers' view of a tree's <c>.editorconfig</c> with the editor's indentation (<c>editor.insertSpaces</c>,
/// <c>editor.tabSize</c>) filled in where it doesn't set <c>indent_style</c>, <c>tab_width</c> or <c>indent_size</c>, as
/// <see cref="FormattingFeature.OptionsAsync"/> merges them for formatting. Without it Roslyn's formatting analyzer
/// (IDE0055) measured such a file against four spaces: the Error List flagged every line in the editor's tabs, and none
/// indented with spaces (#830).
/// </summary>
internal sealed class EditorIndentationOptionsProvider(AnalyzerConfigOptionsProvider inner, Protocol.FormattingOptions editor) : AnalyzerConfigOptionsProvider
{
    private readonly ConditionalWeakTable<SyntaxTree, AnalyzerConfigOptions> _trees = new();

    public override AnalyzerConfigOptions GlobalOptions => inner.GlobalOptions;

    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _trees.GetValue(tree, t => new WithIndentation(inner.GetOptions(t), editor));

    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => inner.GetOptions(textFile);

    private sealed class WithIndentation : AnalyzerConfigOptions
    {
        private readonly AnalyzerConfigOptions _inner;
        private readonly Dictionary<string, string> _filled = new(KeyComparer);

        public WithIndentation(AnalyzerConfigOptions inner, Protocol.FormattingOptions editor)
        {
            _inner = inner;
            var (insertSpaces, tabSize, indentSize) = FormattingFeature.EditorConfigIndentation(inner);
            var size = Math.Clamp(editor.TabSize, 1, 64);

            // Only what the .editorconfig doesn't set (or sets to a value it doesn't take, such as "unset").
            if (insertSpaces is null)
            {
                _filled["indent_style"] = editor.InsertSpaces ? "space" : "tab";
            }

            if (!IsSize(inner, "tab_width"))
            {
                _filled["tab_width"] = (tabSize ?? size).ToString(CultureInfo.InvariantCulture);
            }

            if (!IsSize(inner, "indent_size") && !(inner.TryGetValue("indent_size", out var indent) && indent.Equals("tab", StringComparison.OrdinalIgnoreCase)))
            {
                _filled["indent_size"] = (indentSize ?? size).ToString(CultureInfo.InvariantCulture);
            }

            static bool IsSize(AnalyzerConfigOptions options, string key) =>
                options.TryGetValue(key, out var value) && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0;
        }

        public override IEnumerable<string> Keys => _inner.Keys.Concat(_filled.Keys).Distinct(KeyComparer);

        public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) =>
            _filled.TryGetValue(key, out value) || _inner.TryGetValue(key, out value);
    }
}
