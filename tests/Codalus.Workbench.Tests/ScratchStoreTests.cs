using Codalus.Workbench.Scratches;

namespace Codalus.Workbench.Tests;

/// <summary>M85's scratch files: their folder, names, renames, deletes, kinds and the SQL connections kept for them.</summary>
public sealed class ScratchStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "codalus-scratches-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Scratches_are_named_after_their_language_and_numbered()
    {
        var store = new ScratchStore(_folder);
        Assert.Empty(store.List()); // no folder yet

        var first = store.Create(".cs", "Console.WriteLine(1);\n");
        var second = store.Create("cs", string.Empty);
        var json = store.Create(".json", "{}");

        Assert.Equal("scratch.cs", first.Name);
        Assert.Equal("scratch_1.cs", second.Name);
        Assert.Equal("scratch.json", json.Name);
        Assert.Equal("Console.WriteLine(1);\n", File.ReadAllText(first.Path));
        Assert.Equal(ScratchKind.CSharp, first.Kind);
        Assert.Equal(ScratchKind.Text, json.Kind);

        // The folder's own files (the MSBuild files that keep a repository's settings out, the state) aren't scratches.
        Assert.Equal(["scratch.cs", "scratch.json", "scratch_1.cs"], store.List().Select(s => s.Name).Order(StringComparer.Ordinal));
        Assert.All(ScratchStore.IsolationFiles, name => Assert.True(File.Exists(Path.Combine(_folder, name))));
        Assert.False(store.Contains(Path.Combine(_folder, "Directory.Packages.props")));
        Assert.True(store.Contains(first.Path));
        Assert.False(store.Contains(Path.Combine(_folder, "sub", "scratch.cs")));
        Assert.False(store.Contains(null));
    }

    [Fact]
    public void Kinds_follow_the_extension()
    {
        Assert.Equal(ScratchKind.CSharp, ScratchStore.KindOf("a.CS"));
        Assert.Equal(ScratchKind.Sql, ScratchStore.KindOf("q.sql"));
        Assert.Equal(ScratchKind.Http, ScratchStore.KindOf("r.http"));
        Assert.Equal(ScratchKind.Http, ScratchStore.KindOf("r.rest"));
        Assert.Equal(ScratchKind.Text, ScratchStore.KindOf("notes.md"));
    }

    [Fact]
    public void Rename_keeps_the_connection_and_refuses_what_isnt_a_scratch_name()
    {
        var store = new ScratchStore(_folder);
        var query = store.Create(".sql", "select 1;");
        store.SetConnection(query.Path, "my-db", "app");

        var renamed = store.Rename(query.Path, "orders.sql");
        Assert.Equal(Path.Combine(_folder, "orders.sql"), renamed);
        Assert.False(File.Exists(query.Path));
        Assert.Equal<(string, string?)?>(("my-db", "app"), store.ConnectionOf(renamed));
        Assert.Null(store.ConnectionOf(query.Path));

        // Kept for the next session: a new store reads it back.
        Assert.Equal<(string, string?)?>(("my-db", "app"), new ScratchStore(_folder).ConnectionOf(renamed));

        var other = store.Create(".sql", string.Empty);
        Assert.Throws<IOException>(() => store.Rename(other.Path, "orders.sql"));
        Assert.Throws<ArgumentException>(() => store.Rename(other.Path, "../out.sql"));
        Assert.Throws<ArgumentException>(() => store.Rename(other.Path, ".hidden.sql"));
        Assert.Throws<ArgumentException>(() => store.Rename(other.Path, "Directory.Build.props"));
        Assert.Throws<ArgumentException>(() => store.Rename(other.Path, "  "));
    }

    [Fact]
    public void Delete_removes_the_file_and_what_was_kept_for_it_and_says_so()
    {
        var store = new ScratchStore(_folder);
        var changes = 0;
        store.Changed += (_, _) => changes++;
        var query = store.Create(".sql", string.Empty);
        store.SetConnection(query.Path, "db", null);

        store.Delete(query.Path);

        Assert.False(File.Exists(query.Path));
        Assert.Null(new ScratchStore(_folder).ConnectionOf(query.Path));
        Assert.Equal(2, changes); // created, deleted
    }

    [Fact]
    public void An_unreadable_state_file_means_no_connections()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, ScratchStore.StateFileName), "{ not json");
        var store = new ScratchStore(_folder);
        Assert.Null(store.ConnectionOf(Path.Combine(_folder, "q.sql")));

        store.SetConnection(Path.Combine(_folder, "q.sql"), "db", null); // written again, readable
        Assert.Equal<(string, string?)?>(("db", null), new ScratchStore(_folder).ConnectionOf(Path.Combine(_folder, "q.sql")));
    }
}
