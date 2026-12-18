using System.Globalization;
using System.Xml;

namespace Codalus.Previewer.Maui;

/// <summary>
/// What the designer host reads from the root's start tag before loading (M72a, ADR 0134): the root's element, its
/// <c>x:Class</c> (which names the root in selection paths, as the C# host's logical tree names it) and the design
/// size, <c>d:DesignWidth</c> and <c>d:DesignHeight</c> in any design namespace. MAUI's loader applies the other
/// <c>d:</c> properties itself in design mode.
/// </summary>
internal sealed record DesignSize(string? RootNamespace, string? RootName, string? ClassName, double? Width, double? Height)
{
    public const string Xaml2009 = "http://schemas.microsoft.com/winfx/2009/xaml";
    public const string Xaml2006 = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static readonly DesignSize Empty = new(null, null, null, null, null);

    /// <summary>The root's name in a selection path: the class's name when it has <c>x:Class</c>, else the element's.</summary>
    public string? RootType => ClassName is { Length: > 0 } cls ? cls[(cls.LastIndexOf('.') + 1)..].Trim() : RootName;

    public static DesignSize Read(string xaml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xaml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true });
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                string? className = null;
                double? width = null;
                double? height = null;
                var designPrefixes = new HashSet<string>(StringComparer.Ordinal);
                if (reader.MoveToFirstAttribute())
                {
                    do
                    {
                        if (reader.Prefix == "xmlns" && reader.Value.Contains("/design", StringComparison.OrdinalIgnoreCase) || reader.Prefix == "xmlns" && reader.Value.Contains("expression/blend", StringComparison.OrdinalIgnoreCase))
                        {
                            designPrefixes.Add(reader.LocalName);
                        }
                    }
                    while (reader.MoveToNextAttribute());

                    reader.MoveToFirstAttribute();
                    do
                    {
                        if (reader.LocalName == "Class" && reader.NamespaceURI is Xaml2009 or Xaml2006)
                        {
                            className = reader.Value;
                        }
                        else if (designPrefixes.Contains(reader.Prefix) && reader.LocalName is "DesignWidth" or "DesignHeight"
                                 && double.TryParse(reader.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0)
                        {
                            if (reader.LocalName == "DesignWidth")
                            {
                                width = value;
                            }
                            else
                            {
                                height = value;
                            }
                        }
                    }
                    while (reader.MoveToNextAttribute());

                    reader.MoveToElement();
                }

                return new DesignSize(reader.NamespaceURI, reader.LocalName, className, width, height);
            }
        }
        catch (XmlException)
        {
            // The loader reports the XML's error with its position.
        }

        return Empty;
    }

    /// <summary>A <c>clr-namespace:</c> or <c>using:</c> XML namespace's CLR namespace and assembly, or null for another.</summary>
    public static (string Namespace, string? Assembly)? ClrNamespace(string xmlNamespace)
    {
        if (xmlNamespace.StartsWith("using:", StringComparison.Ordinal))
        {
            return (xmlNamespace["using:".Length..].Trim(), null);
        }

        if (!xmlNamespace.StartsWith("clr-namespace:", StringComparison.Ordinal))
        {
            return null;
        }

        string? assembly = null;
        var parts = xmlNamespace["clr-namespace:".Length..].Split(';');
        foreach (var part in parts.Skip(1))
        {
            if (part.Trim().StartsWith("assembly=", StringComparison.Ordinal))
            {
                assembly = part.Trim()["assembly=".Length..];
            }
        }

        return (parts[0].Trim(), assembly);
    }
}
