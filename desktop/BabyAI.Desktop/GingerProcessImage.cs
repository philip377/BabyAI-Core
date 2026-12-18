using System.Buffers;

namespace BabyAI.Desktop;

// Query once per sample. Only the buffer is reusable, never the path or the result.
internal static class GingerProcessImage
{
    private const int Capacity = 32768;
    private const string Expected = "Ginger4.exe";
    internal delegate bool Query<T>(T source, uint flags, char[] buffer, ref int length);

    internal static string? Read<T>(T source, Query<T> query, ArrayPool<char> pool)
    {
        char[] buffer = pool.Rent(Capacity);
        try
        {
            // The allocation may be larger. Do not silently increase the native bound
            // or let a stale terminator make a truncated reply look complete.
            var image = buffer.AsSpan(0, Capacity);
            image.Fill('\uffff');
            int length = Capacity;
            if (!query(source, 0, buffer, ref length) || length <= 0 || length >= Capacity ||
                image[length] != '\0') return null;
            ReadOnlySpan<char> path = image[..length];
            if (path.Contains('\0')) return null;
            int slash = path.LastIndexOf('\\');
            // Like the independent evidence workers, reject a bare file name.
            if (slash < 0) return null;
            var name = path[(slash + 1)..];
            if (!name.Equals(Expected, StringComparison.OrdinalIgnoreCase)) return null;
            return name.SequenceEqual(Expected) ? Expected : name.ToString();
        }
        finally
        {
            pool.Return(buffer, clearArray: true);
        }
    }
}
