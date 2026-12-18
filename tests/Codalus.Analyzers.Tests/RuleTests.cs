namespace Codalus.Analyzers.Tests;

/// <summary>
/// Each rule (M75a, ADR 0139) on what it must report and what it mustn't. A line that ends with <c>// CDLnnnn</c> is
/// where that rule must report; nothing else may be reported.
/// </summary>
public sealed class RuleTests
{
    private const string ProcessTree = """
        namespace Codalus.Platform
        {
            public static class ProcessTree
            {
                public static void Kill(System.Diagnostics.Process process) => process.Kill(entireProcessTree: true);
            }

            public static class ToolTelemetry
            {
                public static void Apply(System.Diagnostics.ProcessStartInfo start) { }
            }
        }

        namespace Codalus.Rpc
        {
            public sealed record ProcessLaunchInfo(string Program, string[] Arguments)
            {
                public static ProcessLaunchInfo Host(string program) => null!;
                public static ProcessLaunchInfo FromPath(string program) => null!;
            }
        }

        """;

    [Fact]
    public async Task CDL0001_a_tree_ended_with_Process_Kill_outside_ProcessTree()
    {
        await AssertReportsAsync(new ProcessTreeKillAnalyzer(), ProcessTree + """
            namespace App.Core
            {
                using System.Diagnostics;

                public static class Runner
                {
                    public static void End(Process process, bool tree)
                    {
                        process.Kill(entireProcessTree: true); // CDL0001
                        process.Kill(true); // CDL0001
                        process.Kill(tree); // CDL0001
                        process.Kill(false);
                        process.Kill();
                        Codalus.Platform.ProcessTree.Kill(process);
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task CDL0001_holds_in_tests_too()
    {
        await AssertReportsAsync(new ProcessTreeKillAnalyzer(), """
            public static class Cleanup
            {
                public static void End(System.Diagnostics.Process process) => process.Kill(true); // CDL0001
            }
            """, scope: "tests");
    }

    [Fact]
    public async Task CDL0005_reflection_by_name_in_an_AOT_compatible_assembly()
    {
        const string Source = """
            using System;
            using System.Reflection;

            public sealed class View { }

            public static class Locator
            {
                public static object? Find(string name)
                {
                    var type = Type.GetType(name); // CDL0005
                    _ = typeof(View).GetMethod("ToString"); // CDL0005
                    _ = typeof(View).GetProperties(); // CDL0005
                    _ = Activator.CreateInstance(typeof(View)); // CDL0005
                    _ = Assembly.Load(name); // CDL0005
                    _ = Activator.CreateInstance<View>();
                    _ = typeof(View).Name;
                    return type;
                }
            }
            """;
        await AssertReportsAsync(new AotReflectionAnalyzer(), Source, properties: [("IsAotCompatible", "true")]);
        await AssertReportsAsync(new AotReflectionAnalyzer(), Source, properties: [("PublishAot", "true")]);
        await AssertReportsAsync(new AotReflectionAnalyzer(), Unmarked(Source));
        await AssertReportsAsync(new AotReflectionAnalyzer(), Unmarked(Source), scope: "tests", properties: [("IsAotCompatible", "true")]);
    }

    private const string Credentials = """
        namespace Codalus.Platform.Credentials
        {
            public interface ICredentialStore
            {
                string? Read(string key);
            }

            public static class CredentialStore
            {
                public static ICredentialStore Create() => null!;
            }

            internal static class Advapi
            {
                [System.Runtime.InteropServices.DllImport("advapi32.dll", EntryPoint = "CredReadW")]
                public static extern bool CredRead(string target, int type, int flags, out nint credential);
            }
        }

        namespace Codalus.Workbench.Secrets
        {
            using Codalus.Platform.Credentials;

            public sealed class SecretStorage(ICredentialStore store)
            {
                public string? Get(string key) => store.Read(key);
            }
        }

        """;

    [Fact]
    public async Task CDL0006_the_credential_stores_outside_SecretStorage()
    {
        await AssertReportsAsync(new CredentialStoreAnalyzer(), Credentials + """
            namespace App.Core
            {
                using Codalus.Platform.Credentials;
                using Codalus.Workbench.Secrets;

                internal static class Keychain
                {
                    [System.Runtime.InteropServices.DllImport("/System/Library/Frameworks/Security.framework/Security")]
                    public static extern int SecItemCopyMatching(nint query, out nint result); // CDL0006

                    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
                    public static extern bool CredWriteW(nint credential, int flags); // CDL0006

                    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
                    public static extern bool RegCloseKey(nint key);
                }

                public static class Startup
                {
                    public static SecretStorage Secrets() => new(CredentialStore.Create());

                    public static string? Bypass()
                    {
                        var store = CredentialStore.Create(); // CDL0006
                        return store.Read("github"); // CDL0006
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task CDL0006_a_secret_written_to_a_file()
    {
        await AssertReportsAsync(new CredentialStoreAnalyzer(), """
            using System.IO;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Settings
            {
                public string ApiKey { get; set; } = "";

                public async Task SaveAsync(string path, string text, string token, string password, CancellationToken cancellationToken)
                {
                    File.WriteAllText(path, token); // CDL0006
                    File.AppendAllText(path, password); // CDL0006
                    File.WriteAllText(path, ApiKey); // CDL0006
                    File.WriteAllText(path, text);
                    await File.WriteAllTextAsync(path, text, cancellationToken);
                }
            }
            """);
    }

    [Fact]
    public async Task CDL0006_doesnt_hold_in_tests()
    {
        await AssertReportsAsync(new CredentialStoreAnalyzer(), """
            public static class Fixture
            {
                public static void Save(string path, string token) => System.IO.File.WriteAllText(path, token);
            }
            """, scope: "tests");
    }

    private const string Models = """
        namespace Codalus.Workbench.Ai
        {
            public sealed class LanguageModelService
            {
                public System.Threading.Tasks.Task<string> ChatAsync(string prompt) => System.Threading.Tasks.Task.FromResult(prompt);

                public System.Threading.Tasks.Task<string> RetryAsync(string prompt) => ChatAsync(prompt);
            }

            public sealed class AiService(LanguageModelService models)
            {
                public System.Threading.Tasks.Task<string> AskAsync(string prompt) => models.ChatAsync(prompt);
            }
        }

        namespace Codalus.Plugins.Proposed
        {
            public abstract class LanguageModelProvider
            {
                public abstract System.Threading.Tasks.Task<string> ChatAsync(string prompt);
            }
        }

        namespace Codalus.Plugins.Host.Proposed
        {
            internal sealed class HostLanguageModelRegistry
            {
                public System.Func<string, System.Threading.Tasks.Task<string>> Send(Codalus.Plugins.Proposed.LanguageModelProvider provider) => prompt => provider.ChatAsync(prompt);
            }
        }

        """;

    [Fact]
    public async Task CDL0007_a_model_request_outside_AiService()
    {
        await AssertReportsAsync(new ModelRequestAnalyzer(), Models + """
            namespace App.Core
            {
                using Codalus.Workbench.Ai;

                public sealed class Summaries(LanguageModelService models, Codalus.Plugins.Proposed.LanguageModelProvider provider)
                {
                    public System.Threading.Tasks.Task<string> FileAsync(string text) => models.ChatAsync(text); // CDL0007

                    public System.Threading.Tasks.Task<string> PluginAsync(string text) => provider.ChatAsync(text); // CDL0007
                }

                public sealed class Wrapped : Codalus.Plugins.Proposed.LanguageModelProvider
                {
                    private readonly Codalus.Plugins.Proposed.LanguageModelProvider _inner = null!;

                    public override System.Threading.Tasks.Task<string> ChatAsync(string prompt) => _inner.ChatAsync(prompt);
                }
            }
            """);
    }

    [Fact]
    public async Task CDL0008_fork_imported_in_src_and_tests()
    {
        const string Source = """
            using System.Runtime.InteropServices;

            internal static partial class Native
            {
                [DllImport("libc", SetLastError = true)]
                public static extern int fork(); // CDL0008

                [DllImport("libutil", EntryPoint = "forkpty")]
                public static extern int StartTerminal(out int master, nint name, nint termios, nint size); // CDL0008

                [LibraryImport("libc", EntryPoint = "vfork")]
                public static partial int Spawn(); // CDL0008

                [DllImport("libc")]
                public static extern int posix_spawn(out int pid, string path, nint actions, nint attributes, string[] argv, string[] envp);

                public static partial int Spawn() => 0;
            }
            """;
        await AssertReportsAsync(new ForkAnalyzer(), Source);
        await AssertReportsAsync(new ForkAnalyzer(), Source, scope: "tests");
    }

    [Fact]
    public async Task CDL0009_a_process_started_without_the_telemetry_opt_outs()
    {
        await AssertReportsAsync(new ToolTelemetryAnalyzer(), ProcessTree + """
            namespace App.Core
            {
                using System.Diagnostics;
                using Codalus.Rpc;

                public static class Tools
                {
                    public static ProcessStartInfo Git() => new("git"); // CDL0009

                    public static ProcessLaunchInfo Npm() => new ProcessLaunchInfo("npm", []); // CDL0009

                    public static ProcessLaunchInfo Node() => ProcessLaunchInfo.FromPath("node"); // CDL0009

                    [System.Diagnostics.CodeAnalysis.SuppressMessage("Codalus.Architecture", "CDL0009", Justification = "The user's own program.")]
                    public static ProcessStartInfo Program(string path) => new(path);
                }
            }
            """);
    }

    [Fact]
    public async Task CDL0009_a_file_that_applies_the_opt_outs_or_starts_a_host()
    {
        await AssertReportsAsync(new ToolTelemetryAnalyzer(), ProcessTree + """
            namespace App.Core
            {
                public static class Build
                {
                    public static System.Diagnostics.ProcessStartInfo Dotnet()
                    {
                        var start = new System.Diagnostics.ProcessStartInfo("dotnet");
                        Codalus.Platform.ToolTelemetry.Apply(start);
                        return start;
                    }
                }
            }
            """);
        await AssertReportsAsync(new ToolTelemetryAnalyzer(), """
            namespace Codalus.Rpc
            {
                public sealed record ProcessLaunchInfo(string Program, string[] Arguments)
                {
                    public static ProcessLaunchInfo Host(string program) => null!;
                }
            }

            namespace App.Core
            {
                public static class Hosts
                {
                    public static Codalus.Rpc.ProcessLaunchInfo Language() => Codalus.Rpc.ProcessLaunchInfo.Host("codalus-languagehost");
                }
            }
            """);
        await AssertReportsAsync(new ToolTelemetryAnalyzer(), """
            public static class Stand
            {
                public static System.Diagnostics.ProcessStartInfo In() => new("git");
            }
            """, scope: "tests");
    }

    [Fact]
    public async Task Without_the_build_property_a_file_under_tests_is_a_tests_file()
    {
        // An editor that doesn't pass build properties: the path decides.
        Assert.Empty(await AnalyzerRun.RunAsync(new ToolTelemetryAnalyzer(), """
            public static class Stand
            {
                public static System.Diagnostics.ProcessStartInfo In() => new("git");
            }
            """, scope: ""));
    }

    private static async Task AssertReportsAsync(Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer analyzer, string source, string scope = "src", (string, string)[]? properties = null)
    {
        var expected = source.Split('\n')
            .Select((line, index) => (Line: line.TrimEnd('\r'), Number: index + 1))
            .Where(line => line.Line.Contains("// CDL", StringComparison.Ordinal))
            .Select(line => (Id: line.Line[(line.Line.LastIndexOf("// CDL", StringComparison.Ordinal) + 3)..].Trim(), line.Number))
            .ToList();
        var actual = await AnalyzerRun.RunAsync(analyzer, source, scope, properties ?? []);
        Assert.Equal(expected, actual);
    }

    /// <summary><paramref name="source"/> where nothing may be reported.</summary>
    private static string Unmarked(string source) => source.Replace("// CDL", "// not ", StringComparison.Ordinal);
}
