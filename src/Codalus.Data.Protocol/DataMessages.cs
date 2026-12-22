using System.Text.Json;
using System.Text.Json.Serialization;

namespace Codalus.Data.Protocol;

/// <summary>
/// The data host protocol (ADR 0037, docs/data-protocol.md): JSON-RPC over stdio between the shell and
/// <c>codalus-datahost</c>. Connections are registered by id with their full connection string, which the host keeps in
/// memory only. Values travel as invariant strings (null is SQL NULL); binary values as <c>0x</c> hex.
/// </summary>
public static class DataMethods
{
    public const string ProtocolVersion = "1";

    public const string Initialize = "initialize";
    public const string Shutdown = "shutdown";
    public const string Exit = "exit";

    public const string Connect = "data/connect";
    public const string Disconnect = "data/disconnect";
    public const string Test = "data/test";
    public const string Databases = "data/databases";
    public const string Schema = "data/schema";
    public const string Read = "data/read";
    public const string Count = "data/count";
    public const string Commit = "data/commit";
    public const string CommitPreview = "data/commitPreview";
    public const string Execute = "data/execute";
    public const string CloseSession = "data/closeSession";
    public const string Export = "data/export";
    public const string Import = "data/import";

    /// <summary>A key-value engine's keys (Redis, ADR 0131): <see cref="KeysParams"/> → <see cref="KeysResult"/>.</summary>
    public const string Keys = "data/keys";

    /// <summary>A key's value by its type: <see cref="KeyValueParams"/> → <see cref="KeyValueResult"/>.</summary>
    public const string KeyValue = "data/keyValue";

    /// <summary>Edits to keys, in one MULTI/EXEC: <see cref="KeyCommitParams"/> → <see cref="KeyCommitResult"/>.</summary>
    public const string KeyCommit = "data/keyCommit";

    /// <summary>The commands <see cref="KeyCommit"/> would send, without sending them.</summary>
    public const string KeyCommitPreview = "data/keyCommitPreview";

    /// <summary>The databases a cloud sign-in can reach (M70c): <see cref="CloudDiscoverParams"/> → <see cref="CloudDiscoverResult"/>.</summary>
    public const string CloudDiscover = "data/cloudDiscover";

    /// <summary>
    /// Where the Cloud and NoSQL workload is (ADR 0140): <see cref="CloudPartParams"/>, sent before the first request that
    /// needs it (a cloud or NoSQL engine, an Azure or AWS sign-in, <see cref="CloudDiscover"/>); the host loads it then.
    /// </summary>
    public const string CloudPart = "data/cloudPart";

    /// <summary>Two schemas compared (M70d, ADR 0133): <see cref="SchemaCompareParams"/> → <see cref="SchemaCompareResult"/>.</summary>
    public const string SchemaCompare = "data/schemaCompare";
}

/// <summary>
/// One side of a schema compare: a registered connection's database (<see cref="Id"/>, and <see cref="Database"/>, the
/// connection's own when null), or a SQL Server database project (<see cref="Project"/>, the path of its
/// <c>.sqlproj</c>, whose <c>.sql</c> files are read).
/// </summary>
public sealed record SchemaSide(string? Id = null, string? Database = null, string? Project = null);

public sealed record SchemaCompareParams(SchemaSide Source, SchemaSide Target);

/// <summary>
/// What a compare found, as differences that bring the target to the source. <see cref="Scripted"/> is false when the
/// engines differ or the target's engine has no script (a report only); then every difference's script is empty. A
/// script is assembled by <see cref="SchemaScripts.Assemble"/> from the chosen differences: <see cref="Prologue"/>,
/// their statements by phase, each followed by <see cref="Separator"/>, then <see cref="Epilogue"/>.
/// </summary>
public sealed record SchemaCompareResult(
    string SourceEngine,
    string TargetEngine,
    string SourceName,
    string TargetName,
    bool Scripted,
    SchemaDifference[] Differences,
    string[] Warnings,
    string Prologue = "",
    string Separator = "\n",
    string Epilogue = "");

