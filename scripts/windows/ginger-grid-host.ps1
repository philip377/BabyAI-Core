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
public sealed class GingerExact
{
    public readonly int Count, Requested, Obtained, Result;
    public GingerExact(int count, int requested, int obtained, int result)
    {
        Count = count; Requested = requested; Obtained = obtained; Result = result;
    }
}

// The channel holds a private memory buffer until every part is complete.
// Items carry only numeric roles. Only a table heading can contain labels.
public sealed class GingerGridReply : IDisposable
{
    private const int BodyLimit = 512 * 1024;
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    private readonly BinaryWriter output;
    private readonly MemoryStream rows = new MemoryStream();
    private readonly BinaryWriter items;
    private readonly long start;
    private long afterOffset;
    private bool begun, repeated, complete, sampled;
    private int headings, count, advertised;
    private long matchingTable;

    private GingerGridReply(BinaryWriter writer)
    {
        output = writer;
        items = new BinaryWriter(rows);
        start = writer.BaseStream.Position;
        writer.Write(0); writer.Write(false); writer.Write(0);
    }

    public void Dispose() { items.Dispose(); rows.Dispose(); }

    private static void Require(bool ok) { if (!ok) throw new InvalidDataException(); }
    private void Limit()
    {
        Require(output.BaseStream.Position - start + rows.Length <= BodyLimit);
    }

    private static void Text(BinaryWriter w, string value)
    {
        Require(value != null && value.Length <= 512);
        byte[] raw = Utf8.GetBytes(value);
        w.Write(checked((ushort)raw.Length)); w.Write(raw);
    }

    private void Site(GingerGridSite site)
    {
        output.Write(site.Handle); output.Write(site.Main); output.Write(site.ProcessId);
        output.Write(site.Visible); output.Write(site.Child);
    }

    private static void Exact(BinaryWriter w, GingerExact evidence)
    {
        w.Write(evidence.Count); w.Write(evidence.Requested);
        w.Write(evidence.Obtained); w.Write(evidence.Result);
    }

    private void Columns(int[] roles, string[] labels)
    {
        Require(roles.Length >= 1 && roles.Length <= 64 && roles.Length == labels.Length);
        output.Write(roles.Length);
        for (int i = 0; i < roles.Length; i++)
        {
            Require(roles[i] == 25 || (roles[i] == 26 && i == 0 && labels[i] == ""));
            output.Write(roles[i]); Text(output, labels[i]); Limit();
        }
    }

    public void Heading(GingerGridSite before, GingerGridSite after, int role, GingerExact cells,
        int[] roles, string[] labels)
    {
        Require(!begun && ++headings <= 600);
        Require(role == 24 && before.Handle == after.Handle && before.ProcessId == after.ProcessId &&
            before.Main == after.Main && before.Visible && after.Visible && before.Child && after.Child);
        Site(before); Site(after); output.Write(role); Exact(output, cells); Columns(roles, labels);
        // Avoid fetching any data-row objects for a wrong or ambiguous table.
        // The parent independently checks these labels again in CountRows.
        int title = 0, price = 0;
        bool product = false;
        foreach (string raw in labels)
        {
            string label = raw.Replace("&", "").Trim().ToLowerInvariant();
            if (label == "\u043d\u0430\u0437\u0432\u0430\u043d\u0438\u0435 \u0443 \u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a\u0430" || label == "\u043d\u0430\u0437\u0432\u0430\u043d\u0438\u0435 \u0432 \u043f\u0440\u0430\u0439\u0441\u0435")
            {
                Require(title == 0);
                title = label == "\u043d\u0430\u0437\u0432\u0430\u043d\u0438\u0435 \u0443 \u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a\u0430" ? 1 : 2;
            }
            if (label == "\u0446\u0435\u043d\u0430 \u0432 \u043f\u0440\u0430\u0439\u0441\u0435" || label == "\u0446\u0435\u043d\u0430")
            {
                Require(price == 0);
                price = label == "\u0446\u0435\u043d\u0430 \u0432 \u043f\u0440\u0430\u0439\u0441\u0435" ? 1 : 2;
            }
            if (label == "\u0442\u043e\u0432\u0430\u0440") { Require(!product); product = true; }
        }
        if (title > 0 && price > 0 && product)
        {
            Require(title == price && matchingTable == 0 && before.Handle > 0);
            matchingTable = before.Handle;
        }
    }

