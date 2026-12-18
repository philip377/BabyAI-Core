# In-memory processing only. No desktop, file or OCR provider is selected here.
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies @([Drawing.Bitmap].Assembly.Location) -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
public static class GingerTabContrast {
    // Trim empty tab background for OCR only; click geometry remains native.
    public static Bitmap TrimInk(Bitmap source) {
        int left=source.Width, top=source.Height, right=-1, bottom=-1;
        for(int y=6;y<source.Height-6;y++) for(int x=6;x<source.Width-6;x++) {
            Color c=source.GetPixel(x,y);
            if(c.R<100 && c.G<100 && c.B<100) {
                left=System.Math.Min(left,x); right=System.Math.Max(right,x);
                top=System.Math.Min(top,y); bottom=System.Math.Max(bottom,y);
            }
        }
        if(right<left || bottom<top) throw new System.InvalidOperationException("No tab text pixels");
        Bitmap result=new Bitmap(right-left+25,bottom-top+25);
        try {
            using(Graphics g=Graphics.FromImage(result)) {
                g.Clear(Color.White);
                g.DrawImage(source,new Rectangle(12,12,right-left+1,bottom-top+1),
                    new Rectangle(left,top,right-left+1,bottom-top+1),GraphicsUnit.Pixel);
            }
            return result;
        } catch { result.Dispose(); throw; }
    }
    public static Bitmap LightText(Bitmap source) {
        Bitmap result=new Bitmap(source.Width,source.Height);
        try {
            for(int y=0;y<source.Height;y++) for(int x=0;x<source.Width;x++) {
                Color c=source.GetPixel(x,y);
                result.SetPixel(x,y,c.R>150 && c.G>150 && c.B>150 ? Color.Black : Color.White);
            }
            return result;
        } catch { result.Dispose(); throw; }
    }
}
public static class GingerTabImage {
    private static void Dimensions(int width,int height) {
        if(width<150 || width>4096 || height<16 || height>40)
            throw new InvalidOperationException("Invalid tab dimensions");
    }

    // The provider transfers ownership of exactly one opaque, unscaled fragment.
    // No resampling, DPI adjustment or alpha blending is permitted on this path.
    public static byte[] ReadRgb24(int x,int y,int width,int height,Rectangle desktop,Func<Rectangle,Bitmap> readRegion) {
        Dimensions(width,height);
        long right=(long)desktop.X+desktop.Width, bottom=(long)desktop.Y+desktop.Height;
        if(readRegion==null || desktop.Width<=0 || desktop.Height<=0 ||
           right>Int32.MaxValue || bottom>Int32.MaxValue || x<desktop.X || y<desktop.Y ||
           (long)x+width>right || (long)y+height>bottom)
            throw new InvalidOperationException("Tab fragment outside desktop");
        using(var image=readRegion(new Rectangle(x,y,width,height))) {
            if(image==null || image.Width!=width || image.Height!=height)
                throw new InvalidOperationException("Tab fragment changed");
            return ConvertBound(image);
        }
    }