/// <summary>What a difference does to the target (<see cref="SchemaDifference.Change"/>).</summary>
public static class SchemaChanges
{
    /// <summary>Only in the source: the script creates it.</summary>
    public const string Create = "create";

    /// <summary>Only in the target: the script drops it.</summary>
    public const string Drop = "drop";

    /// <summary>In both, but not the same: the script changes the target's.</summary>
    public const string Change = "change";
}

/// <summary>
/// An object that differs: its <see cref="Kind"/> (<see cref="DbObjectKinds"/>), name, <see cref="Change"/>, what
/// differs in a table (<see cref="Details"/>), both sides' definitions (a table's as its CREATE TABLE) for a diff, and
/// the statements that bring the target level.
/// </summary>
public sealed record SchemaDifference(
    string Id,
    string Kind,
    string? Schema,
    string Name,
    string Change,
    SchemaDetail[] Details,
    string? SourceDefinition,
    string? TargetDefinition,
    SchemaStatement[] Script)
{
    public string QualifiedName => Schema is { Length: > 0 } schema ? schema + "." + Name : Name;
}

/// <summary>What differs in a table's part (<see cref="SchemaDetail.Part"/>).</summary>
public static class SchemaParts
{
    public const string Column = "column";
    public const string PrimaryKey = "primaryKey";
    public const string UniqueKey = "uniqueKey";
    public const string ForeignKey = "foreignKey";
    public const string Index = "index";
}

/// <summary>
/// A part of a table that differs (<see cref="Part"/>, one of <see cref="SchemaParts"/>), how (<see cref="Change"/>,
/// one of <see cref="SchemaChanges"/>), and each side's description of it (<c>decimal(12,2) not null</c>,
/// <c>(CustomerId) → Customers (Id)</c>), null on the side that hasn't it.
/// </summary>
public sealed record SchemaDetail(string Part, string Name, string Change, string? Source, string? Target);

/// <summary>
/// A statement of a difference's script, and its <see cref="Phase"/> (<see cref="SchemaPhases"/>): statements of every
/// chosen difference run phase by phase, so a view is dropped before its table and a foreign key added after both
/// tables exist.
/// </summary>
public sealed record SchemaStatement(int Phase, string Text);

/// <summary>The order a script runs its statements in.</summary>
public static class SchemaPhases
{
    public const int DropRoutines = 0;
    public const int DropForeignKeys = 1;
    public const int DropKeysAndIndexes = 2;
    public const int DropTables = 3;
    public const int Tables = 4;
    public const int Keys = 5;
    public const int Indexes = 6;
    public const int ForeignKeys = 7;
    public const int Routines = 8;
}

/// <summary>Turns the differences a user chose into the script that runs.</summary>
public static class SchemaScripts
{
    /// <summary>
    /// The chosen differences' statements, phase by phase and in their order within a phase, each once (two differences
    /// can both need a foreign key dropped), between the result's prologue and epilogue.
    /// </summary>
    public static string Assemble(SchemaCompareResult result, IEnumerable<SchemaDifference> chosen)
    {
        var statements = chosen.SelectMany(d => d.Script).Select((s, i) => (s, i)).OrderBy(x => x.s.Phase).ThenBy(x => x.i).Select(x => x.s.Text)
            .Distinct(StringComparer.Ordinal).ToList();
        var text = new System.Text.StringBuilder(result.Prologue);
        foreach (var statement in statements)
        {
            text.Append(statement).Append(result.Separator);
        }

        return text.Append(result.Epilogue).ToString();
    }
}

/// <summary>The Azure subscriptions or AWS regions a sign-in reaches, and their databases (M70c).</summary>
public sealed record CloudDiscoverParams(DataSignIn SignIn);

