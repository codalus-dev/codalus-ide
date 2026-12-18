using System.Collections;
using System.Data.Common;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codalus.Data.Host.Engines;

/// <summary>
/// Rows that are JSON documents (Cosmos DB's documents, DynamoDB's items as JSON, M70c), read as MongoDB's are (M70b): the
/// first 200 decide the columns, <see cref="Leading"/> first; a string cell is its text, a number or a boolean itself,
/// anything else its JSON; the JSON pane gets the whole document, indented. <see cref="Hidden"/> fields (Cosmos DB's
/// system properties) stay in the document and out of the grid.
/// </summary>
internal sealed class JsonDocumentReader : DbDataReader, IDocumentReader
{
    // Text as typed: the default encoder writes a quote as \u0022 and every non-ASCII letter as \uXXXX (found by hand). Still
    // JSON, and the shell only shows it.
    private static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly IAsyncEnumerator<JsonObject>? _documents;
    private readonly List<JsonObject> _first;
    private readonly string[] _names;
    private readonly string[] _types;
    private readonly long _affected;
    private int _at = -1;
    private JsonObject? _row;
    private bool _more;
    private bool _closed;

    private JsonDocumentReader(IAsyncEnumerator<JsonObject>? documents, List<JsonObject> first, bool more, long affected, IReadOnlyList<string> leading, IReadOnlySet<string> hidden)
    {
        _documents = documents;
        _first = first;
        _more = more;
        _affected = affected;
        var names = new List<string>();
        foreach (var name in leading.Where(n => first.Any(d => d.ContainsKey(n))).Concat(first.SelectMany(d => d.Select(p => p.Key))))
        {
            if (!names.Contains(name, StringComparer.Ordinal) && !hidden.Contains(name))
            {
                names.Add(name);
            }
        }

        _names = documents is null ? [] : names.Count > 0 ? [.. names] : ["(empty)"];
        _types = [.. _names.Select(n => TypeName([.. first.Select(d => d.TryGetPropertyValue(n, out var v) ? Kind(v) : "null").Where(k => k != "null").Distinct()]))];
    }

    /// <summary>The fields Cosmos DB adds to every document, which the grid doesn't show.</summary>
    public static readonly IReadOnlySet<string> CosmosSystemFields = new HashSet<string>(["_rid", "_self", "_etag", "_attachments", "_ts", "_lsn"], StringComparer.Ordinal);

    /// <summary>A reader of <paramref name="documents"/>, or of no rows (a statement's <paramref name="affected"/> count) when null.</summary>
    public static async Task<JsonDocumentReader> CreateAsync(IAsyncEnumerable<JsonObject>? documents, long affected, IReadOnlyList<string> leading, IReadOnlySet<string>? hidden, CancellationToken cancellationToken)
    {
        if (documents is null)
        {
            return new JsonDocumentReader(null, [], false, affected, leading, hidden ?? new HashSet<string>());
        }

        var enumerator = documents.GetAsyncEnumerator(cancellationToken);
        var first = new List<JsonObject>();
        var more = false;
        while (first.Count < 200 && (more = await enumerator.MoveNextAsync().ConfigureAwait(false)))
        {
            first.Add(enumerator.Current);
        }

        return new JsonDocumentReader(enumerator, first, more, affected, leading, hidden ?? new HashSet<string>());
    }

    public string CurrentJson => Current.ToJsonString(s_indented);

    public string CurrentExtendedJson => Current.ToJsonString(Plain);

    public override int FieldCount => _names.Length;

    public override bool HasRows => _first.Count > 0;

    public override bool IsClosed => _closed;

    public override int RecordsAffected => (int)Math.Min(int.MaxValue, _affected);

    public override int Depth => 0;

    public override object this[int ordinal] => GetValue(ordinal);

    public override object this[string name] => GetValue(GetOrdinal(name));

    public override string GetName(int ordinal) => _names[ordinal];

    public override int GetOrdinal(string name) => Array.IndexOf(_names, name);

    public override string GetDataTypeName(int ordinal) => _types[ordinal];

    public override Type GetFieldType(int ordinal) => typeof(object);

    public override bool Read() => ReadAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (_documents is null)
        {
            return false;
        }

        _at++;
        if (_at < _first.Count)
        {
            _row = _first[_at];
            return true;
        }

        if (_more && await _documents.MoveNextAsync().ConfigureAwait(false))
        {
            _row = _documents.Current;
            return true;
        }

        _more = false;
        _row = null;
        return false;
    }

    public override bool NextResult() => false;

    public override bool IsDBNull(int ordinal) => !Current.TryGetPropertyValue(_names[ordinal], out var value) || value is null;

    public override object GetValue(int ordinal) =>
        Current.TryGetPropertyValue(_names[ordinal], out var value) && value is not null ? Cell(value) : DBNull.Value;

    public override int GetValues(object[] values)
    {
        var count = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < count; i++)
        {
            values[i] = GetValue(i);
        }

        return count;
    }

    private JsonObject Current => _row ?? throw new InvalidOperationException("No row.");

    /// <summary>A value as a grid cell: a string's text, a number or a boolean as itself, anything else its JSON.</summary>
    internal static object Cell(JsonNode value)
    {
        if (value is JsonValue scalar)
        {
            switch (scalar.GetValueKind())
            {
                case JsonValueKind.String:
                    return scalar.GetValue<string>();
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                case JsonValueKind.Number:
                    var text = scalar.ToJsonString();
                    return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) ? whole
                        : decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) && exact.ToString(CultureInfo.InvariantCulture) == text ? exact
                        : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        return value.ToJsonString(Plain);
    }

    /// <summary>A value's JSON kind: string, number, bool, object, array or null.</summary>
    internal static string Kind(JsonNode? value) => value?.GetValueKind() switch
    {
        null or JsonValueKind.Null or JsonValueKind.Undefined => "null",
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "bool",
        JsonValueKind.Object => "object",
        _ => "array",
    };

    private static string TypeName(IReadOnlyList<string> kinds) => kinds.Count switch
    {
        0 => "null",
        1 => kinds[0],
        _ => "mixed",
    };

    public override bool GetBoolean(int ordinal) => (bool)GetValue(ordinal);

    public override byte GetByte(int ordinal) => Convert.ToByte(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

    public override char GetChar(int ordinal) => Convert.ToChar(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

    public override DateTime GetDateTime(int ordinal) => Convert.ToDateTime(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override decimal GetDecimal(int ordinal) => Convert.ToDecimal(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override double GetDouble(int ordinal) => Convert.ToDouble(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override float GetFloat(int ordinal) => Convert.ToSingle(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override Guid GetGuid(int ordinal) => Guid.Parse(GetString(ordinal));

    public override short GetInt16(int ordinal) => Convert.ToInt16(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override int GetInt32(int ordinal) => Convert.ToInt32(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override long GetInt64(int ordinal) => Convert.ToInt64(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override string GetString(int ordinal) => Convert.ToString(GetValue(ordinal), CultureInfo.InvariantCulture) ?? string.Empty;

    public override IEnumerator GetEnumerator() => new DbEnumerator(this);

    public override async ValueTask DisposeAsync()
    {
        _closed = true;
        if (_documents is not null)
        {
            await _documents.DisposeAsync().ConfigureAwait(false);
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        _closed = true;
        if (disposing && _documents is not null)
        {
            _documents.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }
}
