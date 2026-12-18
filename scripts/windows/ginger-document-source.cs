// C# 5. The host owns the hard deadline for blocking accessibility calls.
// No ambient target discovery, retries, or output outside the typed reply.
public static class GingerDocumentSource
{
    private const string Number = "\u043d\u043e\u043c\u0435\u0440";
    private const string Supplier = "\u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a";
    private const uint Root = 2, ClientObject = 0xfffffffc;
    private static System.InvalidOperationException Invalid()
    {
        return new System.InvalidOperationException("Document identity unavailable.");
    }

    public static void Read(GingerDocumentQuery q, GingerDocumentReply reply)
    {
        try
        {
            q.Check();
            if (reply == null || q.ProcessId <= 0 || q.Started <= 0 ||
                q.Started > System.DateTime.UtcNow.Ticks || q.Main <= 0 || q.Table <= 0 || q.Main == q.Table)
                throw Invalid();
            using (var handle = OpenProcess(0x1000, false, (uint)q.ProcessId))
            {
                if (handle.IsInvalid) throw Invalid();
                q.Check();
                using (var process = System.Diagnostics.Process.GetProcessById(q.ProcessId))
                    new Reader(q, handle, process).Run(reply);
            }
        }
        catch (System.Exception) { throw Invalid(); }
    }

    private sealed class Reader
    {
        private readonly GingerDocumentQuery query;
        private readonly Microsoft.Win32.SafeHandles.SafeProcessHandle handle;
        private readonly System.Diagnostics.Process process;
        private readonly System.IntPtr main, table;
        private readonly uint pid;
        private readonly long started;
        private readonly bool x86;

        internal Reader(GingerDocumentQuery q, Microsoft.Win32.SafeHandles.SafeProcessHandle h,
            System.Diagnostics.Process p)
        {
            query = q; handle = h; process = p;
            main = new System.IntPtr(q.Main); table = new System.IntPtr(q.Table);
            pid = (uint)q.ProcessId; started = q.Started; x86 = q.Is32Bit;
        }

        private void Live()
        {
            query.Check();
            long creation, exit, kernel, user;
            uint code;
            bool wow;
            if (GetProcessId(handle) != pid ||
                !GetProcessTimes(handle, out creation, out exit, out kernel, out user) || creation <= 0 ||
                System.DateTime.FromFileTimeUtc(creation).Ticks != started ||
                !GetExitCodeProcess(handle, out code) || code != 259 ||
                !IsWow64Process(handle, out wow) || (!System.Environment.Is64BitOperatingSystem || wow) != x86)
                throw Invalid();
        }

        private void Image()
        {
            Check();
            var name = new System.Text.StringBuilder(32768);
            int length = name.Capacity;
            if (!QueryFullProcessImageNameW(handle, 0, name, ref length) ||
                length <= 0 || length >= name.Capacity || length != name.Length) throw Invalid();
            string path = name.ToString();
            int slash = path.LastIndexOf('\\');
            if (slash < 0 || !string.Equals(path.Substring(slash + 1), "Ginger4.exe",
                System.StringComparison.OrdinalIgnoreCase)) throw Invalid();
            Check();
            process.Refresh();
            if (process.MainWindowHandle != main) throw Invalid();
            Check();
        }

        private uint Owner(System.IntPtr hwnd)
        {
            uint owner;
            if (GetWindowThreadProcessId(hwnd, out owner) == 0 || owner != pid) throw Invalid();
            return owner;
        }

        private void Windows()
        {
            Owner(main); Owner(table);
            if (GetAncestor(main, Root) != main || GetAncestor(table, Root) != main || !IsChild(main, table) ||
                !IsWindowVisible(main) || !IsWindowVisible(table) || !IsWindowEnabled(main) ||
                !IsWindowEnabled(table) || IsIconic(main) || GetLastActivePopup(main) != main ||
                GetForegroundWindow() != main) throw Invalid();
        }

        private void Check()
        {
            Live();
            Windows();
            if (x86)
            {
                process.Refresh();
                long bytes = process.VirtualMemorySize64;
                if (bytes <= 0 || bytes >= 1792L * 1024 * 1024) throw Invalid();
                Live();
                Windows();
            }
            query.Check();
        }

