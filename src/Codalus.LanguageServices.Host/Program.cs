using Codalus.LanguageServices.Host;
using Codalus.Rpc;
using Codalus.Workbench.Localization.Internal;

// Usage: codalus-lshost. Speaks LSP (plus codalus/ extensions) on stdio; see docs/protocol.md.
var stdin = Console.OpenStandardInput();
var stdout = Console.OpenStandardOutput();

// stdout carries the protocol; anything else (analyzers, generators) writing to Console goes to stderr.
Console.SetOut(Console.Error);

// Visual Basic's Roslyn, from the Visual Basic workload's folder when it's there (ADR 0140).
VisualBasicPart.Use();

// Messages in English, not the operating system's language, until the shell names one (#688, #620).
HostLocalization.UseEnglish();

await using var connection = new JsonRpcConnection(stdin, stdout);
await using var server = new LanguageServer(connection);
server.Register();
connection.Start();
await Task.WhenAny(connection.Completion, server.ExitRequested).ConfigureAwait(false);
return 0;
