using System.Security.Cryptography;
using System.Text;
using BabyAI.Desktop;

internal static class BaselineDocumentWireTests
{
    private static readonly GingerObservedTarget Target = new(5, 123, 42, 43, false);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    private static async Task<(GingerDocumentRequest Request, byte[] Binding)> Send(CancellationToken revoke)
    {
        var budget = new GingerProbeBudget(Limit, default);
        if (!budget.Bind(new GingerReadLifetime(revoke, DateTimeOffset.UtcNow.Add(Limit), Target)))
            throw new Exception("Test grant rejected");
        budget.OpenView();
        var probe = new GingerProbe(budget);
        var request = GingerDocumentRequest.Create(probe, Target, Limit);
        try { GingerDocumentRequest.Create(probe, Target, Limit); throw new Exception("Challenge reused"); }
        catch (InvalidDataException) { }
        using var buffer = new MemoryStream();
        request.Claim(Limit);
        await request.SendAsync(new StreamWriter(buffer, new UTF8Encoding(false, true)), default);
        var bytes = buffer.ToArray();
        if (bytes.Length != 105 || !bytes.AsSpan(0, 8).SequenceEqual("UNIXGD01"u8) ||
            new Guid(bytes.AsSpan(8, 16)) == Guid.Empty || BitConverter.ToInt32(bytes, 24) != Target.ProcessId ||
            BitConverter.ToInt64(bytes, 28) != Target.Started || BitConverter.ToInt64(bytes, 36) != Target.Main ||
            BitConverter.ToInt64(bytes, 44) != Target.Table || bytes[52] != 0 ||
            BitConverter.ToInt32(bytes, 61) != Environment.ProcessId ||
            !bytes.AsSpan(73).SequenceEqual(SHA256.HashData(bytes.AsSpan(0, 73))))
            throw new Exception("Unexpected document input layout");
        return (request, bytes[73..]);
    }

    private static byte[] Packet(byte[] binding, string fault)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        writer.Write(fault == "type" ? "UNIXGB01"u8 : "UNIXGD02"u8);
        writer.Write(binding);
        void Text(string text)
        {
            byte[] raw = Encoding.UTF8.GetBytes(text);
            writer.Write(checked((ushort)raw.Length));
            writer.Write(raw);
        }
        void Field(long handle, string label, string value)
        {
            foreach (bool after in new[] { false, true })
            {
                writer.Write(after && fault == "moved" ? handle + 1 : handle);
                writer.Write(Target.Main);
                writer.Write(Target.ProcessId);
                writer.Write((byte)(fault == "bool" ? 2 : 1));
                writer.Write(true);
            }
            writer.Write(fault == "role" ? 24 : 42);
            Text(label);
            if (fault == "bad-text") { writer.Write((ushort)1); writer.Write((byte)255); }
            else Text(value);
        }
        Field(51, "Номер", "500");
        Field(fault == "same" ? 51 : 52, fault == "duplicate" ? "Номер" : "Поставщик",
            fault == "empty" ? "(null)" : "Тест 🌸");
        writer.Write(fault == "windows" ? 601 : 8);
        writer.Write(fault != "incomplete");
        if (fault == "extra") writer.Write(0);
        writer.Flush();
        writer.Write(SHA256.HashData(buffer.ToArray()));
        writer.Flush();
        var data = buffer.ToArray();
        if (fault == "checksum") data[^1] ^= 1;
        string encoded = Convert.ToBase64String(data);
        return Encoding.ASCII.GetBytes(fault switch
        {
            "prefix" => "    " + encoded, "truncated" => encoded[..^4],
            "overflow" => new string('A', 12_292), _ => encoded
        });
    }

    internal static async Task Run()
    {
        using var revoke = new CancellationTokenSource();
        var first = await Send(revoke.Token);
        var good = Packet(first.Binding, "ok");
        if (first.Request.Take(good) is null || first.Request.Take(good) is not null)
            throw new Exception("Expected exactly one successful document read");
        foreach (string fault in new[] { "replay", "type", "moved", "bool", "role", "bad-text", "duplicate",
            "same", "empty", "windows", "incomplete", "extra", "checksum", "prefix", "truncated", "overflow" })
        {
            var next = await Send(revoke.Token);
            if (next.Binding.SequenceEqual(first.Binding) ||
                next.Request.Take(fault == "replay" ? good : Packet(next.Binding, fault)) is not null ||
                next.Request.Take(Packet(next.Binding, "ok")) is not null)
                throw new Exception("Accepted a bad response or retry: " + fault);
        }
        Console.WriteLine("PASS: fixed document challenge and 16 rejected response variants, no retries");
    }
}
