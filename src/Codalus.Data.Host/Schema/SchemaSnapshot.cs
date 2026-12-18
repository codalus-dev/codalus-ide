using Codalus.Data.Protocol;

namespace Codalus.Data.Host.Schema;

/// <summary>
/// One side of a schema compare (M70d, ADR 0133): its engine, a name for it (the database, the project's file name),
/// its default schema, its objects as the explorer reads them, and the definitions of its views and routines.
/// </summary>
internal sealed record SchemaSnapshot(
    string Engine,
    string Name,
    string? DefaultSchema,
    IReadOnlyList<DbObjectInfo> Objects,
    IReadOnlyDictionary<string, string> Definitions,
    IReadOnlyList<string> Warnings)
{
    /// <summary>How <see cref="Definitions"/> is keyed: the schema and the name, case ignored.</summary>
    public static string Key(string? schema, string name) => ((schema ?? string.Empty) + "\u001f" + name).ToLowerInvariant();

    public string? Definition(DbObjectInfo item) => Definitions.GetValueOrDefault(Key(item.Schema, item.Name));
}