/// <summary>The folder of the Cloud and NoSQL workload's part of the data host (<c>datahost-cloud/</c>).</summary>
public sealed record CloudPartParams(string Folder);

/// <summary>
/// What a sign-in reaches: a group per Azure subscription or AWS region, with its databases; and what couldn't be
/// listed (a subscription or a region the sign-in may not read, a service it can't call), each in a line of its own.
/// </summary>
public sealed record CloudDiscoverResult(CloudGroup[] Groups, string[] Errors);

/// <summary>An Azure subscription (<see cref="Id"/> its id) or an AWS region (its name), and its databases.</summary>
public sealed record CloudGroup(string Id, string Name, CloudDatabase[] Databases);

/// <summary>
/// A database a sign-in found: the engine and connection string to open it with, and the sign-in to use (null when the
/// server takes no token sign-in, such as an RDS instance without IAM authentication, which asks for its password).
/// </summary>
public sealed record CloudDatabase(string Name, string Engine, string ConnectionString, string Kind, DataSignIn? SignIn);

/// <summary>The engines (D15).</summary>
public static class DataEngines
{
    public const string SqlServer = "sqlserver";
    public const string PostgreSql = "postgresql";
    public const string Sqlite = "sqlite";
    public const string MySql = "mysql";
    public const string DuckDb = "duckdb";
    public const string ClickHouse = "clickhouse";
    public const string Redshift = "redshift";
    public const string Snowflake = "snowflake";
    public const string Cassandra = "cassandra";
    public const string MongoDb = "mongodb";
    public const string Redis = "redis";
    public const string CosmosDb = "cosmosdb";
    public const string DynamoDb = "dynamodb";

    /// <summary>
    /// The engines of the Cloud and NoSQL workload (ADR 0140), in the data host's part of their own
    /// (<c>datahost-cloud/</c>): the NoSQL ones and the cloud warehouses. The others are the Data workload's.
    /// </summary>
    public static bool IsCloud(string engine) => engine is Redshift or Snowflake or Cassandra or MongoDb or Redis or CosmosDb or DynamoDb;

    /// <summary>Whether a connection needs the Cloud and NoSQL workload: its engine, or an Azure or AWS sign-in (<see cref="SignInMethods"/>).</summary>
    public static bool NeedsCloud(string engine, DataSignIn? signIn) =>
        IsCloud(engine) || signIn is { } s && (SignInMethods.IsAzure(s.Method) || SignInMethods.IsAws(s.Method));
}

/// <summary>Kinds of schema objects.</summary>
public static class DbObjectKinds
{
    public const string Table = "table";
    public const string View = "view";
    public const string Procedure = "procedure";
    public const string Function = "function";
}

/// <summary>Plan requests of <see cref="ExecuteParams"/>.</summary>
public static class PlanKinds
{
    public const string None = "none";

    /// <summary>The plan without running the statements.</summary>
    public const string Estimated = "estimated";

    /// <summary>Runs the statements and returns the plan with actual counts.</summary>
    public const string Actual = "actual";
}

/// <summary>Errors the host answers with.</summary>
public static class DataErrorCodes
{
    public const int UnknownConnection = -33200;

    /// <summary>The database answered with an error; the message is the database's.</summary>
    public const int DatabaseError = -33201;

    /// <summary>The request isn't possible here (a table without a key isn't editable, a plan the engine doesn't have).</summary>
    public const int NotSupported = -33202;

    /// <summary>A commit's row was changed or deleted by someone else: nothing was committed.</summary>
    public const int Conflict = -33203;
}

public sealed record DataInitializeParams(int ProcessId, string ProtocolVersion);

public sealed record DataInitializeResult(string Name, string Version, string ProtocolVersion, string[] Engines);

/// <summary>
/// <see cref="Library"/>: the engine's native library when the host doesn't carry it (DuckDB's, a part downloaded on
/// first use, ADR 0119); null where it's next to the host.
/// </summary>
public sealed record ConnectParams(string Id, string Engine, string ConnectionString, string? Library = null, DataSignIn? SignIn = null);

