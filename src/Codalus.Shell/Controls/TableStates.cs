using System.Globalization;

namespace Codalus.Shell.Controls;

/// <summary>A table's column widths (the fill column's 0) and the column its rows are sorted by, if one.</summary>
public sealed record TableState(IReadOnlyList<double>? Widths, string? Sort, bool Descending);

/// <summary>
/// The tables' widths and sorts by <see cref="TableHeader.Id"/>, kept in the shell's state file (<c>Tables</c>), so a
/// window opens as it was left, in this session and the next.
/// </summary>
public static class TableStates
{
    private static readonly Lock s_lock = new();
    private static Dictionary<string, TableState> s_states = new(StringComparer.Ordinal);

    public static TableState? Get(string id)
    {
        lock (s_lock)
        {
            return s_states.GetValueOrDefault(id);
        }
    }

    public static void Set(string id, TableState state)
    {
        lock (s_lock)
        {
            s_states[id] = state;
        }
    }

    /// <summary>Every table's state, for the state file.</summary>
    public static Dictionary<string, TableState> Capture()
    {
        lock (s_lock)
        {
            return new Dictionary<string, TableState>(s_states, StringComparer.Ordinal);
        }
    }

    /// <summary>The state file's tables (none: every table as its window first lays it out).</summary>
    public static void Restore(IReadOnlyDictionary<string, TableState>? states)
    {
        lock (s_lock)
        {
            s_states = states is null ? new(StringComparer.Ordinal) : new(states, StringComparer.Ordinal);
        }
    }
}

/// <summary>
/// Orders a table's rows by the column its header sorts by (<see cref="TableHeader.SortKey"/>): numbers as numbers, text
/// case-insensitively with the digits in it as numbers (<c>Item2</c> before <c>Item10</c>), empty values last whichever
/// way. A stable sort: rows that compare equal keep the window's own order.
/// </summary>
public static class TableSort
{
    /// <summary>
    /// <paramref name="rows"/> sorted by the value <paramref name="key"/> gives for <paramref name="column"/>, or as they
    /// are when no column is sorted by or <paramref name="key"/> gives none for it (null).
    /// </summary>
    public static IEnumerable<T> Apply<T>(IEnumerable<T> rows, string? column, bool descending, Func<T, string, object?> key)
    {
        if (column is null)
        {
            return rows;
        }

        var list = rows as IReadOnlyList<T> ?? [.. rows];
        if (list.Count == 0)
        {
            return list;
        }

        var keyed = new (object? Key, int Index)[list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            keyed[i] = (key(list[i], column), i);
        }

        if (keyed.All(k => k.Key is null))
        {
            return list;
        }

        Array.Sort(keyed, (a, b) =>
        {
            var aEmpty = IsEmpty(a.Key);
            var bEmpty = IsEmpty(b.Key);
            var order = aEmpty || bEmpty ? aEmpty.CompareTo(bEmpty) : (descending ? -1 : 1) * Compare(a.Key, b.Key);
            return order != 0 ? order : a.Index.CompareTo(b.Index);
        });
        return keyed.Select(k => list[k.Index]);
    }

    private static bool IsEmpty(object? value) => value is null || value is string { Length: 0 };

    /// <summary>Two values of a column: numbers by value, text naturally, anything else by its text.</summary>
    public static int Compare(object? a, object? b)
    {
        if (ToNumber(a) is { } x && ToNumber(b) is { } y)
        {
            return x.CompareTo(y);
        }

        if (a is IComparable comparable && b is not null && a.GetType() == b.GetType() && a is not string)
        {
            return comparable.CompareTo(b);
        }

        return Natural(Convert.ToString(a, CultureInfo.InvariantCulture) ?? string.Empty, Convert.ToString(b, CultureInfo.InvariantCulture) ?? string.Empty);
    }

    private static double? ToNumber(object? value) => value switch
    {
        int i => i,
        long l => l,
        double d => d,
        float f => f,
        decimal m => (double)m,
        uint u => u,
        ulong u => u,
        short s => s,
        _ => null,
    };

    /// <summary>Case-insensitive, with runs of digits compared as numbers.</summary>
    public static int Natural(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                var si = i;
                var sj = j;
                while (si < a.Length && a[si] == '0')
                {
                    si++;
                }

                while (sj < b.Length && b[sj] == '0')
                {
                    sj++;
                }

                var ei = si;
                var ej = sj;
                while (ei < a.Length && char.IsAsciiDigit(a[ei]))
                {
                    ei++;
                }

                while (ej < b.Length && char.IsAsciiDigit(b[ej]))
                {
                    ej++;
                }

                var length = (ei - si).CompareTo(ej - sj);
                if (length != 0)
                {
                    return length;
                }

                var digits = string.CompareOrdinal(a, si, b, sj, ei - si);
                if (digits != 0)
                {
                    return digits;
                }

                i = ei;
                j = ej;
                continue;
            }

            var c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
            if (c != 0)
            {
                return c;
            }

            i++;
            j++;
        }

        var rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(a, b);
    }
}