    public void VerifyTarget(long table) { Require(!begun && table > 0 && matchingTable == table); }

    public void Begin(long table, GingerExact children)
    {
        VerifyTarget(table);
        Require(!begun && headings > 0 && children.Count >= 2 && children.Count <= 503);
        begun = true;
        advertised = children.Count;
        output.Write(table); Exact(output, children);
        afterOffset = output.BaseStream.Position;
        output.Write(0);
    }

    public void RepeatedHeader(int[] roles, string[] labels)
    {
        Require(begun && !complete && !repeated);
        repeated = true;
        Columns(roles, labels);
    }

    public void Checkpoint(GingerGridSample s)
    {
        Require(begun && !complete && !sampled && count < advertised && count % 16 == 0);
        sampled = true;
        items.Write(s.Index); items.Write(s.ProcessId); items.Write(s.Started);
        Text(items, s.ImageName); items.Write(s.Running); items.Write(s.Is32Bit); items.Write(s.VirtualBytes);
        items.Write(s.Main); items.Write(s.Table); items.Write(s.MainPid); items.Write(s.TablePid);
        items.Write(s.Foreground); items.Write(s.Popup); items.Write(s.MainVisible); items.Write(s.MainEnabled);
        items.Write(s.Minimized); items.Write(s.Child); items.Write(s.TableVisible); items.Write(s.TableEnabled);
        Text(items, s.TableClass);
        Limit();
    }

    public void Item(int index, int role, GingerExact cells, int[] roles)
    {
        Require(begun && !complete && count < advertised && sampled == (count % 16 == 0));
        sampled = false;
        count++;
        items.Write(index); items.Write(role);
        if (role == 3) Require(cells == null && roles.Length == 0);
        else
        {
            Require(role == 28 && roles.Length >= 1 && roles.Length <= 64);
            Exact(items, cells);
            items.Write(roles.Length);
            foreach (int value in roles) items.Write(value);
        }
        Limit();
    }

    public void Complete(int countAfter, GingerGridSite after, int windowCount)
    {
        Require(begun && !complete && !sampled && repeated && count == advertised &&
            windowCount >= headings && windowCount <= 600);
        complete = true;
        long end = output.BaseStream.Position;
        output.BaseStream.Position = start;
        output.Write(windowCount); output.Write(true); output.Write(headings);
        output.BaseStream.Position = afterOffset;
        output.Write(countAfter);
        output.BaseStream.Position = end;
        items.Flush();
        output.Write(count); output.Write(rows.GetBuffer(), 0, (int)rows.Length);
        Site(after);
        Require(output.BaseStream.Position - start <= BodyLimit);
    }

    public static void Run()
    {
        GingerObservationQuery.Run("UNIXGG01", "UNIXGG02", 60, 699148, delegate(GingerObservationQuery q, BinaryWriter writer) {
            using (var reply = new GingerGridReply(writer))
            using (var source = new GingerGridSource(q))
            {
                source.Read(reply);
                if (!reply.complete) throw new InvalidDataException();
            }
        });
    }
}
'@
    $utf8=[Text.UTF8Encoding]::new($false,$true)
    $channel=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-evidence-channel.cs'),$utf8)
    $platform=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-evidence-windows.cs'),$utf8)
    $source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-grid-source.cs'),$utf8)
    Add-Type -AssemblyName Accessibility
    $framework=[Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    Add-Type -ReferencedAssemblies @((Join-Path $framework 'System.dll'),(Join-Path $framework 'System.Core.dll'),
        [Accessibility.IAccessible].Assembly.Location) -TypeDefinition (@($channel,$wire,$platform,$source) -join [Environment]::NewLine)
    [GingerGridReply]::Run()
    exit 0
} catch {
    try {
        $message=[Text.Encoding]::ASCII.GetBytes('Ginger grid read failed')
        $failure=[Console]::OpenStandardError()
        $failure.Write($message,0,$message.Length)
        $failure.Flush()
    } catch {}
    exit 1
}
