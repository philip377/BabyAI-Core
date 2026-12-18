using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace BabyAI.Desktop;

// Common transport for independent, read-only view evidence. Each sealed
// request fixes its package, operation type, limits and result validator.
internal abstract class GingerObservationRequest<T> : GingerReadFrame where T : class
{
    protected static readonly UTF8Encoding Utf8 = new(false, true);
    protected readonly GingerProbe probe;
    protected readonly GingerObservedTarget target;
    private readonly byte[] binding;
    private int taken;

    protected GingerObservationRequest(GingerProbe challenge, GingerObservedTarget owner, byte[] frame, long deadline)
        : base(frame, deadline)
    {
        probe = challenge;
        target = owner;
        binding = frame[^32..];
    }

    protected abstract ProcessStartInfo StartInfo(bool x86);
    protected abstract IDisposable OpenPackage();
    protected abstract ReadOnlySpan<byte> ResponseTag { get; }
    protected abstract T? Decode(BinaryReader reader, string tableClass);

    protected static byte[] Encode(GingerProbe probe, GingerObservedTarget target, TimeSpan limit,
        ReadOnlySpan<byte> prefix, out long deadline)
    {
        long now = DateTime.UtcNow.Ticks;
        if (target is not { ProcessId: > 0, Started: > 0, Main: > 0, Table: > 0 } ||
            target.Started > now || target.Main == target.Table ||
            (target.Is32Bit && (target.Main > int.MaxValue || target.Table > int.MaxValue)) ||
            limit <= TimeSpan.Zero || limit > TimeSpan.FromSeconds(60)) throw Invalid();
        deadline = now + Math.Min(limit.Ticks, probe.Budget.Remaining().Ticks);
        using var parent = Process.GetCurrentProcess();
        using var buffer = new MemoryStream(105);
        using var writer = new BinaryWriter(buffer, Utf8, leaveOpen: true);
        writer.Write(prefix);
        writer.Write(Guid.NewGuid().ToByteArray());
        writer.Write(target.ProcessId);
        writer.Write(target.Started);
        writer.Write(target.Main);
        writer.Write(target.Table);
        writer.Write(target.Is32Bit);
        writer.Write(deadline);
        writer.Write(parent.Id);
        writer.Write(parent.StartTime.ToUniversalTime().Ticks);
        if (buffer.Position != 73) throw Invalid();
        writer.Write(SHA256.HashData(buffer.GetBuffer().AsSpan(0, 73)));
        return buffer.ToArray();
    }

    private string Measure(IGingerBaselinePlatform platform, GingerProbeBudget budget)
    {
        budget.RequireLease(target);
        var process = platform.ProcessSample(target.ProcessId, budget);
        budget.Remaining();
        if (process?.Matches(target, budget) != true) throw new InvalidDataException();
        var window = platform.WindowSample(process, target.Table, budget);
        budget.Remaining();
        if (window?.Matches(target) != true) throw new InvalidDataException();
        budget.RequireTableClass(window.TableClass);
        return window.TableClass;
    }

    private async Task<T?> Collect(IGingerBaselinePlatform platform)
    {
        var budget = probe.Budget;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, budget.RequireLease(target));
        Remaining();
        var tableClass = Measure(platform, budget);
        var info = StartInfo(target.Is32Bit);
        var timeout = Remaining();

        IDisposable Verify()
        {
            budget.RequireLease(target);
            var package = OpenPackage();
            try
            {
                if (Measure(platform, budget) != tableClass) throw new InvalidDataException();
                return package;
            }
            catch { package.Dispose(); throw; }
        }

        var transfer = GingerDiagnostics.RunBaselineAsync(info, timeout, stop.Token, this, Verify);
        try
        {
            // Lease retirement is independent of the caller's cancellation token.
            // Retain the lease until RunBaselineAsync has reaped even a hung child.
            while (!transfer.IsCompleted)
            {
                if (await Task.WhenAny(transfer, Task.Delay(40, stop.Token)).ConfigureAwait(false) == transfer) break;
                budget.RequireLease(target);
            }
        }
        catch
        {
            stop.Cancel();
            try { await transfer.ConfigureAwait(false); } catch { }
            throw;
        }
        var packet = await transfer.ConfigureAwait(false);
        if (Measure(platform, budget) != tableClass) return null;
        var evidence = Take(packet, tableClass);
        budget.Remaining();
        return evidence;
    }

    internal static T? Observe(GingerProbe challenge, IGingerBaselinePlatform platform,
        Func<GingerObservationRequest<T>> create)
    {
        if (challenge is null) return null;
        try
        {
            var request = create();
            // The grant is claimed synchronously, before any work is queued.
            return Task.Run(() => request.Collect(platform), challenge.Budget.Token).GetAwaiter().GetResult();
        }
        catch (Exception) when (challenge.Budget.Token.IsCancellationRequested)
        {
            throw new OperationCanceledException(challenge.Budget.Token);
        }
        catch (TimeoutException) { throw new TimeoutException("Время проверки окна Ginger истекло."); }
        catch (Exception) { return null; } // Never surface provider or decoder text.
    }

    // Only canonical base64 is accepted on the bounded stdout pipe. The hash
    // binds this reply to the entire fresh request. It does not grant access.
    internal T? Take(byte[] packet, string tableClass = "")
    {
        if (Interlocked.Exchange(ref taken, 1) != 0 || !Delivered) return null;
        probe.Budget.RequireLease(target);
        Remaining();
        try
        {
            if (packet.Length == 0 || packet.Length > OutputLimit || packet.Length % 4 != 0) return null;
            var text = Utf8.GetString(packet);
            byte[] data = Convert.FromBase64String(text);
            if (Convert.ToBase64String(data) != text || data.Length < 77 ||
                !data.AsSpan(0, 8).SequenceEqual(ResponseTag) ||
                !CryptographicOperations.FixedTimeEquals(data.AsSpan(8, 32), binding) ||
                !CryptographicOperations.FixedTimeEquals(SHA256.HashData(data.AsSpan(0, data.Length - 32)),
                    data.AsSpan(data.Length - 32))) return null;
            using var stream = new MemoryStream(data, 40, data.Length - 72, false);
            using var reader = new BinaryReader(stream, Utf8);
            var result = Decode(reader, tableClass);
            probe.Budget.RequireLease(target);
            Remaining();
            return stream.Position == stream.Length ? result : null;
        }
        catch (Exception) when (probe.Budget.Token.IsCancellationRequested)
        {
            throw new OperationCanceledException(probe.Budget.Token);
        }
        catch (TimeoutException) { throw new TimeoutException("Время проверки ответа Ginger истекло."); }
        catch (Exception) { return null; }
    }
}