        private sealed class Site
        {
            internal System.IntPtr Hwnd, Main;
            internal int Pid;
            internal bool Visible, Child;
        }

        private Site FieldSite(System.IntPtr hwnd)
        {
            Check();
            var site = new Site {
                Hwnd = hwnd, Main = GetAncestor(hwnd, Root), Pid = (int)Owner(hwnd),
                Visible = IsWindowVisible(hwnd), Child = IsChild(main, hwnd)
            };
            if (hwnd == main || hwnd == table || IsChild(table, hwnd) || site.Main != main ||
                !site.Visible || !site.Child) throw Invalid();
            return site;
        }

        private System.Collections.Generic.List<System.IntPtr> Enumerate()
        {
            Check();
            var all = new System.Collections.Generic.List<System.IntPtr>(600);
            bool truncated = false;
            EnumProc callback = delegate(System.IntPtr hwnd, System.IntPtr ignored) {
                // Include the main window in the 600-window budget. Never
                // throw through an unmanaged enumeration callback.
                if (all.Count >= 599 || hwnd == System.IntPtr.Zero || hwnd == main || all.Contains(hwnd))
                {
                    truncated = true;
                    return false;
                }
                all.Add(hwnd);
                return true;
            };
            if (!EnumChildWindows(main, callback, System.IntPtr.Zero) || truncated || !all.Contains(table))
                throw Invalid();
            Check();
            return all;
        }

        private static void Release(object value)
        {
            if (value != null && System.Runtime.InteropServices.Marshal.IsComObject(value))
                System.Runtime.InteropServices.Marshal.ReleaseComObject(value);
        }

        private static int Bits(object raw)
        {
            try
            {
                if (raw is int && (int)raw >= 0) return (int)raw;
                if (raw is uint && (uint)raw <= int.MaxValue) return (int)(uint)raw;
                throw Invalid();
            }
            finally { Release(raw); }
        }

        private Site Bound(System.IntPtr hwnd, Accessibility.IAccessible client)
        {
            FieldSite(hwnd);
            System.IntPtr actual;
            if (WindowFromAccessibleObject(client, out actual) != 0 || actual != hwnd) throw Invalid();
            return FieldSite(actual);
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
            var iid = typeof(Accessibility.IAccessible).GUID;
            Accessibility.IAccessible client = null;
            try
            {
                if (AccessibleObjectFromWindow(hwnd, ClientObject, ref iid, out client) != 0 || client == null)
                    throw Invalid();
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
                reply.Field(before.Hwnd.ToInt64(), before.Main.ToInt64(), before.Pid, before.Visible, before.Child,
                    after.Hwnd.ToInt64(), after.Main.ToInt64(), after.Pid, after.Visible, after.Child, role, label, value);
                return key;
            }
            finally { Release(client); }
        }

        internal void Run(GingerDocumentReply reply)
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

    private delegate bool EnumProc(System.IntPtr hwnd, System.IntPtr parameter);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetProcessId(Microsoft.Win32.SafeHandles.SafeProcessHandle process);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(Microsoft.Win32.SafeHandles.SafeProcessHandle process,
        out long creation, out long exit, out long kernel, out long user);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out uint code);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool IsWow64Process(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out bool wow);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", ExactSpelling = true,
        CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(Microsoft.Win32.SafeHandles.SafeProcessHandle process,
        uint flags, System.Text.StringBuilder path, ref int length);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumChildWindows(System.IntPtr parent, EnumProc callback, System.IntPtr parameter);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(System.IntPtr hwnd, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern System.IntPtr GetAncestor(System.IntPtr hwnd, uint flag);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern System.IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern System.IntPtr GetLastActivePopup(System.IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(System.IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(System.IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(System.IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsChild(System.IntPtr parent, System.IntPtr child);
    [System.Runtime.InteropServices.DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(System.IntPtr hwnd, uint id, ref System.Guid iid,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Interface)]
        out Accessibility.IAccessible accessible);
    [System.Runtime.InteropServices.DllImport("oleacc.dll")]
    private static extern int WindowFromAccessibleObject(Accessibility.IAccessible accessible, out System.IntPtr hwnd);
}
