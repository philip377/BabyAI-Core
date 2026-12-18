# Guarded UI navigation. No guessed coordinates, text entry or direct server writes.
[CmdletBinding()]
param(
    [ValidateSet('Inspect', 'OpenPrices', 'ReadPrices', 'SelectFirstIncluded', 'OpenMatching', 'InspectMatching', 'OpenSelectedPrice', 'ReadSelectedProduct', 'ReadMatchingCandidates', 'SelectNextIncluded', 'SelectNextProduct')][string]$Mode = 'Inspect',
    [switch]$ConfirmNavigation,
    [string]$AfterPriceNumber
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName Accessibility
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName Microsoft.VisualBasic
# Resolve framework references absolutely: the installed self-contained .NET app
# contains System*.dll facades incompatible with the Windows PowerShell compiler.
$frameworkDirectory = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
Add-Type -ReferencedAssemblies @((Join-Path $frameworkDirectory 'System.dll'), (Join-Path $frameworkDirectory 'System.Core.dll'), [Accessibility.IAccessible].Assembly.Location, [Microsoft.VisualBasic.Interaction].Assembly.Location, [Drawing.Bitmap].Assembly.Location) -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Accessibility;

public sealed class GingerUiBusyException : InvalidOperationException {
    public GingerUiBusyException() : base("Ginger UI is not responding; further input blocked") { }
    public GingerUiBusyException(int error,long elapsed) : base("Ginger UI is not responding; further input blocked (WM_NULL, win32="+error+", elapsed_ms="+elapsed+")") { }
}
public sealed class GingerProductReadStoppedException : InvalidOperationException {
    public GingerProductReadStoppedException(string message) : base(message) { }
    internal static GingerProductReadStoppedException AccessibilityFailure() {
        return new GingerProductReadStoppedException("Ginger accessibility call failed (0x80010100)") {
            HResult=unchecked((int)0x80010100)
        };
    }
    public static bool IsTerminal(Exception cause) {
        return cause is GingerProductReadStoppedException || cause.HResult==unchecked((int)0x80010100);
    }
}
public sealed class GingerCandidateLimitException : InvalidOperationException {
    public long ObservedCount { get; private set; }
    public GingerCandidateLimitException(long count)
        : base("Candidate read limit exceeded: observed "+count+", maximum 256") {
        ObservedCount=count;
    }
}
// A transient read state, never evidence of an empty list or permission to replay input.
public sealed class GingerSearchPendingException : InvalidOperationException {
    public GingerSearchPendingException(string message) : base(message) { }
}
public sealed class GingerMenuNode {
    public IAccessible Owner;
    public object Child;
    public string Name;
    public string Path;
    public int State; public int Role;
}

public sealed class GingerPriceRow {
    internal IAccessible Target;
    internal IAccessible RowTarget;
    public int Position;
    public string Number;
    public string Supplier;
    public string Date;
    public bool Included;
    public bool Selected;
    public bool SupplierFocused;
}
public sealed class GingerPriceSnapshot {
    public long TableHandle;
    public GingerPriceRow[] Rows;
    public bool IdentityVerified = false;
    public bool CanWrite = false;
    public GingerPriceRow[] Queue { get { return Array.FindAll(Rows, row => row.Included); } }
}
public sealed class GingerMatchingView {
    public string Status = "panels_not_verified";
    public long SearchRows = -1;
    public long ProductRows = -1;
    public bool CanMatch = false;
}
public sealed class GingerTabCandidate {
    public long Handle,Parent;
    public int X,Y,Width,Height;
}
public sealed class GingerCatalogueCandidate {
    public int ObservedPosition;
    public string Title, DescriptionText;
    public bool Selected;
    public string DefaultAction;
    public int StateImage;
    public int[] Bounds;
    internal IAccessible ActionOwner;
    internal object ActionChild;
    public bool? Checked; // Only exposed by checkbox rows; never inferred from label text.
    public bool IdentityVerified=false;
}
public sealed class GingerCandidateSnapshot {
    public GingerSelectedProduct Source;
    public long PanelHandle;
    public GingerCatalogueCandidate[] Candidates;
    public bool IdentityVerified=false, CanMatch=false, SearchCompletionVerified=false;
}
public sealed class GingerSearchContext {
    // Raw UI text only; search rows do not prove query completion or product identity.
    public GingerCandidateSnapshot SearchWords, Products;
    public bool QueryWordsMatchSource; // Lexical evidence only, not completion or identity.
    public bool CanMatch=false, SearchCompletionVerified=false;
}
public sealed class GingerFilterOnlyContext {
    // No product contents are observed here. This can only prepare additive filters.
    public GingerCandidateSnapshot SearchWords;
    public long ProductPanelHandle, ProductRows;
    public bool QueryWordsMatchSource;
    public bool CanMatch=false, SearchCompletionVerified=false;
}
public sealed class GingerSelectionEvidence {
    public long TableHandle;
    public int Position, RowState;
    public int[] CellStates;
    public string DocumentNumber, Supplier;
    public bool CanWrite=false;
}
public sealed class GingerProductRow {
    public GingerSelectedProduct Observation;
    public bool Selected;
    internal IAccessible Target;
}
public sealed class GingerProductBaseline {
    public readonly GingerProductRow[] Rows;
    public readonly GingerSelectedProduct Source;
    public readonly bool CanWrite=false,CanMatch=false;
    internal GingerProductBaseline(GingerProductRow[] rows,GingerSelectedProduct source) {
        Rows=rows; Source=source;
    }
}
public sealed class GingerSelectedProduct {
    public long TableHandle;
    public int ObservedRowPosition;
    public string DocumentNumber, Supplier, Title, PriceText, LinkedProductText;
    public bool IdentityVerified=false, CanMatch=false;
}
public sealed class GingerPriceDocument {
    public string Number,Supplier;
    public bool CanWrite=false;
}

public static class GingerMenuAccess {
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X; public int Y; }
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd,ref Point point);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd,ref Point point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd,int command);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X,Y; public uint Data,Flags,Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public MouseInput Mouse; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count,Input[] input,int size);
    [StructLayout(LayoutKind.Sequential)] private struct Rectangle { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out Rectangle rect);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent,IntPtr child);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll",ExactSpelling=true)] private static extern int GetWindowLongW(IntPtr hwnd,int index);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    [DllImport("shcore.dll")] private static extern int GetScaleFactorForMonitor(IntPtr monitor,out int scale);
    private static void RequireInputScale(IntPtr root) {
        int scale;
        if(GetSystemMetrics(80)!=1 || GetScaleFactorForMonitor(MonitorFromWindow(root,2),out scale)!=0 || scale!=100)
            throw new InvalidOperationException("Pointer navigation currently requires one display at 100 percent scale");
    }
    private delegate bool EnumProc(IntPtr hwnd, IntPtr unused);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr root, EnumProc callback, IntPtr unused);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr root);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr SendMessageTimeoutW(
        IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam,uint flags,uint timeout,out IntPtr result);
    [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);
    [DllImport("oleacc.dll")] private static extern int WindowFromAccessibleObject(IAccessible accessible, out IntPtr hwnd);
    [DllImport("oleacc.dll")] private static extern int AccessibleChildren(IAccessible parent, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=2)] object[] children, out int obtained);

    public static string Normalize(string value) {
        return (value ?? "").Replace("&", "").Trim().ToLowerInvariant();
    }
    public static void RequireWindow(IntPtr root, uint process) {
        // Retry only WM_NULL. Never replay a navigation or matching action.
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        for (int attempt = 0; ; attempt++) {
            uint owner;
            if (root == IntPtr.Zero || process == 0 || GetWindowThreadProcessId(root, out owner) == 0 || owner != process)
                throw new InvalidOperationException("Ginger window changed");
            IntPtr response;
            uint timeout=attempt==0 ? 200u : (attempt==1 ? 600u : 1500u);
            if (SendMessageTimeoutW(root,0,IntPtr.Zero,IntPtr.Zero,2,timeout,out response) != IntPtr.Zero)
                break;
            if (attempt == 2)
                throw new GingerUiBusyException(Marshal.GetLastWin32Error(),elapsed.ElapsedMilliseconds);
            System.Threading.Thread.Sleep(100);
        }
        IntPtr popup = GetLastActivePopup(root);
        if (popup != root && popup != IntPtr.Zero && IsWindowVisible(popup))
            throw new InvalidOperationException("A modal or owned window requires attention");
    }
    private static List<IntPtr> Windows(IntPtr root, uint process) {
        RequireWindow(root, process);
        List<IntPtr> windows = new List<IntPtr>();
        windows.Add(root);
        bool limited = false;
        EnumProc callback = delegate(IntPtr hwnd, IntPtr unused) {
            if (windows.Count >= 600) { limited = true; return false; }
            windows.Add(hwnd); return true;
        };
        EnumChildWindows(root, callback, IntPtr.Zero);
        if (limited) throw new InvalidOperationException("Window enumeration truncated");
        return windows;
    }
    // EnumChildWindows is a point-in-time list. A handle can be detached or
    // reused while the root still belongs to the expected Ginger process.
    private static void RequireReadOwner(IntPtr root,uint process,IntPtr hwnd) {
        uint owner;
        if(root==IntPtr.Zero || hwnd==IntPtr.Zero || process==0 ||
           GetWindowThreadProcessId(hwnd,out owner)==0 || owner!=process ||
           (hwnd!=root && !IsChild(root,hwnd)) || !IsWindowVisible(hwnd))
            throw new GingerProductReadStoppedException("Ginger process changed during product read");
    }
    // oleacc can report RPC_E_SYS_CALL_FAILED as a return value instead of a
    // COMException. Never turn this failure into a missing window or empty list.
    private static int CheckAccessibilityResult(int hr) {
        if(hr==unchecked((int)0x80010100))
            throw GingerProductReadStoppedException.AccessibilityFailure();
        return hr;
    }
    // MSAA exposes state as a bit mask. Convert.ToInt32(null) would mean a
    // definite unselected/enabled cell, which is not evidence we actually have.
    private static int RequireAccessibleState(object raw) {
        if(raw is int && (int)raw>=0) return (int)raw;
        if(raw is uint && (uint)raw<=Int32.MaxValue) return (int)(uint)raw;
        throw new GingerProductReadStoppedException("Ginger accessibility state unavailable");
    }
    private static IAccessible Client(IntPtr hwnd) {
        Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        IAccessible value;
        return CheckAccessibilityResult(AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out value)) >= 0 ? value : null;
    }
    private static void Walk(IAccessible owner, object child, string ancestors, int depth, List<GingerMenuNode> nodes) {
        if (depth > 20 || nodes.Count >= 2000) throw new InvalidOperationException("Accessibility enumeration truncated");
        string name = owner.get_accName(child) ?? "";
        int role = Convert.ToInt32(owner.get_accRole(child));
        int state = RequireAccessibleState(owner.get_accState(child));
        string path = ancestors;
        if (role == 12) path = ancestors.Length == 0 ? Normalize(name) : ancestors + "/" + Normalize(name);
        nodes.Add(new GingerMenuNode { Owner=owner, Child=child, Name=name, Path=path, State=state, Role=role });
        if (!(child is int) || (int)child != 0) return;
        int count = owner.accChildCount;
        if (count < 0 || count > 2000 - nodes.Count) throw new InvalidOperationException("Invalid child count");
        if (count == 0) return;
        object[] children = new object[count]; int obtained;
        if (CheckAccessibilityResult(AccessibleChildren(owner, 0, count, children, out obtained)) < 0 || obtained != count)
            throw new InvalidOperationException("Incomplete accessibility read");
        foreach (object item in children) {
            IAccessible nested = item as IAccessible;
            if (nested != null) Walk(nested, 0, path, depth + 1, nodes);
            else if (item is int && (int)item > 0) Walk(owner, item, path, depth + 1, nodes);
            else throw new InvalidOperationException("Unknown accessibility child");
        }
    }
    public static List<GingerMenuNode> Menu(IntPtr root, uint process) {
        List<IAccessible> roots = new List<IAccessible>();
        foreach (IntPtr hwnd in Windows(root, process)) {
            IAccessible value = Client(hwnd);
            if (value != null && Normalize(value.get_accName(0)) == "menustrip1") roots.Add(value);
        }
        if (roots.Count != 1) throw new InvalidOperationException("Expected one menuStrip1");
        List<GingerMenuNode> nodes = new List<GingerMenuNode>();
        Walk(roots[0], 0, "", 0, nodes);
        RequireWindow(root, process);
        return nodes;
    }
    public static void Invoke(IntPtr root, uint process, string path) {
        if (path != "журналы" && path != "журналы/текущие прайс-листы")
            throw new InvalidOperationException("Menu action is not allowed");
        InvokeResolved(root,process,path);
    }
    private static void InvokeResolved(IntPtr root, uint process, string path) {
        List<GingerMenuNode> matches = Menu(root, process).FindAll(n => n.Role == 12 && n.Path == path && Normalize(n.Name) == path.Substring(path.LastIndexOf('/') + 1));
        if (matches.Count != 1) throw new InvalidOperationException("Menu item is missing or ambiguous");
        GingerMenuNode item = matches[0];
        IntPtr hwnd; uint owner;
        if (WindowFromAccessibleObject(item.Owner, out hwnd) < 0 || GetWindowThreadProcessId(hwnd, out owner) == 0 || owner != process)
            throw new InvalidOperationException("Menu owner changed");
        RequireWindow(root, process);
        int state = RequireAccessibleState(item.Owner.get_accState(item.Child));
        // Unavailable, invisible or offscreen controls cannot be invoked.
        if ((state & (1 | 0x8000 | 0x10000)) != 0 || Normalize(item.Owner.get_accName(item.Child)) != Normalize(item.Name))
            throw new InvalidOperationException("Menu item changed or is unavailable");
        if (String.IsNullOrWhiteSpace(item.Owner.get_accDefaultAction(item.Child)))
            throw new InvalidOperationException("Menu exposes no default action");
        item.Owner.accDoDefaultAction(item.Child);
    }
    public static List<string[]> Headers(IntPtr root, uint process) {
        List<string[]> result = new List<string[]>();
        foreach (IntPtr hwnd in Windows(root, process)) {
            if (!IsWindowVisible(hwnd)) continue;
            RequireReadOwner(root,process,hwnd);
            IAccessible value = Client(hwnd);
            if (value == null) continue;
            if (Convert.ToInt32(value.get_accRole(0)) == 24) {
                string[] columns = TableHeaders(value);
                RequireReadOwner(root,process,hwnd);
                if (columns.Length > 0) result.Add(columns);
                continue;
            }
            // Only a visible non-grid client can need the native header fallback.
            StringBuilder name = new StringBuilder(256);
            GetClassNameW(hwnd, name, name.Capacity);
            if (!name.ToString().Contains("SysHeader32")) continue;
            RequireReadOwner(root,process,hwnd);
            List<GingerMenuNode> nodes = new List<GingerMenuNode>();
            Walk(value, 0, "", 0, nodes);
            RequireReadOwner(root,process,hwnd);
            result.Add(nodes.ConvertAll(n => n.Name).ToArray());
        }
        return result;
    }
    // DataGridView exposes an accessible header row, not a SysHeader32 HWND.
    // Inspect only the first four table children and at most 64 header cells.
    // Never recurse through data rows or read cell values.
    private static object[] FirstChildren(IAccessible parent, int limit) {
        int total = parent.accChildCount;
        if (total < 0) throw new InvalidOperationException("Invalid child count");
        int count = Math.Min(total, limit);
        if (count == 0) return new object[0];
        object[] children = new object[count]; int obtained;
        try {
            if (CheckAccessibilityResult(AccessibleChildren(parent, 0, count, children, out obtained)) < 0 || obtained != count)
                throw new InvalidOperationException("Incomplete header read");
            return children;
        } catch {
            Array.Clear(children,0,children.Length);
            throw;
        }
    }
    // The caller has already checked the count. Ask for one extra slot instead
    // of recounting and accepting a prefix if the provider grows in between.
    // S_FALSE with exactly the expected count is the only complete result.
    // An occupied spare slot contradicts the reported count, even for S_FALSE.
    private static object[] ExactChildren(IAccessible parent,int expected,string failure,object[] destination=null) {
        if(expected<1 || expected>503 || (destination!=null && destination.Length!=expected+1))
            throw new GingerProductReadStoppedException(failure);
        object[] children=destination ?? new object[expected+1];
        try {
            int obtained;
            if(CheckAccessibilityResult(AccessibleChildren(parent,0,children.Length,children,out obtained))!=1 ||
                obtained!=expected || children[expected]!=null)
                throw new GingerProductReadStoppedException(failure);
            return children;
        } catch {
            // The provider may already have filled part of the destination.
            Array.Clear(children,0,children.Length);
            throw;
        }
    }
    public static string[] TableHeaders(IAccessible table) {
        object[] prefix=FirstChildren(table,4);
        try {
            foreach (object child in prefix) {
                IAccessible row = child as IAccessible;
                if (row == null || Convert.ToInt32(row.get_accRole(0)) != 28) continue;
                int width = row.accChildCount;
                if (width < 0) throw new GingerProductReadStoppedException("Ginger header width changed");
                if (width == 0 || width > 64) continue;
                object[] cells = ExactChildren(row,width,"Ginger header width changed");
                try {
                    List<string> names = new List<string>();
                    bool headerOnly = true;
                    for (int column=0;column<width;column++) {
                        object cell = cells[column];
                        IAccessible nested = cell as IAccessible;
                        IAccessible owner = nested ?? row;
                        object id = nested != null ? (object)0 : cell;
                        int role = Convert.ToInt32(owner.get_accRole(id));
                        if (role == 26) { names.Add(""); continue; } // Preserve the corner's column offset.
                        if (role != 25) { headerOnly = false; break; }
                        names.Add(owner.get_accName(id) ?? "");
                    }
                    if (headerOnly && names.Count > 0) return names.ToArray();
                } finally { Array.Clear(cells,0,cells.Length); }
            }
        } finally { Array.Clear(prefix,0,prefix.Length); }
        return new string[0];
    }
    public static bool PricesVisible(IntPtr root, uint process) {
        int matches = 0;
        foreach (string[] header in Headers(root, process)) {
            bool supplier = false, included = false, number = false, date = false;
            foreach (string name in header) {
                supplier |= Normalize(name) == "поставщик";
                included |= Normalize(name) == "входит в сводные" || Normalize(name) == "вкл в сводный";
                number |= Normalize(name) == "номер";
                date |= Normalize(name) == "дата";
            }
            if (supplier && included && number && date) matches++;
        }
        RequireWindow(root, process);
        return matches == 1;
    }
    private static int Column(string[] headers, params string[] accepted) {
        int index = -1;
        for (int i=0; i<headers.Length; i++) {
            foreach (string label in accepted) {
                if (Normalize(headers[i]) != label) continue;
                if (index >= 0) throw new InvalidOperationException("Duplicate column");
                index = i;
            }
        }
        return index;
    }
    // Queue position is only navigation progress, never proof that products were processed.
    public static GingerPriceRow NextIncluded(GingerPriceSnapshot snapshot,string afterNumber) {
        if(snapshot==null || snapshot.Rows==null || String.IsNullOrWhiteSpace(afterNumber))
            throw new InvalidOperationException("An observed price number is required");
        HashSet<string> seen=new HashSet<string>(StringComparer.Ordinal);
        GingerPriceRow current=null, next=null;
        bool after=false;
        foreach(GingerPriceRow row in snapshot.Rows) {
            if(row==null || String.IsNullOrWhiteSpace(row.Number) || !seen.Add(row.Number))
                throw new InvalidOperationException("Ambiguous price queue");
            if(row.Number==afterNumber) {
                if(!row.Included) throw new InvalidOperationException("Previous price is no longer included");
                current=row; after=true; continue;
            }
            if(after && row.Included && next==null) next=row;
        }
        if(current==null) throw new InvalidOperationException("Previous price is missing from the queue");
        return next;
    }
    public static bool CheckedValue(string value, int state) {
        if ((state & 32) != 0 || (value != "True" && value != "False"))
            throw new InvalidOperationException("Unknown checkbox state");
        bool included = value == "True";
        if (included != ((state & 16) != 0))
            throw new InvalidOperationException("Checkbox value and state disagree");
        return included;
    }
    private static string CellValue(IAccessible cell) {
        if (cell == null || Convert.ToInt32(cell.get_accRole(0)) != 29)
            throw new InvalidOperationException("Expected a data cell");
        string value = cell.get_accValue(0);
        if (String.IsNullOrWhiteSpace(value) || value == "(null)" || value.Length > 512)
            throw new InvalidOperationException("Missing or oversized cell value");
        return value;
    }
    private static GingerPriceSnapshot ReadPricesOnce(IntPtr root, uint process) {
        GingerPriceSnapshot result = null;
        foreach (IntPtr hwnd in Windows(root, process)) {
            if (!IsWindowVisible(hwnd)) continue;
            IAccessible table = Client(hwnd);
            if (table == null || Convert.ToInt32(table.get_accRole(0)) != 24) continue;
            string[] headers = TableHeaders(table);
            int number=Column(headers,"номер"), supplier=Column(headers,"поставщик");
            int date=Column(headers,"дата"), included=Column(headers,"вкл в сводный","входит в сводные");
            if (number<0 || supplier<0 || date<0 || included<0) continue;
            if (result != null) throw new InvalidOperationException("Ambiguous price tables");
            int count=table.accChildCount;
            if (count<1 || count>503) throw new InvalidOperationException("Price table exceeds read limit");
            List<GingerPriceRow> rows=new List<GingerPriceRow>();
            HashSet<string> numbers=new HashSet<string>(StringComparer.Ordinal);
            bool seenHeader=false;
            foreach(object item in FirstChildren(table,503)) {
                IAccessible row=item as IAccessible;
                if(row==null) throw new InvalidOperationException("Unsupported table child");
                int role=Convert.ToInt32(row.get_accRole(0));
                if(role==3) continue; // Scroll bars are not data rows.
                if(role!=28 || row.accChildCount!=headers.Length)
                    throw new InvalidOperationException("Unexpected price row structure");
                object[] cells=FirstChildren(row,64);
                IAccessible n=cells[number] as IAccessible;
                if(n==null) throw new InvalidOperationException("Unreadable number cell");
                if(Convert.ToInt32(n.get_accRole(0))==25) {
                    if(seenHeader || rows.Count!=0) throw new InvalidOperationException("Unexpected header position");
                    seenHeader=true; continue;
                }
                if(!seenHeader || rows.Count>=500) throw new InvalidOperationException("Missing header or row limit exceeded");
                IAccessible s=cells[supplier] as IAccessible, d=cells[date] as IAccessible, c=cells[included] as IAccessible;
                if(s==null || d==null || c==null) throw new InvalidOperationException("Unreadable price cells");
                string num=CellValue(n);
                if(!numbers.Add(num)) throw new InvalidOperationException("Duplicate price number");
                bool selected=(RequireAccessibleState(row.get_accState(0)) & 2)!=0;
                foreach(object cell in cells) {
                    IAccessible accessible=cell as IAccessible;
                    if(accessible==null) throw new InvalidOperationException("Unreadable selection state");
                    selected |= (RequireAccessibleState(accessible.get_accState(0)) & 2)!=0;
                }
                rows.Add(new GingerPriceRow { Target=s, RowTarget=row, Position=rows.Count, Number=num, Supplier=CellValue(s), Date=CellValue(d),
                    Included=CheckedValue(CellValue(c),RequireAccessibleState(c.get_accState(0))),
                    Selected=selected, SupplierFocused=(RequireAccessibleState(s.get_accState(0)) & 4)!=0 });
            }
            if(!seenHeader || count!=table.accChildCount) throw new InvalidOperationException("Table changed during read");
            result=new GingerPriceSnapshot { TableHandle=hwnd.ToInt64(), Rows=rows.ToArray() };
        }
        RequireWindow(root,process);
        if(result==null) throw new InvalidOperationException("Price table not found");
        return result;
    }
    public static GingerPriceSnapshot ReadPrices(IntPtr root, uint process) {
        GingerPriceSnapshot a=ReadPricesOnce(root,process), b=ReadPricesOnce(root,process);
        if(a.TableHandle!=b.TableHandle || a.Rows.Length!=b.Rows.Length)
            throw new InvalidOperationException("Price snapshot changed");
        for(int i=0;i<a.Rows.Length;i++) {
            GingerPriceRow x=a.Rows[i], y=b.Rows[i];
            if(x.Number!=y.Number || x.Supplier!=y.Supplier || x.Date!=y.Date || x.Included!=y.Included || x.Selected!=y.Selected || x.SupplierFocused!=y.SupplierFocused)
                throw new InvalidOperationException("Price snapshot changed");
        }
        return b; // Observation only; never authorizes a later selection or write.
    }
    private static void SamePrices(GingerPriceSnapshot expected, GingerPriceSnapshot actual, bool selection) {
        if(expected==null || expected.TableHandle!=actual.TableHandle || expected.Rows.Length!=actual.Rows.Length)
            throw new InvalidOperationException("Price table changed; selection blocked");
        for(int i=0;i<expected.Rows.Length;i++) {
            GingerPriceRow x=expected.Rows[i], y=actual.Rows[i];
            if(x.Number!=y.Number || x.Supplier!=y.Supplier || x.Date!=y.Date || x.Included!=y.Included ||
               (selection && (x.Selected!=y.Selected || x.SupplierFocused!=y.SupplierFocused)))
                throw new InvalidOperationException("Price row changed; selection blocked");
        }
    }
    private static int[] PriceViewport(GingerPriceSnapshot snapshot) {
        int first=-1,last=-1;
        for(int i=0;i<snapshot.Rows.Length;i++) {
            GingerPriceRow row=snapshot.Rows[i];
            int state=RequireAccessibleState(row.Target.get_accState(0));
            if(row.Position!=i || (state & (1|0x8000))!=0 || (state & 0x200000)==0)
                throw new InvalidOperationException("Price viewport is not readable");
            if((state & 0x10000)!=0) continue;
            if(first<0) first=i;
            else if(last+1!=i) throw new InvalidOperationException("Discontinuous price viewport");
            last=i;
        }
        if(first<0) throw new InvalidOperationException("No visible supplier cells");
        return new[]{first,last};
    }
    // At most one verified neighbouring page, never a click on an offscreen cell.
    // Scrolling only reveals the row. Selection and opening still have separate gates.
    private static GingerPriceSnapshot RevealPricePage(IntPtr root,uint process,GingerPriceSnapshot before,
        GingerPriceRow target) {
        int[] range=PriceViewport(before);
        int size=range[1]-range[0]+1, index=target.Position;
        bool down=index>range[1];
        if(!target.Included || index<0 || index>=before.Rows.Length || before.Rows[index]!=target ||
            (index>=range[0] && index<=range[1]) || index<range[0]-size || index>range[1]+size)
            throw new InvalidOperationException("Price outside adjacent page; navigation blocked");
        IntPtr table=new IntPtr(before.TableHandle);
        IntPtr bar=DiagnosticVerticalBar(root,process,table);
        int[] current=PriceViewport(before);
        if(range[0]!=current[0] || range[1]!=current[1] || DiagnosticVerticalBar(root,process,table)!=bar)
            throw new InvalidOperationException("Price viewport changed before navigation");
        RequireForeground(root,process);
        IntPtr result;
        // WM_VSCROLL SB_PAGEDOWN / SB_PAGEUP, scoped to this grid and child bar.
        if(SendMessageTimeoutW(table,0x0115,new IntPtr(down ? 3 : 2),bar,0x23,1500,out result)==IntPtr.Zero)
            throw new InvalidOperationException("Price scroll outcome unknown; do not retry");
        GingerPriceSnapshot after=ReadPricesOnce(root,process);
        SamePrices(before,after,true);
        int[] visible=PriceViewport(after);
        if(DiagnosticVerticalBar(root,process,table)!=bar || index<visible[0] || index>visible[1] ||
            (down ? visible[0]<=range[0] : visible[0]>=range[0]))
            throw new InvalidOperationException("Price scroll unverified; do not retry");
        return after;
    }
    public static GingerPriceSnapshot SelectPrice(IntPtr root, uint process, GingerPriceSnapshot expected,
        string number, bool navigationConfirmed) {
        if(!navigationConfirmed) throw new InvalidOperationException("Navigation confirmation required");
        GingerPriceSnapshot fresh=ReadPrices(root,process);
        SamePrices(expected,fresh,true);
        GingerPriceRow[] matches=Array.FindAll(fresh.Rows,r=>r.Number==number && r.Included);
        if(matches.Length!=1) throw new InvalidOperationException("Expected one included price");
        GingerPriceRow target=matches[0];
        // Moving focus could commit an active edit: do not select while an editor is visible.
        foreach(IntPtr child in Windows(new IntPtr(fresh.TableHandle),process)) {
            StringBuilder cls=new StringBuilder(256); GetClassNameW(child,cls,cls.Capacity);
            if(IsWindowVisible(child) && cls.ToString().IndexOf("EDIT",StringComparison.OrdinalIgnoreCase)>=0)
                throw new InvalidOperationException("Finish the active table edit before navigation");
        }
        GingerPriceSnapshot last=ReadPricesOnce(root,process);
        SamePrices(fresh,last,true);
        target=Array.Find(last.Rows,r=>r.Number==number && r.Included);
        int state=RequireAccessibleState(target.Target.get_accState(0));
        if((state & 0x10000)!=0) {
            last=RevealPricePage(root,process,last,target);
            target=Array.Find(last.Rows,r=>r.Number==number && r.Included);
            state=RequireAccessibleState(target.Target.get_accState(0));
            RequireForeground(root,process);
        }
        if((state & (1|0x8000|0x10000))!=0 || (state & 0x200000)==0)
            throw new InvalidOperationException("Price row is not visibly selectable");
        RequireWindow(root,process);
        target.Target.accSelect(3,0); // TAKEFOCUS | TAKESELECTION, never invoke a cell action.
        GingerPriceSnapshot after=ReadPrices(root,process);
        SamePrices(fresh,after,false);
        GingerPriceRow[] selected=Array.FindAll(after.Rows,r=>r.Selected);
        if(selected.Length!=1 || selected[0].Number!=number || !selected[0].SupplierFocused)
            throw new InvalidOperationException("Selection result not verified; do not retry automatically");
        return after; // Still grants no catalogue-write permission or matching action.
    }
    private static void RequireSelectedPrice(GingerPriceSnapshot expected, GingerPriceSnapshot current, string number, bool focus) {
        SamePrices(expected,current,false);
        GingerPriceRow[] rows=Array.FindAll(current.Rows,r=>r.Selected);
        if(rows.Length!=1 || rows[0].Number!=number || !rows[0].Included || (focus && !rows[0].SupplierFocused))
            throw new InvalidOperationException("Selected supplier price not verified");
    }
    private static IntPtr PricePoint(IntPtr root,uint process,GingerPriceSnapshot snapshot,GingerPriceRow row) {
        RequireWindow(root,process);
        IntPtr table=new IntPtr(snapshot.TableHandle); uint owner;
        if(GetWindowThreadProcessId(table,out owner)==0 || owner!=process || !IsWindowVisible(table))
            throw new InvalidOperationException("Price table owner changed");
        string[] headers=TableHeaders(Client(table));
        int number=Column(headers,"номер"), supplier=Column(headers,"поставщик"), date=Column(headers,"дата"), included=Column(headers,"вкл в сводный","входит в сводные");
        if(number<0 || supplier<0 || date<0 || included<0 || row.RowTarget.accChildCount!=headers.Length)
            throw new InvalidOperationException("Price columns changed");
        object[] cells=FirstChildren(row.RowTarget,64);
        IAccessible n=cells[number] as IAccessible, s=cells[supplier] as IAccessible, d=cells[date] as IAccessible, c=cells[included] as IAccessible;
        if(n==null || s==null || d==null || c==null || CellValue(n)!=row.Number || CellValue(s)!=row.Supplier || CellValue(d)!=row.Date ||
           !CheckedValue(CellValue(c),RequireAccessibleState(c.get_accState(0))))
            throw new InvalidOperationException("Price identity or inclusion changed before click");
        IAccessible cell=row.Target;
        if(CellValue(cell)!=row.Supplier || (RequireAccessibleState(cell.get_accState(0)) & (1|0x8000|0x10000))!=0)
            throw new InvalidOperationException("Supplier cell changed or hidden");
        int x,y,w,h; cell.accLocation(out x,out y,out w,out h,0);
        if(w<4 || h<4) throw new InvalidOperationException("Supplier cell geometry unavailable");
        Point point=new Point { X=checked(x+w/2),Y=checked(y+h/2) };
        IAccessible hit=Client(table);
        bool verified=false;
        for(int depth=0;depth<8;depth++) {
            object child=hit.accHitTest(point.X,point.Y);
            IAccessible nested=child as IAccessible;
            if(nested!=null) { hit=nested; }
            else if(!(child is int) || (int)child!=0) break;
            if(Convert.ToInt32(hit.get_accRole(0))==29) {
                int hx,hy,hw,hh; hit.accLocation(out hx,out hy,out hw,out hh,0);
                verified=CellValue(hit)==row.Supplier && hit.get_accName(0)==cell.get_accName(0) && hx==x && hy==y && hw==w && hh==h;
                break;
            }
        }
        if(!verified || !ScreenToClient(table,ref point) || point.X<0 || point.Y<0 || point.X>32767 || point.Y>32767)
            throw new InvalidOperationException("Supplier cell hit-test failed");
        foreach(IntPtr child in Windows(table,process)) {
            StringBuilder cls=new StringBuilder(256); GetClassNameW(child,cls,cls.Capacity);
            if(IsWindowVisible(child) && cls.ToString().IndexOf("EDIT",StringComparison.OrdinalIgnoreCase)>=0)
                throw new InvalidOperationException("Active editor blocks price opening");
        }
        return new IntPtr((point.Y<<16)|point.X);
    }
    public static void OpenSelectedPrice(IntPtr root,uint process,GingerPriceSnapshot expected,string number,bool navigationConfirmed) {
        if(!navigationConfirmed) throw new InvalidOperationException("Navigation confirmation required");
        GingerPriceSnapshot fresh=ReadPrices(root,process);
        RequireSelectedPrice(expected,fresh,number,false);
        GingerPriceRow row=Array.Find(fresh.Rows,r=>r.Number==number);
        ActivateForRead(root,process);
        RequireInputScale(root);
        IntPtr table=new IntPtr(fresh.TableHandle), packed=PricePoint(root,process,fresh,row);
        Point point=new Point { X=(int)(packed.ToInt64() & 65535),Y=(int)((packed.ToInt64()>>16)&65535) };
        if(!ClientToScreen(table,ref point) || WindowFromPoint(point)!=table)
            throw new InvalidOperationException("Supplier cell is covered by another window");
        int left=GetSystemMetrics(76),top=GetSystemMetrics(77),width=GetSystemMetrics(78),height=GetSystemMetrics(79);
        if(width<2 || height<2 || point.X<left || point.Y<top || point.X>=left+width || point.Y>=top+height)
            throw new InvalidOperationException("Supplier cell is outside the desktop");
        int x=(int)(((long)(point.X-left)*65536+32768)/width),y=(int)(((long)(point.Y-top)*65536+32768)/height);
        Input[] input=new Input[4];
        for(int i=0;i<input.Length;i++) input[i]=new Input { Type=0,Mouse=new MouseInput { X=x,Y=y,Flags=(uint)(0xC001|(i%2==0?2:4)) } };
        RequireWindow(root,process);
        if(GetForegroundWindow()!=root || WindowFromPoint(point)!=table || PricePoint(root,process,fresh,row)!=packed)
            throw new InvalidOperationException("Double-click target changed");
        if(SendInput(4,input,Marshal.SizeOf(typeof(Input)))!=4)
            throw new InvalidOperationException("Incomplete price double click; outcome unknown, no retry");
        // Dispatch alone does not establish which document opened. Read the resulting UI.
    }
    public static void WaitForReadableWindow(IntPtr root,uint process) {
        // A selected row can remain visible while Ginger is busy loading its panel.
        // Wait only on the owner and responsiveness probe, before sending any input.
        var readiness=System.Diagnostics.Stopwatch.StartNew();
        while(true) {
            try { RequireWindow(root,process); break; }
            catch(GingerUiBusyException) {
                if(readiness.ElapsedMilliseconds>=10000) throw;
                System.Threading.Thread.Sleep(200);
            }
        }
    }
    public static void ActivateForRead(IntPtr root,uint process) {
        RequireProductReadCapacity(root,process);
        WaitForReadableWindow(root,process);
        if(IsIconic(root)) {
            // Readiness and restoration can take seconds. Never use a pre-wait
            // sample to authorize a later window operation.
            RequireProductReadCapacity(root,process);
            ShowWindowAsync(root,9); // SW_RESTORE, only the verified owner window.
            var restore=System.Diagnostics.Stopwatch.StartNew();
            while(IsIconic(root) && restore.ElapsedMilliseconds<1500) {
                RequireWindow(root,process);
                System.Threading.Thread.Sleep(50);
            }
            if(IsIconic(root)) throw new InvalidOperationException("Ginger window remains minimized");
        }
        RequireProductReadCapacity(root,process);
        if(GetForegroundWindow()==root) return;
        SetForegroundWindow(root);
        if(GetForegroundWindow()!=root) {
            // Standard process activation; never sends a synthetic Alt key or clicks a taskbar position.
            RequireProductReadCapacity(root,process);
            try {
                Microsoft.VisualBasic.Interaction.AppActivate(checked((int)process));
            } catch (ArgumentException) {
                // AppActivate may miss a live process while foreground activation is pending.
                // Verify the exact HWND and PID before allowing the observation loop below.
                RequireWindow(root,process);
            }
        }
        // Activation can complete asynchronously; wait only for observation, never retry input.
        var activation=System.Diagnostics.Stopwatch.StartNew();
        while(GetForegroundWindow()!=root && activation.ElapsedMilliseconds<1500) {
            RequireWindow(root,process);
            System.Threading.Thread.Sleep(50);
        }
        IntPtr active=GetForegroundWindow();
        if(active!=root) {
            uint activeProcess; GetWindowThreadProcessId(active,out activeProcess);
            throw new InvalidOperationException("Ginger activation blocked before observation; expected="+root.ToInt64()+", observed="+active.ToInt64()+", owner="+activeProcess);
        }
        RequireForeground(root,process);
        RequireProductReadCapacity(root,process);
    }
    public static void RequireForeground(IntPtr root,uint process) {
        RequireWindow(root,process);
        if(IsIconic(root)) throw new InvalidOperationException("Ginger window is minimized");
        IntPtr foreground=GetForegroundWindow();
        if(foreground!=root) {
            uint foregroundProcess; GetWindowThreadProcessId(foreground,out foregroundProcess);
            throw new InvalidOperationException("Foreground changed during observation; expected="+root.ToInt64()+", observed="+foreground.ToInt64()+", owner="+foregroundProcess);
        }
    }
    private static string DocumentTableFailure(int tables,List<string[]> observedHeaders) {
        // Diagnostics reuse the completed header read, never row contents or a
        // second native observation. Bound every dimension and mark truncation.
        List<string> groups=new List<string>();
        for(int group=0;group<Math.Min(observedHeaders.Count,6);group++) {
            string[] headers=observedHeaders[group];
            List<string> columns=new List<string>();
            for(int column=0;column<Math.Min(headers.Length,16);column++) {
                string header=headers[column] ?? "";
                StringBuilder text=new StringBuilder();
                for(int i=0;i<Math.Min(header.Length,64);i++) text.Append(Char.IsControl(header[i]) ? ' ' : header[i]);
                if(header.Length>64) text.Append("...");
                columns.Add(text.ToString());
            }
            if(headers.Length>16) columns.Add("... +"+(headers.Length-16)+" columns");
            groups.Add("["+String.Join(" | ",columns.ToArray())+"]");
        }
        if(observedHeaders.Count>6) groups.Add("... +"+(observedHeaders.Count-6)+" header groups");
        return "matching_tables="+tables+"; Supplier price document table not verified; header_groups="+
            observedHeaders.Count+"; headers="+String.Join("; ",groups.ToArray());
    }
    public static GingerPriceDocument ReadPriceDocument(IntPtr root,uint process) {
        int tables=0;
        List<string[]> observedHeaders=Headers(root,process);
        foreach(string[] headers in observedHeaders) {
            // "Новый" is optional metadata; row reading uses only these columns
            // plus "Товар". Document identity and table uniqueness stay required.
            bool records=Column(headers,"название у поставщика")>=0 && Column(headers,"цена в прайсе")>=0;
            bool matching=Column(headers,"название в прайсе")>=0 && Column(headers,"цена")>=0;
            if((records || matching) && Column(headers,"товар")>=0) tables++;
        }
        if(tables!=1) throw new InvalidOperationException(DocumentTableFailure(tables,observedHeaders));
        return ReadDocumentIdentity(root,process);
    }
    // Identity fields can bind tab preparation before a product table is visible.
    // They do not verify a product table, selected row or permission to write.
    public static GingerPriceDocument ReadDocumentIdentity(IntPtr root,uint process) {
        try { return ReadDocumentIdentityOnce(root,process); }
        catch(GingerUiBusyException) {
            // Discard both fields and observe the same window again. No input is replayed.
            System.Threading.Thread.Sleep(400);
            return ReadDocumentIdentityOnce(root,process);
        }
    }
    private static GingerPriceDocument ReadDocumentIdentityOnce(IntPtr root,uint process) {
        string number=null,supplier=null;
        foreach(IntPtr hwnd in Windows(root,process)) {
            if(!IsWindowVisible(hwnd)) continue;
            RequireReadOwner(root,process,hwnd);
            IAccessible value=Client(hwnd);
            if(value==null || Convert.ToInt32(value.get_accRole(0))!=42) continue;
            string name=Normalize(value.get_accName(0));
            if(name!="номер" && name!="поставщик") continue;
            RequireReadOwner(root,process,hwnd);
            string text=value.get_accValue(0);
            RequireReadOwner(root,process,hwnd);
            if(String.IsNullOrWhiteSpace(text) || text=="(null)" || text.Length>512) throw new InvalidOperationException("Document identity field unavailable");
            if(name=="номер") { if(number!=null) throw new InvalidOperationException("Ambiguous document number"); number=text; }
            if(name=="поставщик") { if(supplier!=null) throw new InvalidOperationException("Ambiguous document supplier"); supplier=text; }
        }
        RequireWindow(root,process);
        if(number==null || supplier==null) throw new InvalidOperationException("Document identity unavailable");
        return new GingerPriceDocument { Number=number,Supplier=supplier };
    }
    public static void OpenDocumentMatching(IntPtr root,uint process,GingerPriceDocument expected,bool confirmed) {
        EnsureDocumentMatchingOpen(root,process,expected,confirmed);
    }
    // Return true only if this invocation sent navigation input.
    public static bool EnsureDocumentMatchingOpen(IntPtr root,uint process,GingerPriceDocument expected,bool confirmed) {
        if(!confirmed || expected==null) throw new InvalidOperationException("Document navigation confirmation required");
        GingerPriceDocument current=ReadPriceDocument(root,process);
        if(current.Number!=expected.Number || current.Supplier!=expected.Supplier) throw new InvalidOperationException("Price document changed");
        string status=InspectMatching(root,process).Status;
        if(status=="panels_visible_empty" || status=="rows_observed_identity_unverified") return false;
        if(status!="panels_not_verified") throw new InvalidOperationException("Unknown matching panel status");
        InvokeResolved(root,process,"дополнительно");
        current=ReadPriceDocument(root,process);
        if(current.Number!=expected.Number || current.Supplier!=expected.Supplier) throw new InvalidOperationException("Price document changed while opening menu");
        InvokeResolved(root,process,"дополнительно/сопоставление снизу");
        return true;
    }
    public static string NormalizeTabLabel(string text) {
        return System.Text.RegularExpressions.Regex.Replace(Normalize(text),@"\s+"," ")
            .Replace('\u2014','-').Replace('\u2013','-');
    }
    public static void RequireSelectedTab(double target,double[] others) {
        if(!(target>=0.5 && target<=1) || others==null || others.Length!=2 ||
           !(others[0]>=0 && others[0]<0.5) || !(others[1]>=0 && others[1]<0.5))
            throw new InvalidOperationException("Selected-tab appearance not verified; no retry");
    }
    public static GingerTabCandidate[] TabCandidates(IntPtr root,uint process) {
        List<GingerTabCandidate> candidates=new List<GingerTabCandidate>(), result=new List<GingerTabCandidate>();
        foreach(IntPtr hwnd in Windows(root,process)) {
            if(!IsWindowVisible(hwnd)) continue;
            Rectangle r; StringBuilder cls=new StringBuilder(256); GetClassNameW(hwnd,cls,cls.Capacity);
            if(!cls.ToString().StartsWith("WindowsForms10.Window.") || !GetWindowRect(hwnd,out r)) continue;
            if(r.Bottom-r.Top<16 || r.Bottom-r.Top>40 || r.Right-r.Left<150) continue;
            candidates.Add(new GingerTabCandidate { Handle=hwnd.ToInt64(),Parent=GetParent(hwnd).ToInt64(),X=r.Left,Y=r.Top,Width=r.Right-r.Left,Height=r.Bottom-r.Top });
        }
        foreach(GingerTabCandidate c in candidates) {
            List<GingerTabCandidate> group=candidates.FindAll(x=>x.Parent==c.Parent && x.Y==c.Y && x.Height==c.Height && Math.Abs(x.Width-c.Width)<=4);
            if(group.Count!=3) continue;
            group.Sort((a,b)=>a.X.CompareTo(b.X));
            if(group[1].X-group[0].X-group[0].Width<0 || group[1].X-group[0].X-group[0].Width>4 ||
               group[2].X-group[1].X-group[1].Width<0 || group[2].X-group[1].X-group[1].Width>4) continue;
            if(!result.Exists(x=>x.Handle==c.Handle)) result.Add(c);
        }
        return result.ToArray();
    }
    public static void RequireTabTarget(IntPtr root,uint process,GingerTabCandidate expected) {
        if(expected==null) throw new InvalidOperationException("Tab target missing");
        RequireForeground(root,process);
        RequireInputScale(root);
        GingerTabCandidate[] matches=Array.FindAll(TabCandidates(root,process),c=>c.Handle==expected.Handle && c.Parent==expected.Parent &&
            c.X==expected.X && c.Y==expected.Y && c.Width==expected.Width && c.Height==expected.Height);
        if(matches.Length!=1 || GetForegroundWindow()!=root) throw new InvalidOperationException("Tab target changed");
        RequireTabSurface(expected);
    }
    private static void RequireTabSurface(GingerTabCandidate expected,bool inspectEdges=false) {
        int left=GetSystemMetrics(76),top=GetSystemMetrics(77),width=GetSystemMetrics(78),height=GetSystemMetrics(79);
        long right=(long)left+width,bottom=(long)top+height;
        if(width<2 || height<2 || right>Int32.MaxValue || bottom>Int32.MaxValue ||
           expected.Width<=0 || expected.Height<=0 || expected.X<left || expected.Y<top ||
           (long)expected.X+expected.Width>right || (long)expected.Y+expected.Height>bottom)
            throw new InvalidOperationException("Tab outside desktop");
        Point point=new Point { X=expected.X+expected.Width/2,Y=expected.Y+expected.Height/2 };
        if(WindowFromPoint(point)!=new IntPtr(expected.Handle)) throw new InvalidOperationException("Tab is covered");
        if(inspectEdges) {
            if(GetSystemMetrics(80)!=1 || expected.Width<6 || expected.Height<6)
                throw new InvalidOperationException("Tab display changed");
            for(int i=0;i<4;i++) {
                point.X=expected.X+((i&1)==0 ? 2 : expected.Width-3);
                point.Y=expected.Y+((i&2)==0 ? 2 : expected.Height-3);
                if(WindowFromPoint(point)!=new IntPtr(expected.Handle)) throw new InvalidOperationException("Tab edge is covered");
            }
        }
    }
    public static void ClickVerifiedTab(IntPtr root,uint process,GingerTabCandidate expected,bool confirmed) {
        if(!confirmed) throw new InvalidOperationException("Navigation confirmation required");
        RequireTabTarget(root,process,expected);
        Point point=new Point { X=expected.X+expected.Width/2,Y=expected.Y+expected.Height/2 };
        int left=GetSystemMetrics(76),top=GetSystemMetrics(77),width=GetSystemMetrics(78),height=GetSystemMetrics(79);
        if(width<2 || height<2 || point.X<left || point.Y<top || point.X>=left+width || point.Y>=top+height) throw new InvalidOperationException("Tab outside desktop");
        int x=(int)(((long)(point.X-left)*65536+32768)/width),y=(int)(((long)(point.Y-top)*65536+32768)/height);
        Input[] input=new Input[2];
        input[0]=new Input { Mouse=new MouseInput { X=x,Y=y,Flags=0xC003 } };
        input[1]=new Input { Mouse=new MouseInput { X=x,Y=y,Flags=0xC005 } };
        if(SendInput(2,input,Marshal.SizeOf(typeof(Input)))!=2) throw new InvalidOperationException("Tab click outcome unknown; no retry");
    }
    // These are UI observations only. Position and displayed names are never product IDs.
    // A driver invocation is bound to one process lifetime, including the second
    // snapshot and post-input verification. A budget failure is never a busy retry.
    private sealed class ProductReadSession {
        private uint owner;
        private long creation;
        public void RequireStarted(uint process,long utcTicks) {
            lock(this) {
                if(owner!=process || creation<=0 || DateTime.FromFileTimeUtc(creation).Ticks!=utcTicks)
                    throw new GingerProductReadStoppedException("Ginger process changed during product read");
            }
        }
        public void Check(uint process,long started,bool is32Bit,long virtualBytes) {
            if(process==0 || started<=0 || (is32Bit && virtualBytes<=0))
                throw new GingerProductReadStoppedException("Ginger process metrics unavailable");
            lock(this) {
                if(owner!=0 && (owner!=process || creation!=started))
                    throw new GingerProductReadStoppedException("Ginger process changed during product read");
                owner=process;
                creation=started;
            }
            // Policy for x86: reserve 256 MiB against a conservative 2 GiB ceiling.
            // This is a stop threshold, not an estimate of contiguous free space.
            if(is32Bit && virtualBytes>=1792L*1024*1024)
                throw new GingerProductReadStoppedException("Ginger x86 address budget exhausted (virtual_mib="+
                    (virtualBytes/1048576)+", limit_mib=1792)");
        }
    }
    private static readonly ProductReadSession productSession=new ProductReadSession();
    [DllImport("kernel32.dll")] private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(
        uint access,bool inherit,uint process);
    [DllImport("kernel32.dll")] private static extern bool IsWow64Process(
        Microsoft.Win32.SafeHandles.SafeProcessHandle handle,out bool wow64);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(
        Microsoft.Win32.SafeHandles.SafeProcessHandle handle,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(
        Microsoft.Win32.SafeHandles.SafeProcessHandle handle,out uint code);
    private static void RequireProductReadCapacity(IntPtr root,uint process) {
        uint owner;
        if(GetWindowThreadProcessId(root,out owner)==0 || owner!=process || process==0)
            throw new GingerProductReadStoppedException("Ginger process changed during product read");
        long started,exit,kernel,user,virtualBytes=0;
        bool wow64;
        // Query OS counters only. No process memory access or handle inheritance.
        using(var handle=OpenProcess(0x1000,false,process)) { // PROCESS_QUERY_LIMITED_INFORMATION
            if(handle.IsInvalid || !IsWow64Process(handle,out wow64))
                throw new GingerProductReadStoppedException("Ginger process metrics unavailable");
            if(!Environment.Is64BitOperatingSystem || wow64) {
                try {
                    using(var target=System.Diagnostics.Process.GetProcessById(checked((int)process)))
                        virtualBytes=target.VirtualMemorySize64;
                } catch(ArgumentException) { throw new GingerProductReadStoppedException("Ginger process changed during product read"); }
                  catch(System.ComponentModel.Win32Exception) { throw new GingerProductReadStoppedException("Ginger process metrics unavailable"); }
                  catch(InvalidOperationException) { throw new GingerProductReadStoppedException("Ginger process metrics unavailable"); }
            }
            uint code;
            if(!GetProcessTimes(handle,out started,out exit,out kernel,out user) || !GetExitCodeProcess(handle,out code))
                throw new GingerProductReadStoppedException("Ginger process metrics unavailable");
            // The exit FILETIME is undefined for a running process.
            if(code!=259 || GetWindowThreadProcessId(root,out owner)==0 || owner!=process) // STILL_ACTIVE
                throw new GingerProductReadStoppedException("Ginger process changed during product read");
        }
        productSession.Check(process,started,!Environment.Is64BitOperatingSystem || wow64,virtualBytes);
    }
    private static GingerSelectedProduct ReadSelectedProductOnce(IntPtr root,uint process, List<GingerProductRow> all=null,List<GingerSelectionEvidence> evidence=null,bool allowAmbiguous=false,bool retainTargets=true,int? targetPosition=null,Action<string> progress=null,ProductReadBinding expected=null) {
        try {
            return ReadProductSnapshot(root,process,all,evidence,allowAmbiguous,retainTargets,targetPosition,progress,expected);
        } catch(System.Runtime.InteropServices.COMException ex) {
            CheckAccessibilityResult(ex.ErrorCode);
            throw;
        }
    }
    private static GingerSelectedProduct ReadProductSnapshot(IntPtr root,uint process,List<GingerProductRow> all,List<GingerSelectionEvidence> evidence,bool allowAmbiguous,bool retainTargets,int? targetPosition,Action<string> progress,ProductReadBinding expected) {
        if(progress!=null) progress("document");
        if(expected!=null) RequireForeground(root,process);
        RequireProductReadCapacity(root,process);
        GingerPriceDocument document=ReadPriceDocument(root,process);
        // Two identical snapshots of the wrong document are still invalid.
        // Check the external binding before consuming any rows on either pass.
        if(expected!=null && (document.Number!=expected.Number || document.Supplier!=expected.Supplier))
            throw new GingerProductReadStoppedException("Ginger baseline document changed");
        GingerSelectedProduct result=null;
        int tables=0;
        IntPtr productTable=IntPtr.Zero;
        if(progress!=null) progress("table");
        foreach(IntPtr hwnd in Windows(root,process)) {
            if(!IsWindowVisible(hwnd)) continue;
            RequireReadOwner(root,process,hwnd);
            IAccessible table=Client(hwnd);
            if(table==null || Convert.ToInt32(table.get_accRole(0))!=24) continue;
            string[] headers=TableHeaders(table);
            int title=Column(headers,"название в прайсе","название у поставщика");
            int price=Column(headers,"цена","цена в прайсе"), linked=Column(headers,"товар");
            if(title<0 || price<0 || linked<0) continue;
            if(++tables!=1) throw new InvalidOperationException("Ambiguous product tables");
            if(expected!=null && expected.TableHandle!=0 && hwnd.ToInt64()!=expected.TableHandle)
                throw new GingerProductReadStoppedException("Ginger baseline table changed");
            productTable=hwnd;
            if(progress!=null) progress("rows");
            int count=table.accChildCount, position=0;
            if(count<1 || count>503) throw new InvalidOperationException("Product read limit exceeded");
            // The header takes one slot. Scroll bars can add slots, so the
            // actual data-row count is also checked during and after the loop.
            if(expected!=null && count<=expected.RowCount)
                throw new GingerProductReadStoppedException("Product rows changed");
            RequireProductReadCapacity(root,process);
            RequireReadOwner(root,process,hwnd);
            bool headerSeen=false;
            // One private, fixed-width destination per table enumeration. Never
            // reuse it across snapshots or release the provider's shared objects.
            object[] cells=new object[headers.Length+1];
            object[] items=ExactChildren(table,count,"Product rows changed");
            try {
                for(int index=0;index<count;index++) {
                    // Clear before any checkpoint or provider call for the next row.
                    if(index!=0) Array.Clear(cells,0,cells.Length);
                    if(index%16==0) {
                        // A checkpoint starts a group of grid items. It does not certify
                        // a row count, selection or match. Keep I/O before the guards.
                        if(progress!=null) progress("cells");
                        RequireProductReadCapacity(root,process);
                        RequireReadOwner(root,process,hwnd);
                    }
                    IAccessible row=items[index] as IAccessible;
                    items[index]=null; // Do not root processed row proxies until the end of the table.
                    if(row==null) throw new InvalidOperationException("Unsupported product row");
                    int role=Convert.ToInt32(row.get_accRole(0));
                    if(role==3) continue;
                    if(role!=28 || row.accChildCount!=headers.Length)
                        throw new GingerProductReadStoppedException("Unexpected product row structure");
                    ExactChildren(row,headers.Length,"Product row width changed or cells unavailable",cells);
                    IAccessible nameCell=cells[title] as IAccessible;
                    if(nameCell==null) throw new InvalidOperationException("Missing product cell");
                    if(!headerSeen) {
                        if(Convert.ToInt32(nameCell.get_accRole(0))!=25)
                            throw new InvalidOperationException("Product header missing");
                        // Same width does not imply the same layout. Bind the three
                        // values to this enumeration's header before reading any data.
                        foreach(int column in new[]{title,price,linked}) {
                            IAccessible heading=cells[column] as IAccessible;
                            if(heading==null || (column!=title && Convert.ToInt32(heading.get_accRole(0))!=25) ||
                               Normalize(heading.get_accName(0))!=Normalize(headers[column]))
                                throw new GingerProductReadStoppedException("Ginger product columns changed");
                        }
                        headerSeen=true; continue;
                    }
                    position++;
                    if(expected!=null && position>expected.RowCount)
                        throw new GingerProductReadStoppedException("Product rows changed");
                    int rowState=RequireAccessibleState(row.get_accState(0));
                    int[] cellStates=evidence==null ? null : new int[headers.Length];
                    bool selected=(rowState & 2)!=0;
                    for(int i=0;i<headers.Length;i++) {
                        IAccessible accessible=cells[i] as IAccessible;
                        if(accessible==null) throw new InvalidOperationException("Unreadable product cell");
                        int cellState=RequireAccessibleState(accessible.get_accState(0));
                        if(cellStates!=null) cellStates[i]=cellState;
                        selected |= (cellState & 2)!=0;
                    }
                    // CellValue checks the data role immediately before each value.
                    // Only observations that skip values need a separate role check.
                    if(evidence!=null || (all==null && (allowAmbiguous || !selected))) {
                        if(Convert.ToInt32(nameCell.get_accRole(0))!=29)
                            throw new InvalidOperationException("Expected a data cell");
                        if(evidence!=null) evidence.Add(new GingerSelectionEvidence {
                            TableHandle=hwnd.ToInt64(),Position=position,RowState=rowState,CellStates=cellStates,
                            DocumentNumber=document.Number,Supplier=document.Supplier});
                        continue;
                    }
                    if(!allowAmbiguous && selected && result!=null)
                        throw new InvalidOperationException("Multiple selected products");
                    var observation=new GingerSelectedProduct {
                        TableHandle=hwnd.ToInt64(), ObservedRowPosition=position,
                        DocumentNumber=document.Number,Supplier=document.Supplier,
                        Title=CellValue(nameCell),PriceText=CellValue(cells[price] as IAccessible),
                        LinkedProductText=CellValue(cells[linked] as IAccessible)
                    };
                    if(all!=null) all.Add(new GingerProductRow {
                        Observation=observation, Selected=selected,
                        Target=retainTargets && (!targetPosition.HasValue || targetPosition.Value==position) ? nameCell : null
                    });
                    if(!allowAmbiguous && selected) result=observation;
                }
            } finally {
                Array.Clear(cells,0,cells.Length);
                Array.Clear(items,0,items.Length);
            }
            if(progress!=null) progress("recheck");
            RequireReadOwner(root,process,hwnd);
            if(table.accChildCount!=count || (expected!=null && position!=expected.RowCount))
                throw new GingerProductReadStoppedException("Product rows changed");
        }
        GingerPriceDocument after=ReadPriceDocument(root,process);
        if(after.Number!=document.Number || after.Supplier!=document.Supplier)
            throw new InvalidOperationException("Supplier document changed during read");
        if(result==null && evidence==null && !allowAmbiguous) throw new InvalidOperationException("Exactly one selected product required");
        if((evidence!=null || allowAmbiguous) && tables!=1) throw new InvalidOperationException("Product table missing");
        RequireProductReadCapacity(root,process);
        RequireWindow(root,process);
        RequireReadOwner(root,process,productTable);
        return result;
    }
    public static GingerSelectionEvidence[] InspectProductSelection(IntPtr root,uint process) {
        List<GingerSelectionEvidence> first=new List<GingerSelectionEvidence>(),second=new List<GingerSelectionEvidence>();
        ReadSelectedProductOnce(root,process,null,first);
        ReadSelectedProductOnce(root,process,null,second);
        if(first.Count!=second.Count) throw new InvalidOperationException("Selection evidence changed");
        for(int i=0;i<first.Count;i++) {
            GingerSelectionEvidence a=first[i],b=second[i];
            if(a.TableHandle!=b.TableHandle || a.Position!=b.Position || a.DocumentNumber!=b.DocumentNumber ||
                a.Supplier!=b.Supplier || a.RowState!=b.RowState || a.CellStates.Length!=b.CellStates.Length)
                throw new InvalidOperationException("Selection evidence changed");
            for(int j=0;j<a.CellStates.Length;j++) if(a.CellStates[j]!=b.CellStates[j])
                throw new InvalidOperationException("Cell selection evidence changed");
        }
        return second.ToArray();
    }
    public static GingerSelectedProduct ReadSelectedProduct(IntPtr root,uint process) {
        GingerSelectedProduct first=ReadSelectedProductOnce(root,process);
        GingerSelectedProduct second=ReadSelectedProductOnce(root,process);
        RequireSameSelectedProduct(first,second);
        return second;
    }
    public static void RequireSameSelectedProduct(GingerSelectedProduct first,GingerSelectedProduct second) {
        if(first==null || second==null || first.TableHandle!=second.TableHandle || first.ObservedRowPosition!=second.ObservedRowPosition ||
           first.DocumentNumber!=second.DocumentNumber || first.Supplier!=second.Supplier ||
           first.Title!=second.Title || first.PriceText!=second.PriceText || first.LinkedProductText!=second.LinkedProductText)
            throw new InvalidOperationException("Selected product changed between observations");
    }
    // targetPosition is one-based. It only limits which live cells survive
    // enumeration, never which rows, values and selection flags are checked.
    private static GingerProductRow[] ReadProductRowsOnce(IntPtr root,uint process,bool allowAmbiguous=false,bool retainTargets=true,int? targetPosition=null,Action<string> progress=null,ProductReadBinding expected=null) {
        List<GingerProductRow> rows=new List<GingerProductRow>();
        ReadSelectedProductOnce(root,process,rows,null,allowAmbiguous,retainTargets,targetPosition,progress,expected);
        return rows.ToArray();
    }
    public static void RequireSameProductRows(GingerProductRow[] first,GingerProductRow[] second,bool selection) {
        if(first==null || second==null || first.Length!=second.Length)
            throw new InvalidOperationException("Product row count changed");
        for(int i=0;i<first.Length;i++) {
            RequireSameSelectedProduct(first[i].Observation,second[i].Observation);
            if(selection && first[i].Selected!=second[i].Selected)
                throw new InvalidOperationException("Product selection changed");
        }
    }
    public static GingerProductRow[] ReadProductRows(IntPtr root,uint process) {
        return ReadStableProductRows(root,process,false);
    }
    // For comparison or journaling. Neither snapshot needs live cells. Geometry,
    // selection and diagnostic scrolling keep their own fresh target-bearing reads.
    public static GingerProductRow[] ReadProductValues(IntPtr root,uint process) {
        return ReadStableProductRows(root,process,false,false);
    }
    // Fixed stage codes never contain a window title, supplier, document or cell value.
    public static GingerProductRow[] ReadProductValuesWithProgress(IntPtr root,uint process,Action<string> progress) {
        return ReadProductValuesWithProgress(root,process,progress,null);
    }
    private sealed class ProductReadBinding {
        public readonly string Number,Supplier;
        public readonly int RowCount;
        public readonly long TableHandle;
        public ProductReadBinding(string number,string supplier,int rowCount,long tableHandle=0) {
            Number=number; Supplier=supplier; RowCount=rowCount; TableHandle=tableHandle;
        }
    }
    private static GingerProductRow[] ReadProductValuesWithProgress(IntPtr root,uint process,Action<string> progress,ProductReadBinding expected) {
        return ReadStableProductRows(root,process,false,false,false,progress,expected);
    }
    // Read only. The caller owns the session lock, verified tab, process start
    // and stop signal. No progress event is a receipt or permission to act.
    public static GingerProductBaseline ReadProductBaseline(IntPtr root,uint process,string documentNumber,string supplier,int expectedRows,Func<string,object[]> sessionCurrent,long expectedTable=0) {
        if(root==IntPtr.Zero || process==0 || String.IsNullOrWhiteSpace(documentNumber) ||
           String.IsNullOrWhiteSpace(supplier) || expectedRows<1 || expectedRows>500 || sessionCurrent==null)
            throw new GingerProductReadStoppedException("Missing Ginger baseline context");
        var expected=new ProductReadBinding(documentNumber,supplier,expectedRows,expectedTable);
        Action<string> progress=delegate(string stage) {
            // PowerShell casts both the string "false" and multiple outputs
            // (including a log line followed by $false) to true in a bool delegate.
            object[] decision=sessionCurrent(stage);
            if(decision==null || decision.Length!=1 || !(decision[0] is bool) || !(bool)decision[0])
                throw new GingerProductReadStoppedException("Ginger baseline session stopped");
        };
        GingerProductRow[] rows=ReadProductValuesWithProgress(root,process,progress,expected);
        if(rows.Length!=expectedRows) throw new GingerProductReadStoppedException("Product rows changed");
        GingerSelectedProduct selected=null;
        long table=rows[0].Observation.TableHandle;
        for(int i=0;i<rows.Length;i++) {
            GingerSelectedProduct item=rows[i].Observation;
            if(table==0 || item.TableHandle!=table || item.ObservedRowPosition!=i+1 ||
               item.DocumentNumber!=documentNumber || item.Supplier!=supplier || rows[i].Target!=null)
                throw new GingerProductReadStoppedException("Ginger baseline context changed");
            if(!rows[i].Selected) continue;
            if(selected!=null) throw new GingerProductReadStoppedException("Multiple selected products");
            selected=item;
        }
        if(selected==null) throw new GingerProductReadStoppedException("Exactly one selected product required");
        progress("baseline_check");
        RequireForeground(root,process);
        RequireProductReadCapacity(root,process);
        RequireReadOwner(root,process,new IntPtr(table));
        return new GingerProductBaseline(rows,selected);
    }
    // This is a library entry for a trusted read-only controller. It is not a
    // navigation mode. An inspection must sample the current session independently
    // of the returned rows. PowerShell truthiness is never a session credential.
    public sealed class BaselineReader {
        private readonly Guid id;
        private readonly uint process;
        private readonly long started,deadline;
        private readonly IntPtr root,table;
        private readonly string document,supplier;
        private readonly int count;
        private readonly Func<string,object[]> inspect;
        private readonly System.Diagnostics.Stopwatch clock;
        private readonly long budget;
        private int attempted;
        private string issued;

        public BaselineReader(Guid sessionId,uint processId,long startedUtcTicks,long mainHandle,long tableHandle,
            string documentNumber,string supplierName,int rowCount,long deadlineUtcTicks,Func<string,object[]> current) {
            clock=System.Diagnostics.Stopwatch.StartNew();
            long now=DateTime.UtcNow.Ticks;
            if(sessionId==Guid.Empty || processId==0 || processId>Int32.MaxValue ||
               startedUtcTicks<=0 || startedUtcTicks>now || mainHandle<=0 || tableHandle<=0 || mainHandle==tableHandle ||
               rowCount<1 || rowCount>500 || String.IsNullOrWhiteSpace(documentNumber) ||
               String.IsNullOrWhiteSpace(supplierName) || current==null ||
               deadlineUtcTicks<=now || deadlineUtcTicks>DateTime.MaxValue.Ticks) throw Stopped();
            id=sessionId; process=processId; started=startedUtcTicks;
            root=new IntPtr(mainHandle); table=new IntPtr(tableHandle);
            document=documentNumber; supplier=supplierName; count=rowCount;
            inspect=current; deadline=deadlineUtcTicks; budget=deadline-now;
        }
        private static GingerProductReadStoppedException Stopped() {
            return new GingerProductReadStoppedException("Ginger baseline session stopped");
        }
        internal void CheckTime() {
            if(clock.Elapsed.Ticks>=budget || DateTime.UtcNow.Ticks>=deadline) throw Stopped();
        }
        internal void CheckLimits(int expectedCount,long expectedDeadline) {
            if(count!=expectedCount || deadline!=expectedDeadline) throw Stopped();
            CheckTime();
        }
        internal void Consume(string response) {
            // A rejected handoff spends the issue as well. Never accept null/null.
            string expected=System.Threading.Interlocked.Exchange(ref issued,null);
            if(expected==null || !String.Equals(expected,response,StringComparison.Ordinal)) throw Stopped();
        }
        internal void Discard() { System.Threading.Interlocked.Exchange(ref issued,null); }
        private object[] Check(string stage) {
            CheckTime();
            object[] answer=inspect(stage);
            var state=answer!=null && answer.Length==1 ? answer[0] as System.Collections.IDictionary : null;
            if(state==null || state.Count!=10 || !id.Equals(state["SessionId"]) || !process.Equals(state["ProcessId"]) ||
               !started.Equals(state["StartedUtcTicks"]) || !root.ToInt64().Equals(state["MainHandle"]) ||
               !table.ToInt64().Equals(state["TableHandle"]) ||
               !String.Equals(state["TabStatus"] as string,"new_matching_tab_visually_selected",StringComparison.Ordinal) ||
               !true.Equals(state["LockHeld"]) || !false.Equals(state["StopRequested"]) ||
               !false.Equals(state["CanMatch"]) || !false.Equals(state["CanWrite"])) throw Stopped();
            CheckTime();
            RequireForeground(root,process);
            RequireReadOwner(root,process,table);
            RequireProductReadCapacity(root,process);
            productSession.RequireStarted(process,started);
            CheckTime();
            return new object[]{true};
        }
        public string ReadPacket(Func<object,string> encode) {
            if(System.Threading.Interlocked.Exchange(ref attempted,1)!=0 || encode==null) throw Stopped();
            var snapshot=ReadProductBaseline(root,process,document,supplier,count,Check,table.ToInt64());
            Check("baseline_encode");
            string json=encode(new Dictionary<string,object> {
                {"sessionId",id.ToString("N")},{"processId",process},{"started",started},
                {"mainHandle",root.ToInt64()},{"snapshot",snapshot}
            });
            // Leave room for Windows PowerShell's final CRLF. Check strict UTF-8 before release.
            if(String.IsNullOrWhiteSpace(json) || json.Length>3999998 ||
               new UTF8Encoding(false,true).GetByteCount(json)>15999998) throw Stopped();
            Check("baseline_release");
            System.Threading.Interlocked.Exchange(ref issued,json);
            return json;
        }
    }
    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr parent);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd,uint command);
    [DllImport("user32.dll")] private static extern IntPtr GetDCEx(IntPtr hwnd,IntPtr region,uint flags);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetClipBox(IntPtr dc,out Rectangle bounds);
    [DllImport("gdi32.dll")] private static extern bool GetDCOrgEx(IntPtr dc,out Point origin);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest,int x,int y,int width,int height,
        IntPtr source,int sourceX,int sourceY,uint operation);
    private static bool CopyTabBits(System.Drawing.Bitmap image,IntPtr dc) {
        int width=image.Width,height=image.Height;
        using(var g=System.Drawing.Graphics.FromImage(image)) {
            var dest=g.GetHdc();
            try { return BitBlt(dest,0,0,width,height,dc,0,0,0x00CC0020); } // SRCCOPY
            finally { g.ReleaseHdc(dest); }
        }
    }

    // Read-only. Only a verified child window can supply pixels. The image
    // converter and local recognizer never receive handles or desktop coordinates.
    public sealed class BaselineTabSession : IDisposable {
        private readonly Guid id;
        private readonly uint process;
        private readonly long started,table;
        private readonly IntPtr root;
        private readonly string document,supplier,folder,stop,reservation,originalRoot;
        private readonly string[] directoryPaths;
        private readonly Func<System.Drawing.Bitmap,byte[]> sample;
        private readonly Func<byte[],int,int,bool,object[]> recognize;
        private readonly System.IO.FileStream lease;
        private GingerTabCandidate[] tabs;
        private byte[][] reference;
        public readonly BaselineReader Reader;

        public BaselineTabSession(Guid sessionId,string sessionRoot,uint processId,long startedUtcTicks,
            long mainHandle,long tableHandle,string documentNumber,string supplierName,int rowCount,long deadlineUtcTicks,
            Func<System.Drawing.Bitmap,byte[]> readPixels,Func<byte[],int,int,bool,object[]> readLabel) {
            if(readPixels==null || readLabel==null || String.IsNullOrWhiteSpace(sessionRoot) ||
               !System.Text.RegularExpressions.Regex.IsMatch(sessionRoot,@"^[A-Za-z]:[\\/]")) throw Invalid();
            string path=System.IO.Path.GetFullPath(sessionRoot);
            var drive=new System.IO.DriveInfo(System.IO.Path.GetPathRoot(path));
            if(drive.DriveType!=System.IO.DriveType.Fixed && drive.DriveType!=System.IO.DriveType.Removable &&
               drive.DriveType!=System.IO.DriveType.Ram) throw Invalid();
            id=sessionId; process=processId; started=startedUtcTicks; table=tableHandle;
            originalRoot=sessionRoot;
            root=new IntPtr(mainHandle); document=documentNumber; supplier=supplierName;
            sample=readPixels; recognize=readLabel;
            folder=System.IO.Path.Combine(path,id.ToString("N"));
            stop=System.IO.Path.Combine(path,"STOP");
            reservation=System.IO.Path.Combine(path,"bounds.pending");
            Reader=new BaselineReader(id,process,started,mainHandle,table,document,supplier,rowCount,deadlineUtcTicks,Inspect);
            // Cache names only. Every check must observe fresh attributes all the way to the root.
            var paths=new List<string>();
            for(var p=new System.IO.DirectoryInfo(folder);p!=null;p=p.Parent) paths.Add(p.FullName);
            directoryPaths=paths.ToArray();
            CheckPaths();
            CheckReservation();
            foreach(string entry in System.IO.Directory.EnumerateFileSystemEntries(folder)) throw Invalid();
            // CreateNew is a durable non-retry marker even when the process exits.
            lease=new System.IO.FileStream(System.IO.Path.Combine(folder,"reader.lock"),
                System.IO.FileMode.CreateNew,System.IO.FileAccess.ReadWrite,System.IO.FileShare.None);
            try {
                var bytes=id.ToByteArray();
                lease.Write(bytes,0,bytes.Length);
                lease.Flush(true);
                CheckLease();
            } catch { lease.Dispose(); throw; }
        }
        public void Dispose() {
            Reader.Discard();
            lease.Dispose();
        }
        // Check the independently decoded request before the first window
        // access and again after consuming the exact single issued response.
        public void VerifyRequest(Guid sessionId,string sessionRoot,uint processId,long startedUtcTicks,
            long mainHandle,long tableHandle,string documentNumber,string supplierName,int rowCount,long deadlineUtcTicks) {
            if(id!=sessionId || originalRoot!=sessionRoot || process!=processId || started!=startedUtcTicks ||
               root.ToInt64()!=mainHandle || table!=tableHandle || document!=documentNumber || supplier!=supplierName)
                throw Invalid();
            Reader.CheckLimits(rowCount,deadlineUtcTicks);
            CheckOwner();
        }
        public void VerifyResponse(string packet,Guid sessionId,string sessionRoot,uint processId,long startedUtcTicks,
            long mainHandle,long tableHandle,string documentNumber,string supplierName,int rowCount,long deadlineUtcTicks) {
            Reader.Consume(packet);
            VerifyRequest(sessionId,sessionRoot,processId,startedUtcTicks,mainHandle,tableHandle,
                documentNumber,supplierName,rowCount,deadlineUtcTicks);
            // Encoding and validating the packet can outlive the displayed view.
            // Recheck after consuming the issue, so a failed handoff cannot be retried.
            CheckDocument();
            CheckFrames(false);
            CheckOwner();
            Reader.CheckTime();
        }
        private static GingerProductReadStoppedException Invalid() {
            return new GingerProductReadStoppedException("Ginger baseline tab or session changed");
        }
        private void CheckPaths() {
            Reader.CheckTime();
            foreach(string path in directoryPaths)
                if((System.IO.File.GetAttributes(path) & (System.IO.FileAttributes.Directory|System.IO.FileAttributes.ReparsePoint))
                   !=System.IO.FileAttributes.Directory) throw Invalid();
            CheckStop();
        }
        private void CheckStop() {
            try { System.IO.File.GetAttributes(stop); }
            catch(System.IO.FileNotFoundException) { return; }
            throw Invalid();
        }
        private void CheckReservation() {
            // The parent store holds bounds.pending with FileShare.None. A stale
            // file, missing path or access error is not proof of an active writer.
            if((System.IO.File.GetAttributes(reservation) &
                (System.IO.FileAttributes.Directory|System.IO.FileAttributes.ReparsePoint))!=0) throw Invalid();
            try {
                using(var probe=System.IO.File.Open(reservation,System.IO.FileMode.Open,System.IO.FileAccess.Read,
                    System.IO.FileShare.ReadWrite|System.IO.FileShare.Delete)) { }
            } catch(System.IO.IOException e) {
                if(e.HResult==unchecked((int)0x80070020)) return; // ERROR_SHARING_VIOLATION
                throw;
            }
            throw Invalid();
        }
        private void CheckLease() {
            CheckPaths();
            if(!lease.CanWrite || lease.SafeFileHandle.IsClosed || lease.Length!=16) throw Invalid();
            CheckReservation();
        }
        private void CheckOwner() {
            CheckLease();
            RequireForeground(root,process);
            RequireProductReadCapacity(root,process);
            productSession.RequireStarted(process,started);
            RequireReadOwner(root,process,new IntPtr(table));
            RequireInputScale(root);
        }
        private void CheckDocument() {
            var current=ReadDocumentIdentityOnce(root,process);
            if(current.Number!=document || current.Supplier!=supplier) throw Invalid();
        }
        private static GingerTabCandidate Copy(GingerTabCandidate t) {
            return new GingerTabCandidate {Handle=t.Handle,Parent=t.Parent,X=t.X,Y=t.Y,Width=t.Width,Height=t.Height};
        }
        private void CheckGeometry() {
            var live=TabCandidates(root,process);
            if(live.Length!=3) throw Invalid();
            Array.Sort(live,(a,b)=>a.X.CompareTo(b.X));
            if(tabs==null) tabs=Array.ConvertAll(live,Copy);
            for(int i=0;i<3;i++) {
                var a=tabs[i]; var b=live[i];
                if(a.Handle<=0 || a.Parent<=0 || a.Parent!=tabs[0].Parent ||
                   a.Handle==root.ToInt64() || a.Handle==table || a.Handle==a.Parent || a.Parent==table ||
                   a.Y!=tabs[0].Y || a.Height!=tabs[0].Height || Math.Abs((long)a.Width-tabs[0].Width)>4 ||
                   a.Width<150 || a.Width>4096 || a.Height<16 || a.Height>40 ||
                   a.Handle!=b.Handle || a.Parent!=b.Parent || a.X!=b.X || a.Y!=b.Y ||
                   a.Width!=b.Width || a.Height!=b.Height) throw Invalid();
                if(i>0) {
                    long gap=(long)a.X-tabs[i-1].X-tabs[i-1].Width;
                    if(gap<0 || gap>4) throw Invalid();
                }
                for(int j=0;j<i;j++) if(tabs[j].Handle==a.Handle) throw Invalid();
            }
        }
        private void CheckSurface(GingerTabCandidate t) {
            Reader.CheckTime();
            CheckStop();
            if(!lease.CanWrite || GetForegroundWindow()!=root) throw Invalid();
            var handle=new IntPtr(t.Handle);
            RequireReadOwner(root,process,handle);
            Rectangle rect;
            if(GetParent(handle).ToInt64()!=t.Parent || !GetWindowRect(handle,out rect) ||
               rect.Left!=t.X || rect.Top!=t.Y || (long)rect.Right-rect.Left!=t.Width || (long)rect.Bottom-rect.Top!=t.Height)
                throw Invalid();
            RequireTabSurface(t,true);
        }
        // A narrow overlay can miss all five sample points. Walk the z-order
        // up to the exact child at each level, including the foreground form.
        // A changing list, an unreadable rectangle or a cycle ends the read.
        private void CheckCoverage(IntPtr child,IntPtr tabParent,GingerTabCandidate t) {
            if(GetTopWindow(child)!=IntPtr.Zero) throw Invalid();
            long right=(long)t.X+t.Width,bottom=(long)t.Y+t.Height;
            for(int depth=0;depth<32;depth++) {
                var parent=child==root ? IntPtr.Zero : GetParent(child);
                if(depth==0 && parent!=tabParent) throw Invalid();
                Rectangle rect;
                if(child!=root) {
                    RequireReadOwner(root,process,parent);
                    if(!GetWindowRect(parent,out rect) || rect.Left>t.X || rect.Top>t.Y ||
                       rect.Right<right || rect.Bottom<bottom) throw Invalid();
                }
                var above=GetTopWindow(parent);
                for(int n=0;above!=child;n++) {
                    if(above==IntPtr.Zero || n>=512) throw Invalid();
                    if(IsWindowVisible(above)) {
                        if(!GetWindowRect(above,out rect) || rect.Right<rect.Left || rect.Bottom<rect.Top)
                            throw Invalid();
                        if(rect.Left<right && rect.Right>t.X && rect.Top<bottom && rect.Bottom>t.Y)
                            throw Invalid();
                    }
                    above=GetWindow(above,2); // GW_HWNDNEXT
                }
                if(child==root) return;
                child=parent;
            }
            throw Invalid();
        }
        private void CheckSource(GingerTabCandidate t,IntPtr hwnd,IntPtr dc) {
            CheckSurface(t);
            CheckCoverage(hwnd,new IntPtr(t.Parent),t);
            // BitBlt clips only the destination. Require a single entire source
            // rectangle at the observed window origin on both sides of the copy.
            Rectangle clip; Point origin;
            if(WindowFromDC(dc)!=hwnd || !GetDCOrgEx(dc,out origin) || origin.X!=t.X || origin.Y!=t.Y ||
               GetClipBox(dc,out clip)!=2 || clip.Left!=0 || clip.Top!=0 ||
               clip.Right!=t.Width || clip.Bottom!=t.Height) throw Invalid();
            CheckSurface(t);
        }
        private byte[] ReadTab(GingerTabCandidate t) {
            CheckOwner();
            CheckSurface(t);
            var hwnd=new IntPtr(t.Handle);
            if(hwnd==IntPtr.Zero || hwnd==root) throw Invalid();
            using(var image=new System.Drawing.Bitmap(t.Width,t.Height,System.Drawing.Imaging.PixelFormat.Format24bppRgb)) {
                // DCX_WINDOW | DCX_CACHE | DCX_CLIPCHILDREN | DCX_CLIPSIBLINGS.
                var dc=GetDCEx(hwnd,IntPtr.Zero,0x1B);
                if(dc==IntPtr.Zero) throw Invalid();
                try {
                    CheckSource(t,hwnd,dc);
                    if(!CopyTabBits(image,dc)) throw Invalid();
                    CheckOwner();
                    CheckSource(t,hwnd,dc);
                } finally {
                    if(ReleaseDC(hwnd,dc)!=1) throw Invalid();
                }
                return sample(image);
            }
        }
        private static double BlueRatio(byte[] rgb,int width,int height) {
            int blue=0,total=0;
            for(int y=2;y<height-2;y+=2) for(int x=4;x<width-4;x+=5) {
                int k=3*(y*width+x);
                if(rgb[k+2]>rgb[k]+30 && rgb[k+2]>rgb[k+1]+15) blue++;
                total++;
            }
            return blue/(double)total;
        }
        private void CheckFrames(bool first) {
            CheckGeometry();
            int target=-1;
            double[] ratios=first ? new double[3] : null;
            for(int i=0;i<3;i++) {
                var t=tabs[i];
                var bytes=ReadTab(t);
                CheckSurface(t);
                if(bytes==null || bytes.Length!=3*t.Width*t.Height) throw Invalid();
                if(first) {
                    reference[i]=(byte[])bytes.Clone();
                    ratios[i]=BlueRatio(reference[i],t.Width,t.Height);
                    CheckOwner();
                    var result=recognize((byte[])bytes.Clone(),t.Width,t.Height,ratios[i]>=0.5);
                    CheckOwner();
                    CheckSurface(t);
                    if(result==null || result.Length!=1 || String.IsNullOrWhiteSpace(result[0] as string)) throw Invalid();
                    if(NormalizeTabLabel((string)result[0])=="сопоставление - новые") {
                        if(target!=-1) throw Invalid();
                        target=i;
                    }
                } else {
                    for(int j=0;j<bytes.Length;j++) if(bytes[j]!=reference[i][j]) throw Invalid();
                }
            }
            CheckGeometry();
            if(first) {
                if(target<0) throw Invalid();
                RequireSelectedTab(ratios[target],new[]{ratios[(target+1)%3],ratios[(target+2)%3]});
            }
        }
        private object[] Inspect(string stage) {
            CheckOwner();
            if(reference==null) {
                if(stage!="product_1_document") throw Invalid();
                CheckDocument();
                reference=new byte[3][];
                CheckFrames(true);
            }
            // Re-sample all three frames after OCR and at every checkpoint, even
            // when the same window and table handles survived a tab switch.
            if(stage=="baseline_release") CheckDocument();
            CheckFrames(false);
            CheckLease();
            return new object[]{new Dictionary<string,object>{
                {"SessionId",id},{"ProcessId",process},{"StartedUtcTicks",started},
                {"MainHandle",root.ToInt64()},{"TableHandle",table},
                {"TabStatus","new_matching_tab_visually_selected"},{"LockHeld",true},
                {"StopRequested",false},{"CanMatch",false},{"CanWrite",false}
            }};
        }
    }
    private static GingerProductRow[] ReadStableProductRows(IntPtr root,uint process,bool settleAfterInput,bool retainTargets=true,bool allowAmbiguous=false,Action<string> progress=null,ProductReadBinding expected=null) {
        // Equality needs values and selection flags only. Do not retain hundreds
        // of MSAA cell proxies while collecting the independent second snapshot.
        Action<string> firstStage=null,secondStage=null;
        if(progress!=null) {
            firstStage=delegate(string stage){progress("product_1_"+stage);};
            secondStage=delegate(string stage){progress("product_2_"+stage);};
        }
        GingerProductRow[] first=ReadProductRowsOnce(root,process,allowAmbiguous,false,null,firstStage,expected);
        // After selection the two complete snapshots must agree across the settling pause.
        if(settleAfterInput) System.Threading.Thread.Sleep(600);
        GingerProductRow[] second=ReadProductRowsOnce(root,process,allowAmbiguous,retainTargets,null,secondStage,expected);
        if(progress!=null) progress("product_compare");
        RequireSameProductRows(first,second,true);
        if(progress!=null) progress("product_done");
        return second;
    }
    public static GingerProductRow[] ReadProductRowsForRecovery(IntPtr root,uint process) {
        return ReadStableProductRows(root,process,false,true,true);
    }
    // A recovery journal may start with no unique selection. Only a fresh
    // target-bearing read inside the confirmed navigation can supply a cell.
    public static GingerProductRow[] ReadProductValuesForRecovery(IntPtr root,uint process) {
        return ReadStableProductRows(root,process,false,false,true);
    }
    // Diagnostic Scan only. This gate is deliberately separate from Select and Match:
    // ordinary navigation, recovery and writes must still reject offscreen cells.
    private static bool DiagnosticCellVisible(GingerProductRow row) {
        int state=RequireAccessibleState(row.Target.get_accState(0));
        if((state & (1|0x8000))!=0 || (state & 0x200000)==0)
            throw new InvalidOperationException("Diagnostic product cell is unavailable or not selectable");
        return (state & 0x10000)==0;
    }
    private static int[] DiagnosticViewport(GingerProductRow[] rows) {
        int first=0,last=0;
        for(int i=0;i<rows.Length;i++) {
            if(!DiagnosticCellVisible(rows[i])) continue;
            if(first==0) first=i+1;
            else if(last!=i) throw new InvalidOperationException("Discontinuous diagnostic viewport");
            last=i+1;
        }
        if(first==0) throw new InvalidOperationException("No visible product cells");
        return new int[]{first,last};
    }
    private static IntPtr DiagnosticVerticalBar(IntPtr root,uint process,IntPtr table) {
        RequireForeground(root,process);
        uint owner;
        if(!IsChild(root,table) || !IsWindowVisible(table) || !IsWindowEnabled(table) ||
            GetWindowThreadProcessId(table,out owner)==0 || owner!=process)
            throw new InvalidOperationException("Diagnostic product table unavailable");
        IntPtr bar=IntPtr.Zero;
        foreach(IntPtr child in Windows(table,process)) {
            if(!IsWindowVisible(child)) continue;
            StringBuilder cls=new StringBuilder(256);
            if(GetClassNameW(child,cls,cls.Capacity)==0 || GetWindowThreadProcessId(child,out owner)==0 || owner!=process)
                throw new InvalidOperationException("Diagnostic child identity changed");
            string name=cls.ToString();
            if(name.IndexOf("EDIT",StringComparison.OrdinalIgnoreCase)>=0)
                throw new InvalidOperationException("Finish the active table edit before scrolling");
            // Only a direct WinForms vertical scroll control owned by this exact grid.
            if(GetParent(child)!=table || !name.StartsWith("WindowsForms10.SCROLLBAR.",StringComparison.OrdinalIgnoreCase) ||
                (GetWindowLongW(child,-16)&1)==0) continue; // GWL_STYLE / SBS_VERT
            IAccessible control=Client(child);
            if(bar!=IntPtr.Zero || !IsWindowEnabled(child) || control==null || Convert.ToInt32(control.get_accRole(0))!=3)
                throw new InvalidOperationException("Ambiguous or unavailable diagnostic scrollbar");
            bar=child;
        }
        if(bar==IntPtr.Zero) throw new InvalidOperationException("No verified vertical scrollbar in product table");
        return bar;
    }
    // Only the explicit read-only diagnostic controller may call this, after checking
    // its checkpoint, process and before.json. The callback must journal before input.
    // There is no selection here: the caller must still pass through the normal
    // RestoreProductSelectionRowsWithProgress checks and one-shot dispatch.
    public static GingerProductRow[] RevealDiagnosticProductRow(IntPtr root,uint process,GingerProductRow[] expected,
        int position,bool confirmed,Action<string> progress) {
        if(!confirmed || progress==null || expected==null || expected.Length>500 || position<1 || position>expected.Length)
            throw new InvalidOperationException("Confirmed bounded diagnostic observation required");
        // A visible target needs no extra work. Restore will re-read the entire snapshot.
        if(DiagnosticCellVisible(expected[position-1])) return expected;
        int prior=Array.FindIndex(expected,r=>r.Selected)+1;
        if(prior==0 || Array.FindAll(expected,r=>r.Selected).Length!=1)
            throw new InvalidOperationException("One prior selection required before scrolling");
        GingerProductRow[] fresh=ReadProductRowsOnce(root,process);
        RequireSameProductRows(expected,fresh,true);
        GingerSelectedProduct target=fresh[position-1].Observation;
        if(target.ObservedRowPosition!=position || String.IsNullOrWhiteSpace(target.DocumentNumber) ||
            String.IsNullOrWhiteSpace(target.Supplier) || String.IsNullOrWhiteSpace(target.Title))
            throw new InvalidOperationException("Diagnostic product identity incomplete");
        IntPtr table=new IntPtr(target.TableHandle);
        IntPtr bar=DiagnosticVerticalBar(root,process,table);
        int[] before=DiagnosticViewport(fresh);
        if(prior<before[0] || prior>before[1])
            throw new InvalidOperationException("Prior selection no longer visible");
        int request;
        if(position==1 && before[0]>1) request=6; // SB_TOP: start a verified scan at the first row.
        else if(position==before[1]+1 && prior==before[1]) request=1; // SB_LINEDOWN
        else if(position==before[0]-1 && prior==before[0]) request=0; // SB_LINEUP
        else throw new InvalidOperationException("Diagnostic scroll is not a single verified boundary step");
        progress("select_scroll_dispatching");
        if(DiagnosticVerticalBar(root,process,table)!=bar || DiagnosticCellVisible(fresh[position-1]))
            throw new InvalidOperationException("Diagnostic scroll target changed; no further input");
        RequireForeground(root,process);
        IntPtr result;
        // WM_VSCROLL, child HWND in lParam. Never scroll a foreground window by
        // coordinates or keys. Even a timeout may mean the request was delivered.
        if(SendMessageTimeoutW(table,0x0115,new IntPtr(request),bar,0x23,1500,out result)==IntPtr.Zero)
            throw new InvalidOperationException("Diagnostic scroll outcome unknown; no retry");
        GingerProductRow[] after=ReadProductRowsOnce(root,process);
        RequireSameProductRows(fresh,after,true);
        int[] visible=DiagnosticViewport(after);
        if(DiagnosticVerticalBar(root,process,table)!=bar || position<visible[0] || position>visible[1] ||
            (request==1 ? visible[0]<=before[0] : visible[0]>=before[0]))
            throw new InvalidOperationException("Diagnostic scroll unverified; no retry");
        progress("select_scroll_verified");
        return after;
    }
    // The controller must persist and validate a checkpoint recovery intent before this call.
    public static GingerSelectedProduct RestoreProductSelection(IntPtr root,uint process,GingerProductRow[] expected,int position,bool confirmed) {
        return RestoreProductSelectionCore(root,process,expected,position,confirmed,false,null,false)[position-1].Observation;
    }
    public static GingerProductRow[] RestoreProductSelectionRows(IntPtr root,uint process,GingerProductRow[] expected,int position,bool confirmed,bool settleAfterInput) {
        return RestoreProductSelectionRowsWithProgress(root,process,expected,position,confirmed,settleAfterInput,null);
    }
    public static GingerProductRow[] RestoreProductSelectionRowsWithProgress(IntPtr root,uint process,GingerProductRow[] expected,int position,bool confirmed,bool settleAfterInput,Action<string> progress) {
        return RestoreProductSelectionCore(root,process,expected,position,confirmed,settleAfterInput,progress,true);
    }
    // The desktop serializes values and compares them during search. It must not
    // carry references to the original grid into a later operation.
    public static GingerProductRow[] RestoreProductSelectionValuesWithProgress(IntPtr root,uint process,GingerProductRow[] expected,int position,bool confirmed,Action<string> progress) {
        return RestoreProductSelectionCore(root,process,expected,position,confirmed,true,progress,false);
    }
    private static GingerProductRow[] RestoreProductSelectionCore(IntPtr root,uint process,GingerProductRow[] expected,int position,bool confirmed,bool settleAfterInput,Action<string> progress,bool retainTargets) {
        if(!confirmed) throw new InvalidOperationException("Navigation confirmation required");
        if(progress!=null) progress("select_recheck_table");
        GingerProductRow[] fresh=ReadStableProductRows(root,process,false,false,true);
        RequireSameProductRows(expected,fresh,true);
        if(position<1 || position>fresh.Length) throw new InvalidOperationException("Recovery position outside table");
        foreach(IntPtr child in Windows(new IntPtr(fresh[position-1].Observation.TableHandle),process)) {
            StringBuilder cls=new StringBuilder(256); GetClassNameW(child,cls,cls.Capacity);
            if(IsWindowVisible(child) && cls.ToString().IndexOf("EDIT",StringComparison.OrdinalIgnoreCase)>=0)
                throw new InvalidOperationException("Finish the active table edit before recovery");
        }
        if(progress!=null) progress("select_read_target");
        DispatchProductSelection(root,process,fresh,position,true,progress);
        if(progress!=null) progress("select_verify_table");
        GingerProductRow[] after=ReadStableProductRows(root,process,settleAfterInput,retainTargets);
        RequireSameProductRows(fresh,after,false);
        if(!after[position-1].Selected || Array.FindAll(after,r=>r.Selected).Length!=1)
            throw new InvalidOperationException("Recovery selection unverified; no automatic retry");
        return after;
    }
    // One explicit navigation step only. It does not certify candidate freshness.
    public static GingerSelectedProduct SelectNextProduct(IntPtr root,uint process,GingerProductRow[] expected,bool confirmed) {
        GingerProductRow[] after=SelectNextProductValues(root,process,expected,confirmed);
        return after==null ? null : Array.Find(after,r=>r.Selected).Observation;
    }
    // The full verified receipt is also the journal's after-image. Never replace
    // it with a later, unrelated observation or persist live accessibility targets.
    public static GingerProductRow[] SelectNextProductValues(IntPtr root,uint process,GingerProductRow[] expected,bool confirmed) {
        if(!confirmed) throw new InvalidOperationException("Navigation confirmation required");
        GingerProductRow[] fresh=ReadProductValues(root,process);
        RequireSameProductRows(expected,fresh,true);
        int current=Array.FindIndex(fresh,r=>r.Selected);
        if(current<0 || Array.FindAll(fresh,r=>r.Selected).Length!=1)
            throw new InvalidOperationException("Exactly one selected product required");
        if(current==fresh.Length-1) return null; // No wrap; not proof of complete processing.
        foreach(IntPtr child in Windows(new IntPtr(fresh[current].Observation.TableHandle),process)) {
            StringBuilder cls=new StringBuilder(256); GetClassNameW(child,cls,cls.Capacity);
            if(IsWindowVisible(child) && cls.ToString().IndexOf("EDIT",StringComparison.OrdinalIgnoreCase)>=0)
                throw new InvalidOperationException("Finish the active table edit before navigation");
        }
        DispatchProductSelection(root,process,fresh,current+2,false,null);
        GingerProductRow[] after=ReadStableProductRows(root,process,true,false);
        RequireSameProductRows(fresh,after,false);
        if(!after[current+1].Selected || Array.FindAll(after,r=>r.Selected).Length!=1)
            throw new InvalidOperationException("Next product selection unverified; no automatic retry");
        return after;
    }
    // Scope the only dispatch target to this call. Post-input observations must
    // not borrow it, and diagnostic scrolling still reads its own full viewport.
    private static void DispatchProductSelection(IntPtr root,uint process,GingerProductRow[] expected,int position,bool recovery,Action<string> progress) {
        if(position<1 || position>expected.Length)
            throw new InvalidOperationException("Product selection outside table");
        GingerProductRow[] last=ReadProductRowsOnce(root,process,recovery,true,position);
        RequireSameProductRows(expected,last,true);
        GingerProductRow target=last[position-1];
        if(target.Target==null || target.Observation.ObservedRowPosition!=position)
            throw new InvalidOperationException("Missing product selection target");
        int state=RequireAccessibleState(target.Target.get_accState(0));
        if((state & (1|0x8000|0x10000))!=0 || (state & 0x200000)==0)
            throw new InvalidOperationException(recovery ? "Recovery row is not visibly selectable" : "Next product is not visibly selectable");
        RequireWindow(root,process);
        if(progress!=null) progress("select_dispatching");
        RequireProductReadCapacity(root,process);
        RequireReadOwner(root,process,new IntPtr(target.Observation.TableHandle));
        target.Target.accSelect(3,0);
    }
    private static long ListCount(IntPtr hwnd,uint process) {
        uint owner; IntPtr count;
        if(GetWindowThreadProcessId(hwnd,out owner)==0 || owner!=process ||
           SendMessageTimeoutW(hwnd,0x1004,IntPtr.Zero,IntPtr.Zero,2,100,out count)==IntPtr.Zero || count.ToInt64()<0)
            throw new InvalidOperationException("Candidate count unavailable");
        return count.ToInt64();
    }
    private enum MatchingList { Other, Words, Products }
    private static MatchingList ClassifyMatchingList(IntPtr hwnd,uint process) {
        bool isSearch=false,isProduct=false;
        foreach(string[] columns in Headers(hwnd,process)) {
            isSearch |= Column(columns,"слово")>=0 && Column(columns,"поиск")>=0;
            isProduct |= Column(columns,"товар")>=0 && Column(columns,"цена")>=0;
        }
        if(isSearch && isProduct) throw new InvalidOperationException("Ambiguous matching panel");
        return isSearch ? MatchingList.Words : isProduct ? MatchingList.Products : MatchingList.Other;
    }
    // A provider's custom role text or a rounded number is not a standard role.
    private static int CandidateRole(object value,string failure) {
        if(value is int) return (int)value;
        if(value is uint && (uint)value<=Int32.MaxValue) return (int)(uint)value;
        throw new InvalidOperationException(failure);
    }
    // Prefix reads are suitable for discovering table headers, never for a
    // complete product or search-word list. Recheck around the enumeration.
    private static IEnumerable<object> CandidateChildren(IAccessible list,int expected) {
        const string changed="Candidate list changed or incomplete";
        if(expected<0 || expected>260 || list.accChildCount!=expected)
            throw new InvalidOperationException(changed);
        object[] children=expected==0 ? new object[0] : ExactChildren(list,expected,changed);
        try {
            if(list.accChildCount!=expected) throw new InvalidOperationException(changed);
            // Count alone cannot prove that each child was returned once. Check
            // the entire array before asking any child for its role or title.
            const string invalid="Invalid candidate child identifier";
            var ids=new HashSet<int>();
            for(int i=0;i<expected;i++) {
                object child=children[i];
                if(child is int) {
                    if((int)child<=0 || !ids.Add((int)child)) throw new InvalidOperationException(invalid);
                } else {
                    if(!(child is IAccessible) || Object.ReferenceEquals(child,list))
                        throw new InvalidOperationException(invalid);
                    // Bounded by 260. Never call provider Equals or GetHashCode.
                    for(int j=0;j<i;j++)
                        if(Object.ReferenceEquals(child,children[j])) throw new InvalidOperationException(invalid);
                }
            }
            for(int i=0;i<expected;i++) yield return children[i];
        } finally { Array.Clear(children,0,children.Length); }
    }
    private static GingerCandidateSnapshot ReadCandidatesOnce(IntPtr root,uint process,bool searchWords=false,GingerSelectedProduct adjacentSource=null) {
        // Only the immediately preceding panel read may supply its verified end observation.
        GingerSelectedProduct source=adjacentSource??ReadSelectedProductOnce(root,process);
        GingerCandidateSnapshot result=null;
        foreach(IntPtr hwnd in Windows(root,process)) {
            StringBuilder cls=new StringBuilder(256); GetClassNameW(hwnd,cls,cls.Capacity);
            if(!IsWindowVisible(hwnd) || !cls.ToString().Contains("SysListView32")) continue;
            if(ClassifyMatchingList(hwnd,process)!=(searchWords ? MatchingList.Words : MatchingList.Products)) continue;
            if(result!=null) throw new InvalidOperationException("Ambiguous candidate panels");
            long count=ListCount(hwnd,process);
            if(count>256) {
                if(!searchWords) throw new GingerCandidateLimitException(count);
                throw new InvalidOperationException("Search word read limit exceeded: observed "+count+", maximum 256");
            }
            IAccessible list=Client(hwnd);
            if(list==null || CandidateRole(list.get_accRole(0),"Unsupported candidate list")!=33)
                throw new InvalidOperationException("Unsupported candidate list");
            int childCount=list.accChildCount;
            List<GingerCatalogueCandidate> candidates=new List<GingerCatalogueCandidate>();
            foreach(object child in CandidateChildren(list,childCount)) {
                IAccessible nested=child as IAccessible;
                IAccessible owner=nested??list;
                object id=nested!=null?(object)0:child;
                int role=CandidateRole(owner.get_accRole(id),"Unsupported candidate role");
                if(role==9 && nested!=null) continue; // Native header window, not a product.
                if(role!=34 && !(searchWords && role==44)) throw new InvalidOperationException("Unexpected candidate child role: "+role);
                string title=owner.get_accName(id), description=owner.get_accDescription(id)??"";
                if(String.IsNullOrWhiteSpace(title) || title=="(null)" || title.Length>512 || description.Length>2048)
                    throw new InvalidOperationException("Missing or oversized candidate text");
                int itemState=RequireAccessibleState(owner.get_accState(id));
                if(searchWords && role==44 && (itemState & 32)!=0)
                    throw new InvalidOperationException("Indeterminate search checkbox");
                IntPtr imageState=IntPtr.Zero;
                if(searchWords && SendMessageTimeoutW(hwnd,0x102C,new IntPtr(candidates.Count),new IntPtr(0xF000),2,100,out imageState)==IntPtr.Zero)
                    throw new InvalidOperationException("Search state image unavailable");
                int bx=0,by=0,bw=0,bh=0;
                owner.accLocation(out bx,out by,out bw,out bh,id);
                candidates.Add(new GingerCatalogueCandidate {
                    ObservedPosition=candidates.Count+1,Title=title,DescriptionText=description,
                    DefaultAction=owner.get_accDefaultAction(id),
                    StateImage=(int)((imageState.ToInt64() & 0xF000)>>12),Bounds=new int[]{bx,by,bw,bh},ActionOwner=owner,ActionChild=id,
                    Selected=(itemState & 2)!=0, Checked=searchWords && role==44 ? (bool?)((itemState & 16)!=0) : null
                });
            }
            if(candidates.Count!=count || ListCount(hwnd,process)!=count || list.accChildCount!=childCount)
                throw new InvalidOperationException("Candidate list changed or incomplete");
            result=new GingerCandidateSnapshot {Source=source,PanelHandle=hwnd.ToInt64(),Candidates=candidates.ToArray()};
        }
        if(result==null) throw new InvalidOperationException("Candidate panel missing");
        GingerSelectedProduct afterSource=ReadSelectedProductOnce(root,process);
        RequireSameSelectedProduct(source,afterSource);
        result.Source=afterSource;
        RequireWindow(root,process);
        return result;
    }
    private static bool SameBounds(int[] a,int[] b) {
        if(a==null || b==null)return a==b;
        if(a.Length!=b.Length)return false;
        for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;
        return true;
    }
    public static void RequireSameCandidates(GingerCandidateSnapshot first,GingerCandidateSnapshot second) {
        if(first==null || second==null || first.Candidates==null || second.Candidates==null ||
           first.PanelHandle!=second.PanelHandle || first.Candidates.Length!=second.Candidates.Length)
            throw new InvalidOperationException("Candidate panel changed");
        RequireSameSelectedProduct(first.Source,second.Source);
        for(int i=0;i<first.Candidates.Length;i++) {
            GingerCatalogueCandidate a=first.Candidates[i], b=second.Candidates[i];
            if(a==null || b==null || a.ObservedPosition!=b.ObservedPosition || a.Title!=b.Title ||
               a.DescriptionText!=b.DescriptionText || a.Selected!=b.Selected || a.Checked!=b.Checked || a.StateImage!=b.StateImage || a.DefaultAction!=b.DefaultAction || !SameBounds(a.Bounds,b.Bounds))
                throw new InvalidOperationException("Candidate rows changed between observations");
        }
    }
    public static GingerCandidateSnapshot ReadMatchingCandidates(IntPtr root,uint process) {
        GingerCandidateSnapshot first=ReadCandidatesOnce(root,process), second=ReadCandidatesOnce(root,process);
        RequireSameCandidates(first,second);
        return second;
    }
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc,int x,int y);
    public static bool IsActiveSelectionRgb(int r,int g,int b) {
        return r>=0 && r<=90 && g>=35 && g<=180 && b>=110 && b<=255 && b>=g+25;
    }
    public static void RequireActiveBlueSource(IntPtr root,uint process,GingerProductRow[] expected,int position) {
        RequireForeground(root,process);
        RequireInputScale(root);
        GingerProductRow[] rows=ReadProductRows(root,process);
        RequireSameProductRows(expected,rows,true);
        if(position<1 || position>rows.Length || !rows[position-1].Selected || Array.FindAll(rows,r=>r.Selected).Length!=1)
            throw new InvalidOperationException("Exact selected source required for blue verification");
        GingerProductRow row=rows[position-1];
        int x,y,w,h;row.Target.accLocation(out x,out y,out w,out h,0);
        if(w<24 || h<8 || w>10000 || h>1000)throw new InvalidOperationException("Source geometry unavailable");
        IntPtr table=new IntPtr(row.Observation.TableHandle),dc=GetDC(IntPtr.Zero);
        if(dc==IntPtr.Zero)throw new InvalidOperationException("Selection pixels unavailable");
        int blue=0,total=0;
        try {
            for(int band=0;band<2;band++)for(int n=1;n<=16;n++) {
                Point point=new Point {X=x+(w*n/17),Y=band==0?y+2:y+h-3};
                if(WindowFromPoint(point)!=table)throw new InvalidOperationException("Source is covered; color unverified");
                uint pixel=GetPixel(dc,point.X,point.Y);
                if(pixel==0xffffffff)throw new InvalidOperationException("Selection pixel read failed");
                if(IsActiveSelectionRgb((int)(pixel&255),(int)((pixel>>8)&255),(int)((pixel>>16)&255)))blue++;
                total++;
            }
        } finally {ReleaseDC(IntPtr.Zero,dc);}
        RequireForeground(root,process);
        RequireSameProductRows(rows,ReadProductValues(root,process),true);
        if(blue*100<total*70)throw new InvalidOperationException("Source must be actively blue, not light blue; matching blocked");
    }
    private static Point CandidatePoint(IntPtr root,uint process,GingerCandidateSnapshot snapshot,GingerCatalogueCandidate target) {
        RequireForeground(root,process);
        RequireInputScale(root);
        IntPtr panel=new IntPtr(snapshot.PanelHandle); uint owner;
        if(GetWindowThreadProcessId(panel,out owner)==0 || owner!=process || !IsWindowVisible(panel))
            throw new InvalidOperationException("Candidate panel owner changed");
        int x,y,w,h;
        target.ActionOwner.accLocation(out x,out y,out w,out h,target.ActionChild);
        if(!SameBounds(target.Bounds,new int[]{x,y,w,h}) || w<4 || h<4)
            throw new InvalidOperationException("Candidate geometry changed");
        Point point=new Point {X=checked(x+Math.Min(12,w/2)),Y=checked(y+h/2)};
        if(WindowFromPoint(point)!=panel)throw new InvalidOperationException("Candidate covered by another window");
        IAccessible list=Client(panel);
        object hit=list.accHitTest(point.X,point.Y);
        IAccessible hitOwner=hit as IAccessible ?? list;
        object child=hit is IAccessible ? (object)0 : hit;
        if(!(child is int) || (hit is int && (int)hit<=0) ||
           hitOwner.get_accName(child)!=target.Title)
            throw new InvalidOperationException("Candidate hit-test identity mismatch");
        int hx,hy,hw,hh;hitOwner.accLocation(out hx,out hy,out hw,out hh,child);
        if(!SameBounds(target.Bounds,new int[]{hx,hy,hw,hh}))
            throw new InvalidOperationException("Candidate hit-test geometry mismatch");
        return point;
    }
    // One explicitly authorized dispatch. Caller must durably record intent before invocation
    // and reconcile the resulting product table; exceptions never authorize a retry.
    public static void InvokeMatchingCandidate(IntPtr root,uint process,GingerProductRow[] expectedRows,
            GingerCandidateSnapshot expected,int position,string exactTitle,bool confirmed) {
        InvokeMatchingCandidate(root,process,expectedRows,expected,position,exactTitle,confirmed,
            System.Diagnostics.Stopwatch.GetTimestamp()+150L*System.Diagnostics.Stopwatch.Frequency,0);
    }
    public static void RequireMatchingInputDeadline(long deadlineTimestamp,long deadlineUtcTicks,string stopEventName=null) {
        if(!String.IsNullOrEmpty(stopEventName)) {
            // Only the parent keeps a persistent handle. Its disappearance revokes
            // permission even if the child survives; the event stays set after Stop.
            try {
                using(var signal=System.Threading.EventWaitHandle.OpenExisting(stopEventName,System.Security.AccessControl.EventWaitHandleRights.Synchronize)) {
                    if(signal.WaitOne(0)) throw new OperationCanceledException("Matching stopped before dispatch; no matching input sent");
                }
            } catch(System.Threading.WaitHandleCannotBeOpenedException) {
                throw new InvalidOperationException("Matching stop signal unavailable before dispatch; no matching input sent");
            } catch(UnauthorizedAccessException) {
                throw new InvalidOperationException("Matching stop signal unavailable before dispatch; no matching input sent");
            }
        }
        if(deadlineUtcTicks!=0 && DateTime.UtcNow.Ticks>=deadlineUtcTicks)
            throw new TimeoutException("Matching authorization expired before dispatch; no matching input sent");
        if(deadlineTimestamp<=0 || System.Diagnostics.Stopwatch.GetTimestamp()>=deadlineTimestamp)
            throw new TimeoutException("Matching input deadline expired before dispatch; no matching input sent");
    }
    public static void InvokeMatchingCandidate(IntPtr root,uint process,GingerProductRow[] expectedRows,
            GingerCandidateSnapshot expected,int position,string exactTitle,bool confirmed,long deadlineTimestamp,long deadlineUtcTicks,string stopEventName=null) {
        if(!confirmed)throw new InvalidOperationException("Explicit matching confirmation required");
        RequireMatchingInputDeadline(deadlineTimestamp,deadlineUtcTicks,stopEventName);
        if(expected==null || expected.Candidates==null || position<1 || position>expected.Candidates.Length ||
           String.IsNullOrWhiteSpace(exactTitle))throw new InvalidOperationException("Explicit candidate required");
        GingerProductRow[] rows=ReadProductValues(root,process);
        RequireSameProductRows(expectedRows,rows,true);
        GingerCandidateSnapshot fresh=ReadMatchingCandidates(root,process);
        RequireSameCandidates(expected,fresh);
        GingerCatalogueCandidate target=fresh.Candidates[position-1];
        if(target.Title!=exactTitle || Array.FindAll(fresh.Candidates,c=>c.Title==exactTitle).Length!=1)
            throw new InvalidOperationException("Candidate identity ambiguous or changed");
        if(fresh.Source.LinkedProductText!="<не указано" && fresh.Source.LinkedProductText!="<не указано>")
            throw new InvalidOperationException("Source already linked; replacement is not permitted");
        int state=RequireAccessibleState(target.ActionOwner.get_accState(target.ActionChild));
        if((state & (1|0x8000|0x10000))!=0 || target.Bounds==null || target.Bounds.Length!=4 ||
           target.Bounds[2]<4 || target.Bounds[3]<4 || Normalize(target.DefaultAction)!="двойной щелчок")
            throw new InvalidOperationException("Candidate is not visibly actionable");
        RequireForeground(root,process);
        RequireSameProductRows(rows,ReadProductValues(root,process),true);
        RequireSameCandidates(fresh,ReadMatchingCandidates(root,process));
        RequireForeground(root,process);
        Point point=CandidatePoint(root,process,fresh,target);
        int left=GetSystemMetrics(76),top=GetSystemMetrics(77),width=GetSystemMetrics(78),height=GetSystemMetrics(79);
        if(width<2 || height<2 || point.X<left || point.Y<top || point.X>=left+width || point.Y>=top+height)
            throw new InvalidOperationException("Candidate outside desktop");
        int x=(int)(((long)(point.X-left)*65536+32768)/width),y=(int)(((long)(point.Y-top)*65536+32768)/height);
        Input[] input=new Input[4];
        for(int i=0;i<4;i++)input[i]=new Input {Type=0,Mouse=new MouseInput {X=x,Y=y,Flags=(uint)(0xC001|(i%2==0?2:4))}};
        RequireActiveBlueSource(root,process,rows,fresh.Source.ObservedRowPosition);
        Point last=CandidatePoint(root,process,fresh,target);
        if(last.X!=point.X || last.Y!=point.Y)throw new InvalidOperationException("Candidate moved before input");
        // No callback, logging, sleep or input may separate this authorization
        // check from dispatch. All fresh source/blue/candidate/hit guards above stay.
        RequireMatchingInputDeadline(deadlineTimestamp,deadlineUtcTicks,stopEventName);
        if(SendInput(4,input,Marshal.SizeOf(typeof(Input)))!=4)
            throw new InvalidOperationException("Incomplete matching double click; outcome unknown, no retry");
    }
    public static GingerCandidateSnapshot ReadSearchWords(IntPtr root,uint process) {
        GingerCandidateSnapshot first=ReadCandidatesOnce(root,process,true);
        // These full panel reads are adjacent: no input, sleep or external callback
        // intervenes. Reuse only the first read's verified end source as the next
        // read's start; its own fresh end source and the complete panel comparison stay.
        GingerCandidateSnapshot second=ReadCandidatesOnce(root,process,true,first.Source);
        RequireSameCandidates(first,second);
        return second;
    }
    public static void VerifyEnabledSearchWord(GingerCandidateSnapshot before,GingerCandidateSnapshot after,string word) {
        VerifySearchWordState(before,after,word,true);
    }
    public static bool SearchWordsDescribeSource(string[] words,string source) {
        if(words==null || words.Length==0 || String.IsNullOrWhiteSpace(source))return false;
        string pattern=@"\p{L}+|\p{N}+|[^\s]";
        var expected=System.Text.RegularExpressions.Regex.Matches(source.ToLowerInvariant(),pattern);
        var actual=System.Text.RegularExpressions.Regex.Matches(String.Join(" ",words).ToLowerInvariant(),pattern);
        List<string> collapsed=new List<string>();
        List<string> collapsedPeriods=new List<string>();
        HashSet<string> seenLetters=new HashSet<string>();
        bool seenNonNumericPeriod=false;
        for(int i=0;i<expected.Count;i++) {
            string token=expected[i].Value;
            bool letters=System.Text.RegularExpressions.Regex.IsMatch(token,@"^\p{L}+$");
            if(letters && !seenLetters.Add(token))continue;
            collapsed.Add(token);
            // Ginger's word panel can list a repeated abbreviation period once:
            // Giv.Songe ... (L) ... L.E. -> Giv . Songe ... ( L ) ... E.
            // Keep the first period and its position. A period beside any numeric
            // token (including .5, 5. and No.5) is never removed. Other punctuation,
            // quantities and the original full source remain unchanged.
            bool nonNumericPeriod=token=="." &&
                (i==0 || !System.Text.RegularExpressions.Regex.IsMatch(expected[i-1].Value,@"^\p{N}+$")) &&
                (i+1==expected.Count || !System.Text.RegularExpressions.Regex.IsMatch(expected[i+1].Value,@"^\p{N}+$"));
            if(!nonNumericPeriod || !seenNonNumericPeriod)collapsedPeriods.Add(token);
            if(nonNumericPeriod)seenNonNumericPeriod=true;
        }
        // A trailing word or edition year may reuse the panel's earlier pair of
        // delimiters. Keep the edition itself and every preceding token.
        if(expected.Count>=6 && expected[expected.Count-3].Value=="(" &&
           expected[expected.Count-1].Value==")" &&
           System.Text.RegularExpressions.Regex.IsMatch(expected[expected.Count-2].Value,@"^(?:\p{L}+|(?:19|20)[0-9]{2})$") &&
           actual.Count==expected.Count-2) {
            bool earlier=false, same=true;
            for(int i=0;i<expected.Count-3;i++) {
                if(expected[i].Value!=actual[i].Value)same=false;
                if(i+2<expected.Count-3 && expected[i].Value=="(" && expected[i+2].Value==")" &&
                   System.Text.RegularExpressions.Regex.IsMatch(expected[i+1].Value,@"^\p{L}+$"))earlier=true;
            }
            if(earlier && same && actual[actual.Count-1].Value==expected[expected.Count-2].Value)return true;
        }
        // The panel may show the parentheses of (L)/(M)/(U) only once and
        // keep the words of a final two- or three-word note. Accept only the
        // loss of that second, complete pair. Nothing inside the note or in
        // the name, dose, strength or tester label can be dropped or reordered.
        if(actual.Count==expected.Count-2 && expected.Count>=11 &&
           expected[expected.Count-1].Value==")") {
            for(int length=2;length<=3;length++) {
                int note=expected.Count-length-2;
                if(expected[note].Value!="(")continue;
                int strength=note-1;
                if(System.Text.RegularExpressions.Regex.IsMatch(expected[strength].Value,@"^(?:тестер|tester|tectep)$"))strength--;
                int gender=strength-5;
                if(gender<1 || expected[gender].Value!="(" || expected[gender+2].Value!=")" ||
                   !System.Text.RegularExpressions.Regex.IsMatch(expected[gender+1].Value,@"^[lmu]$") ||
                   !System.Text.RegularExpressions.Regex.IsMatch(expected[gender+3].Value,@"^[0-9]+$") ||
                   !System.Text.RegularExpressions.Regex.IsMatch(expected[gender+4].Value,@"^(?:ml|мл)$") ||
                   !System.Text.RegularExpressions.Regex.IsMatch(expected[strength].Value,@"^(?:edp|edt|тв|пв)$"))continue;
                bool same=true;
                for(int i=0;i<actual.Count;i++) {
                    string token=expected[i<note ? i : i+1].Value;
                    if(actual[i].Value!=token || (i<gender && (token=="(" || token==")")) ||
                       (i>=note && !System.Text.RegularExpressions.Regex.IsMatch(token,@"^\p{L}+$"))) {
                        same=false;break;
                    }
                }
                if(same)return true;
            }
        }
        // Some supplier set titles end with "(L) (30ml EDP + 5ml" (no closing
        // bracket in the source). Ginger can list the reused "(" and "ml" only
        // once. Prove this exact suffix, including both amounts and the plus.
        int pack=expected.Count-7;
        if(pack>=3 && expected[pack-3].Value=="(" && expected[pack-1].Value==")" &&
           System.Text.RegularExpressions.Regex.IsMatch(expected[pack-2].Value,@"^(?:l|m|u)$") &&
           expected[pack].Value=="(" && expected[pack+4].Value=="+" &&
           System.Text.RegularExpressions.Regex.IsMatch(expected[pack+1].Value,@"^[0-9]+$") &&
           System.Text.RegularExpressions.Regex.IsMatch(expected[pack+5].Value,@"^[0-9]+$") &&
           (expected[pack+2].Value=="ml" || expected[pack+2].Value=="мл") &&
           expected[pack+6].Value==expected[pack+2].Value &&
           System.Text.RegularExpressions.Regex.IsMatch(expected[pack+3].Value,@"^(?:edp|edt|тв|пв)$") &&
           actual.Count==expected.Count-2) {
            bool same=true;
            for(int i=0;i<actual.Count;i++) {
                if(actual[i].Value!=expected[i<pack ? i : i+1].Value){same=false;break;}
            }
            if(same)return true;
        }
        bool exact=expected.Count==actual.Count;
        if(exact)for(int i=0;i<expected.Count;i++)if(expected[i].Value!=actual[i].Value){exact=false;break;}
        if(exact)return true;
        // Preserve both existing exact and letters-only forms. This is lexical
        // panel/source evidence, not product identity or permission to match.
        foreach(List<string> form in new[] {collapsed,collapsedPeriods}) {
            if(form.Count!=actual.Count)continue;
            bool same=true;
            for(int i=0;i<actual.Count;i++)if(form[i]!=actual[i].Value){same=false;break;}
            if(same)return true;
        }
        return false;
    }
    private static bool SearchWordState(GingerCatalogueCandidate row,bool enabled) {
        if(enabled)return row.StateImage==2 && row.Checked==true;
        return (row.StateImage==0 || row.StateImage==1) && row.Checked!=true;
    }
    public static void VerifySearchWordState(GingerCandidateSnapshot before,GingerCandidateSnapshot after,string word,bool enabled) {
        RequireSameSelectedProduct(before.Source,after.Source);
        if(before.PanelHandle!=after.PanelHandle || before.Candidates.Length!=after.Candidates.Length)
            throw new InvalidOperationException("Search panel changed after filter action");
        int matches=0;
        for(int i=0;i<before.Candidates.Length;i++) {
            GingerCatalogueCandidate a=before.Candidates[i],b=after.Candidates[i];
            if(a.Title!=b.Title || a.DescriptionText!=b.DescriptionText || a.ObservedPosition!=b.ObservedPosition)
                throw new InvalidOperationException("Search terms changed after filter action");
            if(a.Title==word) {
                matches++;
                if(!SearchWordState(b,enabled)) throw new InvalidOperationException("Search star state not verified; do not retry");
            } else if(a.StateImage!=b.StateImage || a.Checked!=b.Checked)
                throw new InvalidOperationException("Another search filter changed");
        }
        if(matches!=1) throw new InvalidOperationException("Search word not unique");
    }
    public static GingerCandidateSnapshot EnableSearchWord(IntPtr root,uint process,GingerCandidateSnapshot expected,string word,bool confirmed) {
        return SetSearchWord(root,process,expected,word,true,confirmed);
    }
    public static GingerCandidateSnapshot SetSearchWord(IntPtr root,uint process,GingerCandidateSnapshot expected,string word,bool enabled,bool confirmed) {
        if(!confirmed) throw new InvalidOperationException("Filter confirmation required");
        RequireForeground(root,process);
        RequireInputScale(root);
        GingerCandidateSnapshot fresh=ReadSearchWords(root,process);
        RequireSameCandidates(expected,fresh);
        if(!SearchWordsDescribeSource(Array.ConvertAll(fresh.Candidates,c=>c.Title),fresh.Source.Title))
            throw new InvalidOperationException("Search words do not describe selected source");
        GingerCatalogueCandidate[] matches=Array.FindAll(fresh.Candidates,c=>c.Title==word);
        if(matches.Length!=1) throw new InvalidOperationException("Search word not unique");
        GingerCatalogueCandidate target=matches[0];
        if(SearchWordState(target,enabled)) return fresh;
        if(!SearchWordState(target,!enabled))
            throw new InvalidOperationException("Unsupported search star state");
        foreach(IntPtr child in Windows(new IntPtr(fresh.Source.TableHandle),process)) {
            StringBuilder cls=new StringBuilder(256);GetClassNameW(child,cls,256);
            if(IsWindowVisible(child) && cls.ToString().IndexOf("EDIT",StringComparison.OrdinalIgnoreCase)>=0)
                throw new InvalidOperationException("Active product editor blocks filter action");
        }
        int[] b=target.Bounds;
        if(b==null || b.Length!=4 || b[2]<40 || b[3]<12 || b[3]>40)
            throw new InvalidOperationException("Search row geometry unavailable");
        // Verified in Ginger at 100% scale: the left state-image slot is 16 px wide.
        Point point=new Point {X=b[0]+8,Y=b[1]+b[3]/2};
        IntPtr panel=new IntPtr(fresh.PanelHandle);
        IAccessible list=Client(panel);
        object hit=list.accHitTest(point.X,point.Y);
        IAccessible hitOwner=hit as IAccessible;
        object hitId=hitOwner!=null?(object)0:hit;
        if(hitOwner==null)hitOwner=list;
        if(!(hitId is int) || hitOwner.get_accName(hitId)!=word)
            throw new InvalidOperationException("Search star hit-test mismatch");
        int hx,hy,hw,hh;hitOwner.accLocation(out hx,out hy,out hw,out hh,hitId);
        if(hx!=b[0] || hy!=b[1] || hw!=b[2] || hh!=b[3] || WindowFromPoint(point)!=panel)
            throw new InvalidOperationException("Search star covered or moved");
        // This fresh double panel read checks the source before/between/after its
        // reads; RequireSameCandidates also binds that source to fresh. A separate
        // immediate double source read adds no input boundary or independent guard.
        RequireSameCandidates(fresh,ReadSearchWords(root,process));
        RequireForeground(root,process);
        if(WindowFromPoint(point)!=panel) throw new InvalidOperationException("Search target changed");
        int left=GetSystemMetrics(76),top=GetSystemMetrics(77),width=GetSystemMetrics(78),height=GetSystemMetrics(79);
        if(width<2 || height<2 || point.X<left || point.X>=left+width || point.Y<top || point.Y>=top+height)
            throw new InvalidOperationException("Search star outside desktop");
        int x=(int)(((long)(point.X-left)*65536+32768)/width),y=(int)(((long)(point.Y-top)*65536+32768)/height);
        Input[] input=new Input[2];
        input[0]=new Input {Mouse=new MouseInput {X=x,Y=y,Flags=0xC003}};
        input[1]=new Input {Mouse=new MouseInput {X=x,Y=y,Flags=0xC005}};
        if(SendInput(2,input,Marshal.SizeOf(typeof(Input)))!=2)
            throw new InvalidOperationException("Filter input outcome unknown; no retry");
        var timer=System.Diagnostics.Stopwatch.StartNew();
        while(true) {
            try {
                GingerCandidateSnapshot after=ReadSearchWords(root,process);
                VerifySearchWordState(fresh,after,word,enabled);
                return after;
            } catch(GingerUiBusyException) {
                if(timer.ElapsedMilliseconds>=10000)throw;
                System.Threading.Thread.Sleep(200);
            }
        }
    }
    private static GingerSearchContext ReadSearchContextOnce(IntPtr root,uint process) {
        GingerCandidateSnapshot words=ReadCandidatesOnce(root,process,true);
        GingerCandidateSnapshot products=ReadCandidatesOnce(root,process,false,words.Source);
        RequireSameSelectedProduct(words.Source,products.Source);
        if(words.PanelHandle==products.PanelHandle)
            throw new InvalidOperationException("Search and product panels must be distinct");
        string[] queryWords=Array.ConvertAll(words.Candidates,row=>row.Title);
        bool lexical=SearchWordsDescribeSource(queryWords,products.Source.Title);
        return new GingerSearchContext {SearchWords=words,Products=products,QueryWordsMatchSource=lexical};
    }
    public static void RequireSameSearchContext(GingerSearchContext first,GingerSearchContext second) {
        if(first==null || second==null) throw new InvalidOperationException("Missing search context");
        if(first.QueryWordsMatchSource!=second.QueryWordsMatchSource)
            throw new InvalidOperationException("Query/source relation changed");
        RequireSameCandidates(first.SearchWords,second.SearchWords);
        RequireSameCandidates(first.Products,second.Products);
        RequireSameSelectedProduct(first.SearchWords.Source,first.Products.Source);
        RequireSameSelectedProduct(second.SearchWords.Source,second.Products.Source);
    }
    public static GingerSearchContext ReadSearchContext(IntPtr root,uint process) {
        return ReadSearchContext(root,process,0);
    }
    public static GingerSearchContext ReadSearchContext(IntPtr root,uint process,int settleMilliseconds) {
        if(settleMilliseconds<0 || settleMilliseconds>1000) throw new ArgumentOutOfRangeException("settleMilliseconds");
        GingerSearchContext first=ReadSearchContextOnce(root,process);
        if(settleMilliseconds>0) System.Threading.Thread.Sleep(settleMilliseconds);
        GingerSearchContext second=ReadSearchContextOnce(root,process);
        RequireSameSearchContext(first,second);
        return second; // A stable query and result list still cannot certify search completion.
    }
    private static GingerFilterOnlyContext ReadFilterOnlyContextOnce(IntPtr root,uint process,bool allowScanSearchReview) {
        GingerCandidateSnapshot words=ReadCandidatesOnce(root,process,true);
        long productPanel=0,productRows=-1;
        foreach(IntPtr hwnd in Windows(root,process)) {
            StringBuilder cls=new StringBuilder(256); GetClassNameW(hwnd,cls,cls.Capacity);
            if(!IsWindowVisible(hwnd) || !cls.ToString().Contains("SysListView32")) continue;
            if(ClassifyMatchingList(hwnd,process)!=MatchingList.Products) continue;
            if(productPanel!=0) throw new InvalidOperationException("Ambiguous candidate panels");
            productPanel=hwnd.ToInt64();
            productRows=ListCount(hwnd,process);
            // Continue the entire window enumeration: an overflow does not prove uniqueness.
        }
        if(productPanel==0) throw new InvalidOperationException("Candidate panel missing");
        if(productPanel==words.PanelHandle) throw new InvalidOperationException("Search and product panels must be distinct");
        GingerSelectedProduct afterSource=ReadSelectedProductOnce(root,process);
        RequireSameSelectedProduct(words.Source,afterSource);
        if(ListCount(new IntPtr(productPanel),process)!=productRows)
            throw new InvalidOperationException("Candidate count changed during filter-only observation");
        RequireWindow(root,process);
        words.Source=afterSource;
        // The list can shrink after the full reader reports overflow. Validate the
        // source/count/window first, then request a fresh full read, not a filter.
        if(productRows<=256) throw new GingerSearchPendingException("Candidate list is within the read limit; complete observation required");
        bool lexical=SearchWordsDescribeSource(Array.ConvertAll(words.Candidates,row=>row.Title),afterSource.Title);
        // A scan can retain the mismatch as evidence for deferral. It still
        // cannot read the overflowing list, enable a filter or approve a pair.
        if(!lexical && !allowScanSearchReview) throw new GingerSearchPendingException("Search words do not describe selected source");
        return new GingerFilterOnlyContext {SearchWords=words,ProductPanelHandle=productPanel,
            ProductRows=productRows,QueryWordsMatchSource=lexical};
    }
    private static void RequireSameFilterOnlyContext(GingerFilterOnlyContext first,GingerFilterOnlyContext second,bool allowScanSearchReview=false) {
        foreach(GingerFilterOnlyContext context in new[] {first,second}) {
            if(context==null || context.CanMatch || context.SearchCompletionVerified || (!context.QueryWordsMatchSource && !allowScanSearchReview) ||
               context.ProductRows<=256 || context.ProductPanelHandle<=0 || context.SearchWords==null ||
               context.SearchWords.PanelHandle<=0 || context.ProductPanelHandle==context.SearchWords.PanelHandle ||
               context.SearchWords.CanMatch || context.SearchWords.IdentityVerified || context.SearchWords.SearchCompletionVerified ||
               context.SearchWords.Source==null || context.SearchWords.Source.CanMatch || context.SearchWords.Source.IdentityVerified)
                throw new InvalidOperationException("Invalid filter-only context");
        }
        if(first.ProductPanelHandle!=second.ProductPanelHandle || first.ProductRows!=second.ProductRows ||
           first.QueryWordsMatchSource!=second.QueryWordsMatchSource)
            throw new InvalidOperationException("Candidate metadata changed between filter-only observations");
        RequireSameCandidates(first.SearchWords,second.SearchWords);
    }
    public static GingerFilterOnlyContext ReadFilterOnlyContext(IntPtr root,uint process,int settleMilliseconds,bool allowScanSearchReview=false) {
        if(settleMilliseconds<0 || settleMilliseconds>1000) throw new ArgumentOutOfRangeException("settleMilliseconds");
        GingerFilterOnlyContext first=ReadFilterOnlyContextOnce(root,process,allowScanSearchReview);
        if(settleMilliseconds>0) System.Threading.Thread.Sleep(settleMilliseconds);
        GingerFilterOnlyContext second=ReadFilterOnlyContextOnce(root,process,allowScanSearchReview);
        RequireSameFilterOnlyContext(first,second,allowScanSearchReview);
        return second;
    }
    public static GingerMatchingView InspectMatching(IntPtr root,uint process) {
        GingerMatchingView result=new GingerMatchingView();
        int search=0, products=0;
        foreach(IntPtr hwnd in Windows(root,process)) {
            StringBuilder cls=new StringBuilder(256); GetClassNameW(hwnd,cls,cls.Capacity);
            if(!IsWindowVisible(hwnd) || !cls.ToString().Contains("SysListView32")) continue;
            MatchingList kind=ClassifyMatchingList(hwnd,process);
            if(kind==MatchingList.Other) continue;
            uint owner; IntPtr count;
            if(GetWindowThreadProcessId(hwnd,out owner)==0 || owner!=process ||
               SendMessageTimeoutW(hwnd,0x1004,IntPtr.Zero,IntPtr.Zero,2,100,out count)==IntPtr.Zero || count.ToInt64()<0)
                throw new InvalidOperationException("Matching row count unavailable");
            if(kind==MatchingList.Words) { search++; result.SearchRows=count.ToInt64(); }
            if(kind==MatchingList.Products) { products++; result.ProductRows=count.ToInt64(); }
        }
        RequireWindow(root,process);
        if(search>1 || products>1) throw new InvalidOperationException("Duplicate matching panels");
        if(search==1 && products==1)
            result.Status=result.SearchRows==0 && result.ProductRows==0 ? "panels_visible_empty" : "rows_observed_identity_unverified";
        return result;
    }
}
'@

