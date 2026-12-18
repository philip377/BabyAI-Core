using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace BabyAI.Desktop;

// This source cannot produce a complete view. No document, supplier, row data,
// reservation path or expected answers are ever sent to this child.
internal sealed class GingerBaselineDocument(GingerObservedTarget target, IGingerBaselinePlatform platform)
    : IGingerDocumentSource
{
    private static readonly TimeSpan ChildLimit = TimeSpan.FromSeconds(15);

    private string Measure(GingerProbeBudget budget)
    {
        budget.RequireLease(target);
        var process = platform.ProcessSample(target.ProcessId, budget);
        budget.Remaining();
        if (process?.Matches(target) != true) throw new InvalidDataException();
        var window = platform.WindowSample(process, target.Table, budget);
        budget.Remaining();
        return window?.Matches(target) == true ? window.TableClass : throw new InvalidDataException();
    }

    private async Task<GingerDocumentEvidence?> Collect(GingerProbe probe, GingerDocumentRequest request)
    {
        var budget = probe.Budget;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, budget.RequireLease(target));
        request.Remaining();
        var tableClass = Measure(budget);
        var info = GingerBaselineHost.DocumentStartInfo(target.Is32Bit);
        var timeout = request.Remaining();

        IDisposable Verify()
        {
            budget.RequireLease(target);
            var package = GingerBaselineHost.OpenDocumentPackage();
            try
            {
                if (Measure(budget) != tableClass) throw new InvalidDataException();
                return package;
            }
            catch { package.Dispose(); throw; }
        }

        var transfer = GingerDiagnostics.RunBaselineAsync(info, timeout, stop.Token, request, Verify);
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
        if (Measure(budget) != tableClass) return null;
        var evidence = request.Take(packet);
        budget.Remaining();
        return evidence;
    }

    public GingerDocumentEvidence? ReadDocument(GingerProbe challenge)
    {
        if (challenge is null) return null;
        try
        {
            var request = GingerDocumentRequest.Create(challenge, target, ChildLimit);
            // All waits are on the capture worker, never on a window dispatcher.
            return Task.Run(() => Collect(challenge, request), challenge.Budget.Token).GetAwaiter().GetResult();
        }
        catch (Exception) when (challenge.Budget.Token.IsCancellationRequested)
        {
            throw new OperationCanceledException(challenge.Budget.Token);
        }
        catch (TimeoutException) { throw new TimeoutException("Время чтения полей Ginger истекло."); }
        catch (Exception) { return null; } // Never surface provider or decoder text.
    }
}

internal sealed class GingerDocumentRequest : GingerReadFrame
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly GingerProbe probe;
    private readonly GingerObservedTarget target;
    private readonly byte[] binding;
    private int taken;
    internal override int OutputLimit => 12_288;

    private GingerDocumentRequest(GingerProbe challenge, GingerObservedTarget owner, byte[] frame, long deadline)
        : base(frame, deadline)
    {
        probe = challenge;
        target = owner;
        binding = frame[^32..];
    }

    internal static GingerDocumentRequest Create(GingerProbe probe, GingerObservedTarget target, TimeSpan limit)
    {
        if (!probe.TryClaimDocument()) throw Invalid();
        probe.Budget.ClaimDocument(target);
        long now = DateTime.UtcNow.Ticks;
        if (target is not { ProcessId: > 0, Started: > 0, Main: > 0, Table: > 0 } ||
            target.Started > now || target.Main == target.Table ||
            (target.Is32Bit && (target.Main > int.MaxValue || target.Table > int.MaxValue)) ||
            limit <= TimeSpan.Zero || limit > TimeSpan.FromSeconds(15)) throw Invalid();
        long deadline = now + Math.Min(limit.Ticks, probe.Budget.Remaining().Ticks);
        using var parent = Process.GetCurrentProcess();
        using var buffer = new MemoryStream(105);
        using var writer = new BinaryWriter(buffer, Utf8, leaveOpen: true);
        writer.Write("UNIXGD01"u8);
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
        return new(probe, target, buffer.ToArray(), deadline);
    }

    // Only canonical base64 is accepted on the bounded stdout pipe. The hash
    // binds this reply to the entire fresh request. It does not grant access.
    internal GingerDocumentEvidence? Take(byte[] packet)
    {
        if (Interlocked.Exchange(ref taken, 1) != 0 || !Delivered) return null;
        probe.Budget.RequireLease(target);
        Remaining();
        try
        {
            if (packet.Length is 0 or > 12_288 || packet.Length % 4 != 0) return null;
            var text = Utf8.GetString(packet);
            byte[] data = Convert.FromBase64String(text);
            if (Convert.ToBase64String(data) != text || data.Length < 77 ||
                !data.AsSpan(0, 8).SequenceEqual("UNIXGD02"u8) ||
                !CryptographicOperations.FixedTimeEquals(data.AsSpan(8, 32), binding) ||
                !CryptographicOperations.FixedTimeEquals(SHA256.HashData(data.AsSpan(0, data.Length - 32)),
                    data.AsSpan(data.Length - 32))) return null;
            using var stream = new MemoryStream(data, 40, data.Length - 72, false);
            using var reader = new BinaryReader(stream, Utf8);
            bool Flag() => reader.ReadByte() switch { 0 => false, 1 => true, _ => throw Invalid() };
            string Text()
            {
                int count = reader.ReadUInt16();
                if (count is < 1 or > 2048) throw Invalid();
                var bytes = reader.ReadBytes(count);
                return bytes.Length == count ? Utf8.GetString(bytes) : throw Invalid();
            }
            GingerControlSite Site() => new(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt32(), Flag(), Flag());
            GingerIdentityField Field() => new(Site(), Site(), reader.ReadInt32(), Text(), Text());
            var fields = new[] { Field(), Field() };
            var result = new GingerDocumentEvidence(probe, target, reader.ReadInt32(), Flag(), [.. fields]);
            if (stream.Position != stream.Length ||
                fields.Any(f => target.Is32Bit && f.Before.Handle > int.MaxValue) ||
                GingerBaselineView.ValidateDocument(result, probe, target) is null) return null;
            return result;
        }
        catch (Exception) { return null; }
    }
}
