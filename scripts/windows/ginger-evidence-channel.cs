using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Security.Cryptography;

public sealed class GingerObservationQuery
{
    public readonly int ProcessId;
    public readonly long Started, Main, Table;
    public readonly bool Is32Bit;
    private readonly long deadline;
    public long DeadlineUtcTicks { get { return deadline; } }
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private readonly TimeSpan limit;
    private readonly Process parent;

    private GingerObservationQuery(BinaryReader input, string magic, int seconds)
    {
        if (Encoding.ASCII.GetString(input.ReadBytes(8)) != magic ||
            new Guid(input.ReadBytes(16)) == Guid.Empty) throw new InvalidDataException();
        ProcessId = input.ReadInt32();
        Started = input.ReadInt64();
        Main = input.ReadInt64();
        Table = input.ReadInt64();
        byte bits = input.ReadByte();
        Is32Bit = bits == 1;
        deadline = input.ReadInt64();
        int caller = input.ReadInt32();
        long creation = input.ReadInt64();
        long now = DateTime.UtcNow.Ticks;
        if (ProcessId <= 0 || Started <= 0 || Started > now || Main <= 0 || Table <= 0 || Main == Table ||
            bits > 1 || Is32Bit != (IntPtr.Size == 4) || (Is32Bit && (Main > int.MaxValue || Table > int.MaxValue)) ||
            caller <= 0 || creation <= 0 || creation > now || deadline <= now ||
            deadline - now > TimeSpan.FromSeconds(seconds).Ticks) throw new InvalidDataException();
        limit = TimeSpan.FromTicks(deadline - now);
        parent = Process.GetProcessById(caller);
        // Keep the handle open so a recycled PID cannot keep this reader alive.
        if (parent.Handle == IntPtr.Zero || parent.StartTime.ToUniversalTime().Ticks != creation)
            throw new InvalidDataException();
        Check();
    }

    public void Check()
    {
        if (elapsed.Elapsed >= limit || DateTime.UtcNow.Ticks >= deadline || parent.HasExited)
            throw new InvalidDataException();
    }

    private void Watch()
    {
        // The parent normally cancels and reaps this worker. Also stop if the
        // parent itself disappears while an accessibility call is blocked.
        try
        {
            while (true) { Check(); Thread.Sleep(100); }
        }
        catch { Environment.Exit(1); }
    }

    internal static void Run(string magic, string response, int seconds, int maximum,
        Action<GingerObservationQuery, BinaryWriter> observe)
    {
        using (var input = new BinaryReader(Console.OpenStandardInput()))
        using (var sha = SHA256.Create())
        {
            byte[] body = input.ReadBytes(73);
            byte[] binding = input.ReadBytes(32);
            if (body.Length != 73 || binding.Length != 32 || input.BaseStream.ReadByte() != -1)
                throw new InvalidDataException();
            byte[] digest = sha.ComputeHash(body);
            for (int i = 0; i < digest.Length; ++i)
                if (digest[i] != binding[i]) throw new InvalidDataException();
            GingerObservationQuery query;
            using (var frame = new BinaryReader(new MemoryStream(body, false)))
                query = new GingerObservationQuery(frame, magic, seconds);
            var watchdog = new Thread(query.Watch) { IsBackground = true };
            watchdog.Start();
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer))
            {
                writer.Write(Encoding.ASCII.GetBytes(response));
                writer.Write(binding);
                query.Check();
                observe(query, writer);
                query.Check();
                writer.Flush();
                writer.Write(sha.ComputeHash(buffer.ToArray()));
                writer.Flush();
                byte[] result = Encoding.ASCII.GetBytes(Convert.ToBase64String(buffer.ToArray()));
                if (result.Length > maximum) throw new InvalidDataException();
                query.Check();
                using (var output = Console.OpenStandardOutput())
                {
                    output.Write(result, 0, result.Length);
                    output.Flush();
                }
            }
        }
    }
}

public sealed class GingerGridSite
{
    public readonly long Handle, Main;
    public readonly int ProcessId;
    public readonly bool Visible, Child;
    public GingerGridSite(long handle, long main, int processId, bool visible, bool child)
    {
        Handle = handle; Main = main; ProcessId = processId;
        Visible = visible; Child = child;
    }
}

public sealed class GingerGridSample
{
    public int Index, ProcessId, MainPid, TablePid;
    public long Started, VirtualBytes, Main, Table, Foreground, Popup;
    public bool Running, Is32Bit, MainVisible, MainEnabled, Minimized, Child, TableVisible, TableEnabled;
    public string ImageName, TableClass;

    internal static void WriteText(BinaryWriter writer, string value)
    {
        if (value == null || value.Length > 512) throw new InvalidDataException();
        byte[] raw = new UTF8Encoding(false, true).GetBytes(value);
        writer.Write(checked((ushort)raw.Length));
        writer.Write(raw);
    }

    // Both independent readers use the same PID, creation time and grid fields.
    internal void WriteTo(BinaryWriter writer)
    {
        writer.Write(Index); writer.Write(ProcessId); writer.Write(Started);
        WriteText(writer, ImageName); writer.Write(Running); writer.Write(Is32Bit); writer.Write(VirtualBytes);
        writer.Write(Main); writer.Write(Table); writer.Write(MainPid); writer.Write(TablePid);
        writer.Write(Foreground); writer.Write(Popup); writer.Write(MainVisible); writer.Write(MainEnabled);
        writer.Write(Minimized); writer.Write(Child); writer.Write(TableVisible); writer.Write(TableEnabled);
        WriteText(writer, TableClass);
    }
}
