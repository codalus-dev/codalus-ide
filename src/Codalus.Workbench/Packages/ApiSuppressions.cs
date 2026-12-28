using System.Xml;
using System.Xml.Linq;
using Codalus.Projects.Protocol;

namespace Codalus.Workbench.Packages;

/// <summary>
/// The breaking changes a project accepts (M84, ADR 0155): the SDK's own <c>CompatibilitySuppressions.xml</c>, which its
/// package validation reads after <c>dotnet pack</c>. The reason for one is a comment above it, which the SDK passes over.
/// </summary>
public static class ApiSuppressions
{
    /// <summary>What the file says of a change in one framework: null when it isn't accepted, else the reason ("" without one).</summary>
    public static string? Reason(XDocument? file, ApiChange change, ApiFrameworkComparison framework) =>
        Find(file, change, framework) is { } suppression ? Comment(suppression)?.Value.Trim() ?? string.Empty : null;

    /// <summary>The file, or null when there is none.</summary>
    /// <exception cref="XmlException">It isn't XML.</exception>
    public static XDocument? Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    /// <summary>Adds the changes that aren't accepted yet, with one reason for all of them, and writes the file.</summary>
    public static void Accept(string path, IEnumerable<(ApiChange Change, ApiFrameworkComparison Framework)> changes, string reason)
    {
        var file = Load(path) ?? new XDocument(
            "\n",
            new XComment(" https://learn.microsoft.com/dotnet/fundamentals/package-validation/diagnostic-ids "),
            "\n",
            new XElement("Suppressions", "\n"));
        var root = file.Root!;
        foreach (var (change, framework) in changes)
        {
            if (Find(file, change, framework) is not null)
            {
                continue;
            }

            // After the last element, before the line of the closing tag.
            var last = root.Elements().LastOrDefault();
            var nodes = new List<object> { "\n  " };
            if (Clean(reason) is { Length: > 0 } text)
            {
                nodes.AddRange([new XComment($" {text} "), "\n  "]);
            }

            nodes.Add(new XElement("Suppression",
                "\n    ", new XElement("DiagnosticId", change.Rule),
                "\n    ", new XElement("Target", change.Target),
                "\n    ", new XElement("Left", framework.BaselinePackagePath),
                "\n    ", new XElement("Right", framework.PackagePath),
                "\n    ", new XElement("IsBaselineSuppression", "true"),
                "\n  "));
            if (last is null)
            {
                root.AddFirst(nodes);
            }
            else
            {
                last.AddAfterSelf(nodes);
            }
        }

        Save(file, path);
    }

    /// <summary>Takes changes back out, with their reasons. A file left with none is deleted.</summary>
    public static void Remove(string path, IEnumerable<(ApiChange Change, ApiFrameworkComparison Framework)> changes)
    {
        if (Load(path) is not { } file)
        {
            return;
        }

        foreach (var (change, framework) in changes)
        {
            if (Find(file, change, framework) is not { } suppression)
            {
                continue;
            }

            if (Comment(suppression) is { } comment)
            {
                Trim(comment);
            }

            Trim(suppression);
        }

        if (file.Root!.HasElements)
        {
            Save(file, path);
        }
        else
        {
            File.Delete(path);
        }

        static void Trim(XNode node)
        {
            if (node.PreviousNode is XText { Value: var text } white && string.IsNullOrWhiteSpace(text))
            {
                white.Remove();
            }

            node.Remove();
        }
    }

    // As the SDK matches them: a side that a suppression doesn't name is any.
    private static XElement? Find(XDocument? file, ApiChange change, ApiFrameworkComparison framework) =>
        file?.Root?.Elements("Suppression").FirstOrDefault(s =>
            Is(s, "DiagnosticId", change.Rule) && Is(s, "Target", change.Target)
            && (s.Element("Left") is null || Is(s, "Left", framework.BaselinePackagePath))
            && (s.Element("Right") is null || Is(s, "Right", framework.PackagePath))
            && string.Equals(s.Element("IsBaselineSuppression")?.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase));

    private static bool Is(XElement suppression, string name, string? value) => suppression.Element(name)?.Value.Trim() == value;

    /// <summary>The comment right above a suppression.</summary>
    private static XComment? Comment(XElement suppression)
    {
        var node = suppression.PreviousNode;
        while (node is XText { Value: var text } && string.IsNullOrWhiteSpace(text))
        {
            node = node.PreviousNode;
        }

        return node as XComment;
    }

    /// <summary>A comment can't hold two hyphens in a row, nor end with one.</summary>
    private static string Clean(string reason)
    {
        var text = string.Join(' ', reason.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        while (text.Contains("--", StringComparison.Ordinal))
        {
            text = text.Replace("--", "- -", StringComparison.Ordinal);
        }

        return new string([.. text.Where(XmlConvert.IsXmlChar)]);
    }

    /// <summary>Writes the file in the line endings it has, or a new one in the platform's, as the SDK writes it.</summary>
    private static void Save(XDocument file, string path)
    {
        // Reading XML turns every line ending into \n, so they're looked up in the file's text.
        var newline = !File.Exists(path) ? Environment.NewLine : File.ReadAllText(path).Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        using var writer = XmlWriter.Create(path, new XmlWriterSettings
        {
            Encoding = new System.Text.UTF8Encoding(false),
            Indent = false,
            OmitXmlDeclaration = false,
            NewLineHandling = NewLineHandling.Replace,
            NewLineChars = newline,
        });
        file.Save(writer);
    }
}
