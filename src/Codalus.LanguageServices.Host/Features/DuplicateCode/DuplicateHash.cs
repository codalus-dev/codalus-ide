namespace Codalus.LanguageServices.Host.Features.DuplicateCode;

/// <summary>Reads a statement's tokens into a <see cref="DuplicateLine"/>, the same way for each language.</summary>
internal sealed class DuplicateHash
{
    private readonly List<string> _names = [];
    private long _shape = 17;
    private long _text = 17;

    /// <summary>A token that is the same in every copy.</summary>
    public void Add(int kind)
    {
        Add(ref _shape, kind);
        Add(ref _text, kind);
    }

    /// <summary>A name: a <paramref name="variable"/>'s may be another in a copy, a member's or a type's isn't.</summary>
    public void AddName(int kind, string name, bool variable)
    {
        Add(kind);
        Add(ref _text, name);
        if (variable)
        {
            _names.Add(name);
        }
        else
        {
            Add(ref _shape, name);
        }
    }

    /// <summary>A literal, which may be another one in a copy.</summary>
    public void AddLiteral(int kind, string text)
    {
        Add(kind);
        Add(ref _text, text);
    }

    public DuplicateLine ToLine(int list, int last, int start, int end) => new(_shape, _text, [.. _names], list, last, start, end);

    private static void Add(ref long hash, int value) => hash = unchecked((hash * 1_000_003) ^ value);

    private static void Add(ref long hash, string value)
    {
        foreach (var c in value)
        {
            Add(ref hash, c);
        }

        Add(ref hash, value.Length);
    }
}