/// <summary>The cloud sign-in methods (<see cref="DataSignIn.Method"/>, M70c).</summary>
public static class SignInMethods
{
    /// <summary>The account the Azure CLI (<c>az login</c>) signed in.</summary>
    public const string AzureCli = "azureCli";

    /// <summary>Entra ID in the system browser, kept in the host's memory only.</summary>
    public const string AzureBrowser = "azureBrowser";

    /// <summary>The environment's credentials, a workload identity or a managed identity (a server, a container, CI).</summary>
    public const string AzureEnvironment = "azureEnvironment";

    /// <summary>A profile of the AWS CLI's (<see cref="DataSignIn.Profile"/>, the default one when null): keys, SSO, an assumed role.</summary>
    public const string AwsProfile = "awsProfile";

    /// <summary>The environment's AWS credentials (variables, a container's or an instance's role).</summary>
    public const string AwsEnvironment = "awsEnvironment";

    public static bool IsAzure(string method) => method is AzureCli or AzureBrowser or AzureEnvironment;

    public static bool IsAws(string method) => method is AwsProfile or AwsEnvironment;

    /// <summary>How a sign-in reads in a connection's description and errors: "Azure CLI", "AWS profile dev (eu-west-1)".</summary>
    public static string Describe(DataSignIn signIn) => signIn.Method switch
    {
        AzureCli => "Azure CLI",
        AzureBrowser => "Entra ID in the browser",
        AzureEnvironment => "Azure environment or managed identity",
        AwsProfile => "AWS profile " + (signIn.Profile ?? "default"),
        AwsEnvironment => "AWS environment credentials",
        _ => signIn.Method,
    } + (signIn.Tenant is { Length: > 0 } tenant ? " (tenant " + tenant + ")" : string.Empty) + (signIn.Region is { Length: > 0 } region ? " (" + region + ")" : string.Empty);
}

/// <summary>
/// How a connection signs in to its cloud (M70c): <see cref="Method"/> one of <see cref="SignInMethods"/>;
/// <see cref="Profile"/> the AWS profile; <see cref="Tenant"/> the Entra ID tenant (the CLI's or the account's own when
/// null); <see cref="Region"/> the AWS region (the profile's when null). The host gets a token before each connection
/// and keeps nothing on disk.
/// </summary>
public sealed record DataSignIn(string Method, string? Profile = null, string? Tenant = null, string? Region = null);

/// <summary>The server's version and the database the connection opens.</summary>
public sealed record ConnectResult(string ServerVersion, string? Database, string? DefaultSchema);

public sealed record ConnectionIdParams(string Id);

public sealed record TestParams(string Engine, string ConnectionString, string? Library = null, DataSignIn? SignIn = null);

public sealed record TestResult(bool Succeeded, string? ServerVersion, string? Error);

/// <summary>The server's databases; <see cref="Counts"/>, where the engine knows them cheaply, each one's keys or documents (Redis).</summary>
public sealed record DatabasesResult(string[] Databases, string? Current, long[]? Counts = null);

/// <summary>One database's objects (null: the connection's own database).</summary>
public sealed record SchemaParams(string Id, string? Database = null);

public sealed record SchemaResult(string? Database, string? DefaultSchema, DbObjectInfo[] Objects);

/// <summary>A table, view, procedure or function. Routines have no columns.</summary>
public sealed record DbObjectInfo(string? Schema, string Name, string Kind, DbColumnInfo[] Columns, DbKeyInfo[] Keys, DbIndexInfo[] Indexes)
{
    public string QualifiedName => Schema is { Length: > 0 } schema ? schema + "." + Name : Name;
}

/// <summary><see cref="Type"/> is the database's type name with its size (<c>nvarchar(200)</c>).</summary>
public sealed record DbColumnInfo(string Name, string Type, bool Nullable, bool IsKey, bool IsIdentity, string? Default);

