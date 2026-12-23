using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Codalus.Platform;

namespace Codalus.Shell.Tests;

/// <summary>
/// Issue 904: on Windows, <c>codalus.exe</c> started through <c>cmd.exe /c</c> (as the C# MCP SDK starts a stdio server)
/// answers on the pipes it was given, not on the console of the cmd that started it. cmd passes its handles on without
/// <c>STARTF_USESTDHANDLES</c>, and attaching to its console then replaces them. It needs the real app host, a
/// GUI-subsystem program: <c>dotnet codalus.dll</c> has its console already.
/// </summary>
public sealed class ParentConsoleTests
{
    private static string ShellExe => Path.Combine(ShellFixture.RepoRoot, "src", "Codalus.Shell", "bin", ShellFixture.Configuration, Codalus.Tests.RepoBuild.TargetFramework, "codalus.exe");

    [Theory]
    [InlineData("")] // every stream a pipe, as an MCP client has them
    [InlineData(" 2>CON")] // standard error on the console: only the other two are pipes
    public async Task Mcp_started_through_cmd_answers_on_its_pipes(string redirection)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Consoles and GUI-subsystem programs are Windows'.");
        using var process = StartThroughCmd("mcp" + redirection);
        try
        {
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
            await process.StandardInput.FlushAsync(TestContext.Current.CancellationToken);
            var line = await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
            Assert.NotNull(line);
            using var answer = JsonDocument.Parse(line);
            Assert.Equal(1, answer.RootElement.GetProperty("id").GetInt32());
            Assert.True(answer.RootElement.TryGetProperty("result", out _), line);

            // Its input is the pipe too: it ends when the client closes it.
            process.StandardInput.Close();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            End(process);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" 2>CON")]
    public async Task The_version_goes_where_cmd_sent_it(string redirection)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Consoles and GUI-subsystem programs are Windows'.");
        using var process = StartThroughCmd("--version" + redirection);
        try
        {
            var text = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
            Assert.Contains(ShellInfo.VersionText, text, StringComparison.Ordinal);
        }
        finally
        {
            End(process);
        }
    }

    /// <summary>codalus.exe under a cmd with a console of its own (no window) and its three streams redirected to the test.</summary>
    private static Process StartThroughCmd(string arguments)
    {
        var start = new ProcessStartInfo("cmd.exe", $"/d /s /c \"\"{ShellExe}\" {arguments}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
        };

        // The app host finds .NET where these tests run from: <root>/shared/Microsoft.NETCore.App/<version>/.
        start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine(); // a full pipe would stop it
        return process;
    }

    private static void End(Process process)
    {
        if (!process.HasExited)
        {
            ProcessTree.Kill(process);
        }

        process.WaitForExit();
    }
}
