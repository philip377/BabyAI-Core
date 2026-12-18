using System.Diagnostics;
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
    Func<TimeSpan, CancellationToken, GingerBaselineObservation?> inspect)
{
    private int attempted;

    internal async Task<(JsonElement Before, JsonElement Baseline)> RunAsync(TimeSpan timeout, CancellationToken token)
    {
        if (Interlocked.Exchange(ref attempted, 1) != 0)
            throw new InvalidDataException("Повторное чтение в этой попытке запрещено.");
        token.ThrowIfCancellationRequested();
        long started = Stopwatch.GetTimestamp();
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new TimeoutException("Недопустимый срок чтения Ginger.");
        long deadline = DateTime.UtcNow.Ticks + timeout.Ticks;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);

        TimeSpan Remaining()
        {
            stop.Token.ThrowIfCancellationRequested();
            long ticks = Math.Min(deadline - DateTime.UtcNow.Ticks,
                timeout.Ticks - Stopwatch.GetElapsedTime(started).Ticks);
            if (ticks <= 0) throw new TimeoutException("Время чтения Ginger истекло.");
            return TimeSpan.FromTicks(ticks);
        }

        GingerBaselineOwner? Observe()
        {
            var state = inspect(Remaining(), stop.Token);
            Remaining();
            return state is { Foreground: true, NewMatchingTabSelected: true, SessionLockHeld: true,
                HasReadCapacity: true, CanMatch: false, CanWrite: false } ? state.Owner : null;
        }

        Task<byte[]> ReadAsync(Guid session)
        {
            Remaining();
            var request = new GingerBaselineRequest(session, root, expected, deadline);
            return GingerBaselineHost.RunAsync(request, use32Bit, Remaining(), stop.Token);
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
            throw new InvalidDataException("Проверка начального снимка Ginger прервана.");
        }
    }
}