/// <summary><see cref="Kind"/>: <c>primary</c>, <c>foreign</c> or <c>unique</c>; foreign keys name what they reference.</summary>
public sealed record DbKeyInfo(string Name, string Kind, string[] Columns, string? ReferencedSchema = null, string? ReferencedTable = null, string[]? ReferencedColumns = null);

public sealed record DbIndexInfo(string Name, string[] Columns, bool IsUnique);

public sealed record DbTableRef(string? Schema, string Name);

/// <summary>
/// A page of a table: <see cref="Count"/> rows from <see cref="Offset"/>, ordered by <see cref="OrderBy"/> (a column) or
/// the primary key. <see cref="Filter"/> is a WHERE condition the user typed.
/// </summary>
public sealed record ReadParams(string Id, string? Database, DbTableRef Table, int Offset, int Count, string? OrderBy = null, bool Descending = false, string? Filter = null);

/// <summary>
/// <see cref="KeyColumns"/> identify rows for edits; a table without a primary key is <see cref="ReadOnly"/>, with the
/// reason. <see cref="Documents"/>: each row's whole document as the MongoDB shell writes it (MongoDB's pages only).
/// </summary>
public sealed record ReadResult(ResultColumn[] Columns, string?[][] Rows, string[] KeyColumns, bool ReadOnly, string? ReadOnlyReason, double ElapsedMilliseconds, string[]? Documents = null);

/// <summary>A result column: its name, the database's type name and whether it accepts NULL (when known).</summary>
public sealed record ResultColumn(string Name, string Type, bool? Nullable = null);

public sealed record CountParams(string Id, string? Database, DbTableRef Table, string? Filter = null);

public sealed record CountResult(long Count);

/// <summary>
/// An edit: <c>insert</c> (<see cref="Values"/>), <c>update</c> (<see cref="Key"/> and the changed <see cref="Values"/>)
/// or <c>delete</c> (<see cref="Key"/>). Values are strings converted to the columns' types; null is NULL.
/// <see cref="Document"/>: a MongoDB document edited as JSON, which replaces the stored one (or is inserted).
/// </summary>
public sealed record RowChange(string Kind, Dictionary<string, string?>? Key = null, Dictionary<string, string?>? Values = null, string? Document = null);

public static class RowChangeKinds
{
    public const string Insert = "insert";
    public const string Update = "update";
    public const string Delete = "delete";
}

/// <summary>Applies every change in one transaction; an update or delete that matches no row rolls everything back.</summary>
public sealed record CommitParams(string Id, string? Database, DbTableRef Table, RowChange[] Changes);

public sealed record CommitResult(int Affected);

/// <summary>
/// The statements a commit would run, as text with the values inlined, and whether they run in one transaction. An engine
/// without transactions (Cassandra) applies them one by one, and a failure leaves the earlier ones applied.
/// </summary>
public sealed record CommitPreviewResult(string[] Statements, bool Transactional);

/// <summary>
/// Runs a batch (SQL Server: separated by <c>GO</c> lines). <see cref="Session"/> keeps a connection for a query editor
/// (temporary tables and <c>SET</c> options last between runs), until <c>data/closeSession</c>.
/// </summary>
public sealed record ExecuteParams(string Id, string Text, string? Database = null, string? Session = null, string Plan = PlanKinds.None, int MaxRows = 10_000);

public sealed record ExecuteResult(ResultSetInfo[] ResultSets, QueryMessage[] Messages, double ElapsedMilliseconds, PlanInfo? Plan);

/// <summary><see cref="Truncated"/>: more rows than the request's limit; <see cref="RecordsAffected"/> is -1 for queries.</summary>
public sealed record ResultSetInfo(ResultColumn[] Columns, string?[][] Rows, bool Truncated, int RecordsAffected);

