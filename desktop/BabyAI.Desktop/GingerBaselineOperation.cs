using System.Text.Json;

namespace BabyAI.Desktop;

// One controller-owned, read-only attempt. No default platform, authority,
// profile path or live route. Binding a lock never grants permission to read.
internal sealed class GingerBaselineOperation(string root, string lockDirectory, Guid operation,
    GingerBaselineOwner expected, bool use32Bit, IGingerBaselinePlatform platform,
    Func<Guid, IGingerReadAuthority?> bind)
{
    private int attempted;

    internal async Task<(JsonElement Before, JsonElement Baseline)> RunAsync(TimeSpan timeout, CancellationToken token)
    {
        if (Interlocked.Exchange(ref attempted, 1) != 0)
            throw new InvalidDataException("Попытка чтения Ginger уже использована.");

        var target = new GingerObservedTarget(expected.ProcessId, expected.Started,
            expected.MainHandle, expected.TableHandle, use32Bit);
        GingerBaselineLease? lease = null;
        GingerBaselineObserver? observer = null;
        GingerBaselineObservation? Inspect(GingerProbeBudget budget)
        {
            // Capture runs this on a worker, after its local STOP check. The
            // queue, lock acquisition and authority binding share its budget.
            if (lease is null)
            {
                lease = GingerBaselineLease.Acquire(lockDirectory, operation, target, bind, budget);
                var view = new GingerBaselineView(target, new GingerBaselineViewSource(target, platform));
                observer = new GingerBaselineObserver(target, platform, new GingerBaselineProofs(lease, view.ReadView));
            }
            var result = observer!.Inspect(budget.Remaining(), budget.Token, budget);
            return result is not null && lease.BindCapture(budget) ? result : null;
        }

        bool ProcessCurrent(GingerProbeBudget budget)
        {
            // No window query or new authority decision between observations.
            GingerProcessSample? sample;
            try { sample = platform.ProcessSample(target.ProcessId, budget); }
            catch { sample = null; }
            // Only our clock can prove expiry. A provider timeout, cancellation
            // or diagnostic string alone is not evidence of a particular fault.
            budget.Remaining();
            return sample is not null && sample.Matches(target, budget);
        }

        try
        {
            var capture = new GingerBaselineCapture(root, expected, use32Bit, Inspect, ProcessCurrent);
            return await capture.RunAsync(timeout, token).ConfigureAwait(false);
        }
        finally
        {
            // Capture awaits worker exit and the last verified read even on cancellation.
            lease?.Dispose();
        }
    }
}
