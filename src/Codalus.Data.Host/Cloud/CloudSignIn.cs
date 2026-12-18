using System.Collections.Concurrent;
using Amazon;
using Amazon.Runtime;
using Amazon.Runtime.CredentialManagement;
using Amazon.Runtime.Credentials;
using Azure.Core;
using Azure.Identity;
using Codalus.Data.Protocol;

namespace Codalus.Data.Host.Cloud;

/// <summary>
/// A connection's cloud sign-in (M70c, D62): Entra ID through Azure.Identity, AWS through the AWS SDK, each by the
/// method the connection names (<see cref="SignInMethods"/>), never a chain that tries others. Tokens are kept in this
/// process's memory until shortly before they expire; nothing is written to disk, and a browser sign-in's account lasts
/// as long as the host.
/// </summary>
internal static class CloudSignIn
{
    /// <summary>A token this close to its expiry is fetched again.</summary>
    private static readonly TimeSpan s_refreshBefore = TimeSpan.FromMinutes(5);

    private static readonly ConcurrentDictionary<(string Method, string? Tenant), TokenCredential> s_azure = new();
    private static readonly ConcurrentDictionary<(string Method, string? Tenant, string Scope), AccessToken> s_tokens = new();

    /// <summary>A stand-in for the clock and the credentials, for tests (null: the real ones).</summary>
    internal static Func<DataSignIn, TokenCredential>? AzureCredentialOverride { get; set; }

    internal static Func<DataSignIn, AWSCredentials>? AwsCredentialOverride { get; set; }

    /// <summary>The Entra ID credential of <paramref name="signIn"/>'s method, one per method and tenant.</summary>
    public static TokenCredential AzureCredential(DataSignIn signIn)
    {
        if (!SignInMethods.IsAzure(signIn.Method))
        {
            throw new CloudSignInException($"This engine signs in with Entra ID, not '{Describe(signIn)}'.");
        }

        if (AzureCredentialOverride is { } stand)
        {
            return stand(signIn);
        }

        return s_azure.GetOrAdd((signIn.Method, signIn.Tenant), key => key.Method switch
        {
            // The Azure CLI's own account: one `az account get-access-token` per token, as any CLI of the user's.
            SignInMethods.AzureCli => new AzureCliCredential(new AzureCliCredentialOptions { TenantId = key.Tenant, ProcessTimeout = TimeSpan.FromSeconds(30) }),
            SignInMethods.AzureBrowser => new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions { TenantId = key.Tenant }),
            _ => new ChainedTokenCredential(
                new EnvironmentCredential(),
                new WorkloadIdentityCredential(new WorkloadIdentityCredentialOptions { TenantId = key.Tenant }),
                new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)),
        });
    }

    /// <summary>An Entra ID access token for <paramref name="scope"/>, from memory while it has five minutes left.</summary>
    public static async Task<string> AzureTokenAsync(DataSignIn signIn, string scope, CancellationToken cancellationToken)
    {
        var key = (signIn.Method, signIn.Tenant, scope);
        if (s_tokens.TryGetValue(key, out var cached) && cached.ExpiresOn - DateTimeOffset.UtcNow > s_refreshBefore)
        {
            return cached.Token;
        }

        try
        {
            var token = await AzureCredential(signIn).GetTokenAsync(new TokenRequestContext([scope], tenantId: signIn.Tenant), cancellationToken).ConfigureAwait(false);
            s_tokens[key] = token;
            return token.Token;
        }
        catch (AuthenticationFailedException ex)
        {
            throw new CloudSignInException($"{Describe(signIn)} didn't give a token: {FirstLine(ex.Message)}", ex);
        }
    }

    /// <summary>The AWS credentials of <paramref name="signIn"/>'s method: its profile's (the AWS CLI's files) or the environment's.</summary>
    public static AWSCredentials AwsCredentials(DataSignIn signIn)
    {
        if (!SignInMethods.IsAws(signIn.Method))
        {
            throw new CloudSignInException($"This engine signs in with AWS, not '{Describe(signIn)}'.");
        }

        if (AwsCredentialOverride is { } stand)
        {
            return stand(signIn);
        }

        if (signIn.Method == SignInMethods.AwsEnvironment)
        {
            return DefaultAWSCredentialsIdentityResolver.GetCredentials();
        }

        var name = signIn.Profile is { Length: > 0 } profile ? profile : "default";
        var chain = new CredentialProfileStoreChain();
        return chain.TryGetProfile(name, out var found) && AWSCredentialsFactory.TryGetAWSCredentials(found, chain, out var credentials)
            ? credentials
            : throw new CloudSignInException($"The AWS CLI has no profile '{name}' with credentials (aws configure, or aws configure sso).");
    }

    /// <summary>The region of <paramref name="signIn"/>: its own, else its profile's, else the environment's; null when none says.</summary>
    public static RegionEndpoint? AwsRegion(DataSignIn signIn)
    {
        if (signIn.Region is { Length: > 0 } region)
        {
            return RegionEndpoint.GetBySystemName(region);
        }

        if (signIn.Method == SignInMethods.AwsProfile
            && new CredentialProfileStoreChain().TryGetProfile(signIn.Profile is { Length: > 0 } p ? p : "default", out var profile)
            && profile.Region is { } own)
        {
            return own;
        }

        return Environment.GetEnvironmentVariable("AWS_REGION") is { Length: > 0 } variable
            ? RegionEndpoint.GetBySystemName(variable)
            : Environment.GetEnvironmentVariable("AWS_DEFAULT_REGION") is { Length: > 0 } fallback ? RegionEndpoint.GetBySystemName(fallback) : null;
    }

    /// <summary>The region, or an error that says where to set one.</summary>
    public static RegionEndpoint RequireAwsRegion(DataSignIn signIn) =>
        AwsRegion(signIn) ?? throw new CloudSignInException($"{Describe(signIn)} has no region: set one on the connection, in the profile (aws configure) or in AWS_REGION.");

    /// <summary>How the method reads in an error.</summary>
    public static string Describe(DataSignIn signIn) => signIn.Method switch
    {
        SignInMethods.AzureCli => "The Azure CLI's account",
        SignInMethods.AzureBrowser => "The browser sign-in to Entra ID",
        SignInMethods.AzureEnvironment => "The environment's Azure identity",
        SignInMethods.AwsProfile => $"The AWS profile '{(signIn.Profile is { Length: > 0 } p ? p : "default")}'",
        SignInMethods.AwsEnvironment => "The environment's AWS credentials",
        _ => signIn.Method,
    };

    private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();

    /// <summary>Forgets every token and credential (tests).</summary>
    internal static void Reset()
    {
        s_azure.Clear();
        s_tokens.Clear();
    }
}

/// <summary>A sign-in that gave no token or credentials; its message says which method and why.</summary>
internal sealed class CloudSignInException(string message, Exception? inner = null) : InvalidOperationException(message, inner);
