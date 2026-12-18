// Isolated, read-only provider. There is no desktop fallback: a bitmap can
// originate only from the DC of one of three independently discovered children.
public sealed class GingerTabsSource : GingerEvidenceWindows
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    private sealed class Tab
    {
        public IntPtr Handle, Parent;
        public string ClassName;
        public int X, Y, Width, Height;

        public bool Same(Tab other)
        {
            return Handle == other.Handle && Parent == other.Parent && ClassName == other.ClassName &&
                X == other.X && Y == other.Y && Width == other.Width && Height == other.Height;
        }

        public bool Adjacent(Tab next)
        {
            long gap = (long)next.X - X - Width;
            return Parent == next.Parent && Y == next.Y && Height == next.Height &&
                Math.Abs(Width - next.Width) <= 4 && gap >= 0 && gap <= 4;
        }
    }

    private sealed class Screen
    {
        public IntPtr Monitor;
        public int Displays, Scale, Left, Top, Width, Height;

        public bool Same(Screen other)
        {
            return Monitor == other.Monitor && Displays == other.Displays && Scale == other.Scale &&
                Left == other.Left && Top == other.Top && Width == other.Width && Height == other.Height;
        }
    }

    private Screen screen;
    private Tab[] tabs;
    private readonly StringBuilder name = new StringBuilder(513);

    public GingerTabsSource(GingerObservationQuery q) : base(q) { }

    public void Read(GingerTabsReply reply)
    {
        if (reply == null || screen != null) throw Invalid();
        Image();
        screen = Display();
        tabs = Discover();
        Capture(reply, 0);
        reply.Recognize(VerifyLayout);
        Capture(reply, 1);
        VerifyLayout();
        reply.Finish(Sample(2));
    }

    private Screen Display()
    {
        Quick();
        var current = new Screen {
            Monitor = MonitorFromWindow(main, 0), Displays = GetSystemMetrics(80),
            Left = GetSystemMetrics(76), Top = GetSystemMetrics(77),
            Width = GetSystemMetrics(78), Height = GetSystemMetrics(79)
        };
        if (current.Displays != 1 || current.Monitor == IntPtr.Zero ||
            GetScaleFactorForMonitor(current.Monitor, out current.Scale) != 0 || current.Scale != 100 ||
            GetDpiForWindow(main) != 96 || current.Width < 2 || current.Height < 2 ||
            (long)current.Left + current.Width > int.MaxValue || (long)current.Top + current.Height > int.MaxValue)
            throw Invalid();
        return current;
    }

    private Tab Candidate(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd)) return null;
        name.Clear();
        int length = GetClassNameW(hwnd, name, name.Capacity);
        if (length <= 0 || length >= name.Capacity - 1 || length != name.Length) throw Invalid();
        string cls = name.ToString();
        if (!cls.StartsWith("WindowsForms10.Window.", StringComparison.Ordinal)) return null;
        Rect r;
        if (!GetWindowRect(hwnd, out r)) throw Invalid();
        long w = (long)r.Right - r.Left, h = (long)r.Bottom - r.Top;
        if (w < 150 || w > 4096 || h < 16 || h > 40) return null;
        var parent = GetParent(hwnd);
        if (parent == IntPtr.Zero || parent == hwnd) throw Invalid();
        return new Tab { Handle = hwnd, Parent = parent, ClassName = cls, X = r.Left, Y = r.Top,
            Width = (int)w, Height = (int)h };
    }

    private Tab[] Discover()
    {
        var candidates = new System.Collections.Generic.List<Tab>();
        foreach (var hwnd in Enumerate())
        {
            query.Check();
            var tab = Candidate(hwnd);
            if (tab != null) candidates.Add(tab);
        }
        candidates.Sort(delegate(Tab a, Tab b) {
            int order = a.Parent.ToInt64().CompareTo(b.Parent.ToInt64());
            if (order == 0) order = a.Y.CompareTo(b.Y);
            if (order == 0) order = a.Height.CompareTo(b.Height);
            return order == 0 ? a.X.CompareTo(b.X) : order;
        });
        Tab[] found = null;
        for (int i = 2; i < candidates.Count; ++i)
        {
            var a = candidates[i - 2];
            var b = candidates[i - 1];
            var c = candidates[i];
            if (!a.Adjacent(b) || !b.Adjacent(c) || Math.Abs(a.Width - c.Width) > 4) continue;
            if (found != null) throw Invalid();
            // A fourth peer at the same height makes the group ambiguous,
            // even if its gap from the other three happens to be larger.
            foreach (var peer in candidates)
            {
                if (peer == a || peer == b || peer == c) continue;
                if (peer.Parent == a.Parent && peer.Y == a.Y && peer.Height == a.Height &&
                    (Math.Abs(peer.Width - a.Width) <= 4 || Math.Abs(peer.Width - b.Width) <= 4 ||
                     Math.Abs(peer.Width - c.Width) <= 4)) throw Invalid();
            }
            found = new[] { a, b, c };
        }
        Check();
        if (found == null) throw Invalid();
        return found;
    }

    private void VerifyLayout()
    {
        Check();
        if (!screen.Same(Display())) throw Invalid();
        var current = Discover();
        for (int i = 0; i < 3; ++i)
        {
            if (!tabs[i].Same(current[i])) throw Invalid();
            Surface(tabs[i]);
            Coverage(tabs[i]);
        }
        Check();
    }

    private void Surface(Tab t)
    {
        Quick();
        if (t.Handle.ToInt64() <= 0 || t.Parent.ToInt64() <= 0 || t.Handle == main ||
            t.Handle == table || t.Parent == table || t.Handle == t.Parent ||
            !screen.Same(Display()) || MonitorFromWindow(t.Handle, 0) != screen.Monitor ||
            GetDpiForWindow(t.Handle) != 96 || GetDpiForWindow(t.Parent) != 96 ||
            t.X < screen.Left || t.Y < screen.Top || (long)t.X + t.Width > (long)screen.Left + screen.Width ||
            (long)t.Y + t.Height > (long)screen.Top + screen.Height) throw Invalid();
        SiteOf(t.Handle);
        if (t.Parent != main) SiteOf(t.Parent);
        var actual = Candidate(t.Handle);
        if (actual == null || !t.Same(actual)) throw Invalid();
        if (WindowFromPoint(new Point { X = t.X + t.Width / 2, Y = t.Y + t.Height / 2 }) != t.Handle)
            throw Invalid();
        for (int corner = 0; corner < 4; ++corner)
        {
            var point = new Point {
                X = t.X + ((corner & 1) == 0 ? 2 : t.Width - 3),
                Y = t.Y + ((corner & 2) == 0 ? 2 : t.Height - 3)
            };
            if (WindowFromPoint(point) != t.Handle) throw Invalid();
        }
        Quick();
    }

    // Five hit tests cannot rule out thin overlays. Follow the actual z-order
    // all the way to the foreground form, including its top-level siblings.
    private void Coverage(Tab t)
    {
        IntPtr child = t.Handle;
        if (GetTopWindow(child) != IntPtr.Zero) throw Invalid();
        long right = (long)t.X + t.Width, bottom = (long)t.Y + t.Height;
        for (int depth = 0; depth < 32; ++depth)
        {
            Quick();
            IntPtr parent = child == main ? IntPtr.Zero : GetParent(child);
            if (depth == 0 && parent != t.Parent) throw Invalid();
            Rect r;
            if (child != main)
            {
                if (parent == IntPtr.Zero || parent == child || parent == table) throw Invalid();
                if (parent != main) SiteOf(parent);
                if (!GetWindowRect(parent, out r) || r.Left > t.X || r.Top > t.Y ||
                    r.Right < right || r.Bottom < bottom) throw Invalid();
            }
            IntPtr above = GetTopWindow(parent);
            for (int n = 0; above != child; ++n)
            {
                if (above == IntPtr.Zero || n >= 512) throw Invalid();
                if ((n & 31) == 0) query.Check();
                if (IsWindowVisible(above))
                {
                    if (!GetWindowRect(above, out r) || r.Right < r.Left || r.Bottom < r.Top ||
                        (r.Left < right && r.Right > t.X && r.Top < bottom && r.Bottom > t.Y)) throw Invalid();
                }
                above = GetWindow(above, 2); // GW_HWNDNEXT
            }
            if (child == main) return;
            child = parent;
        }
        throw Invalid();
    }

    private void VerifySource(Tab t, IntPtr dc)
    {
        Check();
        Surface(t);
        Coverage(t);
        Point origin;
        Rect clip;
        // BitBlt clips only the destination. Require a single, complete
        // source region and the verified child origin on both sides.
        if (WindowFromDC(dc) != t.Handle || !GetDCOrgEx(dc, out origin) ||
            origin.X != t.X || origin.Y != t.Y || GetClipBox(dc, out clip) != 2 ||
            clip.Left != 0 || clip.Top != 0 || clip.Right != t.Width || clip.Bottom != t.Height)
            throw Invalid();
        Surface(t);
    }

    private void Capture(GingerTabsReply reply, int index)
    {
        VerifyLayout();
        reply.Begin(Sample(index), screen.Displays, screen.Scale, screen.Left, screen.Top, screen.Width, screen.Height);
        foreach (var t in tabs)
        {
            Check();
            Surface(t);
            using (var bitmap = new System.Drawing.Bitmap(t.Width, t.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                // DCX_WINDOW | DCX_CACHE | DCX_CLIPCHILDREN | DCX_CLIPSIBLINGS
                IntPtr dc = GetDCEx(t.Handle, IntPtr.Zero, 0x1B);
                if (dc == IntPtr.Zero) throw Invalid();
                try
                {
                    using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                    {
                        IntPtr dest = graphics.GetHdc();
                        try
                        {
                            VerifySource(t, dc);
                            if (!BitBlt(dest, 0, 0, t.Width, t.Height, dc, 0, 0, 0x00CC0020)) throw Invalid();
                            VerifySource(t, dc);
                        }
                        finally { graphics.ReleaseHdc(dest); }
                    }
                }
                finally { if (ReleaseDC(t.Handle, dc) != 1) throw Invalid(); }
                var site = SiteOf(t.Handle);
                var parent = t.Parent == main ? null : SiteOf(t.Parent);
                Surface(t);
                reply.Frame(site.Handle, t.Parent.ToInt64(), site.Main, site.ProcessId,
                    parent == null ? query.ProcessId : parent.ProcessId, t.ClassName,
                    t.X, t.Y, t.Width, t.Height, site.Visible,
                    parent == null ? IsWindowVisible(main) : parent.Visible, true, true, bitmap);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, StringBuilder text, int length);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect bounds);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetTopWindow(IntPtr parent);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("shcore.dll")]
    private static extern int GetScaleFactorForMonitor(IntPtr monitor, out int scale);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetDCEx(IntPtr hwnd, IntPtr region, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr WindowFromDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool GetDCOrgEx(IntPtr dc, out Point origin);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern int GetClipBox(IntPtr dc, out Rect clip);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, uint operation);
}
