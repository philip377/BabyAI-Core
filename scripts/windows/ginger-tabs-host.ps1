# Windows PowerShell 5.1. Only the fixed observation provider is compiled here.
# The parent locks the six files against replacement and checks the embedded bytes.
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
// The response stays in the private channel buffer until both independent
// triples, all labels and the last process sample have been verified.
public sealed class GingerTabsReply
{
    private readonly GingerObservationQuery query;
    private readonly BinaryWriter output;
    private readonly Func<System.Drawing.Bitmap,byte[]> convert;
    private readonly Func<byte[],int,int,bool,object[]> identify;
    private readonly byte[][] first = new byte[3][];
    private readonly int[] widths = new int[3], heights = new int[3];
    private int sets, frames;
    private bool recognized, complete;
    private long serial;

    private GingerTabsReply(GingerObservationQuery q, BinaryWriter writer, object[] readers)
    {
        query = q;
        output = writer;
        Require(readers != null && readers.Length == 2);
        convert = (Func<System.Drawing.Bitmap,byte[]>)readers[0];
        identify = (Func<byte[],int,int,bool,object[]>)readers[1];
    }

    private static void Require(bool ok) { if (!ok) throw new InvalidDataException(); }

    public void Begin(GingerGridSample sample, int displays, int scalePercent,
        int left, int top, int width, int height)
    {
        query.Check();
        Require(sample.Index == sets && sets < 2 && frames == 3 * sets && (sets == 0 || recognized));
        Require(displays == 1 && scalePercent == 100 && width >= 2 && height >= 2);
        long now = Stopwatch.GetTimestamp();
        Require(now > serial);
        serial = now;
        sample.WriteTo(output);
        output.Write(serial); output.Write(displays); output.Write(scalePercent);
        output.Write(left); output.Write(top); output.Write(width); output.Write(height);
        output.Write(3);
        sets++;
    }

    public void Frame(long handle, long parent, long root, int processId, int parentProcessId,
        string className, int x, int y, int width, int height, bool visible, bool parentVisible,
        bool uncovered, bool completeSource, System.Drawing.Bitmap bitmap)
    {
        query.Check();
        Require(frames < 3 * sets && visible && parentVisible && uncovered && completeSource);
        Require(processId == query.ProcessId && parentProcessId == processId && root == query.Main);
        Require(width >= 150 && width <= 4096 && height >= 16 && height <= 40 &&
            bitmap.Width == width && bitmap.Height == height);
        byte[] rgb = convert(bitmap);
        query.Check();
        Require(rgb.Length == 3 * width * height);
        if (sets == 1)
        {
            first[frames] = rgb;
            widths[frames] = width; heights[frames] = height;
        }
        else
        {
            int index = frames - 3;
            Require(widths[index] == width && heights[index] == height &&
                !Object.ReferenceEquals(first[index], rgb));
            for (int i = 0; i < rgb.Length; i++) Require(first[index][i] == rgb[i]);
        }
        output.Write(handle); output.Write(parent); output.Write(root);
        output.Write(processId); output.Write(parentProcessId); GingerGridSample.WriteText(output, className);
        output.Write(x); output.Write(y); output.Write(width); output.Write(height);
        output.Write(visible); output.Write(parentVisible); output.Write(uncovered); output.Write(completeSource);
        output.Write(rgb.Length); output.Write(rgb);
        frames++;
    }

    // Select contrast using the observed pixels only. The parent derives
    // selection independently from the original, unmodified RGB bytes.
    private static bool Blue(byte[] rgb, int width, int height)
    {
        int count = 0, total = 0;
        for (int y = 2; y < height - 2; y += 2)
        for (int x = 4; x < width - 4; x += 5)
        {
            int k = 3 * (y * width + x);
            if (rgb[k+2] > rgb[k]+30 && rgb[k+2] > rgb[k+1]+15) count++;
            total++;
        }
        return count * 2 >= total;
    }

    public void Recognize(Action check)
    {
        query.Check();
        Require(!recognized && sets == 1 && frames == 3);
        long limit = Math.Min(15L * TimeSpan.TicksPerSecond, query.DeadlineUtcTicks - DateTime.UtcNow.Ticks);
        Require(limit > 0);
        var timer = Stopwatch.StartNew();
        var labels = new string[3];
        for (int i = 0; i < 3; i++)
        {
            check();
            query.Check();
            Require(timer.Elapsed.Ticks < limit);
            object[] result = identify((byte[])first[i].Clone(), widths[i], heights[i],
                Blue(first[i], widths[i], heights[i]));
            query.Check();
            check();
            Require(result != null && result.Length == 1 && result[0] is string);
            labels[i] = (string)result[0];
            Require(!String.IsNullOrWhiteSpace(labels[i]) && labels[i].Length <= 256);
        }
        long elapsed = timer.Elapsed.Ticks;
        Require(elapsed > 0 && elapsed < limit);
        output.Write(elapsed); output.Write(limit);
        foreach (string value in labels) GingerGridSample.WriteText(output, value);
        recognized = true;
    }

    public void Finish(GingerGridSample sample)
    {
        query.Check();
        Require(!complete && recognized && sets == 2 && frames == 6 && sample.Index == 2);
        sample.WriteTo(output);
        complete = true;
    }

    public static void Run(Func<long, object[]> factory)
    {
        GingerObservationQuery.Run("UNIXGT01", "UNIXGT02", 30, 4000000,
            delegate(GingerObservationQuery q, BinaryWriter writer) {
                var reply = new GingerTabsReply(q, writer, factory(q.DeadlineUtcTicks));
                q.Check();
                using (var source = new GingerTabsSource(q)) source.Read(reply);
                Require(reply.complete);
            });
    }
}
'@
    $utf8=[Text.UTF8Encoding]::new($false,$true)
    $channel=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-evidence-channel.cs'),$utf8)
    $platform=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-evidence-windows.cs'),$utf8)
    $source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-tabs-source.cs'),$utf8)
    . (Join-Path $PSScriptRoot 'ginger-tab-imaging.ps1')
    . (Join-Path $PSScriptRoot 'ginger-tab-ocr.ps1')
    Add-Type -AssemblyName Accessibility
    $framework=[Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    Add-Type -ReferencedAssemblies @((Join-Path $framework 'System.dll'),(Join-Path $framework 'System.Core.dll'),
        [Drawing.Bitmap].Assembly.Location,[Accessibility.IAccessible].Assembly.Location) -TypeDefinition (@($channel,$wire,$platform,$source) -join [Environment]::NewLine)
    $factory=[Func[long,object[]]]{
        param([long]$deadline)
        $images=[GingerTabImageSource]::new([GingerTabOcr]::ReadPng,4096,$deadline,15000)
        return ,([object[]]@($images.ReadBoundPixels,$images.ReadLabel))
    }
    [GingerTabsReply]::Run($factory)
    exit 0
} catch {
    try {
        $message=[Text.Encoding]::ASCII.GetBytes('Ginger tab read failed')
        $failure=[Console]::OpenStandardError()
        $failure.Write($message,0,$message.Length)
        $failure.Flush()
    } catch {}
    exit 1
}
