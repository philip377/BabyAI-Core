# Compile the production decoder and lifetime code with a C#-only fake.
# Remove both Windows OCR entry points before compiling any test callbacks.
$adapter=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/windows/ginger-tab-ocr.ps1'))
$adapter=$adapter.Replace('OcrEngine.MaxImageDimension','4096U').Replace('OcrEngine.TryCreateFromUserProfileLanguages()','(OcrEngine)null')
$marker='$compiler.CompileAssemblyFromSource($parameters,[string[]]@($source))'
if($adapter.Contains('OcrEngine.') -or !$adapter.Contains($marker)){throw 'Unrecognized OCR boundary'}
$fixtureCode=@'
// A WinRT-shaped operation that acknowledges Cancel without completing.
public sealed class SyntheticOperation : Windows.Foundation.IAsyncOperation<string> {
    public bool RejectBinding;
    public string Terminal;
    public int ResultsRead;
    public readonly System.Threading.ManualResetEventSlim CancelRequested=new System.Threading.ManualResetEventSlim();
    public uint Id {get {return 1;}}
    public Windows.Foundation.AsyncStatus Status {get;private set;}
    public System.Exception ErrorCode {get {return null;}}
    private Windows.Foundation.AsyncOperationCompletedHandler<string> callback;
    public Windows.Foundation.AsyncOperationCompletedHandler<string> Completed {
        get { return callback; }
        set {
            if(RejectBinding) throw new System.Exception("synthetic-sensitive-text");
            callback=value;
            if(Terminal=="native-error" || Terminal=="native-canceled" || Terminal=="native-result-error"){
                Status=Terminal=="native-error" ? Windows.Foundation.AsyncStatus.Error :
                    Terminal=="native-canceled" ? Windows.Foundation.AsyncStatus.Canceled : Windows.Foundation.AsyncStatus.Completed;
                callback(this,Status);
            }
        }
    }
    public void Cancel() { CancelRequested.Set(); }
    public void Close() { throw new System.Exception("Closed a pending operation"); }
    public string GetResults() {
        ResultsRead++;
        if(Terminal=="native-result-error")throw new System.Exception("synthetic-sensitive-text");
        return "late";
    }
    public void Complete() {
        Status=Windows.Foundation.AsyncStatus.Completed;
        callback(this,Status);
    }
}
public sealed class SyntheticTabOcr {
    public readonly SyntheticOperation Operation=new SyntheticOperation();
    public readonly System.Func<byte[],System.Threading.CancellationToken,System.Threading.Tasks.Task<string>> ReadPng;
    public readonly System.Threading.ManualResetEventSlim Started=new System.Threading.ManualResetEventSlim();
    public readonly System.Threading.ManualResetEventSlim Release=new System.Threading.ManualResetEventSlim();
    private readonly System.Threading.Tasks.TaskCompletionSource<string[]> pending=
        new System.Threading.Tasks.TaskCompletionSource<string[]>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
    private Windows.Graphics.Imaging.SoftwareBitmap last;
    private System.Threading.CancellationToken token;
    public int Calls,Limits,Width,Height;
    public string Mode="ok";
    public uint Maximum=4096;
    public int Milliseconds=10000;
    public string Caption="Synthetic";
    public bool Canceled { get { return token.IsCancellationRequested; } }
    public bool Alive {
        get {
            try { return last!=null && last.PixelWidth==Width && last.PixelHeight==Height; }
            catch { return false; }
        }
    }
    public bool Released() {
        return System.Threading.SpinWait.SpinUntil(()=>!Alive,3000);
    }
    public void Finish() { pending.TrySetResult(new[]{"late"}); }
    private async System.Threading.Tasks.Task<string[]> WaitForNative(GingerTabOcr.Frame frame,System.Threading.CancellationToken cancel) {
        Operation.RejectBinding=Mode=="unbound";
        Operation.Terminal=Mode;
        var text=await frame.Complete(Operation,cancel).ConfigureAwait(false);
        return new[]{text};
    }
    public SyntheticTabOcr() {
        ReadPng=(png,cancel) => GingerTabOcr.Start(png,cancel,Limit,Read,Milliseconds);
    }
    private uint Limit() {
        System.Threading.Interlocked.Increment(ref Limits);
        if(Mode=="limit-error") throw new System.Exception("synthetic-sensitive-text");
        return Maximum;
    }
    private System.Threading.Tasks.Task<string[]> Read(GingerTabOcr.Frame frame,System.Threading.CancellationToken cancel) {
        System.Threading.Interlocked.Increment(ref Calls);
        last=frame.Bitmap; Width=last.PixelWidth; Height=last.PixelHeight;
        token=cancel;
        Started.Set();
        string[] output=new[]{Caption};
        switch(Mode) {
            case "native-error":
            case "native-canceled":
            case "native-result-error":
            case "native":
            case "unbound": return WaitForNative(frame,cancel);
            case "pending": return pending.Task;
            case "sync": if(!Release.Wait(6000))throw new System.Exception("Synchronous test deadline"); break;
            case "throw": throw new System.Exception("synthetic-sensitive-text");
            case "fault": pending.SetException(new System.Exception("synthetic-sensitive-text")); return pending.Task;
            case "cancel": pending.SetCanceled(); return pending.Task;
            case "null-task": return null;
            case "no-lines": output=new string[0]; break;
            case "null-lines": output=null; break;
            case "duplicate": output=new[]{Caption,Caption};break;
            case "shape":
                var buffer=new Windows.Storage.Streams.Buffer((uint)(4*Width*Height));
                last.CopyToBuffer(buffer);
                using(var data=Windows.Storage.Streams.DataReader.FromBuffer(buffer)){
                    var pixels=new byte[buffer.Length];
                    data.ReadBytes(pixels);
                    if(pixels[4*(22*Width+22)]>100 || pixels[0]<230)throw new System.Exception("Lost ink or margin");
                }
                output=new[]{Width>195 ? Caption : "Other"};break;
        }
        return System.Threading.Tasks.Task.FromResult(output);
    }
}
'@
$testCode=$adapter.Replace($marker,'$compiler.CompileAssemblyFromSource($parameters,[string[]]@($source,$fixtureCode))')
$testCode=$testCode.Replace("throw 'Local tab OCR compilation failed'","throw ('Synthetic adapter compilation failed ' + (`$compiled.Errors.ErrorNumber -join ','))")
& ([scriptblock]::Create($testCode))