    // The session owns this bitmap and disposes it as soon as conversion ends.
    internal static byte[] ConvertBound(Bitmap image) {
        int width=image.Width,height=image.Height;
        Dimensions(width,height);
        PixelFormat format=image.PixelFormat;
        bool alpha=format==PixelFormat.Format32bppArgb;
        if(!alpha && format!=PixelFormat.Format24bppRgb && format!=PixelFormat.Format32bppRgb)
            throw new InvalidOperationException("Unsupported tab format");
        int step=format==PixelFormat.Format24bppRgb ? 3 : 4;
        var data=image.LockBits(new Rectangle(0,0,width,height),ImageLockMode.ReadOnly,format);
        try {
            if(data.Scan0==IntPtr.Zero || Math.Abs((long)data.Stride)<width*step)
                throw new InvalidOperationException("Invalid tab stride");
            var rgb=new byte[3*width*height];
            if(step==3) {
                // A fresh frame owns the complete destination. Copy only the active
                // bytes of each signed-stride row, then exchange B and R in place.
                int bytes=3*width;
                for(int line=0;line<height;line++)
                    Marshal.Copy(IntPtr.Add(data.Scan0,checked(line*data.Stride)),rgb,line*bytes,bytes);
                for(int i=0;i<rgb.Length;i+=3) {
                    byte blue=rgb[i]; rgb[i]=rgb[i+2]; rgb[i+2]=blue;
                }
                return rgb;
            }
            var row=new byte[step*width];
            int k=0;
            for(int line=0;line<height;line++) {
                // Scan0 is the first visual row, including when Stride is negative.
                Marshal.Copy(IntPtr.Add(data.Scan0,checked(line*data.Stride)),row,0,row.Length);
                for(int i=0;i<row.Length;i+=step) {
                    if(alpha && row[i+3]!=255) throw new InvalidOperationException("Transparent tab pixels");
                    rgb[k++]=row[i+2]; rgb[k++]=row[i+1]; rgb[k++]=row[i];
                }
            }
            return rgb;
        } finally { image.UnlockBits(data); }
    }

    // Only the three initial labels take the slower contrast and crop path.
    // Keep the original RGB24 buffers unchanged for subsequent identity checks.
    public static Bitmap PrepareLabel(byte[] rgb,int width,int height,bool selected,int maximumDimension) {
        Dimensions(width,height);
        if(rgb==null || rgb.Length!=3*width*height || maximumDimension<1)
            throw new InvalidOperationException("Invalid tab label source");
        using(var original=new Bitmap(width,height,PixelFormat.Format24bppRgb))
        using(var scaled=new Bitmap(3*width,3*height)) {
            var data=original.LockBits(new Rectangle(0,0,width,height),ImageLockMode.WriteOnly,original.PixelFormat);
            try {
                var row=new byte[width*3];
                int k=0;
                for(int line=0;line<height;line++) {
                    for(int i=0;i<row.Length;i+=3) {
                        row[i+2]=rgb[k++]; row[i+1]=rgb[k++]; row[i]=rgb[k++];
                    }
                    Marshal.Copy(row,0,IntPtr.Add(data.Scan0,checked(line*data.Stride)),row.Length);
                }
            } finally { original.UnlockBits(data); }
            using(var g=Graphics.FromImage(scaled)) {
                g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(original,0,0,scaled.Width,scaled.Height);
            }
            using(var contrast=selected ? GingerTabContrast.LightText(scaled) : null) {
                var label=GingerTabContrast.TrimInk(contrast ?? scaled);
                // The Windows decoder applies another 1.5x scale. Round up here.
                if((3*Math.Max(label.Width,label.Height)+1)/2<=maximumDimension) return label;
                label.Dispose();
                throw new InvalidOperationException("Tab label exceeds OCR limit");
            }
        }
    }
}

// Bound to one read-only session. The controller supplies only an in-memory
// region reader and an asynchronous local recognizer. Neither is started here.
public sealed class GingerTabImageSource {
    public readonly Func<int,int,int,int,byte[]> ReadPixels;
    public readonly Func<Bitmap,byte[]> ReadBoundPixels;
    public readonly Func<byte[],int,int,bool,object[]> ReadLabel;
    private readonly Func<Rectangle> bounds;
    private readonly Func<Rectangle,Bitmap> region;
    // Must return the local operation's Task immediately. The controller's
    // outer process deadline also covers a stalled synchronous provider.
    private readonly Func<byte[],CancellationToken,Task<string>> startRecognition;
    private readonly long deadline,budget;
    private readonly int maxDimension,ocrMilliseconds;
    private readonly Stopwatch lifetime=Stopwatch.StartNew(),ocr=new Stopwatch();
    private int labels;
    private bool failed;

