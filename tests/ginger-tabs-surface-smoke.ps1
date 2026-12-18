# Compile just the reviewed traversal. No native declarations, Windows adapter,
# session, screen reader or recognizer are included in this assembly.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$file=Join-Path $PSScriptRoot '../scripts/windows/ginger-tabs-source.cs'
$source=[IO.File]::ReadAllText($file)
$boundary=$source.IndexOf('    [System.Runtime.InteropServices.DllImport(', [StringComparison]::Ordinal)
if ($boundary -le 0) { throw 'Missing tab window boundary' }
$source=$source.Substring(0,$boundary).Replace("`r`n","`n")
# Fail closed on new calls in the retained portion. Re-review its dependencies
# before updating this normalized-source digest. Do not auto-update the pin.
$sha=[Security.Cryptography.SHA256]::Create()
try {
    $digest=[Convert]::ToBase64String($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($source)))
} finally { $sha.Dispose() }
if ($digest -cne 'GALZn0beU1ex2cqo+DfPJOlm8QmUpiGGBHI3JWX8NfU=') {
    throw 'Tab traversal changed. Review the in-memory test boundary before compiling.'
}
$fixture=@'
using System;
using System.Drawing;
using System.Text;
using System.Collections.Generic;
namespace TabSurfaceFixture {

public sealed class GingerObservationQuery {
    public readonly int ProcessId = 5;
    public void Check() {
        if (Scenario.Fault == "retired" && Scenario.Labels > 0) throw new InvalidOperationException();
    }
}
public sealed class SampleData { public int Index; }
public sealed class Site {
    public long Handle, Main;
    public int ProcessId;
    public bool Visible;
}
public abstract class GingerEvidenceWindows {
    protected readonly GingerObservationQuery query;
    protected readonly IntPtr main = new IntPtr(42), table = new IntPtr(43);
    protected GingerEvidenceWindows(GingerObservationQuery q) { query = q; }
    protected static InvalidOperationException Invalid() { return new InvalidOperationException(); }
    protected void Quick() { query.Check(); }
    protected void Check() { query.Check(); }
    protected void Image() { query.Check(); Scenario.Images++; }
    protected SampleData Sample(int index) {
        Scenario.Require(index == Scenario.Samples++);
        return new SampleData { Index = index };
    }
    protected bool IsWindowVisible(IntPtr hwnd) { return hwnd != IntPtr.Zero; }
    protected Site SiteOf(IntPtr hwnd) {
        if (Scenario.Fault == "foreign" && hwnd.ToInt32() == 101) throw Invalid();
        return new Site { Handle = hwnd.ToInt64(), Main = 42, ProcessId = 5, Visible = true };
    }
    protected List<IntPtr> Enumerate() {
        var all = new List<IntPtr> { table, new IntPtr(102), new IntPtr(44), new IntPtr(100), new IntPtr(101) };
        if (Scenario.Fault == "ambiguous") all.Add(new IntPtr(103));
        return all;
    }
}
public sealed class GingerTabsReply {
    internal int Sets, Frames;
    internal bool Done;
    internal readonly List<Bitmap> Seen = new List<Bitmap>();
    public void Begin(SampleData s, int displays, int scale, int left, int top, int width, int height) {
        Scenario.Require(s.Index == Sets && Sets < 2 && Frames == Sets * 3 && Scenario.Labels == Sets * 3 &&
            displays == 1 && scale == 100 && left == 0 && top == 0 && width == 640 && height == 480);
        Sets++;
    }
    public void Frame(long handle, long parent, long root, int pid, int parentPid, string name,
        int x, int y, int width, int height, bool visible, bool parentVisible, bool uncovered,
        bool completeSource, Bitmap bitmap) {
        int i = Frames % 3;
        Scenario.Require(Sets == 1 + Frames / 3 && handle == 100 + i && parent == 44 && root == 42 &&
            pid == 5 && parentPid == 5 && name == "WindowsForms10.Window.Fixture" &&
            x == 20 + i * 152 && y == 40 && width == 150 && height == 16 &&
            visible && parentVisible && uncovered && completeSource && !Seen.Contains(bitmap) &&
            bitmap.Width == width && bitmap.Height == height && Scenario.Active == 0 &&
            Scenario.Released == Frames + 1 && Scenario.Copies == Frames + 1);
        // The destination Graphics and its private memory HDC must be released.
        bitmap.GetPixel(0, 0);
        Seen.Add(bitmap);
        Frames++;
    }
    public void Recognize(Action check) {
        Scenario.Require(Sets == 1 && Frames == 3 && Scenario.Labels == 0);
        for (int i = 0; i < 3; ++i) { check(); Scenario.Labels++; check(); }
    }
    public void Finish(SampleData s) {
        Scenario.Require(!Done && Sets == 2 && Frames == 6 && s.Index == 2 && Scenario.Labels == 3);
        Done = true;
    }
}
public static class Scenario {
    internal static string Fault;
    internal static int Images, Samples, Labels, Acquired, Released, Active, Copies, Clips;
    internal static void Require(bool ok) {
        if (!ok) throw new Exception("Synthetic surface contract failed: " + Fault);
    }
    public static void Run(string fault, int expectedAcquired, int expectedCopies, int expectedFrames) {
        Fault = fault;
        Images = Samples = Labels = Acquired = Released = Active = Copies = Clips = 0;
        var reply = new GingerTabsReply();
        bool success = false;
        try {
            new GingerTabsSource(new GingerObservationQuery()).Read(reply);
            success = true;
        } catch (InvalidOperationException) {}
        Require(success == (fault == "ok") && reply.Done == success && Images == 1 &&
            Active == 0 && Acquired == expectedAcquired && Released == Acquired &&
            Copies == expectedCopies && reply.Frames == expectedFrames);
        if (success) Require(Samples == 3 && Clips == 12 && Labels == 3 && reply.Sets == 2);
        foreach (var bitmap in reply.Seen) {
            bool disposed = false;
            try { bitmap.GetPixel(0, 0); }
            catch (ArgumentException) { disposed = true; }
            catch (ObjectDisposedException) { disposed = true; }
            Require(disposed);
        }
    }
}
'@
# The following methods are part of the production class only in this test.
# Integer tokens are local to the fixture. The destination HDC is never used.
$synthetic=@'
    private static int GetClassNameW(IntPtr hwnd, StringBuilder value, int capacity) {
        value.Append(hwnd.ToInt32() >= 100 ? "WindowsForms10.Window.Fixture" : "Other");
        return value.Length;
    }
    private static IntPtr GetParent(IntPtr hwnd) {
        return new IntPtr(hwnd.ToInt32() >= 100 ? 44 : 42);
    }
    private static bool GetWindowRect(IntPtr hwnd, out Rect r) {
        int id = hwnd.ToInt32();
        if (id >= 100 && id <= 103) {
            int x = 20 + 152 * (id - 100);
            if (Scenario.Fault == "shift" && Scenario.Labels > 0) ++x;
            r = new Rect { Left = x, Top = 40, Right = x + 150, Bottom = 56 };
        } else if (id == 77) {
            // A one-pixel overlay away from every hit-test point.
            r = new Rect { Left = 35, Top = 45, Right = 36, Bottom = 46 };
        } else r = new Rect { Right = 640, Bottom = 480 };
        return true;
    }
    private static IntPtr GetTopWindow(IntPtr parent) {
        switch (parent.ToInt32()) {
            case 0: return new IntPtr(Scenario.Fault == "overlay" ? 77 : 42);
            case 42: return new IntPtr(44);
            case 44: return new IntPtr(100);
            default: return IntPtr.Zero;
        }
    }
    private static IntPtr GetWindow(IntPtr hwnd, uint command) {
        Scenario.Require(command == 2);
        return new IntPtr(hwnd.ToInt32() == 77 ? 42 : hwnd.ToInt32() + 1);
    }
    private static IntPtr WindowFromPoint(Point p) {
        if (Scenario.Fault == "edge" && p.X == 22 && p.Y == 42) return new IntPtr(77);
        return new IntPtr(100 + (p.X - 20) / 152);
    }
    private static int GetSystemMetrics(int index) {
        switch (index) {
            case 76: case 77: return 0;
            case 78: return 640;
            case 79: return 480;
            case 80: return Scenario.Fault == "displays" ? 2 : 1;
            default: throw new Exception("Unexpected metric");
        }
    }
    private static IntPtr MonitorFromWindow(IntPtr hwnd, uint flags) {
        return new IntPtr(Scenario.Fault == "monitor" && hwnd.ToInt32() == 102 ? 2 : 1);
    }
    private static uint GetDpiForWindow(IntPtr hwnd) {
        return Scenario.Fault == "dpi" && hwnd.ToInt32() == 44 ? 120u : 96u;
    }
    private static int GetScaleFactorForMonitor(IntPtr monitor, out int scale) {
        scale = Scenario.Fault == "scale" ? 125 : 100;
        return 0;
    }
    private static IntPtr GetDCEx(IntPtr hwnd, IntPtr region, uint flags) {
        Scenario.Require(hwnd.ToInt32() == 100 + Scenario.Acquired % 3 && Scenario.Active == 0 &&
            flags == 0x1B && region == IntPtr.Zero);
        Scenario.Active = hwnd.ToInt32();
        Scenario.Acquired++;
        return new IntPtr(500 + Scenario.Active);
    }
    private static void VerifyToken(IntPtr dc) {
        Scenario.Require(Scenario.Active != 0 && dc.ToInt32() == 500 + Scenario.Active);
    }
    private static int ReleaseDC(IntPtr hwnd, IntPtr dc) {
        VerifyToken(dc);
        Scenario.Require(hwnd.ToInt32() == Scenario.Active);
        Scenario.Active = 0;
        Scenario.Released++;
        return Scenario.Fault == "release" ? 0 : 1;
    }
    private static IntPtr WindowFromDC(IntPtr dc) {
        VerifyToken(dc);
        return new IntPtr(Scenario.Fault == "wrong-dc" ? 77 : Scenario.Active);
    }
    private static bool GetDCOrgEx(IntPtr dc, out Point p) {
        VerifyToken(dc);
        p = new Point { X = 20 + 152 * (Scenario.Active - 100), Y = 40 };
        if (Scenario.Fault == "origin") p.X++;
        return true;
    }
    private static int GetClipBox(IntPtr dc, out Rect r) {
        VerifyToken(dc);
        Scenario.Clips++;
        r = new Rect { Right = 150, Bottom = 16 };
        if (Scenario.Fault == "clip-before" || (Scenario.Fault == "clip-after" && Scenario.Copies > 0))
            --r.Right;
        return 2;
    }
    private static bool BitBlt(IntPtr dest, int x, int y, int width, int height,
        IntPtr dc, int sx, int sy, uint operation) {
        VerifyToken(dc);
        Scenario.Require(dest != IntPtr.Zero && x == 0 && y == 0 && width == 150 && height == 16 &&
            sx == 0 && sy == 0 && operation == 0x00CC0020 && Scenario.Clips == 2 * Scenario.Copies + 1);
        Scenario.Copies++;
        return Scenario.Fault != "copy";
    }
}
}
'@
$code=@($fixture,$source,$synthetic) -join [Environment]::NewLine
if ($code -match 'DllImport|LibraryImport|\bextern\b|\bunsafe\b|\bProcess\b|\bConsole\b|\bFile\b|System\.Reflection|NativeLibrary|oleacc|user32|gdi32|shcore|CopyFromScreen|FromHwnd|FromHdc|Accessibility|WindowsRuntime') {
    throw 'Unexpected platform dependency in synthetic tab test'
}
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies @([Drawing.Bitmap].Assembly.Location) -TypeDefinition $code
[TabSurfaceFixture.Scenario]::Run('ok',6,6,6)
foreach ($fault in 'displays','monitor','dpi','scale','foreign','ambiguous','overlay','edge') {
    [TabSurfaceFixture.Scenario]::Run($fault,0,0,0)
}
foreach ($fault in 'wrong-dc','origin','clip-before') {
    [TabSurfaceFixture.Scenario]::Run($fault,1,0,0)
}
foreach ($fault in 'clip-after','copy','release') {
    [TabSurfaceFixture.Scenario]::Run($fault,1,1,0)
}
foreach ($fault in 'shift','retired') {
    [TabSurfaceFixture.Scenario]::Run($fault,3,3,3)
}
"PASS: $([IntPtr]::Size*8)-bit synthetic tab surfaces, two sets, six copies, 16 rejected cases, balanced releases"
