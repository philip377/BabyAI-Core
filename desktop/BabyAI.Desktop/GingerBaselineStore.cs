using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BabyAI.Desktop;

// Started is the process creation time in UTC ticks, not the time the scan began.
internal sealed record GingerBaselineOwner(int ProcessId, long Started, long MainHandle, long TableHandle,
    string Document, string Supplier, int Total);

// One attempt in a new, empty, local session root. The controller owns the session lock.
// Its inspection must return null on loss of focus, tab, lock, capacity or permission.
// Nothing on disk is sufficient to recreate a trusted in-process receipt or authorize input.
internal sealed class GingerBaselineStore
{
    private const int TableLimit = 16_000_000, SmallLimit = 64 * 1024;
    private const string Bounds = "bounds.local.json";
    private static readonly JsonSerializerOptions Strict = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8
    };

    private sealed record Observation(long TableHandle, int ObservedRowPosition, string DocumentNumber,
        string Supplier, string Title, string PriceText, string LinkedProductText, bool IdentityVerified, bool CanMatch);
    private sealed record Row(Observation Observation, bool Selected);
    private sealed record Snapshot(Row[] Rows, Observation Source, bool CanMatch, bool CanWrite);
    private sealed record Packet(string sessionId, int processId, long started, long mainHandle, Snapshot snapshot);
    private sealed record Receipt(byte[] BoundsHash, byte[] BeforeHash, byte[] BaselineHash);

    private readonly string root, directory;
    private readonly Guid session = Guid.NewGuid();
    private readonly GingerBaselineOwner owner;
    private readonly Func<GingerBaselineOwner?> inspect;
    private int attempted;
    private volatile bool hasDirectory;
    private readonly object readLock = new();
    private Receipt? published;

    internal GingerBaselineStore(string root, GingerBaselineOwner expected, Func<GingerBaselineOwner?> inspect)
    {
        if (!Path.IsPathFullyQualified(root) || new Uri(Path.GetFullPath(root)).IsUnc ||
            new DriveInfo(Path.GetPathRoot(root)!).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram) ||
            expected.ProcessId <= 0 || expected.Started <= 0 || expected.Started > DateTime.MaxValue.Ticks ||
            expected.MainHandle <= 0 || expected.TableHandle <= 0 || expected.Total is < 1 or > 500 ||
            !Text(expected.Document) || !Text(expected.Supplier)) throw Invalid();
        this.root = Path.GetFullPath(root);
        directory = Path.Combine(this.root, session.ToString("N"));
        this.inspect = inspect;
        owner = expected;
    }

    private static bool Text(string value) =>
        !string.IsNullOrWhiteSpace(value) && value != "(null)" && value.Length <= 512;

    private static InvalidDataException Invalid() =>
        new("Начальный снимок Ginger не подтверждён. Продолжение запрещено.");

    private static void CheckDirectory(string path)
    {
        for (DirectoryInfo? dir = new(path); dir != null; dir = dir.Parent)
            if ((dir.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw Invalid();
    }

    // The parent can still see a stop while the child is blocked inside a native call.
    // This guard only checks local files. It never polls the UI for a second snapshot.
    internal void CheckReadingAllowed()
    {
        CheckDirectory(hasDirectory ? directory : root);
        RequireMissing(Path.Combine(root, "STOP"));
    }

    private void CheckSession()
    {
        CheckReadingAllowed();
        if (inspect() != owner) throw Invalid();
        // An external stop may arrive while the controller inspects the window.
        RequireMissing(Path.Combine(root, "STOP"));
        CheckDirectory(hasDirectory ? directory : root);
    }

    private static void RequireMissing(string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        throw Invalid();
    }

    private Snapshot Validate(byte[] packet)
    {
        if (packet is not { Length: > 0 and <= TableLimit }) throw Invalid();
        Packet data;
        try { data = JsonSerializer.Deserialize<Packet>(packet, Strict) ?? throw Invalid(); }
        catch (JsonException) { throw Invalid(); }
        var snapshot = data.snapshot;
        if (data.sessionId != session.ToString("N") || data.processId != owner.ProcessId ||
            data.started != owner.Started || data.mainHandle != owner.MainHandle ||
            snapshot.CanWrite || snapshot.CanMatch || snapshot.Rows.Length != owner.Total) throw Invalid();
        int selected = 0;
        for (int i = 0; i < snapshot.Rows.Length; i++)
        {
            var row = snapshot.Rows[i] ?? throw Invalid();
            var value = row.Observation;
            if (value.IdentityVerified || value.CanMatch || value.ObservedRowPosition != i + 1 ||
                value.TableHandle != owner.TableHandle || value.DocumentNumber != owner.Document ||
                value.Supplier != owner.Supplier || !Text(value.Title) || !Text(value.PriceText) ||
                !Text(value.LinkedProductText)) throw Invalid();
            if (row.Selected && (++selected != 1 || value != snapshot.Source)) throw Invalid();
        }
        if (selected != 1) throw Invalid();
        return snapshot;
    }

    internal async Task PublishAsync(Func<Guid, Task<byte[]>> readSnapshot, Action checkBudget)
    {
        if (Interlocked.Exchange(ref attempted, 1) != 0) throw Invalid();
        // Do not expose a receipt until all writer handles have closed successfully.
        var receipt = await PublishOnceAsync(readSnapshot, checkBudget).ConfigureAwait(false);
        checkBudget();
        lock (readLock) published = receipt;
    }

    private async Task<Receipt> PublishOnceAsync(Func<Guid, Task<byte[]>> readSnapshot, Action checkBudget)
    {
        checkBudget();
        // Never start even the first independent probe for a spent directory.
        // Repeat the emptiness check after probing to catch a concurrent owner.
        CheckReadingAllowed();
        if (Directory.EnumerateFileSystemEntries(root).Any()) throw Invalid();
        CheckSession();
        if (Directory.EnumerateFileSystemEntries(root).Any()) throw Invalid();
        var pending = Path.Combine(root, "bounds.pending");
        var target = Path.Combine(root, Bounds);
        checkBudget();
        // Reserve before asking for any data. On failure keep the attempt, never retry it.
        using var reservation = new FileStream(pending, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        RequireMissing(target);
        RequireMissing(directory);
        Directory.CreateDirectory(directory);
        hasDirectory = true;
        CheckSession();
        // The reservation remains exclusive across the entire child lifetime.
        // Do not detach a cancelled child or make an interrupted attempt reusable.
        var packet = await readSnapshot(session).ConfigureAwait(false);
        checkBudget();
        var snapshot = Validate(packet);
        CheckSession();
        var before = Encode(new { process_id = owner.ProcessId, rows = snapshot.Rows }, TableLimit);
        var baseline = Encode(new { process_id = owner.ProcessId, directory, source = snapshot.Source,
            row_count = owner.Total }, SmallLimit);
        var beforeHash = SHA256.HashData(before);
        var baselineHash = SHA256.HashData(baseline);
        var bounds = Encode(new
        {
            processId = owner.ProcessId, tableHandle = owner.TableHandle, folder = session.ToString("N"),
            total = owner.Total, initialPosition = snapshot.Source.ObservedRowPosition,
            started = owner.Started, mainHandle = owner.MainHandle, document = owner.Document, supplier = owner.Supplier,
            beforeSha256 = Convert.ToHexString(beforeHash), baselineSha256 = Convert.ToHexString(baselineHash)
        }, SmallLimit);
        var receipt = new Receipt(SHA256.HashData(bounds), beforeHash, baselineHash);

        // Hold both data files against writes and deletion through publication on Windows.
        checkBudget();
        using var table = CreateData("before.json", before);
        checkBudget();
        using var source = CreateData("baseline.json", baseline);
        checkBudget();
        Write(reservation, bounds);
        Verify(table, TableLimit, receipt.BeforeHash);
        Verify(source, SmallLimit, receipt.BaselineHash);
        Verify(reservation, SmallLimit, receipt.BoundsHash);
        CheckSession();
        reservation.Dispose();
        RequireMissing(Path.Combine(root, "STOP"));
        checkBudget();
        File.Move(pending, target, overwrite: false);
        // A stop racing the rename leaves evidence on disk but no trusted receipt.
        using var marker = OpenData(target);
        Verify(marker, SmallLimit, receipt.BoundsHash);
        CheckSession();
        return receipt;
    }

    internal (JsonElement Before, JsonElement Baseline) ReadVerified()
    {
        lock (readLock)
        {
            var receipt = published ?? throw Invalid();
            try
            {
                CheckSession();
                using var marker = OpenData(Path.Combine(root, Bounds));
                using var table = OpenData(Path.Combine(directory, "before.json"));
                using var source = OpenData(Path.Combine(directory, "baseline.json"));
                Verify(marker, SmallLimit, receipt.BoundsHash);
                var before = JsonElement.Parse(Verify(table, TableLimit, receipt.BeforeHash));
                var baseline = JsonElement.Parse(Verify(source, SmallLimit, receipt.BaselineHash));
                CheckSession();
                return (before, baseline);
            }
            catch
            {
                published = null;
                throw;
            }
        }
    }

    private static byte[] Encode<T>(T value, int limit)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Strict);
        return bytes.Length <= limit ? bytes : throw Invalid();
    }

    private FileStream CreateData(string name, byte[] bytes)
    {
        var file = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        try { Write(file, bytes); return file; }
        catch { file.Dispose(); throw; }
    }

    private static void Write(FileStream file, byte[] bytes)
    {
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }

    private static FileStream OpenData(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw Invalid();
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static byte[] Verify(FileStream file, int limit, byte[] expected)
    {
        if (file.Length <= 0 || file.Length > limit) throw Invalid();
        file.Position = 0;
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(expected)) throw Invalid();
        return bytes;
    }
}
