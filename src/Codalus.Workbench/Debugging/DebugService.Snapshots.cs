using Stopwatch = System.Diagnostics.Stopwatch;
using System.Globalization;
using Codalus.Debugging;

namespace Codalus.Workbench.Debugging;

/// <summary>
/// Snapshot points under an adapter that can't capture them (M68b, D60 (2)): netcoredbg stops at the hit, and the IDE
/// reads the stack, the frames' values and the listed expressions over DAP, then continues. It keeps to the point's
/// budget as the Codalus debugger does (the stack and the top frame's own values always, then the expressions, then
/// the values' members and the frames below, cut short and marked partial when the time is up), but the round trips hold
/// the program longer, which the capture says.
/// </summary>
public sealed partial class DebugService
{
    /// <summary>The children of one value an IDE capture lists at most.</summary>
    private const int SnapshotChildren = 100;

    private async Task CaptureOnClientAsync(IDebugAdapter adapter, BreakpointSpec breakpoint, SnapshotSettings settings, StackFrame[] frames, int threadId, long stoppedAt)
    {
        var options = settings.ToOptions();
        int capture;
        lock (_gate)
        {
            capture = _captures.GetValueOrDefault(breakpoint);
            if (capture >= options.MaxCaptures)
            {
                return;
            }

            capture = _captures[breakpoint] = capture + 1;
        }

        RecordHit(breakpoint.Location);
        var budget = TimeSpan.FromMilliseconds(options.BudgetMilliseconds);
        var partial = false;
        bool OutOfTime()
        {
            if (Stopwatch.GetElapsedTime(stoppedAt) < budget)
            {
                return false;
            }

            partial = true;
            return true;
        }

        var token = _session.Token;
        var locals = new SnapshotValue[]?[frames.Length];
        SnapshotValue[]? expressions = null;
        try
        {
            await ReadCaptureAsync(adapter, frames, options, locals, read => expressions = read, OutOfTime, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DapException or DapConnectionLostException)
        {
            partial = true;
            Output?.Invoke(this, DebugOutput.Diagnostic($"A snapshot couldn't be read in full: {ex.Message}\n"));
        }

        var held = Stopwatch.GetElapsedTime(stoppedAt).TotalMilliseconds;
        var thread = Threads.FirstOrDefault(t => t.Id == threadId)?.Name;
        Snapshots.Add(new DebugSnapshot(
            new SnapshotEvent(
                breakpoint.Path,
                breakpoint.Line,
                capture,
                adapter.DisplayThreadId(threadId),
                thread,
                DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                Math.Round(held, 2),
                partial,
                [.. frames.Select((f, i) => new SnapshotFrame(f.Name, f.Source?.Path, f.Line, f.Column, locals[i], External: f.PresentationHint is "subtle" or "label"))],
                expressions,
                capture >= options.MaxCaptures),
            ByIde: true));
    }

    /// <summary>
    /// Reads a capture into <paramref name="locals"/> (one entry a frame) and <paramref name="expressionsRead"/>, what
    /// says most first, as the Codalus debugger does: the top frame's own arguments and locals whatever the time (a
    /// capture without them says little; netcoredbg on a loaded Windows runner took a whole second to get there, CI run
    /// 49263669775), the listed expressions, then the members of the top frame's values and the frames below.
    /// netcoredbg reads members by running their getters in the program, two of a list's throw, and that took all of a
    /// 10 s budget on Windows before the expression the user asked for was read (CI run 51778943560).
    /// </summary>
    internal static async Task ReadCaptureAsync(
        IDebugAdapter adapter,
        StackFrame[] frames,
        SnapshotOptions options,
        SnapshotValue[]?[] locals,
        Action<SnapshotValue[]> expressionsRead,
        Func<bool> outOfTime,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < frames.Length; i++)
        {
            if (i > 0 && (frames[i].Source?.Path is null || frames[i].PresentationHint is "subtle" or "label"))
            {
                continue; // a library's or the runtime's frame: its values aren't the program's own (as the debugger's captures)
            }

            if (i > 0 && outOfTime())
            {
                break;
            }

            var variables = await ReadScopesAsync(adapter, frames[i], outOfTime, always: i == 0, cancellationToken).ConfigureAwait(false);
            locals[i] = [.. variables.Select(v => new SnapshotValue(v.Name, v.Value, v.Type))];
            if (i == 0 && options.Expressions is { Length: > 0 } listed)
            {
                expressionsRead(await ReadExpressionsAsync(adapter, frames[0], listed, outOfTime, cancellationToken).ConfigureAwait(false));
            }

            for (var v = 0; v < variables.Count; v++)
            {
                if (await ReadMembersAsync(adapter, variables[v], options.Depth, outOfTime, cancellationToken).ConfigureAwait(false) is { } members)
                {
                    locals[i]![v] = locals[i]![v] with { Children = members };
                }
            }
        }
    }

    private static async Task<SnapshotValue[]> ReadExpressionsAsync(IDebugAdapter adapter, StackFrame frame, string[] expressions, Func<bool> outOfTime, CancellationToken cancellationToken)
    {
        var read = new List<SnapshotValue>();
        foreach (var expression in expressions)
        {
            if (outOfTime())
            {
                read.Add(new SnapshotValue(expression, "(not read: the snapshot's time ran out)"));
                continue;
            }

            try
            {
                var result = await adapter.EvaluateAsync(expression, frame.Id, "watch", cancellationToken).ConfigureAwait(false);
                read.Add(new SnapshotValue(expression, result.Result, result.Type));
            }
            catch (DapException ex)
            {
                read.Add(new SnapshotValue(expression, "(" + ex.Message + ")"));
            }
        }

        return [.. read];
    }

    /// <summary>A frame's own values, without their members; with <paramref name="always"/> whatever the time.</summary>
    private static async Task<List<Variable>> ReadScopesAsync(IDebugAdapter adapter, StackFrame frame, Func<bool> outOfTime, bool always, CancellationToken cancellationToken)
    {
        var values = new List<Variable>();
        foreach (var scope in await adapter.ScopesAsync(frame.Id, cancellationToken).ConfigureAwait(false))
        {
            if (scope.Expensive || (!always && outOfTime()))
            {
                continue;
            }

            values.AddRange((await adapter.VariablesAsync(scope.VariablesReference, cancellationToken).ConfigureAwait(false)).Take(SnapshotChildren));
        }

        return values;
    }

    /// <summary>A value's members, <paramref name="depth"/> levels deep, or null when it has none to read or the time is up.</summary>
    private static async Task<SnapshotValue[]?> ReadMembersAsync(IDebugAdapter adapter, Variable variable, int depth, Func<bool> outOfTime, CancellationToken cancellationToken)
    {
        // A lazy value (a Results View) runs the program's code to be read: never in a capture.
        if (depth <= 0 || variable.VariablesReference <= 0 || variable.PresentationHint?.Lazy == true || outOfTime())
        {
            return null;
        }

        var values = new List<SnapshotValue>();
        foreach (var member in (await adapter.VariablesAsync(variable.VariablesReference, cancellationToken).ConfigureAwait(false)).Take(SnapshotChildren))
        {
            values.Add(new SnapshotValue(member.Name, member.Value, member.Type, await ReadMembersAsync(adapter, member, depth - 1, outOfTime, cancellationToken).ConfigureAwait(false)));
        }

        return [.. values];
    }
}
