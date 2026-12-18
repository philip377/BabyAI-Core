# Windows PowerShell 5.1. Importing the adapter only compiles its types.
# CodeDom accepts the system's split WinMD files as compiler metadata without
# attempting to load them as normal .NET assemblies. No Windows SDK required.
& {
    $ErrorActionPreference='Stop'
    $framework=[Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    $metadata=Join-Path ([Environment]::SystemDirectory) 'WinMetadata'
    $parameters=[CodeDom.Compiler.CompilerParameters]::new()
    $parameters.GenerateInMemory=$true
    foreach($name in 'System','System.Core','System.Collections','System.IO','System.Runtime','System.Threading',
            'System.Threading.Tasks','System.Runtime.WindowsRuntime','System.Runtime.InteropServices.WindowsRuntime'){
        [void]$parameters.ReferencedAssemblies.Add((Join-Path $framework ($name+'.dll')))
    }
    foreach($name in 'Foundation','Storage','Graphics','Media','Globalization'){
        [void]$parameters.ReferencedAssemblies.Add((Join-Path $metadata ('Windows.'+$name+'.winmd')))
    }
    $source=@'
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

public static class GingerTabOcr {
    // A one-shot child must exit if a native completion handler cannot be bound.
    // Keep an untrackable operation and its inputs alive until that exit.
    private static object[] unresolved;
    public static readonly Func<byte[],CancellationToken,Task<string>> ReadPng =
        (png,token) => Start(png,token,() => OcrEngine.MaxImageDimension,WindowsLines,15000);

    // One label per operation. The caller also limits the combined time of
    // all three labels and owns the hard deadline for the child process.
    internal static Task<string> Start(byte[] input,CancellationToken token,Func<uint> maximum,
        Func<Frame,CancellationToken,Task<string[]>> recognize,int milliseconds) {
        var clock=Stopwatch.StartNew();
        var result=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if(token.IsCancellationRequested) { result.TrySetCanceled(); return result.Task; }
        if(Volatile.Read(ref unresolved)!=null || input==null || input.Length<45 || input.Length>8*1024*1024 ||
           milliseconds<1 || milliseconds>15000 || maximum==null || recognize==null) {
            result.TrySetException(Invalid());
            return result.Task;
        }
        byte[] png=(byte[])input.Clone();
        var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var registration=stop.Token.Register(() => result.TrySetCanceled());
        stop.CancelAfter(milliseconds);
        // No PowerShell or apartment-bound UI callbacks run on this worker.
        // Cancellation ends the caller's wait, not ownership of in-flight data.
        Task.Run(async delegate {
            try {
                var cancel=stop.Token;
                cancel.ThrowIfCancellationRequested();
                uint width,height;
                InspectPng(png,out width,out height);
                cancel.ThrowIfCancellationRequested();
                uint limit=maximum();
                if((3*Math.Max(width,height)+1)/2>limit) throw Invalid();
                cancel.ThrowIfCancellationRequested();
                string label;
                using(var frame=new Frame()) {
                    await frame.Decode(png,width,height,limit,cancel).ConfigureAwait(false);
                    cancel.ThrowIfCancellationRequested();
                    string[] lines=await recognize(frame,cancel).ConfigureAwait(false);
                    cancel.ThrowIfCancellationRequested();
                    if(lines==null || lines.Length!=1 || String.IsNullOrWhiteSpace(lines[0]) ||
                       lines[0].Length>256) throw Invalid();
                    foreach(char c in lines[0]) {
                        if(Char.IsControl(c) || c=='\u2028' || c=='\u2029') throw Invalid();
                    }
                    label=lines[0].Trim();
                }
                if(cancel.IsCancellationRequested || clock.ElapsedMilliseconds>=milliseconds) result.TrySetCanceled();
                else result.TrySetResult(label);
            } catch {
                // A failed provider may include a recognized caption in its exception.
                if(stop.IsCancellationRequested) result.TrySetCanceled();
                else result.TrySetException(Invalid());
            } finally {
                registration.Dispose();
                stop.Dispose();
            }
        });
        return result.Task;
    }

    private static InvalidOperationException Invalid() {
        return new InvalidOperationException("Local tab OCR unavailable");
    }
    private static uint BigEndian(byte[] data,int offset) {
        return ((uint)data[offset]<<24)|((uint)data[offset+1]<<16)|((uint)data[offset+2]<<8)|data[offset+3];
    }
    private static readonly uint[] crcTable=BuildCrcTable();
    private static uint[] BuildCrcTable() {
        var table=new uint[256];
        for(uint i=0;i<256;i++) {
            uint x=i;
            for(int bit=0;bit<8;bit++) x=(x>>1)^((x&1)==0 ? 0U : 0xedb88320U);
            table[i]=x;
        }
        return table;
    }
    private static void CheckCrc(byte[] png,int from,int end) {
        uint crc=0xffffffff;
        for(int i=from;i<end;i++) crc=crcTable[(crc^png[i])&255]^(crc>>8);
        if(~crc!=BigEndian(png,end)) throw Invalid();
    }
    private static void InspectPng(byte[] png,out uint width,out uint height) {
        if(BigEndian(png,0)!=0x89504e47 || BigEndian(png,4)!=0x0d0a1a0a ||
           BigEndian(png,8)!=13 || BigEndian(png,12)!=0x49484452) throw Invalid();
        width=BigEndian(png,16); height=BigEndian(png,20);
        // Only the 3x cropped label with its 12-pixel border can enter WinRT.
        if(width<25 || width>4096*3+24 || height<25 || height>40*3+24 ||
           png[24]!=8 || (png[25]!=2 && png[25]!=6) || png[26]!=0 || png[27]!=0 || png[28]!=0)
            throw Invalid();
        CheckCrc(png,12,29);
        int chunks=0,metadata=0;
        bool pixels=false;
        for(int p=33;p<=png.Length-12;) {
            uint size=BigEndian(png,p),kind=BigEndian(png,p+4);
            if(++chunks>4096 || size>png.Length-p-12) throw Invalid();
            CheckCrc(png,p+4,p+8+(int)size);
            p+=12+(int)size;
            if(kind==0x49454e44 && size==0 && p==png.Length && pixels) return; // IEND
            if(kind==0x49444154 && size>0) { pixels=true; continue; } // IDAT
            int flag=kind==0x67414d41 && size==4 ? 1 : // gAMA
                kind==0x73524742 && size==1 ? 2 : // sRGB
                kind==0x70485973 && size==9 ? 4 : 0; // pHYs
            if(pixels || flag==0 || (metadata&flag)!=0) throw Invalid();
            metadata|=flag;
        }
        throw Invalid();
    }

    internal sealed class Frame : IDisposable {
        private IRandomAccessStream stream;
        private bool nativeBusy;
        internal SoftwareBitmap Bitmap {get; private set;}

        internal async Task<T> Complete<T>(IAsyncOperation<T> operation,CancellationToken cancel) {
            nativeBusy=true;
            var done=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            // Do not treat a cancellation request as a terminal native event.
            // If binding the callback fails we cannot safely close the inputs.
            CancellationTokenRegistration registration;
            try {
                operation.Completed=(finished,status) => {
                    if(status!=AsyncStatus.Completed) { done.TrySetException(Invalid()); return; }
                    try { done.TrySetResult(finished.GetResults()); }
                    catch { done.TrySetException(Invalid()); }
                };
                registration=cancel.Register(() => ThreadPool.QueueUserWorkItem(_ => {
                    try { operation.Cancel(); } catch { }
                }));
            } catch {
                Interlocked.CompareExchange(ref unresolved,new object[]{this,operation},null);
                ThreadPool.QueueUserWorkItem(_ => { try { operation.Cancel(); } catch { } });
                throw Invalid();
            }
            using(registration) {
                try { return await done.Task.ConfigureAwait(false); }
                finally { nativeBusy=false; }
            }
        }

        internal async Task Decode(byte[] png,uint width,uint height,uint limit,CancellationToken cancel) {
            // The .NET Framework extension uses an aggregate Windows.winmd
            // reference. Bind just this overload to the system's projected type.
            var wrap=typeof(WindowsRuntimeStreamExtensions).GetMethod("AsRandomAccessStream",new[]{typeof(Stream)});
            stream=(IRandomAccessStream)wrap.Invoke(null,new object[]{new MemoryStream(png,false)});
            cancel.ThrowIfCancellationRequested();
            var decoder=await Complete(BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId,stream),cancel)
                .ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if(decoder.FrameCount!=1 || decoder.PixelWidth!=width || decoder.PixelHeight!=height) throw Invalid();
            var transform=new BitmapTransform {
                ScaledWidth=(uint)Math.Round(width*1.5),
                ScaledHeight=(uint)Math.Round(height*1.5)
            };
            if(transform.ScaledWidth>limit || transform.ScaledHeight>limit) throw Invalid();
            cancel.ThrowIfCancellationRequested();
            Bitmap=await Complete(decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,
                transform,ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.DoNotColorManage),cancel)
                .ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if(Bitmap==null || Bitmap.PixelWidth!=transform.ScaledWidth || Bitmap.PixelHeight!=transform.ScaledHeight ||
               Bitmap.BitmapPixelFormat!=BitmapPixelFormat.Bgra8) throw Invalid();
        }
        public void Dispose() {
            if(nativeBusy) return;
            try { if(Bitmap!=null) Bitmap.Dispose(); }
            finally { if(stream!=null) stream.Dispose(); }
        }
    }

    private static async Task<string[]> WindowsLines(Frame frame,CancellationToken cancel) {
        cancel.ThrowIfCancellationRequested();
        var engine=OcrEngine.TryCreateFromUserProfileLanguages();
        if(engine==null) throw Invalid();
        cancel.ThrowIfCancellationRequested();
        var result=await frame.Complete(engine.RecognizeAsync(frame.Bitmap),cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        if(result==null || result.Lines.Count!=1) throw Invalid();
        return new[]{result.Lines[0].Text};
    }
}
'@
    $compiler=[Microsoft.CSharp.CSharpCodeProvider]::new()
    try {
        $compiled=$compiler.CompileAssemblyFromSource($parameters,[string[]]@($source))
        if($compiled.Errors.HasErrors){throw 'Local tab OCR compilation failed'}
        $null=$compiled.CompiledAssembly.GetType('GingerTabOcr',$true)
    }finally{$compiler.Dispose()}
}
