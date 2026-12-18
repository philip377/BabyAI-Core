using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

// One short-lived process per field probe. The enclosing application owns the
// lease, checks the entire package and keeps it locked until the worker exits.
internal static class GingerDocumentWorker
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length != 0 || !Console.IsInputRedirected || !Console.IsOutputRedirected ||
                !Console.IsErrorRedirected) throw new InvalidDataException();
            GingerDocumentReply.Run();
            return 0;
        }
        catch
        {
            try
            {
                byte[] message = Encoding.ASCII.GetBytes("Ginger document read failed");
                using (var error = Console.OpenStandardError()) error.Write(message, 0, message.Length);
            }
            catch { }
            return 1;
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

    public static void Run()
    {
        GingerObservationQuery.Run("UNIXGD01", "UNIXGD02", 15, 12288, delegate(GingerObservationQuery query, BinaryWriter writer) {
            var reply = new GingerDocumentReply(writer);
            GingerDocumentSource.Read(query, reply);
            if (!reply.complete || reply.count != 2) throw new InvalidDataException();
        });
    }
}
