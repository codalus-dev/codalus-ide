using System.Data.Common;
using System.Reflection;
using System.Runtime.Loader;
using Codalus.Data.Host.Engines;
using Codalus.Data.Protocol;

namespace Codalus.Data.Host.Cloud;

/// <summary>
/// What the Cloud and NoSQL workload brings the data host (ADR 0140): the NoSQL engines and the cloud warehouses
/// (<see cref="DataEngines.IsCloud"/>), Azure and AWS sign-ins, and the cloud's databases. They are
/// <c>Codalus.Data.Cloud.dll</c> and its SDKs in a folder of their own, <c>datahost-cloud/</c>, which the data workload
/// doesn't carry: the shell sends its folder (<see cref="DataMethods.CloudPart"/>) before the first request that needs it.
/// </summary>
internal interface ICloudPart
{
    /// <summary>One of the part's engines, or null for an engine of the Data workload's.</summary>
    DbEngine? Engine(string engine);

    /// <summary>An Entra ID token for <paramref name="scope"/>, by the sign-in's method.</summary>
    Task<string> AzureTokenAsync(DataSignIn signIn, string scope, CancellationToken cancellationToken);

    /// <summary>An RDS token (AWS IAM) for a server's host, port and user.</summary>
    Task<string> RdsTokenAsync(DataSignIn signIn, string host, int port, string user, CancellationToken cancellationToken);

    Task<CloudDiscoverResult> DiscoverAsync(DataSignIn signIn, CancellationToken cancellationToken);

    /// <summary>An error of a cloud SDK's (a sign-in, a service's answer), which says what went wrong as a database's would.</summary>
    bool IsCloudError(Exception exception);

    Task<KeysResult> KeysAsync(DbConnection connection, KeysParams parameters, CancellationToken cancellationToken);

    Task<KeyValueResult> KeyValueAsync(DbConnection connection, KeyValueParams parameters, CancellationToken cancellationToken);

    Task<KeyCommitResult> KeyCommitAsync(DbConnection connection, KeyCommitParams parameters, CancellationToken cancellationToken);

    KeyCommitResult KeyCommitPreview(KeyCommitParams parameters);
}

/// <summary>Loads the Cloud and NoSQL part (<see cref="ICloudPart"/>) once, from the folder the shell sent or next to the host.</summary>
internal static class CloudPart
{
    public const string AssemblyName = "Codalus.Data.Cloud";
    private static readonly Lock s_gate = new();
    private static ICloudPart? s_part;
    private static string? s_folder;

    /// <summary>How a sign-in's method reads in an error (the part's own errors too).</summary>
    public static string Describe(DataSignIn signIn) => signIn.Method switch
    {
        SignInMethods.AzureCli => "The Azure CLI's account",
        SignInMethods.AzureBrowser => "The browser sign-in to Entra ID",
        SignInMethods.AzureEnvironment => "The environment's Azure identity",
        SignInMethods.AwsProfile => $"The AWS profile '{(signIn.Profile is { Length: > 0 } p ? p : "default")}'",
        SignInMethods.AwsEnvironment => "The environment's AWS credentials",
        _ => signIn.Method,
    };

    /// <summary>The part, when it's loaded.</summary>
    public static ICloudPart? Loaded => Volatile.Read(ref s_part);

    /// <summary>Where the shell says the part is (<c>datahost-cloud/</c>, next to the shell or downloaded).</summary>
    public static void Use(string folder)
    {
        lock (s_gate)
        {
            s_folder = folder;
        }
    }

    /// <summary>The part, loaded on first use; a NotSupportedException that says what to download when it isn't here.</summary>
    public static ICloudPart Require(string what)
    {
        if (Loaded is { } loaded)
        {
            return loaded;
        }

        lock (s_gate)
        {
            if (s_part is not null)
            {
                return s_part;
            }

            var assembly = LoadAssembly() ?? throw new NotSupportedException(
                $"{what} needs the Cloud and NoSQL workload, which isn't downloaded. Download it in Tools → Workloads and Components.");
            var type = assembly.GetTypes().Single(t => typeof(ICloudPart).IsAssignableFrom(t) && !t.IsAbstract);
            var part = (ICloudPart)Activator.CreateInstance(type)!;
            Volatile.Write(ref s_part, part);
            return part;
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The data host isn't trimmed.")]
    private static Assembly? LoadAssembly()
    {
        // Already the app's (a test that references it), or next to the host (a build that put it there).
        try
        {
            return Assembly.Load(AssemblyName);
        }
        catch (FileNotFoundException)
        {
        }

        if (s_folder is not { } folder || Path.Combine(folder, AssemblyName + ".dll") is not { } path || !File.Exists(path))
        {
            return null;
        }

        // Its own dependencies from its folder, as its deps.json lists them (managed and native); what the host already
        // has (the protocol, ADO.NET providers both use) is the host's, so the two share one copy of each type.
        var resolver = new AssemblyDependencyResolver(path);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            resolver.ResolveAssemblyToPath(name) is { } file && File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
            resolver.ResolveUnmanagedDllToPath(name) is { } file && File.Exists(file) ? System.Runtime.InteropServices.NativeLibrary.Load(file) : IntPtr.Zero;
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
    }
}

/// <summary>A sign-in that gave no token or credentials; its message says which method and why.</summary>
internal sealed class CloudSignInException(string message, Exception? inner = null) : InvalidOperationException(message, inner);
