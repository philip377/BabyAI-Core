using System.Text.Json;

namespace BabyAI.Desktop;

// Supplied by a trusted observer, independently of the child and its packet.
// The owner includes the process start time, both windows, document, supplier
// and count. A missing observation or a missing prerequisite stops this attempt.
internal sealed record GingerBaselineObservation(GingerBaselineOwner Owner, bool Foreground,
    bool NewMatchingTabSelected, bool SessionLockHeld, bool HasReadCapacity, bool CanMatch, bool CanWrite);

// A single read-only operation. No recovery, navigation, input or write path.
// The observer must be bounded and safe to call from a worker thread.
internal sealed class GingerBaselineCapture(string root, GingerBaselineOwner expected, bool use32Bit,
    Func<GingerProbeBudget, GingerBaselineObservation?> inspect,
    Func<GingerProbeBudget, bool>? processCurrent = null)
{
    private int attempted;

    internal GingerBaselineCapture(string root, GingerBaselineOwner expected, bool use32Bit,
        Func<TimeSpan, CancellationToken, GingerBaselineObservation?> inspect)
        : this(root, expected, use32Bit, budget => inspect(budget.Remaining(), budget.Token)) { }

    internal async Task<(JsonElement Before, JsonElement Baseline)> RunAsync(TimeSpan timeout, CancellationToken token)
    {
        if (Interlocked.Exchange(ref attempted, 1) != 0)
            throw new InvalidDataException("Повторное чтение в этой попытке запрещено.");
        token.ThrowIfCancellationRequested();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var budget = new GingerProbeBudget(timeout, stop.Token);
        CancellationTokenRegistration revocation = default;

        TimeSpan Remaining() => budget.Remaining();

        GingerBaselineOwner? Observe()
        {
            Remaining();
            var state = inspect(budget);
            // The one immutable grant also cancels a blocked main process
            // between observations, independently of the caller and STOP.
            if (state is not null && !revocation.Token.CanBeCanceled && budget.Revoked.CanBeCanceled)
                revocation = budget.Revoked.UnsafeRegister(_ =>
                {
                    budget.Report(GingerReadFailure.PermissionRevoked);
                    stop.Cancel();
                }, null);
            Remaining();
            return state is { Foreground: true, NewMatchingTabSelected: true, SessionLockHeld: true,
                HasReadCapacity: true, CanMatch: false, CanWrite: false } ? state.Owner : null;
        }

        // A child stalled inside a table call cannot reach its own next group
        // checkpoint. Sample only process metadata, separately from the STOP timer.
        async Task WatchProcessAsync(PeriodicTimer timer, Func<GingerProbeBudget, bool> current)
        {
            try
            {
                while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
                {
                    Remaining();
                    if (!current(budget)) throw new InvalidDataException();
                }
            }
            catch
            {
                // A failed check also invalidates a racing host result.
                stop.Cancel();
                throw;
            }
        }

        async Task<byte[]> ReadAsync(Guid session)
        {
            Remaining();
            var request = new GingerBaselineRequest(session, root, expected, budget.DeadlineUtcTicks);
            using var timer = processCurrent is null ? null : new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            var watch = timer is null ? Task.CompletedTask : WatchProcessAsync(timer, processCurrent!);
            try
            {
                return await GingerBaselineHost.RunAsync(request, use32Bit, Remaining(), stop.Token).ConfigureAwait(false);
            }
            catch (GingerBaselineRequest.RpcRefusal)
            {
                budget.Report(GingerReadFailure.AccessibilityRpc);
                throw;
            }
            finally
            {
                // Join even a sample already in progress before validation,
                // the next view or lease disposal can use the platform again.
                timer?.Dispose();
                await watch.ConfigureAwait(false);
            }
        }

        // Watch only local state. The first independent probe precedes the
        // reservation and the last two run during verified readback.
        async Task WatchAsync(GingerBaselineStore store, PeriodicTimer timer)
        {
            try
            {
                while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
                {
                    Remaining();
                    store.CheckReadingAllowed();
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // A different guard already cancelled the host. Preserve its failure.
            }
            catch
            {
                // Latch the failure even if STOP disappears during cleanup.
                stop.Cancel();
                throw;
            }
        }

        try
        {
            // Even the first directory checks, ownership probe and package hashing
            // must not run on the calling UI thread. Queue time consumes the budget.
            return await Task.Run(async () =>
            {
                Remaining();
                var store = new GingerBaselineStore(root, expected, Observe);
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
                var watch = WatchAsync(store, timer);
                (JsonElement Before, JsonElement Baseline) result;
                try
                {
                    // Await the operation itself, including child termination.
                    // Cancelling the watch must never detach an in-flight read.
                    await store.PublishAsync(ReadAsync, () => Remaining()).ConfigureAwait(false);
                    Remaining();
                    result = store.ReadVerified();
                }
                finally
                {
                    timer.Dispose();
                    await watch.ConfigureAwait(false);
                }
                store.CheckReadingAllowed();
                Remaining();
                return result;
            }, token).ConfigureAwait(false);
        }
        // Do not expose paths, observer exceptions, document values or child output.
        catch (Exception) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (Exception) when (budget.Failure != GingerReadFailure.Unknown)
        {
            throw GingerReadFailures.Rejected(budget.Failure);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException("Время чтения Ginger истекло.");
        }
        catch (InvalidOperationException)
        {
            throw new InvalidOperationException("Считыватель Ginger не подтвердил снимок.");
        }
        catch (Exception)
        {
            throw GingerReadFailures.Rejected(GingerReadFailure.Unknown);
        }
        finally { revocation.Dispose(); }
    }
}
