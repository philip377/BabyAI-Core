using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BabyAI.Desktop;

// One private stdin frame for a reserved read. Its digest detects damage, not
// authority: the child still needs the controller's exclusive reservation.
internal sealed class GingerBaselineRequest : GingerReadFrame
{
    // The pinned PowerShell host reserves this exit for a numeric HRESULT.
    // It must finish the exchange with *both* response streams empty.
    internal const int RpcExit = 42;
    internal sealed class RpcRefusal() : InvalidOperationException("Считыватель Ginger отклонил запрос.");

    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const int MaxFrame = 64 + 6 + 4096 + 2048 + 2048 + 32;
    internal GingerBaselineRequest(Guid session, string root, GingerBaselineOwner owner, long deadlineUtcTicks)
        : base(Encode(session, root, owner, deadlineUtcTicks), deadlineUtcTicks) { }

    private static byte[] Encode(Guid session, string root, GingerBaselineOwner owner, long deadlineUtcTicks)
    {
        long now = DateTime.UtcNow.Ticks;
        if (session == Guid.Empty || owner is null || owner.ProcessId <= 0 ||
            owner.Started <= 0 || owner.Started > now || owner.MainHandle <= 0 || owner.TableHandle <= 0 ||
            owner.MainHandle == owner.TableHandle || owner.Total is < 1 or > 500 ||
            (IntPtr.Size == 4 && (owner.MainHandle > int.MaxValue || owner.TableHandle > int.MaxValue)) ||
            deadlineUtcTicks <= now || deadlineUtcTicks > DateTime.MaxValue.Ticks) throw Invalid();
        ValidateText(root, 1024);
        ValidateText(owner.Document, 512);
        ValidateText(owner.Supplier, 512);
        if (root.Length < 4 || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != '\\' ||
            root.IndexOfAny(['<', '>', ':', '"', '/', '|', '?', '*'], 2) >= 0) throw Invalid();
        foreach (var part in root[3..].Split('\\'))
            if (part.Length == 0 || part[^1] is ' ' or '.' ||
                Regex.IsMatch(part, @"^(?:CON|NUL|AUX|PRN|COM[1-9\u00B9\u00B2\u00B3]|LPT[1-9\u00B9\u00B2\u00B3]|CONIN\$|CONOUT\$) *(?:\.|$)",
                    RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)) throw Invalid();

        using var buffer = new MemoryStream(MaxFrame);
        try
        {
            using var writer = new BinaryWriter(buffer, Utf8, leaveOpen: true);
            writer.Write("UNIXGB01"u8);
            writer.Write(session.ToByteArray());
            writer.Write(owner.ProcessId);
            writer.Write(owner.Started);
            writer.Write(owner.MainHandle);
            writer.Write(owner.TableHandle);
            writer.Write(owner.Total);
            writer.Write(deadlineUtcTicks);
            foreach (var value in new[] { root, owner.Document, owner.Supplier })
            {
                int size = Utf8.GetByteCount(value);
                writer.Write(checked((ushort)size));
                writer.Write(value.AsSpan());
            }
            writer.Flush();
            int length = checked((int)buffer.Length);
            if (length > MaxFrame - 32) throw Invalid();
            writer.Write(SHA256.HashData(buffer.GetBuffer().AsSpan(0, length)));
            return buffer.ToArray();
        }
        catch (EncoderFallbackException) { throw Invalid(); }
        finally { CryptographicOperations.ZeroMemory(buffer.GetBuffer()); }
    }

    private static void ValidateText(string value, int limit)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit ||
            value.Trim().Equals("(null)", StringComparison.OrdinalIgnoreCase) ||
            value.Any(c => char.IsControl(c) || c is '\uFEFF' or '\u2028' or '\u2029')) throw Invalid();
    }
}

// Both fixed child processes use the same single-use, deadline-bound pipe.
// The frame types and acceptance checks are deliberately separate.
internal abstract class GingerReadFrame(byte[] frame, long deadline)
{
    private readonly long created = Stopwatch.GetTimestamp();
    private readonly TimeSpan lifetime = TimeSpan.FromTicks(deadline - DateTime.UtcNow.Ticks);
    private const int Fresh = 0, Claimed = 1, Sending = 2, Discarded = 3;
    private int state;
    private int delivered;
    protected bool Delivered => Volatile.Read(ref delivered) == 1;
    internal virtual int OutputLimit => 4_000_000;
    protected static InvalidDataException Invalid() => new("Задание для чтения Ginger отклонено.");

    internal TimeSpan Claim(TimeSpan timeout)
    {
        if (Interlocked.CompareExchange(ref state, Claimed, Fresh) != Fresh) throw Invalid();
        try
        {
            if (timeout <= TimeSpan.Zero) throw Invalid();
            var remaining = Remaining();
            return remaining < timeout ? remaining : timeout;
        }
        catch { DiscardClaim(); throw; }
    }

    // Only the owner of the successful claim may discard it. If the writer has
    // started, it owns the bytes until the pipe is closed, including on timeout.
    internal void DiscardClaim()
    {
        if (Interlocked.CompareExchange(ref state, Discarded, Claimed) == Claimed)
            CryptographicOperations.ZeroMemory(frame);
    }

    internal TimeSpan Remaining()
    {
        long ticks = Math.Min(deadline - DateTime.UtcNow.Ticks, (lifetime - Stopwatch.GetElapsedTime(created)).Ticks);
        if (ticks <= 0) throw new TimeoutException("Время чтения Ginger истекло.");
        return TimeSpan.FromTicks(ticks);
    }

    // Windows anonymous pipes can block a synchronous writer. Never run this
    // on the UI thread, and never rely on closing the pipe to enforce a timeout.
    internal Task SendAsync(StreamWriter input, CancellationToken token) =>
        Task.Factory.StartNew(() =>
        {
            if (Interlocked.CompareExchange(ref state, Sending, Claimed) != Claimed) throw Invalid();
            try
            {
                using (input)
                {
                    token.ThrowIfCancellationRequested();
                    Remaining();
                    input.BaseStream.Write(frame);
                } // EOF is mandatory, including for a short request.
                Volatile.Write(ref delivered, 1);
            }
            catch (IOException) { throw Invalid(); }
            finally
            {
                CryptographicOperations.ZeroMemory(frame);
                Volatile.Write(ref state, Discarded);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
}
