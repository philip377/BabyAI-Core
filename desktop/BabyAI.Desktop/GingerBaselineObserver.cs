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
    internal bool Matches(GingerObservedTarget target) => HasReadCapacity && ProcessId == target.ProcessId &&
        Started == target.Started && Is32Bit == target.Is32Bit &&
        string.Equals(ImageName, "Ginger4.exe", StringComparison.OrdinalIgnoreCase);

    // Attribute failures only to a fresh platform measurement. A malformed
    // child packet, absent process or unknown image is not such evidence.
    internal bool Matches(GingerObservedTarget target, GingerProbeBudget budget)
    {
        if (Matches(target)) return true;
        if (!Running || ProcessId <= 0 || Started <= 0 ||
            !string.Equals(ImageName, "Ginger4.exe", StringComparison.OrdinalIgnoreCase)) return false;
        if (ProcessId != target.ProcessId || Started != target.Started)
            budget.Report(GingerReadFailure.ProcessChanged);
        else if (Is32Bit && target.Is32Bit)
            budget.Report(VirtualBytes <= 0 ? GingerReadFailure.MetricsUnavailable : GingerReadFailure.AddressSpace);
        return false;
    }
}
internal sealed record GingerWindowSample(long Main, long Table, int MainPid, int TablePid, long Foreground,
    long Popup, bool MainVisible, bool MainEnabled, bool Minimized, bool Child, bool TableVisible,
    bool TableEnabled, string TableClass)
{
    internal bool HasFocus => Main > 0 && MainVisible && MainEnabled && !Minimized && Foreground == Main && Popup == Main;
    internal bool Matches(GingerObservedTarget target) => HasFocus && Child && TableVisible && TableEnabled &&
        Main == target.Main && Table == target.Table && MainPid == target.ProcessId && TablePid == target.ProcessId &&
        GingerEvidenceText.Valid(TableClass);
}

internal static class GingerEvidenceText
{
    internal static bool Valid(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 512 &&
        !value.Trim().Equals("(null)", StringComparison.OrdinalIgnoreCase) &&
        !value.Any(c => char.IsControl(c) || c is '\uFEFF' or '\u2028' or '\u2029');
}

// A local revocation fence shared by all subprobes of this observation.
// Checking it never calls the policy provider or the window driver.
internal sealed class GingerReadLifetime(CancellationToken revoked, DateTimeOffset expires, GingerObservedTarget target)
{
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly TimeSpan limit = expires - DateTimeOffset.UtcNow;
    private int retired;
    internal CancellationToken Revoked { get; } = revoked;
    internal GingerObservedTarget Target { get; } = target;
    internal DateTimeOffset Expires { get; } = expires;
    internal bool Active => Volatile.Read(ref retired) == 0 && !Revoked.IsCancellationRequested &&
        DateTimeOffset.UtcNow < Expires && Stopwatch.GetElapsedTime(started) < limit;
    internal long RemainingTicks => Math.Min((Expires - DateTimeOffset.UtcNow).Ticks,
        (limit - Stopwatch.GetElapsedTime(started)).Ticks);
    internal void Retire() => Interlocked.Exchange(ref retired, 1);
}

internal sealed class GingerProbeBudget
{
    // Only the first confirmed failure crosses observation boundaries.
    // Every observation retains its own claims, thread ownership and timer.
    private sealed class FailureSlot { internal int Code; }
    private readonly FailureSlot failure;
    private readonly long start = Stopwatch.GetTimestamp(), deadline;
    private readonly TimeSpan limit;
    private GingerReadLifetime? lifetime;
    private string? tableClass;
    private int viewThread, documents, grids, tabReads;
    internal CancellationToken Token { get; }
    internal CancellationToken Revoked => Volatile.Read(ref lifetime)?.Revoked ?? default;
    internal long DeadlineUtcTicks => Math.Min(deadline,
        Volatile.Read(ref lifetime)?.Expires.UtcTicks ?? long.MaxValue);
    internal GingerReadFailure Failure => (GingerReadFailure)Volatile.Read(ref failure.Code);

    internal void Report(GingerReadFailure reason)
    {
        if (reason != GingerReadFailure.Unknown && Enum.IsDefined(reason))
            Interlocked.CompareExchange(ref failure.Code, (int)reason, (int)GingerReadFailure.Unknown);
    }

    internal bool Bind(GingerReadLifetime owner)
    {
        var existing = Interlocked.CompareExchange(ref lifetime, owner, null);
        return (existing is null || existing == owner) && owner.Active;
    }

    internal GingerProbeBudget(TimeSpan remaining, CancellationToken token, GingerProbeBudget? operation = null)
    {
        token.ThrowIfCancellationRequested();
        if (remaining <= TimeSpan.Zero || remaining.TotalMilliseconds > uint.MaxValue - 1)
            throw new TimeoutException();
        limit = remaining;
        deadline = DateTime.UtcNow.Ticks + remaining.Ticks;
        Token = token;
        failure = operation?.failure ?? new FailureSlot();
    }

