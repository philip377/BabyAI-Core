# Windows PowerShell, x64 + WOW64. Query only the test host, never a desktop window.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/windows/ginger-navigation.ps1'))
function Fragment([string]$from,[string]$to) {
    $start=$source.IndexOf($from,[StringComparison]::Ordinal)
    $stop=$source.IndexOf($to,[StringComparison]::Ordinal)
    if($start -lt 0 -or $stop -le $start){throw 'Missing capacity guard boundary'}
    $source.Substring($start,$stop-$start)
}
$exception=Fragment 'public sealed class GingerProductReadStoppedException ' 'public sealed class GingerCandidateLimitException '
$guard=Fragment 'private sealed class ProductReadSession ' 'private static GingerSelectedProduct ReadSelectedProductOnce('
if($guard -match 'user32|oleacc|SendInput|AccessibleObjectFromWindow|ReadProcessMemory'){throw 'Unexpected desktop or memory access'}
$session=Fragment 'private sealed class ProductReadSession ' 'private static readonly ProductReadSession productSession='
$activation=Fragment 'public static void ActivateForRead(' 'public static void RequireForeground('
# Use the production control flow, but give it only in-memory window methods.
$activation=$activation.Replace('Microsoft.VisualBasic.Interaction.AppActivate(', 'SimulateAppActivate(')
if($activation -match 'Microsoft\.|DllImport|user32|oleacc|SendInput|System\.Diagnostics\.Process'){
    throw 'Unexpected desktop dependency in the activation fixture'
}
$code=@'
using System;
using System.Runtime.InteropServices;
'@ + $exception + @'
public static class CapacityFixture {
    static int probes,changeAt;
    static uint GetWindowThreadProcessId(IntPtr root,out uint p) {
        probes++;
        using(var host=System.Diagnostics.Process.GetCurrentProcess()) p=(uint)host.Id;
        if(probes==changeAt) p=0;
        return 1;
    }
    public static void Run() {
        uint self;
        long started;
        using(var host=System.Diagnostics.Process.GetCurrentProcess()) {
            self=(uint)host.Id; started=host.StartTime.ToUniversalTime().Ticks;
        }
        RequireProductReadCapacity(new IntPtr(1),self);
        RequireProductReadCapacity(new IntPtr(1),self);
        productSession.RequireStarted(self,started);
        bool rejected=false;
        try {productSession.RequireStarted(self,started+1);}
        catch(GingerProductReadStoppedException) {rejected=true;}
        if(!rejected) throw new Exception("Stale UTC process timestamp accepted");
        if(probes!=4) throw new Exception("Owner not checked around each process sample");
        foreach(int boundary in new[]{5,7}) {
            changeAt=boundary;
            try {RequireProductReadCapacity(new IntPtr(1),self);}
            catch(GingerProductReadStoppedException ex) {
                if(ex.Message.Contains("process changed") && probes==boundary) continue;
                throw;
            }
            throw new Exception("Changed owner accepted");
        }
    }
'@ + $guard + "`n}" + @'
public static class ActivationFixture {
    static readonly IntPtr Root=new IntPtr(1);
    static ProductReadSession session;
    static bool minimized,active,fallback,replaced;
    static string calls,failAfter;
    static void RequireProductReadCapacity(IntPtr root,uint p) {
        bool failed=calls==failAfter;
        session.Check(p,failed && replaced ? 2 : 1,true,(failed && !replaced ? 1900L : 900L)*1048576);
    }
    static void WaitForReadableWindow(IntPtr root,uint p) { calls+="W"; }
    static void RequireWindow(IntPtr root,uint p) { throw new Exception("Unexpected activation retry"); }
    static bool IsIconic(IntPtr root) { return minimized; }
    static void ShowWindowAsync(IntPtr root,int mode) {
        if(mode!=9 || root!=Root || !minimized) throw new Exception("Wrong restore target");
        calls+="R"; minimized=false;
    }
    static IntPtr GetForegroundWindow() { return active ? Root : IntPtr.Zero; }
    static void SetForegroundWindow(IntPtr root) { calls+="F"; active=!fallback; }
    static void SimulateAppActivate(int p) { calls+="A"; active=true; }
    static uint GetWindowThreadProcessId(IntPtr root,out uint p) { p=5;return 1; }
    static void RequireForeground(IntPtr root,uint p) {
        if(!active || minimized) throw new Exception("Unverified foreground");
        calls+="V";
    }
    static void Check(bool iconic,bool current,bool useFallback,string failure,string expected) {
        minimized=iconic; active=current; fallback=useFallback; calls=""; failAfter=failure;
        session=new ProductReadSession();
        session.Check(5,1,true,900L*1048576);
        bool stopped=false;
        try { ActivateForRead(Root,5); }
        catch(GingerProductReadStoppedException ex) {
            if(!ex.Message.Contains(replaced ? "process changed" : "budget exhausted")) throw;
            stopped=true;
        }
        if(stopped!=(failure!=null) || calls!=expected)
            throw new Exception("Activation boundary "+failure+" expected "+expected+", observed "+calls+", stopped="+stopped);
    }
    public static void Run() {
        // W = wait, R = restore, F = foreground request, A = fallback, V = verification.
        foreach(bool restart in new[]{false,true}) {
            replaced=restart;
            Check(true,false,true,"","");
            Check(true,false,true,"W","W");
            Check(false,false,false,"W","W");
            Check(false,true,false,"W","W");
            Check(true,false,true,"WR","WR");
            Check(true,true,false,"WR","WR");
            Check(true,false,true,"WRF","WRF");
            Check(true,false,true,"WRFAV","WRFAV");
            Check(false,false,false,"WFV","WFV");
        }
        Check(false,true,false,null,"W");
        Check(false,false,false,null,"WFV");
        Check(true,false,true,null,"WRFAV");
    }
'@ + $session + "`n" + $activation + "`n}"
Add-Type -TypeDefinition $code
[CapacityFixture]::Run()
[ActivationFixture]::Run()
"PASS: $([IntPtr]::Size*8)-bit host, process times, architecture, read budget, ownership and 21 simulated activation cases. No UI."

# Run the independent grid algorithm in the same architecture without loading
# either the COM declaration or the native window implementation.
& (Join-Path $PSScriptRoot 'ginger-grid-structure-smoke.ps1')
& (Join-Path $PSScriptRoot 'ginger-tabs-surface-smoke.ps1')
