using System.Diagnostics;

namespace BabyAI.Desktop;

// Selectors only. Neither the document identity nor the access decision is part
// of the target passed to this observer.
internal sealed record GingerObservedTarget(int ProcessId, long Started, long Main, long Table, bool Is32Bit);
internal sealed record GingerProcessSample(int ProcessId, long Started, string ImageName, bool Running,
    bool Is32Bit, long VirtualBytes)
{
    // Same conservative x86 ceiling as GingerMenuAccess.RequireProductReadCapacity.
    private const long X86Stop = 1792L * 1024 * 1024;
    internal bool HasReadCapacity => Running && (!Is32Bit || VirtualBytes is > 0 and < X86Stop);
}
internal sealed record GingerWindowSample(long Main, long Table, int MainPid, int TablePid, long Foreground,
    long Popup, bool MainVisible, bool MainEnabled, bool Minimized, bool Child, bool TableVisible,
    bool TableEnabled, string TableClass)
{
    internal bool HasFocus => Main > 0 && MainVisible && MainEnabled && !Minimized && Foreground == Main && Popup == Main;
}

internal sealed class GingerProbeBudget
{
    private readonly long start = Stopwatch.GetTimestamp(), deadline;
    private readonly TimeSpan limit;
    internal CancellationToken Token { get; }

    internal GingerProbeBudget(TimeSpan remaining, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (remaining <= TimeSpan.Zero || remaining.TotalMilliseconds > uint.MaxValue - 1)
            throw new TimeoutException();
        limit = remaining;
        deadline = DateTime.UtcNow.Ticks + remaining.Ticks;
        Token = token;
    }

    internal TimeSpan Remaining()
    {
        Token.ThrowIfCancellationRequested();
        var left = Math.Min(deadline - DateTime.UtcNow.Ticks,
            limit.Ticks - Stopwatch.GetElapsedTime(start).Ticks);
        return left > 0 ? TimeSpan.FromTicks(left) : throw new TimeoutException();
    }
}

internal interface IGingerBaselinePlatform
{
    GingerProcessSample? ProcessSample(int pid, GingerProbeBudget budget);
    GingerWindowSample? WindowSample(GingerProcessSample process, long table, GingerProbeBudget budget);
}

// A distinct challenge per read rejects accidental reuse of a previous result.
// It cannot make an untrusted source authoritative. Only a live lock owner and
// an independent observer of the selected tab and unique grid may supply facts.
internal sealed class GingerProbe(GingerProbeBudget budget)
{
    private int leaseUsed;
    internal GingerProbeBudget Budget { get; } = budget;
    internal bool TryClaimLease() => Interlocked.Exchange(ref leaseUsed, 1) == 0;
}

internal sealed record GingerAccessSample(GingerProbe Probe, GingerObservedTarget Target, Guid LeaseId,
    bool SessionLockHeld, bool CanRead, bool? CanMatch, bool? CanWrite);
internal sealed record GingerViewSample(GingerProbe Probe, GingerObservedTarget Target, string Document,
    string Supplier, int Total, bool UniqueTable, bool NewMatchingTabSelected);

internal interface IGingerBaselineProofs
{
    GingerAccessSample? ReadAccess(GingerProbe probe);
    GingerViewSample? ReadView(GingerProbe probe);
}

