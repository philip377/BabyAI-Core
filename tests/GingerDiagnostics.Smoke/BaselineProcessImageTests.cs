using System.Buffers;
using System.Text;
using BabyAI.Desktop;

internal static class BaselineProcessImageTests
{
    private const int Capacity = 32768;
    private const string PathText = @"X:\Длинный путь\🌸\Ginger4.exe";

    // Deliberately oversize. The native limit must be independent of pool bucket size.
    private sealed class TestPool : ArrayPool<char>
    {
        private readonly char[] buffer = new char[Capacity + 16];
        private bool held;
        internal int Returns;
        public override char[] Rent(int minimumLength)
        {
            if (held || minimumLength != Capacity) throw new Exception("Invalid image buffer rental");
            held = true;
            return buffer;
        }

        public override void Return(char[] array, bool clearArray)
        {
            if (!held || array != buffer || !clearArray) throw new Exception("Uncleared image buffer");
            Array.Clear(buffer);
            Returns++;
            held = false;
        }
    }

    private static bool Fill(string text, uint flags, char[] buffer, ref int length)
    {
        if (flags != 0 || length != Capacity) throw new Exception("Wrong query flags or size");
        text.CopyTo(buffer);
        length = text.Length;
        buffer[length] = '\0';
        return true;
    }

    private static string? Read(string text) => GingerProcessImage.Read(text, Fill, ArrayPool<char>.Shared);

    private static string? Previous(string text)
    {
        var image = new StringBuilder(Capacity);
        image.Append(text);
        string path = image.ToString();
        string name = path[(path.LastIndexOf('\\') + 1)..];
        return name.Equals("Ginger4.exe", StringComparison.OrdinalIgnoreCase) ? name : null;
    }

    private static long Measure(Func<string, string?> sample)
    {
        for (int i = 0; i < 8; i++) _ = sample(PathText);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 256; i++)
            if (sample(PathText) != "Ginger4.exe") throw new Exception("Mismatched synthetic image");
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    internal static void Run()
    {
        var pool = new TestPool();
        int calls = 0;
        string? Check(string input, int? count = null, bool ok = true, bool terminate = true, bool fail = false)
        {
            int before = calls;
            bool Query(string text, uint flags, char[] buffer, ref int length)
            {
                if (++calls != before + 1 || text != input || flags != 0 || length != Capacity)
                    throw new Exception("Repeated or invalid synthetic request");
                text.CopyTo(buffer);
                if (terminate) buffer[text.Length] = '\0';
                if (fail) throw new IOException("synthetic image query");
                length = count ?? text.Length;
                return ok;
            }
            try { return GingerProcessImage.Read(input, Query, pool); }
            finally
            {
                if (calls != before + 1 || pool.Returns != calls) throw new Exception("Unbalanced image check");
            }
        }

        string longest = new string('я', Capacity - 1 - PathText.Length) + PathText;
        if (Check(PathText) != "Ginger4.exe" || Check(longest) != "Ginger4.exe" ||
            Check(@"X:\GINGER4.EXE") != "GINGER4.EXE" || Check("Ginger4.exe") != null ||
            Check(PathText, terminate: false) != null || Check(PathText, ok: false) != null ||
            Check(PathText, -1) != null || Check(PathText, 0) != null || Check(PathText, Capacity) != null ||
            Check(PathText, int.MaxValue) != null || Check(PathText, PathText.Length - 1) != null ||
            Check(PathText, PathText.Length + 1) != null || Check("x\0" + PathText) != null ||
            Check(PathText + ".bak") != null || Check(@"X:\notGinger4.exe") != null ||
            Check(PathText + @"\") != null || Check("") != null)
            throw new Exception("Accepted a malformed image or rejected a valid one");
        try { Check(PathText, fail: true); throw new Exception("Query failure lost"); }
        catch (IOException) { }
        if (Check("wrong.exe") != null || Check(PathText) != "Ginger4.exe")
            throw new Exception("Stale image after a failed query");

        // A second outstanding query must not replace the first query's buffer.
        bool Nested(string text, uint flags, char[] buffer, ref int length)
        {
            Fill(text, flags, buffer, ref length);
            if (Read(@"X:\other.exe") != null) throw new Exception("Wrong nested image");
            return true;
        }
        if (GingerProcessImage.Read(PathText, Nested, ArrayPool<char>.Shared) != "Ginger4.exe")
            throw new Exception("Overlapping samples shared a buffer");

        long oldBytes = Measure(Previous), newBytes = Measure(Read);
        if (oldBytes < 256L * Capacity * 2 || newBytes >= oldBytes / 4)
            throw new Exception("Unexpected allocation cost for synthetic process names");
        Console.WriteLine($"PASS: synthetic process image, {calls} fresh queries, bounded UTF-16, " +
            $"cleared returns and nested leases, 256 managed samples {oldBytes} -> {newBytes} bytes");
    }
}
