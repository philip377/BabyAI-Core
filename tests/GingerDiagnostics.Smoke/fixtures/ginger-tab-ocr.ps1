# synthetic-ocr-only. Decode the actual PNG produced by the image pipeline.
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies @([Drawing.Bitmap].Assembly.Location) -TypeDefinition @'
using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

public static class GingerTabOcr
{
    public static readonly Func<byte[], CancellationToken, Task<string>> ReadPng = Decode;

    private static Task<string> Decode(byte[] png, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (png == null || png.Length < 32 || png.Length > 16384) throw new InvalidDataException();
        using (var stream = new MemoryStream(png, false))
        using (var image = new Bitmap(stream))
        {
            if (image.RawFormat.Guid != System.Drawing.Imaging.ImageFormat.Png.Guid ||
                image.Width < 60 || image.Width > 180 || image.Height < 40 || image.Height > 56 ||
                image.GetPixel(0, 0).ToArgb() != Color.White.ToArgb()) throw new InvalidDataException();
            int ink = 0;
            for (int x = 0; x < image.Width; x++)
            {
                Color c = image.GetPixel(x, image.Height / 2);
                if (c.R < 100 && c.G < 100 && c.B < 100) ++ink;
            }
            token.ThrowIfCancellationRequested();
            // PrepareLabel scales each stroke by three and crops its white margin.
            if (Math.Abs(ink - 48) <= 3) return Task.FromResult("First");
            if (Math.Abs(ink - 96) <= 3)
                return Task.FromResult("\u0421\u043e\u043f\u043e\u0441\u0442\u0430\u0432\u043b\u0435\u043d\u0438\u0435 - \u043d\u043e\u0432\u044b\u0435");
            if (Math.Abs(ink - 144) <= 3) return Task.FromResult("Last");
            throw new InvalidDataException();
        }
    }
}
'@
