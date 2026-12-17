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
if($source -notmatch 'public static void ActivateForRead\(IntPtr root,uint process\)\s*\{\s*RequireProductReadCapacity\(root,process\);'){
    throw 'Activation must check capacity before interacting with the window'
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
        using(var host=System.Diagnostics.Process.GetCurrentProcess()) self=(uint)host.Id;
        RequireProductReadCapacity(new IntPtr(1),self);
        RequireProductReadCapacity(new IntPtr(1),self);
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
'@ + $guard + "`n}"
Add-Type -TypeDefinition $code
[CapacityFixture]::Run()
"PASS: $([IntPtr]::Size*8)-bit host, process times, architecture, read budget and ownership. No UI."
