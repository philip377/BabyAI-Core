// C# 5. Only the column headings can carry text across this boundary.
public sealed class GingerGridSource : GingerEvidenceWindows
{
    public GingerGridSource(GingerObservationQuery q) : base(q) { }
    private int attempted;

    [System.Runtime.InteropServices.DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(Accessibility.IAccessible parent, int start, int count,
        [System.Runtime.InteropServices.Out, System.Runtime.InteropServices.MarshalAs(
            System.Runtime.InteropServices.UnmanagedType.LPArray, SizeParamIndex = 2)]
        object[] children, out int obtained);

    private sealed class Header
    {
        internal GingerExact Cells;
        internal int[] Roles;
        internal string[] Labels;
        internal int Total;
    }

    private static void Clear(object[] slots)
    {
        bool failed = false;
        for (int i = 0; i < slots.Length; ++i)
        {
            object value = slots[i];
            slots[i] = null;
            try { Release(value); }
            catch (System.Exception) { failed = true; }
        }
        if (failed) throw Invalid();
    }

    private int Role(Accessibility.IAccessible owner, object id)
    {
        Quick();
        int role = Bits(owner.get_accRole(id));
        Quick();
        if (role <= 0) throw Invalid();
        return role;
    }

    // The final slot is a sentinel, never a row or column. A successful
    // prefix is not an exact enumeration, even if the previous count matched.
    private GingerExact Exact(Accessibility.IAccessible owner, int count, object[] slots)
    {
        if (count < 1 || count > 503 || slots.Length != count + 1) throw Invalid();
        Quick();
        int obtained;
        int result = AccessibleChildren(owner, 0, slots.Length, slots, out obtained);
        Quick();
        if (result != 1 || obtained != count || slots[count] != null) throw Invalid();
        return new GingerExact(count, slots.Length, obtained, result);
    }

    // Simple MSAA children are positive integer IDs relative to the row.
    // A missing child must never be treated as CHILDID_SELF.
    private static Accessibility.IAccessible Cell(Accessibility.IAccessible row, object raw, out object id)
    {
        var cell = raw as Accessibility.IAccessible;
        if (cell != null) { id = 0; return cell; }
        if (!(raw is int) || (int)raw <= 0) throw Invalid();
        id = raw;
        return row;
    }

    private Header Cells(System.IntPtr hwnd, Accessibility.IAccessible row, int width, bool heading)
    {
        Quick();
        int count = row.accChildCount;
        Quick();
        if (count < 1 || count > 64 || (width != 0 && width != count)) throw Invalid();
        var slots = new object[count + 1];
        try
        {
            var cells = new Header { Cells = Exact(row, count, slots), Roles = new int[count] };
            System.Collections.Generic.HashSet<int> ids = null;
            for (int j = 0; j < count; ++j)
            {
                object id;
                var cell = Cell(row, slots[j], out id);
                if ((int)id != 0)
                {
                    if (ids == null) ids = new System.Collections.Generic.HashSet<int>();
                    if (!ids.Add((int)id)) throw Invalid();
                }
                int role = Role(cell, id);
                if (heading && role != 25 && !(j == 0 && role == 26)) throw Invalid();
                cells.Roles[j] = role;
            }
            if (heading)
            {
                // Validate the entire header before requesting even one name.
                // Recheck each column's role immediately before and after it.
                cells.Labels = new string[count];
                for (int j = 0; j < count; ++j)
                {
                    if (cells.Roles[j] == 26) { cells.Labels[j] = ""; continue; }
                    object id;
                    var cell = Cell(row, slots[j], out id);
                    SiteOf(hwnd);
                    if (Role(cell, id) != 25) throw Invalid();
                    string label = cell.get_accName(id);
                    if (Role(cell, id) != 25 || label == null || label.Length > 512) throw Invalid();
                    cells.Labels[j] = label;
                }
                SiteOf(hwnd);
            }
            Quick();
            if (row.accChildCount != count || Role(row, 0) != 28) throw Invalid();
            return cells;
        }
        finally { Clear(slots); }
    }

    // Probe one slot at a time and stop at the header. Never fetch the
    // remaining rows of an unrelated table merely to identify its columns.
    private Header Heading(System.IntPtr hwnd, GingerGridReply reply)
    {
        SiteOf(hwnd);
        var client = OpenClient(hwnd);
        try
        {
            int role = Role(client, 0);
            if (role != 24)
            {
                if (hwnd == table) throw Invalid();
                return null;
            }
            var before = BoundSite(hwnd, client);
            int total = client.accChildCount;
            if (total < 1) throw Invalid();
            for (int index = 0; index < System.Math.Min(total, 4); ++index)
            {
                object[] slot = new object[1];
                try
                {
                    SiteOf(hwnd);
                    int obtained;
                    if (AccessibleChildren(client, index, 1, slot, out obtained) != 0 || obtained != 1)
                        throw Invalid();
                    SiteOf(hwnd);
                    var row = slot[0] as Accessibility.IAccessible;
                    if (row == null) throw Invalid();
                    int itemRole = Role(row, 0);
                    if (itemRole == 3 && index < 2) continue;
                    if (itemRole != 28) throw Invalid();
                    var header = Cells(hwnd, row, 0, true);
                    header.Total = total;
                    if (client.accChildCount != total || Role(client, 0) != role) throw Invalid();
                    var after = BoundSite(hwnd, client);
                    if (reply != null) reply.Heading(before, after, role, header.Cells, header.Roles, header.Labels);
                    return header;
                }
                finally { Clear(slot); }
            }
            throw Invalid();
        }
        finally { Release(client); }
    }

    private static void SameColumns(Header a, Header b)
    {
        if (a == null || b == null || a.Roles.Length != b.Roles.Length) throw Invalid();
        for (int j = 0; j < a.Roles.Length; ++j)
            if (a.Roles[j] != b.Roles[j] || a.Labels[j] != b.Labels[j]) throw Invalid();
    }

    private void Rows(Accessibility.IAccessible client, Header original, GingerGridReply reply)
    {
        BoundSite(table, client);
        if (Role(client, 0) != 24) throw Invalid();
        int count = client.accChildCount;
        if (count < 2 || count > 503 || count != original.Total) throw Invalid();
        var slots = new object[count + 1];
        try
        {
            Check();
            var children = Exact(client, count, slots);
            BoundSite(table, client);
            reply.Begin(table.ToInt64(), children);
            bool header = false;
            int bars = 0, rows = 0;
            for (int i = 0; i < count; ++i)
            {
                if (i % 16 == 0) reply.Checkpoint(Sample(i));
                var row = slots[i] as Accessibility.IAccessible;
                if (row == null) throw Invalid();
                slots[i] = null;
                try
                {
                    int role = Role(row, 0);
                    if (role == 3)
                    {
                        if (++bars > 2) throw Invalid();
                        reply.Item(i, role, null, new int[0]);
                        continue;
                    }
                    if (role != 28 || (!header && i >= 4) || (header && ++rows > 500)) throw Invalid();
                    var cells = Cells(table, row, original.Roles.Length, !header);
                    if (!header)
                    {
                        SameColumns(original, cells);
                        reply.RepeatedHeader(cells.Roles, cells.Labels);
                        header = true;
                    }
                    reply.Item(i, role, cells.Cells, cells.Roles);
                }
                finally { Release(row); }
            }
            if (!header || rows == 0) throw Invalid();
            Check();
        }
        finally { Clear(slots); }
    }

    public void Read(GingerGridReply reply)
    {
        if (System.Threading.Interlocked.Exchange(ref attempted, 1) != 0 || reply == null) throw Invalid();
        try
        {
            Image();
            var windows = Enumerate();
            var visible = new bool[windows.Count];
            var headings = new Header[windows.Count];
            Header target = null;
            for (int i = 0; i < windows.Count; ++i)
            {
                query.Check();
                var hwnd = windows[i];
                visible[i] = IsWindowVisible(hwnd);
                if (!visible[i]) continue;
                headings[i] = Heading(hwnd, reply);
                if (hwnd == table) target = headings[i];
            }
            if (target == null) throw Invalid();
            reply.VerifyTarget(table.ToInt64());
            Check();
            var client = OpenClient(table);
            try
            {
                Rows(client, target, reply);
                // A stable window list alone cannot rule out a second grid
                // that appeared at an existing handle during the scan.
                var after = Enumerate();
                if (windows.Count != after.Count) throw Invalid();
                for (int i = 0; i < after.Count; ++i)
                {
                    query.Check();
                    var hwnd = after[i];
                    if (hwnd != windows[i] || visible[i] != IsWindowVisible(hwnd)) throw Invalid();
                    if (!visible[i]) continue;
                    var current = Heading(hwnd, null);
                    if (current == null && headings[i] == null) continue;
                    SameColumns(headings[i], current);
                    if (hwnd == table && current.Total != target.Total) throw Invalid();
                }
                Image();
                BoundSite(table, client);
                if (Role(client, 0) != 24) throw Invalid();
                int countAfter = client.accChildCount;
                var site = BoundSite(table, client);
                if (countAfter != target.Total) throw Invalid();
                reply.Complete(countAfter, site, windows.Count + 1);
            }
            finally { Release(client); }
        }
        catch (System.Exception) { throw Invalid(); }
    }
}
