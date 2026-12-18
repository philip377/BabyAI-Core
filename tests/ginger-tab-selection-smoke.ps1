# Production orchestration with synthetic documents, tab frames and OCR only.
# No driver import, screen capture, Windows Forms, native API or real process.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/windows/ginger-new-matching-tab.ps1'))
$startMarker='# Begin bound tab selection orchestration.'
$endMarker='# End bound tab selection orchestration.'
$start=$source.IndexOf($startMarker,[StringComparison]::Ordinal)
$end=$source.IndexOf($endMarker,[StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start){throw 'Production tab orchestration boundaries missing'}
$fragmentText=$source.Substring($start+$startMarker.Length,$end-$start-$startMarker.Length)
if($fragmentText -match 'Get-Process|Add-Type|ActivateForRead|Start-Process|CopyFromScreen|DllImport|Invoke-Expression|ginger-windows-ocr\.ps1'){
    throw 'Synthetic fragment unexpectedly includes desktop, process or real OCR setup'
}
$fragment=[scriptblock]::Create($fragmentText)
$navigationSource=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/windows/ginger-navigation.ps1'))
function Read-ProductionMethod([string]$Signature) {
    $methodStart=$navigationSource.IndexOf($Signature,[StringComparison]::Ordinal)
    if($methodStart -lt 0){throw "Production native guard missing: $Signature"}
    $brace=$navigationSource.IndexOf('{',$methodStart);$depth=1;$methodEnd=$brace+1
    while($methodEnd -lt $navigationSource.Length -and $depth -gt 0) {
        if($navigationSource[$methodEnd] -eq '{'){$depth++}
        if($navigationSource[$methodEnd] -eq '}'){$depth--}
        $methodEnd++
    }
    if($depth -ne 0){throw 'Production native guard boundary missing'}
    return $navigationSource.Substring($methodStart,$methodEnd-$methodStart)
}
$nativeGuards=@(
    Read-ProductionMethod 'public static void RequireForeground('
    Read-ProductionMethod 'private static void RequireTabSurface('
    Read-ProductionMethod 'public static void RequireTabTarget('
)
$tabChecks=@(
    Read-ProductionMethod 'public static string NormalizeTabLabel('
    Read-ProductionMethod 'public static void RequireSelectedTab('
)
if((($nativeGuards + $tabChecks) -join '') -match 'DllImport|SendInput|CopyFromScreen|ActivateForRead'){throw 'Unexpected input/native import in extracted guards'}
$fixtureTypes=@'
using System;
using System.Collections.Generic;
public class GingerUiBusyException : System.Exception { public GingerUiBusyException() : base("Synthetic tab timeout") {} }
public class GingerPriceDocument { public string Number; public string Supplier; public bool CanWrite=false; }
public class GingerTabCandidate {
    public long Handle,Parent; public int X,Y,Width,Height;
}
public static class GingerMenuAccess {
    public static string Number,Supplier,GeometryChange,TargetFailure,StrictFailure,FinalNumber,FinalSupplier;
    public static int IdentityReads,StrictReads,TabReads,TargetChecks,WindowChecks,Clicks;
    public static bool UnknownClick;
    public static readonly List<string> Events=new List<string>();
    public static void Reset() {
        Number="Doc-A";Supplier="Supplier-A";GeometryChange=TargetFailure="";
        StrictFailure="";FinalNumber=FinalSupplier=null;
        IdentityReads=StrictReads=TabReads=TargetChecks=WindowChecks=Clicks=0;UnknownClick=false;Events.Clear();
    }
    private static void Owner(IntPtr root,uint process) {
        if(root.ToInt64()!=42 || process!=7) throw new Exception("Unexpected synthetic process/window");
    }
    public static string Normalize(string value) {return (value ?? "").Replace("&","").Trim().ToLowerInvariant();}
'@ + [Environment]::NewLine + ($tabChecks -join [Environment]::NewLine) + @'

    public static void RequireWindow(IntPtr root,uint process) {Owner(root,process);WindowChecks++;Events.Add("window");}
    public static void RequireForeground(IntPtr root,uint process) {Owner(root,process);if(TargetFailure!="")throw new Exception(TargetFailure);}
    public static GingerPriceDocument ReadDocumentIdentity(IntPtr root,uint process) {
        Owner(root,process);IdentityReads++;Events.Add("document");
        return new GingerPriceDocument {Number=Number,Supplier=Supplier};
    }
    public static GingerPriceDocument ReadPriceDocument(IntPtr root,uint process) {
        Owner(root,process);StrictReads++;Events.Add("strict_document");
        if(StrictFailure!="")throw new InvalidOperationException(StrictFailure);
        return new GingerPriceDocument {Number=FinalNumber ?? Number,Supplier=FinalSupplier ?? Supplier};
    }
    public static GingerTabCandidate[] TabCandidates(IntPtr root,uint process) {
        Owner(root,process);TabReads++;Events.Add("geometry");
        var tabs=new List<GingerTabCandidate>();
        for(int i=0;i<3;i++) tabs.Add(new GingerTabCandidate {Handle=100+i,Parent=90,X=10+i*202,Y=20,Width=200,Height=24});
        if(GeometryChange=="handle")tabs[0].Handle=999;
        if(GeometryChange=="parent")tabs[0].Parent=999;
        if(GeometryChange=="x")tabs[0].X++;
        if(GeometryChange=="y")tabs[0].Y++;
        if(GeometryChange=="width")tabs[0].Width++;
        if(GeometryChange=="height")tabs[0].Height++;
        if(GeometryChange=="missing")tabs.RemoveAt(2);
        if(GeometryChange=="extra")tabs.Add(new GingerTabCandidate {Handle=103,Parent=90,X=616,Y=20,Width=200,Height=24});
        if(GeometryChange=="duplicate")tabs[2]=tabs[0];
        return tabs.ToArray();
    }
    public static void RequireTabTarget(IntPtr root,uint process,GingerTabCandidate expected) {
        Owner(root,process);TargetChecks++;Events.Add("target:"+expected.Handle);
        if(TargetFailure!="")throw new Exception(TargetFailure);
        // Geometry is deliberately not checked by this double: the production
        // Require-TabGeometry orchestration must detect the changed snapshots.
    }
    public static void ClickVerifiedTab(IntPtr root,uint process,GingerTabCandidate expected,bool confirmed) {
        Owner(root,process);if(!confirmed)throw new Exception("Unconfirmed synthetic click");
        Clicks++;Events.Add("click:"+expected.Handle);
        if(UnknownClick)throw new Exception("Tab click outcome unknown; no retry");
    }
}
'@ + @'

// Compile the actual native guard bodies against scalar dependencies only.
// A minimized HWND can still equal foreground; reject it before geometry/input.
public static class TabTargetGuardFixture {
    private struct Point { public int X,Y; }
    private static bool minimized,covered,changed;
    private static long foreground;
    private static int scale,windowChecks,geometryReads,scaleChecks,checks,desktopWidth,desktopHeight;
    private static int displays,hiddenX,hiddenY;
    private static void RequireWindow(IntPtr root,uint process) {
        if(root.ToInt64()!=42 || process!=7)throw new Exception("Unexpected synthetic owner");
        windowChecks++;
    }
    private static bool IsIconic(IntPtr root) {return minimized;}
    private static IntPtr GetForegroundWindow() {return new IntPtr(foreground);}
    private static uint GetWindowThreadProcessId(IntPtr root,out uint owner) {owner=7;return 1;}
    private static void RequireInputScale(IntPtr root) {scaleChecks++;if(scale!=100)throw new InvalidOperationException("unsupported scale");}
    private static GingerTabCandidate[] TabCandidates(IntPtr root,uint process) {
        geometryReads++;
        return new[] {new GingerTabCandidate {Handle=changed?999:101,Parent=90,X=212,Y=20,Width=200,Height=24}};
    }
    private static IntPtr WindowFromPoint(Point point) {return new IntPtr(covered || (point.X==hiddenX && point.Y==hiddenY)?999:101);}
    private static int GetSystemMetrics(int metric) {return metric==78?desktopWidth:metric==79?desktopHeight:metric==80?displays:0;}
    private static GingerTabCandidate Expected() {return new GingerTabCandidate {Handle=101,Parent=90,X=212,Y=20,Width=200,Height=24};}
    private static void Reset() {minimized=covered=changed=false;foreground=42;scale=100;windowChecks=geometryReads=scaleChecks=0;desktopWidth=1920;desktopHeight=1080;displays=1;hiddenX=hiddenY=-1;}
    private static void Check(bool value,string message) {checks++;if(!value)throw new Exception(message);}
    private static void Denied(string message) {
        try {RequireTabTarget(new IntPtr(42),7,Expected());}
        catch(InvalidOperationException error) {Check(error.Message.Contains(message),"Unexpected target rejection: "+error.Message);return;}
        throw new Exception("Production target guard accepted "+message);
    }
'@ + [Environment]::NewLine + ($nativeGuards -join [Environment]::NewLine) + @'

    public static int Run() {
        checks=0;
        Reset();minimized=true;Denied("Ginger window is minimized");
        Check(foreground==42 && windowChecks==1 && geometryReads==0 && scaleChecks==0,
            "Minimized foreground target continued into geometry instead of stopping");
        Reset();foreground=99;Denied("Foreground changed");
        Check(geometryReads==0 && scaleChecks==0,"Wrong foreground continued into geometry");
        Reset();scale=150;Denied("unsupported scale");
        Reset();covered=true;Denied("Tab is covered");
        Reset();desktopWidth=411;Denied("Tab outside desktop");
        Reset();desktopHeight=43;Denied("Tab outside desktop");
        Reset();desktopWidth=412;desktopHeight=44;RequireTabTarget(new IntPtr(42),7,Expected());
        RequireTabSurface(Expected(),true);
        foreach(int x in new[]{214,409}) foreach(int y in new[]{22,41}) {
            Reset();hiddenX=x;hiddenY=y;
            try {RequireTabSurface(Expected(),true);throw new Exception("Covered edge accepted");}
            catch(InvalidOperationException e){Check(e.Message.Contains("edge"),"Wrong edge rejection");}
        }
        Reset();displays=2;
        try {RequireTabSurface(Expected(),true);throw new Exception("Display change accepted");}
        catch(InvalidOperationException e){Check(e.Message.Contains("display"),"Wrong display rejection");}
        Reset();changed=true;Denied("Tab target changed");
        Reset();RequireTabTarget(new IntPtr(42),7,Expected());
        Check(windowChecks==1 && geometryReads==1 && scaleChecks==1,"Valid target skipped its native guards");
        return checks;
    }
}
'@
Add-Type -TypeDefinition $fixtureTypes -Language CSharp
$nativeChecks=[TabTargetGuardFixture]::Run()
$temporaryRoot=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
$fixtureRoot=Join-Path $temporaryRoot ('babyai-tab-selection-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixtureRoot)
$script:checks=0
$script:cases=0
function Require([bool]$Condition,[string]$Message) {
    $script:checks++
    if(-not $Condition){throw $Message}
}
function Change-SyntheticState([string]$Event) {
    if(-not $scenario.Changes.ContainsKey($Event)){return}
    $change=[string]$scenario.Changes[$Event]
    [GingerMenuAccess]::Events.Add('change:'+$change)
    switch($change) {
        'number' {[GingerMenuAccess]::Number='Other document'}
        'supplier' {[GingerMenuAccess]::Supplier='Other supplier'}
        'number_case' {[GingerMenuAccess]::Number='doc-a'}
        'supplier_case' {[GingerMenuAccess]::Supplier='supplier-a'}
        'foreground' {[GingerMenuAccess]::TargetFailure='Synthetic foreground changed'}
        'dpi' {[GingerMenuAccess]::TargetFailure='Synthetic unsupported DPI'}
        'covered' {[GingerMenuAccess]::TargetFailure='Synthetic target covered'}
        'cancel' {throw [OperationCanceledException]::new('Synthetic cancellation')}
        default {[GingerMenuAccess]::GeometryChange=$change}
    }
}
function Read-TabFrame($Tab,[string]$Name) {
    if($Name -ceq 'before-1' -and $scenario.BusyReads -gt 0) {
        $scenario.BusyReads--
        throw [GingerUiBusyException]::new()
    }
    Change-SyntheticState ('before:'+$Name)
    [GingerMenuAccess]::RequireTabTarget($window,$processId,$Tab)
    [GingerMenuAccess]::Events.Add('frame:'+$Name)
    $script:frameNames.Add($Name)
    $index=[int]($Tab.Handle-100)
    if($index -lt 0 -or $index -gt 2){throw 'Unexpected synthetic frame target'}
    $after=$Name.StartsWith('after',[StringComparison]::Ordinal)
    $blue=0.0
    if($after) {
        if($index -eq $scenario.TargetIndex -and -not $scenario.WrongAfterBlue){$blue=0.8}
        if($index -ne $scenario.TargetIndex -and $scenario.OtherAfterBlue){$blue=0.8}
    } elseif($scenario.AlreadySelected -and $index -eq $scenario.TargetIndex) {$blue=0.8}
    $hash='pixels-'+$index
    if($scenario.ChangedPixelFrame -ceq $Name){$hash='changed-'+$index}
    if($scenario.CaseOnlyPixelFrame -ceq $Name){$hash=$hash.ToUpperInvariant()}
    Change-SyntheticState ('after:'+$Name)
    [GingerMenuAccess]::RequireTabTarget($window,$processId,$Tab)
    Change-SyntheticState ('return:'+$Name)
    return [pscustomobject]@{path=(Join-Path $directory ($Name+'.png'));ocr_path=(Join-Path $directory ($Name+'-ocr.png'));hash=$hash;blue_ratio=$blue}
}
function Invoke-TabOcr([string]$Path) {
    $script:ocrCalls++
    [GingerMenuAccess]::Events.Add('ocr')
    if($scenario.OcrFailure){throw 'Synthetic OCR unavailable'}
    $name=[IO.Path]::GetFileName($Path)
    if($name -cnotmatch '^before-([0-2])-ocr\.png$'){throw 'OCR requested for an unexpected frame'}
    $index=[int]$Matches[1]
    $label='Другая вкладка'
    if($scenario.Labels -eq 'none') {$label='Сопоставление - новые товары'}
    elseif($index -eq $scenario.TargetIndex -or ($scenario.Labels -eq 'duplicate' -and $index -eq (($scenario.TargetIndex+1)%3))) {
        $label=if($scenario.Labels -eq 'normalized'){'  СОПОСТАВЛЕНИЕ  —  НОВЫЕ  '}else{'Сопоставление - новые'}
    }
    return @([pscustomobject]@{text=$label})
}
function Start-Sleep([int]$Milliseconds) {
    if($Milliseconds -eq 400) {
        Change-SyntheticState 'busy-wait'
        return
    }
    if($Milliseconds -ne 500){throw 'Unexpected synthetic settling interval'}
    $script:waits++
    [GingerMenuAccess]::Events.Add('settle')
}
function Invoke-SelectionCase {
    param([string]$Name,[hashtable]$Options=@{},[string]$Failure='',[int]$ExpectedClicks=0,[switch]$PostFailure,[int]$ExpectedStrictReads=0)
    [GingerMenuAccess]::Reset()
    $script:cases++
    $script:frameNames=[Collections.Generic.List[string]]::new()
    $script:ocrCalls=0;$script:waits=0
    $scenario=@{BusyReads=0;AlreadySelected=$false;TargetIndex=1;Changes=@{};ChangedPixelFrame='';CaseOnlyPixelFrame='';Labels='exact';OcrFailure=$false;WrongAfterBlue=$false;OtherAfterBlue=$false}
    foreach($key in $Options.Keys){$scenario[$key]=$Options[$key]}
    if($Options.ContainsKey('InitialNumber')){[GingerMenuAccess]::Number=$Options.InitialNumber}
    if($Options.ContainsKey('InitialSupplier')){[GingerMenuAccess]::Supplier=$Options.InitialSupplier}
    if($Options.ContainsKey('InitialGeometry')){[GingerMenuAccess]::GeometryChange=$Options.InitialGeometry}
    if($Options.ContainsKey('UnknownClick')){[GingerMenuAccess]::UnknownClick=$Options.UnknownClick}
    if($Options.ContainsKey('StrictFailure')){[GingerMenuAccess]::StrictFailure=$Options.StrictFailure}
    if($Options.ContainsKey('FinalNumber')){[GingerMenuAccess]::FinalNumber=$Options.FinalNumber}
    if($Options.ContainsKey('FinalSupplier')){[GingerMenuAccess]::FinalSupplier=$Options.FinalSupplier}
    $window=[IntPtr]42;$processId=[uint32]7
    $expectedDocument=[GingerPriceDocument]@{Number='Doc-A';Supplier='Supplier-A'}
    $directory=Join-Path $fixtureRoot ([string]$script:cases)
    [void][IO.Directory]::CreateDirectory($directory)
    $errorMessage=$null;$result=$null
    try {
        $raw=@(& $fragment)
        Require ($raw.Count -gt 0) "$Name returned no result"
        $result=ConvertFrom-Json -InputObject ($raw -join [Environment]::NewLine)
    } catch {$errorMessage=$_.Exception.GetBaseException().Message}
    Require ([GingerMenuAccess]::Clicks -eq $ExpectedClicks) "$Name sent an unexpected or repeated click"
    Require ($script:ocrCalls -le 3) "$Name repeated OCR"
    Require ($script:waits -le 1) "$Name repeated a settling/input cycle"
    $strictReads=if($Failure){$ExpectedStrictReads}else{1}
    Require ([GingerMenuAccess]::StrictReads -eq $strictReads) "$Name skipped, repeated or prematurely attempted strict table proof"
    if($Failure) {
        Require ($null -ne $errorMessage -and $errorMessage.Contains($Failure)) "$Name failed unexpectedly: $errorMessage"
        Require ($null -eq $result) "$Name published a successful result after failure"
        if(-not $PostFailure) {
            Require ($script:waits -eq 0 -and @($script:frameNames | Where-Object {$_ -like 'after*'}).Count -eq 0) "$Name continued beyond its pre-action/input failure"
        }
    } else {
        Require ($null -eq $errorMessage) "$Name failed: $errorMessage"
        Require ($result.status -ceq 'new_matching_tab_visually_selected' -and $result.can_match -eq $false) "$Name returned an unsupported success/authority"
        Require ([bool]$result.clicked -eq ($ExpectedClicks -eq 1) -and $result.document_number_and_supplier_stable -eq $true) "$Name misstated click/document outcome"
        Require ($result.diagnostics -ceq $directory) "$Name lost its diagnostic directory"
        Require ($result.process_id -eq 7 -and $result.window_handle -eq 42 -and $result.document.Number -ceq 'Doc-A' -and $result.document.Supplier -ceq 'Supplier-A') "$Name returned an unbound process/document result"
        Require ($script:ocrCalls -eq 3 -and $script:frameNames.Count -eq 9 -and $script:waits -eq 1) "$Name skipped full OCR/recheck/after observations"
        Require ([GingerMenuAccess]::IdentityReads -ge 3 -and [GingerMenuAccess]::TabReads -ge 3) "$Name skipped identity or whole-tab rechecks"
        $events=@([GingerMenuAccess]::Events)
        $lastRecheck=[Array]::IndexOf($events,'frame:recheck-2')
        $action=if($ExpectedClicks -eq 1){[Array]::IndexOf($events,('click:'+(100+$scenario.TargetIndex)))}else{[Array]::IndexOf($events,'settle')}
        Require ($lastRecheck -ge 0 -and $action -gt $lastRecheck) "$Name changed the input ordering"
        Require (@($events[($lastRecheck+1)..($action-1)] | Where-Object {$_ -ceq 'document'}).Count -ge 1) "$Name did not recheck the document after the final recheck frame"
        Require (@($events[($lastRecheck+1)..($action-1)] | Where-Object {$_ -ceq ('target:'+(100+$scenario.TargetIndex))}).Count -ge 1) "$Name did not verify the native target before click/accept"
    }
    if([GingerMenuAccess]::StrictReads -gt 0) {
        $events=@([GingerMenuAccess]::Events)
        $strictIndex=[Array]::IndexOf($events,'strict_document')
        $afterIndices=@(for($index=0;$index -lt $events.Count;$index++){if($events[$index] -like 'frame:after*'){$index}})
        Require ($afterIndices.Count -eq 3 -and $strictIndex -gt $afterIndices[-1]) "$Name used strict proof before observing the final tab appearance"
        Require ($events[-1] -ceq 'strict_document') "$Name continued observation or input after the final strict proof/result failure"
    }
    return [pscustomobject]@{Frames=@($script:frameNames);Events=@([GingerMenuAccess]::Events);Ocr=$script:ocrCalls;Waits=$script:waits}
}
try {
    [void](Invoke-SelectionCase 'one transient tab timeout' @{BusyReads=1;AlreadySelected=$true})
    [void](Invoke-SelectionCase 'persistent tab timeout' @{BusyReads=2} -Failure 'Synthetic tab timeout')
    [void](Invoke-SelectionCase 'supplier changed during busy wait' @{BusyReads=1;Changes=@{'busy-wait'='supplier'}} -Failure 'Supplier price document changed')
    foreach($index in 0,1,2) {
        [void](Invoke-SelectionCase "inactive target $index" @{TargetIndex=$index} -ExpectedClicks 1)
        [void](Invoke-SelectionCase "already selected target $index" @{TargetIndex=$index;AlreadySelected=$true})
    }
    [void](Invoke-SelectionCase 'normalized exact caption' @{Labels='normalized'} -ExpectedClicks 1)
    foreach($field in 'InitialNumber','InitialSupplier') {
        foreach($value in 'changed','doc-a','supplier-a') {
            $options=@{};$options[$field]=$value
            $case=Invoke-SelectionCase "initial $field/$value" $options -Failure 'Supplier price document changed'
            Require ($case.Frames.Count -eq 0 -and $case.Ocr -eq 0) 'Initial document rejection still observed tabs'
        }
    }
    foreach($change in 'number','supplier','number_case','supplier_case') {
        foreach($event in 'after:before-1','after:recheck-2') {
            foreach($selected in $false,$true) {
                [void](Invoke-SelectionCase "$event $change selected=$selected" @{Changes=@{$event=$change};AlreadySelected=$selected} -Failure 'Supplier price document changed')
            }
        }
        foreach($selected in $false,$true) {
            [void](Invoke-SelectionCase "post $change selected=$selected" @{Changes=@{'after:after'=$change};AlreadySelected=$selected} -Failure 'Supplier price document changed' -ExpectedClicks ([int](-not $selected)) -PostFailure)
        }
    }
    foreach($geometry in 'handle','parent','x','y','width','height','missing','extra','duplicate') {
        foreach($selected in $false,$true) {
            $expectedFailure=if($geometry -in 'missing','extra'){'Tab group changed'}else{'Tab geometry changed'}
            [void](Invoke-SelectionCase "preaction geometry $geometry selected=$selected" @{Changes=@{'after:recheck-2'=$geometry};AlreadySelected=$selected} -Failure $expectedFailure)
        }
    }
    foreach($geometry in 'missing','extra') {
        [void](Invoke-SelectionCase "initial geometry $geometry" @{InitialGeometry=$geometry} -Failure 'One three-tab group required')
    }
    foreach($selected in $false,$true) {
        [void](Invoke-SelectionCase "post geometry selected=$selected" @{Changes=@{'after:after-2'='x'};AlreadySelected=$selected} -Failure 'Tab geometry changed' -ExpectedClicks ([int](-not $selected)) -PostFailure)
        foreach($failure in 'foreground','dpi','covered') {
            $message=switch($failure){'foreground'{'Synthetic foreground changed'}'dpi'{'Synthetic unsupported DPI'}'covered'{'Synthetic target covered'}}
            [void](Invoke-SelectionCase "$failure selected=$selected" @{Changes=@{'return:recheck-2'=$failure};AlreadySelected=$selected} -Failure $message)
        }
        foreach($frame in 'recheck-0','recheck-1','recheck-2') {
            [void](Invoke-SelectionCase "changed $frame selected=$selected" @{ChangedPixelFrame=$frame;AlreadySelected=$selected} -Failure 'Tab pixels changed')
        }
        [void](Invoke-SelectionCase "case-only hash change selected=$selected" @{CaseOnlyPixelFrame='recheck-1';AlreadySelected=$selected} -Failure 'Tab pixels changed')
        foreach($option in 'WrongAfterBlue','OtherAfterBlue') {
            $options=@{AlreadySelected=$selected};$options[$option]=$true
            [void](Invoke-SelectionCase "$option selected=$selected" $options -Failure 'Selected-tab appearance not verified' -ExpectedClicks ([int](-not $selected)) -PostFailure)
        }
    }
    foreach($labels in 'none','duplicate') {
        [void](Invoke-SelectionCase "caption $labels" @{Labels=$labels} -Failure 'Exact new matching tab label not uniquely recognized')
    }
    $ocr=Invoke-SelectionCase 'OCR failure' @{OcrFailure=$true} -Failure 'Synthetic OCR unavailable'
    Require ($ocr.Ocr -eq 1 -and $ocr.Frames.Count -eq 1) 'OCR failure was retried or ignored'
    $unknown=Invoke-SelectionCase 'unknown click outcome' @{UnknownClick=$true} -Failure 'Tab click outcome unknown' -ExpectedClicks 1
    Require ($unknown.Waits -eq 0 -and @($unknown.Frames | Where-Object {$_ -like 'after*'}).Count -eq 0) 'Unknown input continued to postprocessing or retry'
    [void](Invoke-SelectionCase 'cancellation before input' @{Changes=@{'after:recheck-2'='cancel'}} -Failure 'Synthetic cancellation')
    foreach($selected in $false,$true) {
        foreach($count in 0,2) {
            $message="matching_tables=$count; Supplier price document table not verified"
            [void](Invoke-SelectionCase "final table count $count selected=$selected" @{AlreadySelected=$selected;StrictFailure=$message} -Failure $message -ExpectedClicks ([int](-not $selected)) -PostFailure -ExpectedStrictReads 1)
        }
        foreach($field in 'FinalNumber','FinalSupplier') {
            foreach($value in 'different','doc-a','supplier-a') {
                $options=@{AlreadySelected=$selected};$options[$field]=$value
                [void](Invoke-SelectionCase "final $field/$value selected=$selected" $options -Failure 'Supplier price document changed after tab selection' -ExpectedClicks ([int](-not $selected)) -PostFailure -ExpectedStrictReads 1)
            }
        }
    }
    Write-Output "PASS: $script:cases bound tab scenarios, $script:checks checks + $nativeChecks production native-guard checks; no native UI or model"
} finally {
    $cleanup=[IO.Path]::GetFullPath($fixtureRoot)
    if([IO.Path]::GetDirectoryName($cleanup) -cne $temporaryRoot -or -not [IO.Path]::GetFileName($cleanup).StartsWith('babyai-tab-selection-',[StringComparison]::Ordinal)){
        throw 'Unexpected tab test cleanup path'
    }
    if(Test-Path -LiteralPath $cleanup) {
        if(([IO.File]::GetAttributes($cleanup) -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Unexpected tab fixture reparse point'}
        Remove-Item -LiteralPath $cleanup -Recurse -Force
    }
}
