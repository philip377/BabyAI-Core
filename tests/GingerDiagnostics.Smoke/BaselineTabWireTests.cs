using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using BabyAI.Desktop;

// Only synthetic RGB data travels through the in-memory body decoder.
internal static class BaselineTabWireTests
{
    private const string Caption = "Сопоставление - новые";
    private const string TableClass = "Grid";
    private static readonly GingerObservedTarget Target = new(5, 123, 42, 43, true);

    private static byte[] Body(long started, string fault, int width, int height, int selected)
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        void Text(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            w.Write(checked((ushort)bytes.Length));
            w.Write(bytes);
        }

        void Checkpoint(int index)
        {
            w.Write(index == 1 && fault == "checkpoint" ? 0 : index);
            w.Write(index == 1 && fault == "pid" ? 6 : Target.ProcessId);
            w.Write(index == 2 && fault == "restarted" ? 124L : Target.Started);
            Text("Ginger4.exe");
            w.Write(true);
            w.Write(index == 0 && fault == "architecture" ? false : Target.Is32Bit);
            w.Write(index == 2 && fault == "capacity" ? 1792L * 1024 * 1024 : 32L * 1024 * 1024);
            w.Write(Target.Main); w.Write(Target.Table); w.Write(Target.ProcessId); w.Write(Target.ProcessId);
            w.Write(index == 1 && fault == "focus" ? 7L : Target.Main); w.Write(Target.Main);
            w.Write(true); w.Write(true); w.Write(false); w.Write(true); w.Write(true); w.Write(true);
            Text(index == 2 && fault == "class" ? "Other" : TableClass);
        }

        void Set(int set)
        {
            Checkpoint(set);
            long first = started + 1;
            long last = fault == "transport" ? Stopwatch.GetTimestamp() : started + Stopwatch.Frequency / 20;
            w.Write((set, fault) switch
            {
                (0, "stale") => started - 1, (1, "duplicate") => first,
                (1, "reversed") => started, (1, "future") => long.MaxValue,
                _ => set == 0 ? first : last
            });
            w.Write(fault == "monitors" ? 2 : 1);
            w.Write(fault == "dpi" ? 125 : 100);
            w.Write(0); w.Write(0);
            w.Write(3 * width + (fault == "clipped" ? 23 : 24));
            w.Write(40 + height + (set == 1 && fault == "screen" ? 1 : 0));
            w.Write(set == 1 && fault == "count" ? int.MaxValue : 3);
            for (int i = 0; i < 3; i++)
            {
                // Change both copies for geometry faults so equality alone cannot reject them.
                string problem = i == 1 ? fault : "";
                w.Write(problem switch
                {
                    "table" => Target.Table, "alias" => 100L, "replaced" when set == 1 => 200L,
                    _ => 100L + i
                });
                w.Write(problem == "parent" ? 301L : 300L);
                w.Write(problem == "root" ? 7L : Target.Main);
                w.Write(problem == "owner" ? 7 : Target.ProcessId);
                w.Write(problem == "parent-owner" ? 7 : Target.ProcessId);
                Text(problem == "tab-class" ? "Other" : "WindowsForms10.Window.Fixture");
                w.Write(problem switch
                {
                    "overlap" => 19 + width, "gap" => 25 + width, "overflow" => int.MaxValue,
                    _ => 20 + i * (width + 2)
                });
                w.Write(40);
                w.Write(problem == "width" ? int.MaxValue : width);
                w.Write(problem == "height" ? -1 : height);
                w.Write(problem != "hidden"); w.Write(problem != "parent-hidden");
                w.Write((byte)(problem switch { "flag" => 2, "covered" => 0, _ => 1 }));
                w.Write(problem != "incomplete");
                byte[] rgb = new byte[3 * width * height];
                if (i == selected || problem == "extra-blue")
                    for (int k = fault == "red" ? 0 : 2; k < rgb.Length; k += 3) rgb[k] = 180;
                if (set == 1 && problem == "pixel") rgb[^1] ^= 1;
                w.Write(problem switch
                {
                    "length" => int.MaxValue, "negative" => -1, "short" => rgb.Length - 1, _ => rgb.Length
                });
                w.Write(rgb);
            }
        }

