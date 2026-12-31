using System.Globalization;
using System.Runtime.InteropServices;

namespace Codalus.Debugging.Host.NetFx;

/// <summary>
/// The guard of a step over or into: breakpoints of the session's own where the step can end, for a runtime that loses
/// the step. On Windows on Arm the runtime sometimes never completes a step that a module's load interrupts: it still
/// says the stepper is active, and the program runs on (CI runs 49147042017, 49573250917, 50467862709 and 52824207003).
/// Nothing tells the session, so the breakpoints are set with every step there; a step that completes removes them.
/// </summary>
internal sealed partial class NetFxDebugSession
{
    /// <summary>
    /// How many hits that aren't the step's end (another thread's, a deeper call of the same method) a guard takes
    /// before it's given up: each stops the program for a moment, and a deep recursion would never get through them.
    /// </summary>
    private const int MaxGuardMisses = 200;

    private static readonly string? s_stepGuard = Environment.GetEnvironmentVariable("CODALUS_CLR_DEBUGGER_STEP_GUARD");

    /// <summary>Whether steps are guarded: on Windows on Arm, or as <c>CODALUS_CLR_DEBUGGER_STEP_GUARD</c> says (tests).</summary>
    public bool GuardSteps { get; init; } = s_stepGuard switch
    {
        "1" or "lose" => true,
        "0" => false,
        _ => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64,
    };

    /// <summary>A frame a guarded step can end in: its method, how deep it is on the thread, and the lines' offsets.</summary>
    private sealed record GuardedFrame(IClrModule Module, int Method, int Depth, HashSet<int> Offsets);

    private sealed record StepGuard(int ThreadId, List<GuardedFrame> Frames, List<IClrBreakpoint> Breakpoints)
    {
        public int Misses { get; set; }
    }

    private StepGuard? _stepGuard;

    /// <summary>
    /// Sets the guard of a step from <paramref name="thread"/>'s innermost frame: a breakpoint on each line of its method
    /// and of its caller's (the user's, when the method returns) but the line the step is on. An <c>await</c>'s step has
    /// such breakpoints already (<see cref="AwaitResume"/>).
    /// </summary>
    private void GuardStep(IClrThread thread)
    {
        EndStepGuard();
        if (!GuardSteps || _asyncResume is not null)
        {
            return;
        }

        var guard = new StepGuard(thread.Id, [], []);
        var frames = SafeFrames(thread);
        for (var i = 0; i < frames.Count && guard.Frames.Count < 2; i++)
        {
            var frame = frames[i];
            if (frame.Module is null || (guard.Frames.Count > 0 && !IsUserCode(frame)))
            {
                continue;
            }

            if (GuardFrame(frame, frames.Count - i, guard.Breakpoints) is not { } guarded)
            {
                break; // a frame in an edited method's old version, or without lines
            }

            guard.Frames.Add(guarded);
        }

        if (guard.Frames.Count > 0)
        {
            _stepGuard = guard;
        }
    }

    private GuardedFrame? GuardFrame(IClrFrame frame, int depth, List<IClrBreakpoint> breakpoints)
    {
        try
        {
            // Breakpoints go into the method's latest version, which a frame an edit left behind isn't in.
            if (frame.Module is not { } module || Types.Info(module) is not { } info || Process.CodeVersion(module, frame.MethodToken) != frame.CodeVersion
                || info.RangeAt(frame.MethodToken, frame.IlOffset, frame.CodeVersion) is not { } range)
            {
                return null;
            }

            var offsets = info.SequencePoints(frame.MethodToken, frame.CodeVersion).Where(p => !p.IsHidden && (p.Offset < range.Start || p.Offset >= range.End)).Select(p => p.Offset).ToHashSet();
            var users = _byBreakpoint.Values.SelectMany(s => s.Bound).Where(b => ReferenceEquals(b.Module, module) && b.Method == frame.MethodToken && b.Version == frame.CodeVersion).Select(b => b.Offset).ToHashSet();
            foreach (var offset in offsets.Where(o => !users.Contains(o)))
            {
                breakpoints.Add(Process.CreateBreakpoint(module, frame.MethodToken, offset));
            }

            return new GuardedFrame(module, frame.MethodToken, depth, offsets);
        }
        catch (InvalidOperationException ex)
        {
            log.WriteLine("The step's guard: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// A breakpoint was hit during a guarded step: when it's the step's thread, on a line of a frame the step can end in,
    /// the step ends here. The runtime's own step, lost or about to complete here too, is cancelled.
    /// </summary>
    private bool GuardHit(IClrThread thread)
    {
        if (_stepGuard is not { } guard || _step is not { } step)
        {
            return false;
        }

        if (thread.Id != guard.ThreadId || TopFrame(thread) is not { } frame
            || SafeFrames(thread).Count is var depth && !guard.Frames.Any(f => f.Depth == depth && f.Method == frame.MethodToken && ReferenceEquals(f.Module, frame.Module) && f.Offsets.Contains(frame.IlOffset)))
        {
            if (++guard.Misses >= MaxGuardMisses)
            {
                EndStepGuard();
            }

            return false;
        }

        Trace?.WriteLine($"[session] the {step.Kind} step ends at its guard, at IL offset {frame.IlOffset.ToString(CultureInfo.InvariantCulture)}");
        Process.CancelStep();

        // On a line's start: no returned value is there to read any more, and no rest of a line to go into.
        step.Depth = 0;
        step.ResumeInto = false;
        return StepCompleted(thread);
    }

    /// <summary>Removes the guard's breakpoints: the step ended, or another starts.</summary>
    private void EndStepGuard()
    {
        if (_stepGuard is not { } guard)
        {
            return;
        }

        _stepGuard = null;
        foreach (var breakpoint in guard.Breakpoints)
        {
            try
            {
                breakpoint.Activate(false);
            }
            catch (InvalidOperationException ex)
            {
                log.WriteLine("The step's guard: " + ex.Message);
            }
        }
    }
}
