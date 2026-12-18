using Codalus.Debugging;
using Codalus.Workbench.Debugging;
using Codalus.Workbench.Testing;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Where an exception stop shows its exception was thrown when the stopped frame has no source (<see cref="ThrowSite"/>):
/// an exception unhandled after an await stopped with only the runtime's frames, and the editor showed nothing. The
/// debugger's half (the stop itself) is <c>RuntimeAsyncDebuggingTests</c>.
/// </summary>
public sealed class ThrowSiteTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("codalus-throw-site-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string File(string name)
    {
        var path = Path.Combine(_folder, name);
        System.IO.File.WriteAllText(path, "// source\n");
        return path;
    }

    private static string Trace(params (string Method, string? File, int Line)[] frames) =>
        string.Join("\n", frames.Select(f => f.File is null ? $"   at {f.Method}" : $"   at {f.Method} in {f.File}:line {f.Line}"));

    private static StackFrame External => new(1, "System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw", null, 0, 0, PresentationHint: "subtle");

    [Fact]
    public async Task The_first_frame_of_the_trace_whose_file_exists_is_the_throw_site()
    {
        var thrower = File("Thrower.cs");
        var program = File("Program.cs");
        var gone = Path.Combine(_folder, "Gone.cs"); // a library's PDB path from another machine
        var exception = new ExceptionInfoResponse("System.InvalidOperationException", Details: new ExceptionDetails("failed", StackTrace: Trace(
            ("Library.Helper.Check()", gone, 3),
            ("App.Thrower.FailLaterAsync(String reason) ", thrower, 10),
            ("App.Program.Main(String[] args)", program, 62),
            ("App.Program.<Main>(String[] args)", null, 0))));

        var site = await DebugService.ThrowSiteAsync(External, exception, Ct);

        Assert.Equal(new ThrowSite(thrower, 10, "App.Thrower.FailLaterAsync(String reason)"), site);
    }

    [Fact]
    public async Task An_inner_exception_is_read_when_the_outer_ones_trace_names_no_file()
    {
        var worker = File("Worker.cs");
        var exception = new ExceptionInfoResponse("System.AggregateException", Details: new ExceptionDetails("One or more errors occurred.",
            StackTrace: Trace(("System.Threading.Tasks.Task.Wait()", null, 0)),
            InnerException: [new ExceptionDetails("boom", StackTrace: Trace(("App.Worker.Run()", worker, 7)))]));

        Assert.Equal(new ThrowSite(worker, 7, "App.Worker.Run()"), await DebugService.ThrowSiteAsync(External, exception, Ct));
    }

    [Fact]
    public async Task A_stop_at_a_frame_with_source_or_without_a_trace_has_none()
    {
        var thrower = File("Thrower.cs");
        var exception = new ExceptionInfoResponse("System.Exception", Details: new ExceptionDetails("x", StackTrace: Trace(("App.Thrower.Fail()", thrower, 4))));
        var atSource = new StackFrame(1, "App.Thrower.Fail", new Source("Thrower.cs", thrower), 4, 9);

        Assert.Null(await DebugService.ThrowSiteAsync(atSource, exception, Ct));
        Assert.Null(await DebugService.ThrowSiteAsync(External, new ExceptionInfoResponse("System.Exception"), Ct));
        Assert.Null(await DebugService.ThrowSiteAsync(External, null, Ct));
    }

    [Fact]
    public void A_stack_trace_line_names_its_method()
    {
        Assert.Equal("App.Thrower.FailLaterAsync(String reason)", StackTraces.Method("   at App.Thrower.FailLaterAsync(String reason) in /src/Thrower.cs:line 10"));
        Assert.Equal("App.Program.<Main>(String[] args)", StackTraces.Method("   at App.Program.<Main>(String[] args)"));
    }
}