/// <summary><see cref="Kind"/>: <c>info</c>, <c>warning</c> or <c>error</c>.</summary>
public sealed record QueryMessage(string Kind, string Text, int? Line = null);

/// <summary>An execution plan: the engine's own (<see cref="Format"/> <c>xml</c>, <c>json</c> or <c>text</c>) and its tree.</summary>
public sealed record PlanInfo(string Format, string Raw, PlanNode[] Roots, bool Actual);

/// <summary>
/// A plan operator: <see cref="CostPercent"/> is its own share of the statement's estimated cost (0–100) when the engine
/// gives costs.
/// </summary>
public sealed record PlanNode(string Operation, string? Detail, double? EstimatedRows, double? ActualRows, double? EstimatedCost, double? CostPercent, PlanNode[] Children);

public sealed record SessionParams(string Id, string Session);

/// <summary>Writes a table's rows, or a query's, to <see cref="Path"/> as <c>csv</c> or <c>json</c>.</summary>
public sealed record ExportParams(string Id, string? Database, string Format, string Path, DbTableRef? Table = null, string? Query = null);

/// <summary>Inserts the rows of a CSV file (with a header row of column names) or a JSON array of objects, in one transaction.</summary>
public sealed record ImportParams(string Id, string? Database, DbTableRef Table, string Format, string Path);

public sealed record TransferResult(long Rows);

public sealed record DataEmpty;

/// <summary>Redis's key types as <see cref="KeyInfo.Type"/> and <see cref="KeyValueResult.Type"/> say them.</summary>
public static class KeyTypes
{
    public const string String = "string";
    public const string Hash = "hash";
    public const string List = "list";
    public const string Set = "set";
    public const string SortedSet = "zset";
    public const string Stream = "stream";
}

/// <summary>
/// A page of keys matching <see cref="Pattern"/> (glob, <c>user:*</c>), from <see cref="Cursor"/> ("0" at first): SCAN's
/// <c>COUNT</c> is a hint, so a page may hold more or fewer than <see cref="Count"/>.
/// </summary>
public sealed record KeysParams(string Id, string? Database, string Pattern, string Cursor, int Count = 200);

/// <summary>A key, its type and its time to live in seconds (null: none).</summary>
public sealed record KeyInfo(string Key, string Type, long? Ttl);

/// <summary>The page's keys, and the cursor of the next page ("0": that was the last).</summary>
public sealed record KeysResult(KeyInfo[] Keys, string Cursor);

public sealed record KeyValueParams(string Id, string? Database, string Key, int MaxEntries = 1000);

/// <summary>
/// One entry of a key's value: a hash's field and value, a list's index and value, a set's member, a sorted set's member
/// and score, a stream's entry id and its fields as JSON.
/// </summary>
public sealed record KeyEntry(string? Field, string Value, double? Score = null);

/// <summary>
/// A key's value by its type: a string's <see cref="Text"/>, the others' <see cref="Entries"/> (the first
/// <see cref="KeyValueParams.MaxEntries"/>, <see cref="Truncated"/> when there are more; <see cref="Length"/> of all).
/// Null <see cref="Type"/>: the key doesn't exist. <see cref="ReadOnly"/> types (streams, modules') can't be edited.
/// </summary>
public sealed record KeyValueResult(string Key, string? Type, long? Ttl, string? Text, KeyEntry[]? Entries, long Length, bool Truncated, bool ReadOnly);

/// <summary>What a <see cref="KeyEdit"/> does.</summary>
public static class KeyEditKinds
{
    /// <summary>A string's value: <see cref="KeyEdit.Value"/>.</summary>
    public const string SetString = "setString";

    /// <summary>A hash's field (<see cref="KeyEdit.Field"/>) set to <see cref="KeyEdit.Value"/>.</summary>
    public const string SetField = "setField";

    /// <summary>A hash's field, removed.</summary>
    public const string RemoveField = "removeField";