    internal TimeSpan Remaining()
    {
        var owner = Volatile.Read(ref lifetime);
        if (owner is { Active: false })
        {
            // Retirement, expiry and cancellation by the caller are not revocation.
            if (owner.Revoked.IsCancellationRequested) Report(GingerReadFailure.PermissionRevoked);
            Token.ThrowIfCancellationRequested();
            throw new InvalidDataException("Сеанс чтения Ginger завершён.");
        }
        Token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref tableClass) == string.Empty) throw new InvalidDataException();
        var left = Math.Min(deadline - DateTime.UtcNow.Ticks,
            limit.Ticks - Stopwatch.GetElapsedTime(start).Ticks);
        if (owner is not null) left = Math.Min(left, owner.RemainingTicks);
        return left > 0 ? TimeSpan.FromTicks(left) : throw new TimeoutException();
    }

    // Pin the class across all five child requests, not only across the
    // before/after pair inside each one. An A -> B -> A transition must fail.
    internal void RequireTableClass(string value)
    {
        Remaining();
        if (!GingerEvidenceText.Valid(value) ||
            (Interlocked.CompareExchange(ref tableClass, value, null) is { } first && first != value))
        {
            Interlocked.Exchange(ref tableClass, string.Empty);
            throw new InvalidDataException();
        }
    }

    // One target and one synchronous view callback. The two field probes
    // bracket the grid. A captured budget cannot reopen that view later.
    internal void OpenView()
    {
        Remaining();
        if (Volatile.Read(ref lifetime) is not { Active: true } ||
            Interlocked.CompareExchange(ref viewThread, Environment.CurrentManagedThreadId, 0) != 0)
            throw new InvalidDataException();
    }

    internal void CloseView() => Interlocked.Exchange(ref viewThread, -1);

    internal void ClaimDocument(GingerObservedTarget target)
    {
        RequireLease(target);
        if (Volatile.Read(ref viewThread) != Environment.CurrentManagedThreadId ||
            Interlocked.Increment(ref documents) > 2) throw new InvalidDataException();
    }

    internal void ClaimGrid(GingerObservedTarget target)
    {
        RequireLease(target);
        if (Volatile.Read(ref viewThread) != Environment.CurrentManagedThreadId ||
            Interlocked.Exchange(ref grids, 1) != 0) throw new InvalidDataException();
    }

    internal void ClaimTabs(GingerObservedTarget target)
    {
        RequireLease(target);
        if (Volatile.Read(ref viewThread) != Environment.CurrentManagedThreadId ||
            Interlocked.Increment(ref tabReads) > 2) throw new InvalidDataException();
    }

    internal CancellationToken RequireLease(GingerObservedTarget target)
    {
        var owner = Volatile.Read(ref lifetime);
        Remaining();
        return Volatile.Read(ref viewThread) > 0 && owner is { Active: true } && owner.Target == target
            ? owner.Revoked : throw new InvalidDataException();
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
    private int leaseUsed, viewUsed, observationUsed;
    internal GingerProbeBudget Budget { get; } = budget;
    internal bool TryClaimLease() => Interlocked.Exchange(ref leaseUsed, 1) == 0;
    internal bool TryClaimView() => Interlocked.Exchange(ref viewUsed, 1) == 0;
    internal bool TryClaimObservation() => Interlocked.Exchange(ref observationUsed, 1) == 0;
}

internal sealed record GingerAccessSample(GingerProbe Probe, GingerObservedTarget Target, Guid LeaseId,
    bool SessionLockHeld, bool CanRead, bool? CanMatch, bool? CanWrite);
internal sealed record GingerViewSample(GingerProbe Probe, GingerObservedTarget Target, string Document,
    string Supplier, int Total, bool UniqueTable, bool NewMatchingTabSelected, string TableClass);

internal interface IGingerBaselineProofs
{
    GingerAccessSample? ReadAccess(GingerProbe probe);
    GingerViewSample? ReadView(GingerProbe probe);
}

// One observer per attempt. No live authority is wired. No fallback to the
// request, reader packet, cached files or UI commands.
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
        if (process is null || !process.Matches(target, budget)) return null;

        var window = platform.WindowSample(process, target.Table, budget);
        CheckActive(budget);
        if (window is null || !window.Matches(target)) return null;
        budget.RequireTableClass(window.TableClass);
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
            view.Probe != probe || view.Target != measured || view.TableClass != before.Class ||
            !GingerEvidenceText.Valid(view.Document) || !GingerEvidenceText.Valid(view.Supplier))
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

    internal GingerBaselineObservation? Inspect(TimeSpan remaining, CancellationToken token,
        GingerProbeBudget? operation = null)
    {
        if (Interlocked.CompareExchange(ref state, Inspecting, Available) != Available)
        {
            Interlocked.Exchange(ref state, Stopped);
            return null;
        }
        bool success = false;
        try
        {
            var budget = new GingerProbeBudget(remaining, token, operation);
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