// One observer per attempt. No production source of view/lease proofs is wired
// yet. No fallback to the request, reader packet, cached files or UI commands.
internal sealed class GingerBaselineObserver(GingerObservedTarget target, IGingerBaselinePlatform platform,
    IGingerBaselineProofs proofs)
{
    private sealed record Measurement(GingerObservedTarget Target, string Class, bool HasFocus, bool HasReadCapacity);
    private const int Available = 0, Inspecting = 1, Stopped = 2;
    private int state;
    private (GingerBaselineOwner Owner, Guid Lease, string Class)? pinned;

    private void CheckActive(GingerProbeBudget budget)
    {
        budget.Remaining();
        if (Volatile.Read(ref state) != Inspecting) throw new InvalidOperationException();
    }

    private Measurement? Measure(GingerProbeBudget budget)
    {
        CheckActive(budget);
        var process = platform.ProcessSample(target.ProcessId, budget);
        CheckActive(budget);
        if (process is not { HasReadCapacity: true } || process.ProcessId != target.ProcessId ||
            process.Started != target.Started || process.Is32Bit != target.Is32Bit ||
            !string.Equals(process.ImageName, "Ginger4.exe", StringComparison.OrdinalIgnoreCase)) return null;

        var window = platform.WindowSample(process, target.Table, budget);
        CheckActive(budget);
        if (window is not { HasFocus: true, Child: true,
                TableVisible: true, TableEnabled: true } || window.Main != target.Main ||
            window.Table != target.Table || window.MainPid != process.ProcessId || window.TablePid != process.ProcessId ||
            !ValidText(window.TableClass))
            return null;
        return new(new(process.ProcessId, process.Started, window.Main, window.Table, process.Is32Bit),
            window.TableClass, window.HasFocus, process.HasReadCapacity);
    }

    private GingerAccessSample? Access(GingerObservedTarget measured, GingerProbeBudget budget)
    {
        CheckActive(budget);
        var probe = new GingerProbe(budget);
        var access = proofs.ReadAccess(probe);
        CheckActive(budget);
        return access is { SessionLockHeld: true, CanRead: true, CanMatch: false, CanWrite: false } &&
            access.Probe == probe && access.Target == measured && access.LeaseId != Guid.Empty ? access : null;
    }

    private static bool ValidText(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 512 &&
        !value.Trim().Equals("(null)", StringComparison.OrdinalIgnoreCase) &&
        !value.Any(c => char.IsControl(c) || c is '\uFEFF' or '\u2028' or '\u2029');

    private GingerBaselineObservation? Check(GingerProbeBudget budget)
    {
        if (target.ProcessId <= 0 || target.Started <= 0 || target.Started > DateTime.UtcNow.Ticks ||
            target.Main <= 0 || target.Table <= 0 || target.Main == target.Table) return null;
        var before = Measure(budget);
        if (before is null || (pinned is { } prior && prior.Class != before.Class)) return null;
        var measured = before.Target;
        var access = Access(measured, budget);
        if (access is null || (pinned is { } previous && previous.Lease != access.LeaseId)) return null;

        var probe = new GingerProbe(budget);
        var view = proofs.ReadView(probe);
        CheckActive(budget);
        if (view is not { UniqueTable: true, NewMatchingTabSelected: true, Total: >= 1 and <= 500 } ||
            view.Probe != probe || view.Target != measured || !ValidText(view.Document) || !ValidText(view.Supplier))
            return null;
        if (Measure(budget) != before || Access(measured, budget)?.LeaseId != access.LeaseId) return null;

        var owner = new GingerBaselineOwner(measured.ProcessId, measured.Started, measured.Main, measured.Table,
            view.Document, view.Supplier, view.Total);
        if (pinned is { } last && last.Owner != owner) return null;
        pinned = (owner, access.LeaseId, before.Class);
        // Both measurements and both access checks succeeded, including the
        // x86 address-space gate. No capability is inherited from the caller.
        return new(owner, before.HasFocus, view.NewMatchingTabSelected, access.SessionLockHeld, before.HasReadCapacity,
            access.CanMatch!.Value, access.CanWrite!.Value);
    }

    internal GingerBaselineObservation? Inspect(TimeSpan remaining, CancellationToken token)
    {
        if (Interlocked.CompareExchange(ref state, Inspecting, Available) != Available)
        {
            Interlocked.Exchange(ref state, Stopped);
            return null;
        }
        bool success = false;
        try
        {
            var budget = new GingerProbeBudget(remaining, token);
            var result = Check(budget);
            budget.Remaining();
            success = result is not null && Interlocked.CompareExchange(ref state, Available, Inspecting) == Inspecting;
            return success ? result : null;
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (TimeoutException) { throw new TimeoutException("Время проверки Ginger истекло."); }
        catch (Exception) { return null; }
        finally
        {
            if (!success) Interlocked.Exchange(ref state, Stopped);
        }
    }
}