    /// <summary>A list's element at <see cref="KeyEdit.Index"/> set to <see cref="KeyEdit.Value"/>.</summary>
    public const string SetIndex = "setIndex";

    /// <summary>An element added at a list's end.</summary>
    public const string Append = "append";

    /// <summary>A list's element at <see cref="KeyEdit.Index"/>, removed (its value <see cref="KeyEdit.Value"/> as read, checked).</summary>
    public const string RemoveIndex = "removeIndex";

    /// <summary>A set's member, or a sorted set's with <see cref="KeyEdit.Score"/>, added (a sorted set's existing member: its score set).</summary>
    public const string AddMember = "addMember";

    /// <summary>A set's or sorted set's member, removed.</summary>
    public const string RemoveMember = "removeMember";

    /// <summary>The time to live: <see cref="KeyEdit.Ttl"/> seconds, or none when null.</summary>
    public const string Expire = "expire";

    /// <summary>The key renamed to <see cref="KeyEdit.NewKey"/> (refused when that one exists).</summary>
    public const string Rename = "rename";

    /// <summary>The key deleted.</summary>
    public const string Delete = "delete";

    /// <summary>A new key of <see cref="KeyEdit.Type"/> with its first entry (<see cref="KeyEdit.Field"/>, <see cref="KeyEdit.Value"/>, <see cref="KeyEdit.Score"/>).</summary>
    public const string Create = "create";
}

public sealed record KeyEdit(string Kind, string Key, string? Field = null, string? Value = null, double? Score = null, long? Index = null, long? Ttl = null, string? NewKey = null, string? Type = null);

public sealed record KeyCommitParams(string Id, string? Database, KeyEdit[] Edits);

/// <summary>The commands sent (or, for a preview, that would be), and how many edits applied.</summary>
public sealed record KeyCommitResult(string[] Commands, int Applied);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DataInitializeParams))]
[JsonSerializable(typeof(DataInitializeResult))]
[JsonSerializable(typeof(ConnectParams))]
[JsonSerializable(typeof(ConnectResult))]
[JsonSerializable(typeof(ConnectionIdParams))]
[JsonSerializable(typeof(TestParams))]
[JsonSerializable(typeof(CloudDiscoverParams))]
[JsonSerializable(typeof(CloudDiscoverResult))]
[JsonSerializable(typeof(CloudPartParams))]
[JsonSerializable(typeof(DataSignIn))]
[JsonSerializable(typeof(TestResult))]
[JsonSerializable(typeof(DatabasesResult))]
[JsonSerializable(typeof(SchemaParams))]
[JsonSerializable(typeof(SchemaResult))]
[JsonSerializable(typeof(ReadParams))]
[JsonSerializable(typeof(ReadResult))]
[JsonSerializable(typeof(CountParams))]
[JsonSerializable(typeof(CountResult))]
[JsonSerializable(typeof(CommitParams))]
[JsonSerializable(typeof(CommitResult))]
[JsonSerializable(typeof(CommitPreviewResult))]
[JsonSerializable(typeof(ExecuteParams))]
[JsonSerializable(typeof(ExecuteResult))]
[JsonSerializable(typeof(SessionParams))]
[JsonSerializable(typeof(ExportParams))]
[JsonSerializable(typeof(ImportParams))]
[JsonSerializable(typeof(TransferResult))]
[JsonSerializable(typeof(DataEmpty))]
[JsonSerializable(typeof(KeysParams))]
[JsonSerializable(typeof(KeysResult))]
[JsonSerializable(typeof(KeyValueParams))]
[JsonSerializable(typeof(KeyValueResult))]
[JsonSerializable(typeof(KeyCommitParams))]
[JsonSerializable(typeof(KeyCommitResult))]
[JsonSerializable(typeof(SchemaCompareParams))]
[JsonSerializable(typeof(SchemaCompareResult))]
[JsonSerializable(typeof(JsonElement))]
public sealed partial class DataJsonContext : JsonSerializerContext;
