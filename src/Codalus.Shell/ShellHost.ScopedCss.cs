using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Editor;
using Codalus.Workbench.Languages;
using Codalus.Workbench.Localization;

namespace Codalus.Shell;

/// <summary>
/// Scoped CSS (M16d, ADR 0027): in a component's <c>.razor.css</c> (or a page's <c>.cshtml.css</c>), selectors complete
/// the class names and ids of the component's markup, and Blazor's <c>::deep</c>. The file nests under its component
/// in Solution Explorer by the usual rule (an added extension).
/// </summary>
public sealed partial class ShellHost
{
    IReadOnlyList<CompletionItem> IEditorServices.ExtraCompletions(CodeDocument document, int offset)
    {
        if (!ScopedCss.IsScoped(document.Path))
        {
            return [];
        }

        var (kind, wordStart) = ScopedCss.At(document.Text.Text, offset);
        if (kind == ScopedCssCompletion.None)
        {
            return [];
        }

        if (kind == ScopedCssCompletion.PseudoElement)
        {
            return
            [
                new CompletionItem("::deep")
                {
                    Kind = CompletionItemKind.Keyword,
                    TextEdit = new TextEdit(new LanguageServices.Protocol.Range(document.PositionAt(wordStart - 2), document.PositionAt(offset)), "::deep"),
                    SortText = "::deep",
                    Detail = Localizer.Get("msg.scopedCss.blazorScopedCss", "Blazor scoped CSS"),
                    Documentation = MarkupContent.Markdown(Localizer.Get("msg.scopedCss.deepDocumentation", "Applies the rule to the elements of child components too: `.parent ::deep h2` matches `h2` elements that child components render inside `.parent`.")),
                },
            ];
        }

        var component = ScopedCss.Component(document.Path);
        string markup;
        if (Editors.FirstOrDefault(e => SolutionPaths.Comparer.Equals(e.Model.Path, component)) is { } open)
        {
            markup = open.Model.Text.Text;
        }
        else
        {
            try
            {
                markup = File.ReadAllText(component);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        var (classes, ids) = ScopedCss.Names(markup);
        var detail = kind == ScopedCssCompletion.ClassName
            ? Localizer.Format("msg.scopedCss.classIn", "class in {0}", Path.GetFileName(component))
            : Localizer.Format("msg.scopedCss.idIn", "id in {0}", Path.GetFileName(component));
        // Each name covers its "." or "#": the CSS server's list replaces the whole simple selector (".rel"), so a name
        // without it matched nothing typed and the list showed empty (found by hand in the 1.4 QA pass).
        var prefix = kind == ScopedCssCompletion.ClassName ? "." : "#";
        var range = new LanguageServices.Protocol.Range(document.PositionAt(wordStart - 1), document.PositionAt(offset));
        return [.. (kind == ScopedCssCompletion.ClassName ? classes : ids).Select(name => new CompletionItem(name)
        {
            Kind = CompletionItemKind.Value,
            TextEdit = new TextEdit(range, prefix + name),
            FilterText = prefix + name,
            SortText = "0" + name,
            Detail = detail,
        })];
    }
}
