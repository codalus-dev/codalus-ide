using Codalus.Data.Protocol;
using Codalus.Platform.Credentials;
using Codalus.Workbench.Data;
using Codalus.Workbench.Secrets;

namespace Codalus.Workbench.Tests;

/// <summary>
/// The credential store is asked only about a connection that keeps its password there. Saving a DuckDB file's
/// connection deleted a password it never had, and on Linux without libsecret that warned the store couldn't be used
/// (found by hand).
/// </summary>
public sealed class DataConnectionSecretsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "data-secrets-" + Guid.NewGuid().ToString("N")[..8]);

    public DataConnectionSecretsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_connection_without_a_saved_password_leaves_the_credential_store_alone()
    {
        var store = new UnavailableStore();
        var secrets = new SecretStorage(store, "Codalus IDE (tests)");
        string? fellBack = null;
        secrets.FellBack += (_, message) => fellBack = message;
        await using var data = new DataService(() => null, _root, secrets);

        // A file's connection, saved, saved again and removed: no password anywhere.
        var file = new DataConnection("shop", "shop.duckdb", DataEngines.DuckDb, "Data Source=" + Path.Combine(_root, "shop.duckdb"));
        await data.SaveAsync(file, string.Empty, Ct);
        await data.SaveAsync(data.Find("shop")!, null, Ct);
        await data.RemoveAsync("shop", Ct);

        // A server's whose password is typed each session.
        var server = new DataConnection("pg", "Shop", DataEngines.PostgreSql, "Host=db;Username=app", SavePassword: false);
        await data.SaveAsync(server, "typed", Ct);
        await data.RemoveAsync("pg", Ct);
        Assert.Equal(0, store.Calls);
        Assert.Null(fellBack);

        // One that saved its password: turning that off deletes it.
        await data.SaveAsync(server with { Id = "saved", SavePassword = true }, "s3cret", Ct);
        Assert.Equal(1, store.Calls);
        await data.SaveAsync(data.Find("saved")! with { SavePassword = false }, null, Ct);
        Assert.NotNull(fellBack); // the fallback took the delete, after the store failed once
    }

    /// <summary>A store that can't be reached, as the Secret Service without libsecret: it counts the calls.</summary>
    private sealed class UnavailableStore : ICredentialStore
    {
        public int Calls { get; private set; }

        public string Name => "unavailable";

        public bool IsPersistent => true;

        public Task<string?> GetAsync(string service, string account, CancellationToken cancellationToken = default) => Fail<string?>();

        public Task SetAsync(string service, string account, string secret, CancellationToken cancellationToken = default) => Fail<object?>();

        public Task<bool> DeleteAsync(string service, string account, CancellationToken cancellationToken = default) => Fail<bool>();

        private Task<T> Fail<T>()
        {
            Calls++;
            throw new CredentialStoreUnavailableException("No Secret Service here.");
        }
    }
}