    public GingerTabImageSource(Func<Rectangle> desktop,Func<Rectangle,Bitmap> readRegion,
        Func<byte[],CancellationToken,Task<string>> readPng,int maximumDimension,
        long deadlineUtcTicks,int timeoutMilliseconds) : this(readPng,maximumDimension,deadlineUtcTicks,timeoutMilliseconds) {
        if(desktop==null || readRegion==null) throw new ArgumentException("Invalid imaging context");
        bounds=desktop; region=readRegion; ReadPixels=Sample;
    }

    public GingerTabImageSource(Func<byte[],CancellationToken,Task<string>> readPng,int maximumDimension,
        long deadlineUtcTicks,int timeoutMilliseconds) {
        long now=DateTime.UtcNow.Ticks;
        if(readPng==null || maximumDimension<1 ||
           deadlineUtcTicks<=now || deadlineUtcTicks>DateTime.MaxValue.Ticks ||
           timeoutMilliseconds<1 || timeoutMilliseconds>15000) throw new ArgumentException("Invalid imaging context");
        startRecognition=readPng; maxDimension=maximumDimension;
        deadline=deadlineUtcTicks; budget=deadline-now; ocrMilliseconds=timeoutMilliseconds;
        ReadBoundPixels=ConvertBound; ReadLabel=Recognize;
    }

    private int Remaining(bool recognizing) {
        long ticks=Math.Min(deadline-DateTime.UtcNow.Ticks,budget-lifetime.Elapsed.Ticks);
        if(recognizing) ticks=Math.Min(ticks,ocrMilliseconds*TimeSpan.TicksPerMillisecond-ocr.Elapsed.Ticks);
        if(failed || ticks<TimeSpan.TicksPerMillisecond) throw new TimeoutException("Tab inspection stopped");
        return (int)Math.Min(Int32.MaxValue,ticks/TimeSpan.TicksPerMillisecond);
    }

    private byte[] ConvertBound(Bitmap image) {
        try {
            Remaining(false);
            byte[] rgb=GingerTabImage.ConvertBound(image);
            Remaining(false);
            return rgb;
        } catch {
            failed=true;
            throw new InvalidOperationException("Tab sample unavailable");
        }
    }

    private byte[] Sample(int x,int y,int width,int height) {
        try {
            Remaining(false);
            var before=bounds();
            Remaining(false);
            byte[] rgb=GingerTabImage.ReadRgb24(x,y,width,height,before,region);
            if(bounds()!=before) throw new InvalidOperationException();
            Remaining(false);
            return rgb;
        } catch {
            failed=true;
            throw new InvalidOperationException("Tab sample unavailable");
        }
    }

    private object[] Recognize(byte[] rgb,int width,int height,bool selected) {
        // All three labels spend one monotonic budget. Only managed PNG bytes
        // cross the asynchronous boundary, never a bitmap or open stream.
        try {
            if(++labels>3) throw new InvalidOperationException();
            if(labels==1) ocr.Start();
            Remaining(true);
            byte[] png;
            using(var label=GingerTabImage.PrepareLabel(rgb,width,height,selected,maxDimension))
            using(var stream=new System.IO.MemoryStream()) {
                label.Save(stream,ImageFormat.Png);
                png=stream.ToArray();
            }
            using(var cancellation=new CancellationTokenSource()) {
                cancellation.CancelAfter(Remaining(true));
                try {
                    var task=startRecognition(png,cancellation.Token);
                    if(task==null || !task.Wait(Remaining(true))) throw new TimeoutException();
                    string text=task.GetAwaiter().GetResult();
                    Remaining(true);
                    if(cancellation.IsCancellationRequested || String.IsNullOrWhiteSpace(text) || text.Length>256 ||
                       text.IndexOfAny(new char[]{'\r','\n','\0'})>=0) throw new InvalidOperationException();
                    return new object[]{text};
                } catch { cancellation.Cancel(); throw; }
            }
        } catch {
            failed=true;
            // Provider messages can contain text from the observed window.
            throw new InvalidOperationException("Tab label unavailable");
        }
    }
}
'@
