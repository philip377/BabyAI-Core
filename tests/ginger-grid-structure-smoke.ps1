# Execute the production traversal with an in-memory accessibility tree.
# Exclude the only native declaration. Never compile the real Windows adapter.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$scripts=Join-Path $PSScriptRoot '../scripts/windows'
$source=[IO.File]::ReadAllText((Join-Path $scripts 'ginger-grid-source.cs'))
$start=$source.IndexOf('    [System.Runtime.InteropServices.DllImport(', [StringComparison]::Ordinal)
$end=$source.IndexOf('    private sealed class Header', [StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start -or $source.Substring($start,$end-$start) -notmatch 'extern int AccessibleChildren\('){
    throw 'Missing grid enumeration boundary'
}
$source=$source.Remove($start,$end-$start)
$channel=[IO.File]::ReadAllText((Join-Path $scripts 'ginger-evidence-channel.cs'))
$models=$channel.Substring($channel.IndexOf('public sealed class GingerGridSite',[StringComparison]::Ordinal))
# Include only the bounded reply encoder. The executable entry point and
# the real channel must never be present in this in-memory fixture.
$hostSource=[IO.File]::ReadAllText((Join-Path $scripts 'ginger-grid-host.cs'))
$boundary='public sealed class GingerExact'
$offset=$hostSource.IndexOf($boundary,[StringComparison]::Ordinal)
if($offset -le 0 -or $hostSource.LastIndexOf($boundary,[StringComparison]::Ordinal) -ne $offset){
    throw 'Missing grid reply boundary'
}
$wire=$hostSource.Substring($offset)
if($wire -notmatch 'public sealed class GingerGridReply : IDisposable' -or
   ($wire+$source+$models) -match 'GingerGridWorker|\bMain\(|DllImport|LibraryImport|GetEnvironmentVariable|\bProcess\b|\bConsole\b|\bFile\b|System.Reflection|NativeLibrary|oleacc|user32|accValue|accSelect|accFocus|accDescription'){
    throw 'Unexpected production dependency in synthetic grid test'
}
$fixture=@'
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
namespace GridFixture {
namespace Accessibility {
    public sealed class IAccessible {
        internal readonly int Role;
        internal readonly int Index;
        internal IAccessible(int role, int index) { Role = role; Index = index; }
        public int accChildCount { get {
            if (Role == 24) return 503;
            if (Role != 28) throw new InvalidDataException();
            return 4;
        } }
        public object get_accRole(object child) {
            int id = (int)child;
            if (id == 0) return Role;
            if (Role != 28 || id < 1 || id > 4) throw new InvalidDataException();
            if (id == 1) return 26;
            if (Index == 1) return Scenario.Fault == "not-header" && id == 4 ? 29 : 25;
            return 29;
        }
        public string get_accName(object child) {
            int id = (int)child;
            if (Index != 1 || (int)get_accRole(id) != 25) {
                Scenario.DataNames++;
                throw new InvalidDataException();
            }
            Scenario.HeaderNames++;
            if (id == 2) return "\u041d\u0430\u0437\u0432\u0430\u043d\u0438\u0435 \u0432 \u043f\u0440\u0430\u0439\u0441\u0435";
            if (id == 3) return "\u0426\u0435\u043d\u0430";
            return Scenario.Fault == "wrong-table" ||
                (Scenario.Fault == "changed-header" && Scenario.HeaderNames > 6) ? "Other" : "\u0422\u043e\u0432\u0430\u0440";
        }
    }
}

public sealed class GingerObservationQuery {
    public void Check() { }
    public static void Run(string a, string b, int seconds, int maximum, Action<GingerObservationQuery, BinaryWriter> read) {
        using (var buffer = new MemoryStream())
        using (var output = new BinaryWriter(buffer)) {
            read(new GingerObservationQuery(), output);
            output.Flush();
            if (buffer.Length < 10000 || buffer.Length > 512 * 1024) throw new InvalidDataException();
        }
    }
}

public abstract class GingerEvidenceWindows : IDisposable {
    protected readonly GingerObservationQuery query;
    protected readonly IntPtr table = new IntPtr(43);
    protected GingerEvidenceWindows(GingerObservationQuery q) { query = q; }
    public void Dispose() {}
    protected static InvalidOperationException Invalid() { return new InvalidOperationException(); }
    protected static void Release(object value) { }
    protected static int Bits(object value) { return (int)value; }
    protected void Quick() { query.Check(); }
    protected void Check() { query.Check(); }
    protected void Image() { query.Check(); }
    protected bool IsWindowVisible(IntPtr hwnd) { return true; }
    protected List<IntPtr> Enumerate() {
        var list = new List<IntPtr> { table, new IntPtr(80) };
        if (Scenario.Fault == "second-table") list.Add(new IntPtr(44));
        return list;
    }
    protected GingerGridSite SiteOf(IntPtr hwnd) { return new GingerGridSite(hwnd.ToInt64(), 42, 5, true, true); }
    protected GingerGridSite BoundSite(IntPtr hwnd, Accessibility.IAccessible client) { return SiteOf(hwnd); }
    protected Accessibility.IAccessible OpenClient(IntPtr hwnd) {
        return new Accessibility.IAccessible(hwnd.ToInt64() == 80 ? 42 : 24, 0);
    }
    protected GingerGridSample Sample(int index) {
        if (index != Scenario.Samples++ * 16 || (Scenario.Fault == "retired" && index == 496)) throw Invalid();
        return new GingerGridSample { Index = index, ImageName = "Ginger4.exe", TableClass = "Grid" };
    }
    protected static int AccessibleChildren(Accessibility.IAccessible parent, int start, int count,
        object[] slots, out int obtained) {
        int total = parent.accChildCount;
        obtained = Math.Min(total - start, count);
        if (parent.Role == 24 && count > 1) {
            Scenario.Full++;
            if (Scenario.Fault == "truncated") obtained--;
            if (Scenario.Fault == "grew") obtained++;
        }
        if (parent.Role == 28 && parent.Index == 501 && Scenario.Fault == "short-cell") obtained--;
        for (int j = 0; j < obtained; ++j) {
            int i = j + start;
            if (parent.Role == 24) slots[j] = new Accessibility.IAccessible(i == 0 || i == 502 ? 3 : 28, i);
            else slots[j] = Scenario.Fault == "duplicate-id" && parent.Index == 501 && j == 3 ? 3 : j + 1;
        }
        if (Scenario.Fault == "wrong-result" && count > 1) return 0;
        return obtained == count ? 0 : 1;
    }
}

public static class Scenario {
    internal static string Fault;
    internal static int Full, HeaderNames, DataNames, Samples;
    public static void Run(string fault) {
        Fault = fault;
        Full = HeaderNames = DataNames = Samples = 0;
        bool finished = false;
        try { GingerGridReply.Run(); finished = true; }
        catch (InvalidOperationException) {}
        catch (InvalidDataException) {}
        bool valid = fault == "ok";
        if (finished != valid || DataNames != 0 ||
            (valid && (Full != 1 || HeaderNames != 9 || Samples != 32)) ||
            ((fault == "second-table" || fault == "wrong-table" || fault == "not-header") && Full != 0) ||
            (fault == "not-header" && HeaderNames != 0))
            throw new Exception("Unexpected grid traversal: " + fault);
    }
}
'@
Add-Type -TypeDefinition (@($fixture,$models,$wire,$source,'}') -join [Environment]::NewLine)
foreach($scenario in @('ok','second-table','wrong-table','not-header','changed-header','short-cell','duplicate-id',
    'truncated','grew','wrong-result','retired')){
    [GridFixture.Scenario]::Run($scenario)
}
"PASS: $([IntPtr]::Size*8)-bit in-memory structure traversal, 500 rows, 32 checkpoints, 10 rejected cases, zero product reads"
