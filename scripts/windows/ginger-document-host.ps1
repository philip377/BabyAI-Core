# Windows PowerShell 5.1. Only the fixed observation provider is compiled here.
# The parent locks the four files against replacement and checks the embedded bytes.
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

    public static void Run()
    {
        GingerObservationQuery.Run("UNIXGD01", "UNIXGD02", 15, 12288, delegate(GingerObservationQuery query, BinaryWriter writer) {
            var reply = new GingerDocumentReply(writer);
            GingerDocumentSource.Read(query, reply);
            if (!reply.complete || reply.count != 2) throw new InvalidDataException();
        });
    }
}
'@
    $utf8=[Text.UTF8Encoding]::new($false,$true)
    $channel=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-evidence-channel.cs'),$utf8)
    $platform=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-evidence-windows.cs'),$utf8)
    $source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-document-source.cs'),$utf8)
    Add-Type -AssemblyName Accessibility
    $framework=[Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    Add-Type -ReferencedAssemblies @((Join-Path $framework 'System.dll'),(Join-Path $framework 'System.Core.dll'),
        [Accessibility.IAccessible].Assembly.Location) -TypeDefinition (@($channel,$wire,$platform,$source) -join [Environment]::NewLine)
    [GingerDocumentReply]::Run()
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
