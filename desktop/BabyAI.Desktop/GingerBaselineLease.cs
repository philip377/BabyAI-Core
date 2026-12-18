namespace BabyAI.Desktop;

// Issued independently by the controller of the current operation. No grant
// or lock identity is supplied to the authority through the challenge.
internal sealed record GingerReadDecision(GingerProbe Challenge, Guid LeaseId, Guid OperationId,
    GingerObservedTarget Target, bool? CanRead, bool? CanMatch, bool? CanWrite,
    DateTimeOffset ExpiresUtc, CancellationToken Revoked);

internal interface IGingerReadAuthority
{
    GingerReadDecision? Inspect(GingerProbe challenge);
}

// Each source must provide its own fresh result. There is deliberately no
// default authority, live route or fallback to the child packet.
internal sealed class GingerBaselineProofs(GingerBaselineLease lease,
    Func<GingerProbe, GingerViewSample?> readView) : IGingerBaselineProofs
{
    public GingerAccessSample? ReadAccess(GingerProbe probe) => lease.ReadAccess(probe);
    public GingerViewSample? ReadView(GingerProbe probe) => lease.ReadView(probe, readView);
}

// Holds one exclusive file handle for a single operation. The controller must
// keep the lease alive until the reader has exited, even if a proof fails.
internal sealed class GingerBaselineLease : IDisposable
{
    private readonly object sync = new();
    private readonly GingerBaselineFileLock file;
    private readonly Guid operation;
    private readonly GingerObservedTarget target;
    private readonly IGingerReadAuthority authority;
    private bool checking, stopped, disposed;
    private GingerReadLifetime? lifetime;
    private GingerProbeBudget? observation;
    private bool viewAvailable;
    internal Guid Id { get; } = Guid.NewGuid();

    private GingerBaselineLease(GingerBaselineFileLock file, Guid operation, GingerObservedTarget target,
        Func<Guid, IGingerReadAuthority?> bind)
    {
        this.file = file;
        this.operation = operation;
        this.target = target;
        // Only the controller sees the newly acquired lock identity. It must
        // independently authorize the operation, target and every challenge.
        authority = bind(Id) ?? throw new InvalidDataException("Нет источника разрешений Ginger.");
    }

    internal static GingerBaselineLease Acquire(string directory, Guid operation, GingerObservedTarget target,
        Func<Guid, IGingerReadAuthority?> bind, GingerProbeBudget budget)
    {
        budget.Remaining();
        if (operation == Guid.Empty || bind is null || target is null || target.ProcessId <= 0 ||
            target.Started <= 0 || target.Started > DateTime.UtcNow.Ticks ||
            target.Main <= 0 || target.Table <= 0 || target.Main == target.Table)
            throw new InvalidDataException("Сеанс чтения Ginger не подтверждён.");
        var handle = GingerBaselineFileLock.Acquire(directory, budget);
        try
        {
            budget.Remaining();
            var lease = new GingerBaselineLease(handle, operation, target, bind);
            budget.Remaining();
            return lease;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private bool Active()
    {
        lock (sync) return !stopped && (lifetime is null || lifetime.Active);
    }

    // Extend the same revocation and expiry fence to the main reader and
    // verified readback. This is not a new authorization or a new lifetime.
    internal bool BindCapture(GingerProbeBudget budget)
    {
        lock (sync)
            return !stopped && !checking && !viewAvailable && lifetime is not null && budget.Bind(lifetime);
    }

    internal GingerAccessSample? ReadAccess(GingerProbe probe) => Guard<GingerAccessSample>(probe, held =>
    {
        var budget = probe.Budget;
        var challenge = new GingerProbe(budget);
        var decision = authority.Inspect(challenge);
        budget.Remaining();
        if (decision is not { CanRead: true, CanMatch: false, CanWrite: false } ||
            decision.Challenge != challenge || decision.LeaseId != Id || decision.OperationId != operation ||
            decision.Target != target || decision.ExpiresUtc.Offset != TimeSpan.Zero ||
            !decision.Revoked.CanBeCanceled || decision.Revoked.IsCancellationRequested) return null;

        // A reissued grant, even one for the same window, cannot extend this attempt.
        lock (sync)
        {
            if (stopped) return null;
            lifetime ??= new(decision.Revoked, decision.ExpiresUtc, decision.Target);
            if (decision.Revoked != lifetime.Revoked || decision.ExpiresUtc != lifetime.Expires ||
                !budget.Bind(lifetime)) return null;
        }
        if (budget != observation)
        {
            observation = budget;
            viewAvailable = true;
        }
        return new(probe, decision.Target, decision.LeaseId, held, decision.CanRead.Value,
            decision.CanMatch, decision.CanWrite);
    });

    internal GingerViewSample? ReadView(GingerProbe probe, Func<GingerProbe, GingerViewSample?> read) =>
        Guard<GingerViewSample>(probe, _ =>
        {
            // Only the first successful access check in this observation opens
            // the view. The post-check cannot authorize another read.
            if (observation != probe.Budget || !viewAvailable || lifetime is null) return null;
            viewAvailable = false;
            probe.Budget.OpenView();
            try
            {
                var view = read(probe);
                return view is not null && view.Probe == probe && view.Target == target ? view : null;
            }
            finally { probe.Budget.CloseView(); }
        });

    private T? Guard<T>(GingerProbe probe, Func<bool, T?> inspect) where T : class
    {
        lock (sync)
        {
            if (checking || stopped)
            {
                stopped = true;
                lifetime?.Retire();
                return null;
            }
            checking = true;
        }

        // Never hold sync across a callback. Disposal or a concurrent probe
        // invalidates its answer, but keeps the file locked until it returns.
        T? result = null;
        try
        {
            var budget = probe.Budget;
            budget.Remaining();
            bool held = probe.TryClaimLease() && Active() && file.IsHeld(budget);
            budget.Remaining();
            if (held && Active())
            {
                result = inspect(held);
                budget.Remaining();
                if (result is not null && (!Active() || !file.IsHeld(budget))) result = null;
                budget.Remaining();
            }
        }
        catch (Exception) when (probe?.Budget.Token.IsCancellationRequested == true)
        {
            result = null;
            throw new OperationCanceledException(probe.Budget.Token);
        }
        catch (TimeoutException) { result = null; throw new TimeoutException("Время проверки доступа Ginger истекло."); }
        catch (Exception) { result = null; }
        finally
        {
            lock (sync)
            {
                if (result is null || stopped || lifetime is not { Active: true })
                {
                    stopped = true;
                    lifetime?.Retire();
                    result = null;
                }
                checking = false;
                if (disposed) file.Dispose();
            }
        }
        return result;
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            stopped = disposed = true;
            lifetime?.Retire();
            if (!checking) file.Dispose();
        }
    }
}
