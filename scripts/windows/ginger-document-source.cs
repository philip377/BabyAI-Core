// Read only the two named document controls. Never enter the product grid.
public sealed class GingerDocumentSource : GingerEvidenceWindows
{
    private const string Number = "\u043d\u043e\u043c\u0435\u0440";
    private const string Supplier = "\u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a";

    private GingerDocumentSource(GingerObservationQuery q) : base(q) { }

    public static void Read(GingerObservationQuery q, GingerDocumentReply reply)
    {
        using (var source = new GingerDocumentSource(q)) source.Run(reply);
    }

    private GingerGridSite FieldSite(System.IntPtr hwnd)
    {
        Check();
        var site = SiteOf(hwnd);
        if (hwnd == table || IsChild(table, hwnd)) throw Invalid();
        return site;
    }

    private GingerGridSite Bound(System.IntPtr hwnd, Accessibility.IAccessible client)
    {
        FieldSite(hwnd);
        BoundSite(hwnd, client);
        return FieldSite(hwnd);
    }

    private static string Label(string text)
    {
        return (text ?? "").Replace("&", "").Trim().ToLowerInvariant();
    }

    private static void RequireReadable(Accessibility.IAccessible client)
    {
        // Invisible, off-screen or password-protected fields are never evidence.
        if ((Bits(client.get_accState(0)) & (0x8000 | 0x10000 | 0x20000000)) != 0) throw Invalid();
    }

    // The discovery pass requests roles only, then names of text fields.
    // No value is requested until both labels have been found uniquely.
    private string Inspect(System.IntPtr hwnd, string expected, GingerDocumentReply reply)
    {
        FieldSite(hwnd);
        var client = OpenClient(hwnd);
        try
        {
            FieldSite(hwnd);
            int role = Bits(client.get_accRole(0));
            FieldSite(hwnd);
            if (role == 0) throw Invalid();
            if (role != 42)
            {
                if (expected != null) throw Invalid();
                return null;
            }
            Bound(hwnd, client);
            string label = client.get_accName(0);
            FieldSite(hwnd);
            string key = Label(label);
            if (expected == null)
            {
                if (key == Number || key == Supplier) { RequireReadable(client); FieldSite(hwnd); }
                return key;
            }
            if (key != expected || (key != Number && key != Supplier)) throw Invalid();
            var before = Bound(hwnd, client);
            RequireReadable(client);
            FieldSite(hwnd);
            string value = client.get_accValue(0);
            var after = Bound(hwnd, client);
            RequireReadable(client);
            FieldSite(hwnd);
            if (Bits(client.get_accRole(0)) != role) throw Invalid();
            FieldSite(hwnd);
            if (client.get_accName(0) != label) throw Invalid();
            FieldSite(hwnd);
            if (string.IsNullOrWhiteSpace(value) || value.Length > 512 || value.Trim() == "(null)")
                throw Invalid();
            reply.Field(before.Handle, before.Main, before.ProcessId, before.Visible, before.Child,
                after.Handle, after.Main, after.ProcessId, after.Visible, after.Child, role, label, value);
            return key;
        }
        finally { Release(client); }
    }

    private void Run(GingerDocumentReply reply)
    {
        Image();
        var windows = Enumerate();
        var visibility = new bool[windows.Count];
        System.IntPtr number = System.IntPtr.Zero, supplier = System.IntPtr.Zero;
        for (int i = 0; i < windows.Count; ++i)
        {
            query.Check();
            var hwnd = windows[i];
            visibility[i] = IsWindowVisible(hwnd);
            if (!visibility[i] || hwnd == table || IsChild(table, hwnd)) continue;
            string label = Inspect(hwnd, null, null);
            if (label == Number)
            {
                if (number != System.IntPtr.Zero) throw Invalid();
                number = hwnd;
            }
            if (label == Supplier)
            {
                if (supplier != System.IntPtr.Zero) throw Invalid();
                supplier = hwnd;
            }
        }
        if (number == System.IntPtr.Zero || supplier == System.IntPtr.Zero || number == supplier)
            throw Invalid();
        Inspect(number, Number, reply);
        Inspect(supplier, Supplier, reply);
        var after = Enumerate();
        if (windows.Count != after.Count) throw Invalid();
        for (int i = 0; i < windows.Count; ++i)
        {
            var hwnd = after[i];
            if (windows[i] != hwnd || visibility[i] != IsWindowVisible(hwnd)) throw Invalid();
            if (!visibility[i] || hwnd == table || IsChild(table, hwnd)) continue;
            // Stable HWNDs alone do not rule out a newly duplicated label.
            string label = Inspect(hwnd, null, null);
            if ((label == Number) != (hwnd == number) || (label == Supplier) != (hwnd == supplier))
                throw Invalid();
        }
        FieldSite(number); FieldSite(supplier);
        Image();
        reply.Complete(windows.Count + 1);
    }
}