        Set(0);
        const long second = TimeSpan.TicksPerSecond;
        w.Write(fault switch
        {
            "zero" => 0L, "deadline" => second, "transport" => 1L,
            "impossible-elapsed" => second / 2, _ => second / 100
        });
        w.Write(fault == "limit" ? 16 * second : second);
        for (int i = 0; i < 3; i++)
        {
            if (i == 1 && fault == "utf8") { w.Write((ushort)1); w.Write((byte)0xff); }
            else if (i == 1 && fault == "text-size") w.Write(ushort.MaxValue);
            else if (i == 1 && fault == "too-long") Text(new string('x', 257));
            else if (i == 1 && fault == "control") Text("Other\n");
            else if (i == 1 && fault == "double-label") Text(Caption);
            else Text(i == (fault == "moved-label" ? 1 : selected) && fault != "no-label" ? Caption : "Other");
        }
        Set(1);
        Checkpoint(2);
        if (fault == "tail") w.Write((byte)0);
        w.Flush();
        if (fault == "cut") buffer.SetLength(buffer.Length - 1);
        if (fault == "cut-rgb") buffer.SetLength(buffer.Length / 4);
        return buffer.ToArray();
    }

    private static void Check(string fault, int width = 150, int height = 16, int selected = 0)
    {
        var budget = new GingerProbeBudget(TimeSpan.FromSeconds(30), default);
        if (!budget.Bind(new GingerReadLifetime(default, DateTimeOffset.UtcNow.AddSeconds(30), Target)))
            throw new Exception("Test grant rejected");
        budget.OpenView();
        try
        {
            var probe = new GingerProbe(budget);
            long started = Stopwatch.GetTimestamp() - Stopwatch.Frequency / 10;
            var body = Body(started, fault, width, height, selected);
            using var reader = new BinaryReader(new MemoryStream(body, writable: false));
            var result = GingerTabsPacket.Read(reader, probe, Target, TableClass, started);
            if (fault.Length != 0)
            {
                if (result is not null) throw new Exception("Malformed tab body accepted: " + fault);
                return;
            }
            if (result is null || !new GingerBaselineTabs().Verify(result, probe, Target) ||
                result.Before.Frames[selected].Lines is not [Caption] ||
                result.After.Frames[selected].Rgb.Length != width * height * 3 ||
                reader.BaseStream.Position != body.Length)
                throw new Exception("Valid synthetic tab body lost data");
        }
        finally { budget.CloseView(); }
    }

    // Serialize the actual single-use request, then try a separately signed
    // reply with a bad type, an old binding or a broken digest. Each rejection
    // consumes the request, just like a successful read.
    private static async Task Transport()
    {
        byte[]? previous = null;
        foreach (string fault in new[] { "", "wrong-type", "old-binding", "checksum", "oversize", "tail" })
        {
            var budget = new GingerProbeBudget(TimeSpan.FromSeconds(30), default);
            if (!budget.Bind(new GingerReadLifetime(default, DateTimeOffset.UtcNow.AddSeconds(30), Target)))
                throw new Exception("Test grant rejected");
            budget.OpenView();
            try
            {
                var probe = new GingerProbe(budget);
                var request = GingerTabsRequest.Create(probe, Target);
                try
                {
                    GingerGridRequest.Create(probe, Target);
                    throw new Exception("Tab challenge reused by grid");
                }
                catch (InvalidDataException) { }
                using var buffer = new MemoryStream();
                request.Claim(TimeSpan.FromSeconds(30));
                await request.SendAsync(new StreamWriter(buffer, new UTF8Encoding(false, true)), default);
                var bytes = buffer.ToArray();
                if (bytes.Length != 105 || !bytes.AsSpan(0, 8).SequenceEqual("UNIXGT01"u8) ||
                    !bytes.AsSpan(73).SequenceEqual(SHA256.HashData(bytes.AsSpan(0, 73))) ||
                    previous is not null && bytes.AsSpan(73).SequenceEqual(previous))
                    throw new Exception("Unexpected tab challenge");
                var body = Body(Stopwatch.GetTimestamp(), "transport", 150, 16, 1);
                byte[] Packet(string error)
                {
                    if (error == "oversize") return new byte[request.OutputLimit + 4];
                    using var data = new MemoryStream();
                    data.Write(error == "wrong-type" ? "UNIXGG02"u8 : "UNIXGT02"u8);
                    data.Write(error == "old-binding" ? previous! : bytes.AsSpan(73));
                    data.Write(body);
                    if (error == "tail") data.WriteByte(0);
                    var digest = SHA256.HashData(data.ToArray());
                    if (error == "checksum") digest[0] ^= 1;
                    data.Write(digest);
                    return Encoding.ASCII.GetBytes(Convert.ToBase64String(data.ToArray()));
                }
                if ((request.Take(Packet(fault), TableClass) is not null) != (fault == "") ||
                    request.Take(Packet(""), TableClass) is not null)
                    throw new Exception("Tab frame accepted incorrectly or twice: " + fault);
                previous = bytes[73..];
            }
            finally { budget.CloseView(); }
        }
        Console.WriteLine("PASS: typed tab request, binding, replay, checksum and size limit");
    }

    internal static async Task Run()
    {
        Check("");
        Check("", 4096, 40, 2);
        string[] faults = [
            "checkpoint", "pid", "restarted", "architecture", "capacity", "focus", "class",
            "stale", "duplicate", "reversed", "future", "monitors", "dpi", "clipped", "screen", "count",
            "table", "alias", "replaced", "parent", "root", "owner", "parent-owner", "tab-class",
            "overlap", "gap", "overflow", "width", "height", "hidden", "parent-hidden", "flag",
            "covered", "incomplete", "extra-blue", "red", "pixel", "length", "negative", "short",
            "zero", "deadline", "limit", "impossible-elapsed", "utf8", "text-size", "too-long", "control",
            "double-label", "moved-label", "no-label", "tail", "cut", "cut-rgb"
        ];
        foreach (var fault in faults) Check(fault);
        Console.WriteLine($"PASS: synthetic RGB tabs through 4096x40, {faults.Length} rejected tab bodies");
        await Transport();
    }
}
