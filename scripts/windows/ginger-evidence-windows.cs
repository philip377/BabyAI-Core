// Shared Windows metadata checks. Neither data-cell values nor document
// fields belong to this adapter. Each worker compiles exactly one provider.
public abstract class GingerEvidenceWindows : System.IDisposable
{
    private const uint Root = 2, ClientObject = 0xfffffffc;
    protected static System.InvalidOperationException Invalid()
    {
        return new System.InvalidOperationException("Ginger observation unavailable.");
    }

    protected readonly GingerObservationQuery query;
    protected readonly System.IntPtr main, table;
    private readonly Microsoft.Win32.SafeHandles.SafeProcessHandle handle;
    private readonly System.Diagnostics.Process process;
    private readonly uint pid;
    private readonly long started;
    private readonly bool x86;
    private string imageName, tableClass;
    private readonly System.Text.StringBuilder classBuffer = new System.Text.StringBuilder(513);
    private long virtualBytes;

    protected GingerEvidenceWindows(GingerObservationQuery q)
    {
        q.Check();
        query = q;
        main = new System.IntPtr(q.Main); table = new System.IntPtr(q.Table);
        pid = (uint)q.ProcessId; started = q.Started; x86 = q.Is32Bit;
        handle = OpenProcess(0x1000, false, pid);
        try
        {
            if (handle.IsInvalid) throw Invalid();
            Live();
            process = System.Diagnostics.Process.GetProcessById(q.ProcessId);
            Check();
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        if (process != null) process.Dispose();
        handle.Dispose();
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

    protected void Image()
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
        imageName = path.Substring(slash + 1);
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

    private string StableClass()
    {
        var name = classBuffer;
        name.Clear();
        int size = GetClassNameW(table, name, name.Capacity);
        if (size <= 0 || size >= name.Capacity - 1 || size != name.Length) throw Invalid();
        if (tableClass == null) tableClass = name.ToString();
        if (size != tableClass.Length) throw Invalid();
        for (int i = 0; i < size; i++) if (name[i] != tableClass[i]) throw Invalid();
        return tableClass;
    }

    protected void Quick()
    {
        Live();
        Owner(main); Owner(table);
        if (GetAncestor(main, Root) != main || GetAncestor(table, Root) != main || !IsChild(main, table) ||
            !IsWindowVisible(main) || !IsWindowVisible(table) || !IsWindowEnabled(main) ||
            !IsWindowEnabled(table) || IsIconic(main) || GetLastActivePopup(main) != main ||
            GetForegroundWindow() != main) throw Invalid();
        StableClass();
        query.Check();
    }

    protected void Check()
    {
        Live();
        if (x86)
        {
            process.Refresh();
            virtualBytes = process.VirtualMemorySize64;
            if (virtualBytes <= 0 || virtualBytes >= 1792L * 1024 * 1024) throw Invalid();
        }
        Quick();
    }

    protected GingerGridSample Sample(int index)
    {
        Check();
        if (imageName == null) throw Invalid();
        long creation, exit, kernel, user;
        uint code;
        bool wow;
        if (!GetProcessTimes(handle, out creation, out exit, out kernel, out user) ||
            !GetExitCodeProcess(handle, out code) || !IsWow64Process(handle, out wow)) throw Invalid();
        var sample = new GingerGridSample {
            Index = index, ProcessId = (int)GetProcessId(handle),
            Started = System.DateTime.FromFileTimeUtc(creation).Ticks,
            ImageName = imageName, Running = code == 259,
            Is32Bit = !System.Environment.Is64BitOperatingSystem || wow, VirtualBytes = virtualBytes,
            Main = GetAncestor(table, Root).ToInt64(), Table = table.ToInt64(),
            MainPid = (int)Owner(main), TablePid = (int)Owner(table),
            Foreground = GetForegroundWindow().ToInt64(), Popup = GetLastActivePopup(main).ToInt64(),
            MainVisible = IsWindowVisible(main), MainEnabled = IsWindowEnabled(main),
            Minimized = IsIconic(main), Child = IsChild(main, table),
            TableVisible = IsWindowVisible(table), TableEnabled = IsWindowEnabled(table),
            TableClass = StableClass()
        };
        Quick();
        return sample;
    }

    protected GingerGridSite SiteOf(System.IntPtr hwnd)
    {
        Quick();
        var site = new GingerGridSite(hwnd.ToInt64(), GetAncestor(hwnd, Root).ToInt64(),
            (int)Owner(hwnd), IsWindowVisible(hwnd), IsChild(main, hwnd));
        if (hwnd == main || site.Main != main.ToInt64() || !site.Visible || !site.Child) throw Invalid();
        return site;
    }

    protected GingerGridSite BoundSite(System.IntPtr hwnd, Accessibility.IAccessible client)
    {
        Check();
        SiteOf(hwnd);
        System.IntPtr actual;
        if (WindowFromAccessibleObject(client, out actual) != 0 || actual != hwnd) throw Invalid();
        return SiteOf(actual);
    }

    protected Accessibility.IAccessible OpenClient(System.IntPtr hwnd)
    {
        Check();
        SiteOf(hwnd);
        var iid = typeof(Accessibility.IAccessible).GUID;
        Accessibility.IAccessible client = null;
        try
        {
            if (AccessibleObjectFromWindow(hwnd, ClientObject, ref iid, out client) != 0 || client == null)
                throw Invalid();
            SiteOf(hwnd);
            return client;
        }
        catch { Release(client); throw; }
    }

    protected System.Collections.Generic.List<System.IntPtr> Enumerate()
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

    protected static void Release(object value)
    {
        if (value != null && System.Runtime.InteropServices.Marshal.IsComObject(value))
            System.Runtime.InteropServices.Marshal.ReleaseComObject(value);
    }

    protected static int Bits(object raw)
    {
        try
        {
            if (raw is int && (int)raw >= 0) return (int)raw;
            if (raw is uint && (uint)raw <= int.MaxValue) return (int)(uint)raw;
            throw Invalid();
        }
        finally { Release(raw); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true,
        CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassNameW(System.IntPtr hwnd, System.Text.StringBuilder text, int length);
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
    protected static extern bool IsWindowVisible(System.IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(System.IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(System.IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    protected static extern bool IsChild(System.IntPtr parent, System.IntPtr child);
    [System.Runtime.InteropServices.DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(System.IntPtr hwnd, uint id, ref System.Guid iid,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Interface)]
        out Accessibility.IAccessible accessible);
    [System.Runtime.InteropServices.DllImport("oleacc.dll")]
    private static extern int WindowFromAccessibleObject(Accessibility.IAccessible accessible, out System.IntPtr hwnd);
}