function Read-GingerBaselinePacket([GingerMenuAccess+BaselineTabSession]$Session) {
    # Emit one complete payload only after the final session check. No file or command parameters.
    $Session.Reader.ReadPacket([Func[object,string]]{
        param($payload)
        $encoded=@(Microsoft.PowerShell.Utility\ConvertTo-Json -InputObject $payload -Depth 10 -Compress -ErrorAction Stop *>&1)
        if($encoded.Count -ne 1 -or $encoded[0] -isnot [string]){throw 'Invalid baseline encoding'}
        return $encoded[0]
    })
}

function Open-GingerPriceList($window,$processId,$actions) {
    if ([GingerMenuAccess]::PricesVisible($window,$processId)) { return }

    [GingerMenuAccess]::Invoke($window, $processId, 'журналы')
    $actions.Add('Журналы')
    # Re-resolve the leaf from a fresh tree. Never reuse a cached element index.
    [GingerMenuAccess]::Invoke($window, $processId, 'журналы/текущие прайс-листы')
    $actions.Add('Текущие прайс-листы')
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    do {
        $visible=$false
        try { $visible=[GingerMenuAccess]::PricesVisible($window, $processId) }
        catch {
            if ($_.Exception.GetBaseException() -isnot [GingerUiBusyException]) { throw }
            # Only observe the loading window; never repeat the menu action.
        }
        if($visible){break}
        if ($deadline.Elapsed.TotalSeconds -ge 30) { throw 'Price table not verified after navigation; do not retry automatically' }
        Start-Sleep -Milliseconds 200
    } while($true)
}
$processes = @(Get-Process -Name Ginger4 -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne [IntPtr]::Zero })
if ($processes.Count -ne 1) { throw 'Exactly one visible Ginger4 process is required' }
$target = $processes[0]
if ([IO.Path]::GetFileName($target.Path) -ine 'Ginger4.exe') { throw 'Unexpected process executable' }
$window = $target.MainWindowHandle
$processId = [uint32]$target.Id
$actions = [System.Collections.Generic.List[string]]::new()
$prices = $null
$selectedProduct = $null
$candidateSnapshot = $null
if ($Mode -eq 'ReadMatchingCandidates') { $candidateSnapshot = [GingerMenuAccess]::ReadMatchingCandidates($window, $processId) }
if ($Mode -eq 'SelectNextProduct') {
    if (-not $ConfirmNavigation) { throw 'Navigation confirmation required' }
    $beforeProducts=[GingerMenuAccess]::ReadProductValues($window,$processId)
    $selectedProduct=[GingerMenuAccess]::SelectNextProduct($window,$processId,$beforeProducts,$true)
    if ($null -eq $selectedProduct) {
        $actions.Add('No later observed source row; selection unchanged; processing completion not established')
    } else {
        $actions.Add('Next source row observed; candidate freshness and processing completion not established')
    }
}
if ($Mode -eq 'ReadSelectedProduct') { $selectedProduct = [GingerMenuAccess]::ReadSelectedProduct($window, $processId) }
$matchingStatus = 'not_requested'
$matchingView = $null
if ($Mode -eq 'InspectMatching') { $matchingView = [GingerMenuAccess]::InspectMatching($window, $processId); $matchingStatus = $matchingView.Status }
if ($Mode -eq 'ReadPrices') { $prices = [GingerMenuAccess]::ReadPrices($window, $processId) }
if ($Mode -eq 'SelectFirstIncluded') {
    if (-not $ConfirmNavigation) { throw 'Navigation confirmation required' }
    $before = [GingerMenuAccess]::ReadPrices($window, $processId)
    if ($before.Queue.Length -eq 0) { throw 'No included prices; no selection performed' }
    $prices = [GingerMenuAccess]::SelectPrice($window, $processId, $before, $before.Queue[0].Number, $true)
    $actions.Add('Select first included price: selection verified')
}
if ($Mode -eq 'SelectNextIncluded') {
    if (-not $ConfirmNavigation) { throw 'Navigation confirmation required' }
    $before = [GingerMenuAccess]::ReadPrices($window, $processId)
    $next = [GingerMenuAccess]::NextIncluded($before, $AfterPriceNumber)
    if ($null -eq $next) {
        $actions.Add('No later included price; selection unchanged; processing completion not established')
        $prices = $before
    } else {
        $prices = [GingerMenuAccess]::SelectPrice($window, $processId, $before, $next.Number, $true)
        $actions.Add('Select next included price after observed document: selection verified')
    }
}
if ($Mode -eq 'OpenMatching') {
    if (-not $ConfirmNavigation) { throw 'Navigation confirmation required' }
    $document = [GingerMenuAccess]::ReadPriceDocument($window, $processId)
    [GingerMenuAccess]::OpenDocumentMatching($window, $processId, $document, $true)
    $actions.Add('Ensure bottom matching view for verified supplier document')
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        try {
            $matchingView = [GingerMenuAccess]::InspectMatching($window, $processId)
        } catch {
            if ($_.Exception.GetBaseException() -isnot [GingerUiBusyException]) { throw }
            if ($timer.Elapsed.TotalSeconds -ge 10) { throw }
            Start-Sleep -Milliseconds 200
            continue # Observe loading only; never invoke the menu again.
        }
        if ($matchingView.Status -ne 'panels_not_verified') { break }
        Start-Sleep -Milliseconds 200
    } while ($timer.Elapsed.TotalSeconds -lt 10)
    $matchingStatus = $matchingView.Status
}
if ($Mode -eq 'OpenPrices' -and -not $ConfirmNavigation) { throw 'Navigation confirmation required' }
if ($Mode -eq 'OpenPrices') { Open-GingerPriceList $window $processId $actions }
if ($Mode -eq 'OpenSelectedPrice') {
    if (-not $ConfirmNavigation) { throw 'Navigation confirmation required' }
    [GingerMenuAccess]::ActivateForRead($window, $processId)
    $before = [GingerMenuAccess]::ReadPrices($window, $processId)
    $selected = @($before.Rows | Where-Object Selected)
    if ($selected.Count -ne 1) { throw 'Exactly one selected price is required' }
    [GingerMenuAccess]::OpenSelectedPrice($window, $processId, $before, $selected[0].Number, $true)
    $deadline=[Diagnostics.Stopwatch]::StartNew()
    do {
        $document=$null
        try {$document=[GingerMenuAccess]::ReadPriceDocument($window,$processId)} catch {
            if([GingerProductReadStoppedException]::IsTerminal($_.Exception.GetBaseException())){throw}
        }
        if($null -ne $document){break}
        Start-Sleep -Milliseconds 200
    } while($deadline.Elapsed.TotalSeconds -lt 10)
    if($null -eq $document -or $document.Number -ne $selected[0].Number -or $document.Supplier -ne $selected[0].Supplier) {throw 'Opened price document not verified; no retry'}
    $actions.Add('Double-click supplier cell: document number and supplier verified')
}
$menu = @([GingerMenuAccess]::Menu($window, $processId) | Where-Object { $_.Path -in @('журналы', 'журналы/текущие прайс-листы') } | ForEach-Object { @{name=$_.Name; path=$_.Path; state=$_.State} })
[pscustomobject]@{
    source = 'Ginger semantic navigation'; mode = $Mode; process_id = $processId
    prices_visible = [GingerMenuAccess]::PricesVisible($window, $processId)
    actions = $actions.ToArray(); menu = $menu
    headers = [GingerMenuAccess]::Headers($window, $processId).ToArray()
    catalogue_changed = $false; row_identity_verified = $false
    candidate_snapshot = $candidateSnapshot
    selected_product = $selectedProduct
    prices = $prices
    matching_status = $matchingStatus
    matching_view = $matchingView
} | ConvertTo-Json -Depth 6
