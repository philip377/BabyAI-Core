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

        TimeSpan Remaining()
        {
            token.ThrowIfCancellationRequested();
            long ticks = Math.Min(deadline - DateTime.UtcNow.Ticks,
                timeout.Ticks - Stopwatch.GetElapsedTime(started).Ticks);
            if (ticks <= 0) throw new TimeoutException("Время чтения Ginger истекло.");
            return TimeSpan.FromTicks(ticks);
        }

        GingerBaselineOwner? Observe()
        {
            var state = inspect(Remaining(), token);
            Remaining();
            return state is { Foreground: true, NewMatchingTabSelected: true, SessionLockHeld: true,
                HasReadCapacity: true, CanMatch: false, CanWrite: false } ? state.Owner : null;
        }

        async Task<byte[]> ReadAsync(GingerBaselineStore store, Guid session)
        {
            Remaining();
            var request = new GingerBaselineRequest(session, root, expected, deadline);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var read = GingerBaselineHost.RunAsync(request, use32Bit, Remaining(), stop.Token);
            try
            {
                while (!read.IsCompleted)
                {
                    if (await Task.WhenAny(read, Task.Delay(250, stop.Token)).ConfigureAwait(false) == read) break;
                    Remaining();
                    store.CheckReadingAllowed();
                }
            }
            catch
            {
                // Keep the reservation until the process has actually exited.
                stop.Cancel();
                try { await read.ConfigureAwait(false); } catch { /* Preserve the original stop. */ }
                throw;
            }
            return await read.ConfigureAwait(false);
        }

        try
        {
            // Even the first directory checks, ownership probe and package hashing
            // must not run on the calling UI thread. Queue time consumes the budget.
            return await Task.Run(async () =>
            {
                Remaining();
                var store = new GingerBaselineStore(root, expected, Observe);
                await store.PublishAsync(id => ReadAsync(store, id), () => Remaining()).ConfigureAwait(false);
                Remaining();
                var result = store.ReadVerified();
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
