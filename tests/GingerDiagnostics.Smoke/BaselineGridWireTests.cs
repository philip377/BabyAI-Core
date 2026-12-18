using System.Security.Cryptography;
using System.Text;
using BabyAI.Desktop;

// In-memory transport only. No desktop process, window, or lock is used.
internal static class BaselineGridWireTests
{
    private static readonly GingerObservedTarget Target = new(5, 123, 42, 43, false);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private const int BodyLimit = 512 * 1024;
    private const int EncodedLimit = ((BodyLimit + 72 + 2) / 3) * 4;

    private static GingerProbe Open(CancellationToken revoke)
    {
        var budget = new GingerProbeBudget(Limit, default);
        if (!budget.Bind(new GingerReadLifetime(revoke, DateTimeOffset.UtcNow.Add(Limit), Target)))
            throw new Exception("Test grant rejected");
        budget.OpenView();
        return new(budget);
    }

    private static void Refuse(Action create)
    {
        try { create(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Observation challenge reused");
    }

    private static async Task<(GingerGridRequest Request, GingerProbe Probe, byte[] Binding)> Send(
        CancellationToken revoke)
    {
        var probe = Open(revoke);
        var request = GingerGridRequest.Create(probe, Target);
        Refuse(() => GingerDocumentRequest.Create(probe, Target, Limit));
        Refuse(() => GingerGridRequest.Create(new GingerProbe(probe.Budget), Target));
        if (request.OutputLimit != EncodedLimit) throw new Exception("Unexpected grid frame limit");
        using var buffer = new MemoryStream();
        request.Claim(Limit);
        await request.SendAsync(new StreamWriter(buffer, new UTF8Encoding(false, true)), default);
        var bytes = buffer.ToArray();
        if (bytes.Length != 105 || !bytes.AsSpan(0, 8).SequenceEqual("UNIXGG01"u8) ||
            new Guid(bytes.AsSpan(8, 16)) == Guid.Empty || BitConverter.ToInt32(bytes, 24) != Target.ProcessId ||
            BitConverter.ToInt64(bytes, 28) != Target.Started || BitConverter.ToInt64(bytes, 36) != Target.Main ||
            BitConverter.ToInt64(bytes, 44) != Target.Table || bytes[52] != 0 ||
            !bytes.AsSpan(73).SequenceEqual(SHA256.HashData(bytes.AsSpan(0, 73))))
            throw new Exception("Unexpected grid input layout");
        return (request, probe, bytes[73..]);
    }

    private static byte[] Packet(byte[] binding, string fault = "")
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        void Text(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            w.Write(checked((ushort)bytes.Length));
            w.Write(bytes);
        }
        void Site()
        {
            w.Write(Target.Table); w.Write(Target.Main); w.Write(Target.ProcessId);
            w.Write((byte)(fault == "site-flag" ? 2 : 1)); w.Write(true);
        }
        void Exact(int count)
        {
            w.Write(count); w.Write(count + 1); w.Write(count); w.Write(1);
        }
        void Columns(bool repeated)
        {
            w.Write(fault == "columns" ? int.MaxValue : 3);
            w.Write(25); Text("Название в прайсе");
            w.Write(25); Text("Цена");
            w.Write(25);
            if (fault == "text-size") w.Write(ushort.MaxValue);
            else Text(repeated && fault == "header" ? "Другая" : "Товар");
        }
        void Row(int index, int role)
        {
            w.Write(index); w.Write(28); Exact(3);
            w.Write(index == 1 && fault == "width" ? int.MaxValue : 3);
            w.Write(role); w.Write(role);
            if (index != 1 || fault != "short-row") w.Write(index == 1 && fault == "role" ? 25 : role);
        }

        w.Write(fault == "type" ? "UNIXGD02"u8 : "UNIXGG02"u8);
        w.Write(binding);
        w.Write(6); w.Write((byte)(fault switch { "flag" => 2, "incomplete" => 0, _ => 1 }));
        w.Write(fault == "tables" ? int.MaxValue : 1);
        Site(); Site(); w.Write(24); Exact(3); Columns(false);
        w.Write(Target.Table); Exact(2); w.Write(fault == "changed" ? 3 : 2);
        Columns(true); w.Write(fault == "items" ? int.MaxValue : 2);

        // Checkpoint at slot zero, then a header and one data row.
        w.Write(fault == "checkpoint" ? 1 : 0); w.Write(Target.ProcessId); w.Write(Target.Started);
        Text("Ginger4.exe"); w.Write(true); w.Write(Target.Is32Bit); w.Write(0L);
        w.Write(Target.Main); w.Write(Target.Table); w.Write(Target.ProcessId); w.Write(Target.ProcessId);
        w.Write(Target.Main); w.Write(Target.Main);
        w.Write(true); w.Write(true); w.Write(false); w.Write(true); w.Write(true);
        w.Write((byte)(fault == "window-flag" ? 2 : 1));
        if (fault == "utf8") { w.Write((ushort)1); w.Write((byte)0xff); }
        else Text(fault == "class" ? "Other" : "Grid");
        Row(0, 25); Row(1, 29); Site();
        if (fault == "tail") w.Write((byte)0);
        w.Flush();
        // Recompute the digest even for malformed bodies so the parser itself
        // must reject them. One extra decoded byte still fits the base64 limit.
        if (fault == "cut") buffer.SetLength(buffer.Length - 1);
        if (fault == "body-limit") buffer.SetLength(40 + BodyLimit + 1);
        buffer.Position = buffer.Length;
        w.Write(SHA256.HashData(buffer.ToArray()));
        w.Flush();
        var data = buffer.ToArray();
        if (fault == "checksum") data[^1] ^= 1;
        var encoded = Convert.ToBase64String(data);
        return Encoding.ASCII.GetBytes(fault switch
        {
            "truncated" => encoded[..^4], "overflow" => new string('A', EncodedLimit + 4), _ => encoded
        });
    }

    internal static async Task Run()
    {
        using var revoke = new CancellationTokenSource();
        var documentProbe = Open(revoke.Token);
        var document = GingerDocumentRequest.Create(documentProbe, Target, Limit);
        Refuse(() => GingerGridRequest.Create(documentProbe, Target));
        document.Claim(Limit);
        document.DiscardClaim();
        documentProbe.Budget.CloseView();

        var first = await Send(revoke.Token);
        var good = Packet(first.Binding);
        var evidence = first.Request.Take(good, "Grid");
        if (evidence is null || GingerBaselineView.CountRows(evidence, first.Probe, Target) != 1 ||
            evidence.Tables.Length != 1 || evidence.Tables[0].Columns.Length != 3 ||
            first.Request.Take(good, "Grid") is not null)
            throw new Exception("Expected exactly one accepted grid frame");
        first.Probe.Budget.CloseView();

        foreach (string fault in new[] {
            "replay", "type", "checksum", "truncated", "cut", "tail", "body-limit", "overflow",
            "flag", "incomplete", "site-flag", "window-flag", "class", "utf8", "text-size", "tables",
            "columns", "items", "width", "short-row", "header", "role", "changed", "checkpoint"
        })
        {
            var next = await Send(revoke.Token);
            byte[] packet = fault == "replay" ? good : Packet(next.Binding, fault);
            // A permissive UTF-8 decoder would replace 0xff and accept this class.
            if (next.Binding.SequenceEqual(first.Binding) ||
                next.Request.Take(packet, fault == "utf8" ? "\uFFFD" : "Grid") is not null ||
                next.Request.Take(Packet(next.Binding), "Grid") is not null)
                throw new Exception("Accepted a bad grid frame or retry: " + fault);
            next.Probe.Budget.CloseView();
        }
        Console.WriteLine("PASS: synthetic one-row grid, typed one-use challenges and strict frame rejection");
    }
}
