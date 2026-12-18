# Windows PowerShell 5.1. Only the fixed document provider is compiled here.
# The parent locks both files against replacement and checks the embedded bytes.
try {
    Set-StrictMode -Version Latest
    $ErrorActionPreference='Stop'
    $WarningPreference='Stop'
    $ProgressPreference='SilentlyContinue'
    if ($args.Count -ne 0 -or $PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1 -or
        ![Console]::IsInputRedirected -or ![Console]::IsOutputRedirected -or ![Console]::IsErrorRedirected) {
        throw 'Invalid invocation'
    }
    $wire=@'
using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Security.Cryptography;

public sealed class GingerDocumentQuery
{
    public readonly int ProcessId;
    public readonly long Started, Main, Table;
    public readonly bool Is32Bit;
    private readonly long deadline;
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private readonly TimeSpan limit;
    private readonly Process parent;

    private GingerDocumentQuery(BinaryReader input)
    {
        if (Encoding.ASCII.GetString(input.ReadBytes(8)) != "UNIXGD01" ||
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
            deadline - now > TimeSpan.FromSeconds(15).Ticks) throw new InvalidDataException();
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

    public static void Run()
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
            GingerDocumentQuery query;
            using (var frame = new BinaryReader(new MemoryStream(body, false)))
                query = new GingerDocumentQuery(frame);
            var watchdog = new Thread(query.Watch) { IsBackground = true };
            watchdog.Start();
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer))
            {
                writer.Write(Encoding.ASCII.GetBytes("UNIXGD02"));
                writer.Write(binding);
                var reply = new GingerDocumentReply(writer);
                query.Check();
                GingerDocumentSource.Read(query, reply);
                query.Check();
                reply.Verify();
                writer.Flush();
                writer.Write(sha.ComputeHash(buffer.ToArray()));
                writer.Flush();
                byte[] result = Encoding.ASCII.GetBytes(Convert.ToBase64String(buffer.ToArray()));
                if (result.Length > 12288) throw new InvalidDataException();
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

public sealed class GingerDocumentReply
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    private readonly BinaryWriter output;
    private int count;
    private bool complete;
    internal GingerDocumentReply(BinaryWriter writer) { output = writer; }

    private void Text(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512) throw new InvalidDataException();
        byte[] bytes = Utf8.GetBytes(value);
        output.Write(checked((ushort)bytes.Length));
        output.Write(bytes);
    }

    private void Site(long handle, long main, int pid, bool visible, bool child)
    {
        output.Write(handle); output.Write(main); output.Write(pid);
        output.Write(visible); output.Write(child);
    }

    public void Field(long handle, long main, int pid, bool visible, bool child,
        long afterHandle, long afterMain, int afterPid, bool afterVisible, bool afterChild,
        int role, string label, string value)
    {
        if (complete || ++count > 2) throw new InvalidDataException();
        Site(handle, main, pid, visible, child);
        Site(afterHandle, afterMain, afterPid, afterVisible, afterChild);
        output.Write(role);
        Text(label);
        Text(value);
    }

    public void Complete(int windows)
    {
        if (complete || count != 2 || windows < 2 || windows > 600) throw new InvalidDataException();
        complete = true;
        output.Write(windows);
        output.Write(true);
    }

    internal void Verify() { if (!complete || count != 2) throw new InvalidDataException(); }
}
'@
    $utf8=[Text.UTF8Encoding]::new($false,$true)
    $source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-document-source.cs'),$utf8)
    Add-Type -AssemblyName Accessibility
    $framework=[Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    Add-Type -ReferencedAssemblies @((Join-Path $framework 'System.dll'),(Join-Path $framework 'System.Core.dll'),
        [Accessibility.IAccessible].Assembly.Location) -TypeDefinition ($wire+[Environment]::NewLine+$source)
    [GingerDocumentQuery]::Run()
    exit 0
} catch {
    try {
        $message=[Text.Encoding]::ASCII.GetBytes('Ginger document read failed')
        $failure=[Console]::OpenStandardError()
        $failure.Write($message,0,$message.Length)
        $failure.Flush()
    } catch {}
    exit 1
}
