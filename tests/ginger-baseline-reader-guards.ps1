# Windows PowerShell 5.1, separate process. Only this library is imported.
# The stream, request, session factory, reader and verifier below are test doubles.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if(('GingerBaselineInput' -as [type]) -or ('GingerMenuAccess' -as [type])){
    throw 'The bridge guards require a fresh process'
}
$path=Join-Path $PSScriptRoot '../scripts/windows/ginger-baseline-reader.ps1'
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
if($errors.Count -or !$ast -or $ast.ParamBlock -or $ast.BeginBlock -or $ast.ProcessBlock -or
   $ast.DynamicParamBlock -or !$ast.EndBlock -or $ast.EndBlock.Traps -or $ast.EndBlock.Statements.Count -ne 1 -or
   $ast.EndBlock.Statements[0] -isnot [Management.Automation.Language.FunctionDefinitionAst] -or
   $ast.EndBlock.Statements[0].Name -cne 'Invoke-GingerBaselineRead'){
    throw 'Expected an inert library containing only the reader'
}
$allowed=@('New-GingerBaselineTabSession','Read-GingerBaselinePacket','ForEach-Object','Set-StrictMode')
foreach($call in $ast.FindAll({param($n)$n -is [Management.Automation.Language.CommandAst]},$true)){
    if($call.GetCommandName() -notin $allowed -or $call.InvocationOperator -ne 'Unknown'){
        throw 'Unexpected command or dynamic invocation in reader'
    }
}
$allowedTypes=@('IO.Stream','GingerBaselineInput','Diagnostics.Stopwatch','DateTime',
    'GingerMenuAccess+BaselineTabSession','object','string','Management.Automation.MethodInvocationException',
    'Runtime.InteropServices.COMException','type')
$allowedCalls=@('Read','StartNew','ReferenceEquals','Dispose','VerifyRequest','VerifyResponse')
$rpcThrows=0
foreach($node in $ast.FindAll({param($n)$true},$true)){
    if($node -is [Management.Automation.Language.InvokeMemberExpressionAst] -and $node.Static -and
       $node.Extent.Text -ceq "[Runtime.InteropServices.COMException]::new('Ginger baseline read failed',0x80010100)"){
        $parent=$node.Parent
        while($parent -is [Management.Automation.Language.CommandExpressionAst] -or
              $parent -is [Management.Automation.Language.PipelineAst]){$parent=$parent.Parent}
        if($parent -isnot [Management.Automation.Language.ThrowStatementAst]){throw 'Unexpected numeric refusal'}
        $rpcThrows++
        continue
    }
    if((($node -is [Management.Automation.Language.TypeExpressionAst] -or
         $node -is [Management.Automation.Language.TypeConstraintAst]) -and $node.TypeName.FullName -notin $allowedTypes) -or
       ($node -is [Management.Automation.Language.InvokeMemberExpressionAst] -and
        ($node.Member -isnot [Management.Automation.Language.StringConstantExpressionAst] -or $node.Member.Value -notin $allowedCalls)) -or
       $node -is [Management.Automation.Language.FileRedirectionAst] -or
       $node -is [Management.Automation.Language.UsingStatementAst]){
        throw 'Unexpected type, invocation or redirection in reader'
    }
}
if($rpcThrows -ne 1){throw 'Expected only one numeric refusal'}
# Run the exact AST that was inspected, without reopening the script.
. ($ast.GetScriptBlock())

Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Threading;
public sealed class GingerBaselineInput {
    public static GingerBaselineInput Current;
    public static Stream Expected;
    public static int Inputs,Factories,Sessions,Requests,Reads,Responses,Disposals;
    public static string Mode;
    public Guid SessionId {get;private set;}
    public string SessionRoot {get;private set;}
    public uint ProcessId {get;private set;}
    public long StartedUtcTicks {get;private set;}
    public long MainHandle {get;private set;}
    public long TableHandle {get;private set;}
    public string DocumentNumber {get;private set;}
    public string SupplierName {get;private set;}
    public int RowCount {get;private set;}
    public long DeadlineUtcTicks {get;private set;}
    public static void Begin(string mode,Stream source){
        Mode=mode;Expected=source;
        Inputs=Factories=Sessions=Requests=Reads=Responses=Disposals=0;
        Current=new GingerBaselineInput {
            SessionId=Guid.NewGuid(),SessionRoot=@"X:\synthetic-secret",ProcessId=17,
            StartedUtcTicks=DateTime.UtcNow.AddMinutes(-1).Ticks,MainHandle=29,TableHandle=31,
            DocumentNumber="synthetic-secret-number",SupplierName="synthetic-secret-name",RowCount=43,
            DeadlineUtcTicks=DateTime.UtcNow.AddMilliseconds(mode.StartsWith("expiry-")?350:60000).Ticks
        };
    }
    public static GingerBaselineInput Read(Stream source){
        if(++Inputs!=1 || !Object.ReferenceEquals(source,Expected) || Mode=="bad-input")
            throw new InvalidDataException("synthetic-secret");
        if(Mode=="rpc-input")throw Rpc();
        return Current;
    }
    public static System.Runtime.InteropServices.COMException Rpc(){
        return new System.Runtime.InteropServices.COMException("synthetic-secret",unchecked((int)0x80010100));
    }
    public static void Check(Guid id,string root,uint pid,long started,long main,long table,
                             string document,string supplier,int rows,long deadline){
        var c=Current;
        if(c.SessionId!=id || c.SessionRoot!=root || c.ProcessId!=pid || c.StartedUtcTicks!=started ||
           c.MainHandle!=main || c.TableHandle!=table || c.DocumentNumber!=document ||
           c.SupplierName!=supplier || c.RowCount!=rows || c.DeadlineUtcTicks!=deadline)
            throw new InvalidDataException("synthetic-secret");
    }
}
public static class GingerMenuAccess {
    public sealed class BaselineTabSession : IDisposable {
        private bool disposed,verified;
        public BaselineTabSession(){GingerBaselineInput.Sessions++;}
        public void VerifyRequest(Guid sessionId,string sessionRoot,uint processId,long startedUtcTicks,
            long mainHandle,long tableHandle,string documentNumber,string supplierName,int rowCount,long deadlineUtcTicks){
            GingerBaselineInput.Requests++;
            GingerBaselineInput.Check(sessionId,sessionRoot,processId,startedUtcTicks,mainHandle,tableHandle,
                documentNumber,supplierName,rowCount,deadlineUtcTicks);
            if(disposed || verified || GingerBaselineInput.Reads!=0 || GingerBaselineInput.Mode=="bad-request")
                throw new InvalidDataException("synthetic-secret");
            if(GingerBaselineInput.Mode=="expiry-request")Thread.Sleep(400);
            verified=true;
        }
        public void BeginRead(){
            if(++GingerBaselineInput.Reads!=1 || !verified || disposed)throw new InvalidDataException("synthetic-secret");
            switch(GingerBaselineInput.Mode){
                case "rpc": case "rpc-noise": case "rpc-after-packet": case "rpc-and-cleanup":
                    throw GingerBaselineInput.Rpc();
                case "rpc-wrong-code":
                    throw new System.Runtime.InteropServices.COMException("0x80010100 synthetic-secret",unchecked((int)0x80010101));
                case "rpc-wrong-type":
                    throw new System.Runtime.InteropServices.ExternalException("synthetic-secret",unchecked((int)0x80010100));
                case "rpc-nested":
                    throw new InvalidOperationException("synthetic-secret",GingerBaselineInput.Rpc());
                case "rpc-text":
                    throw new InvalidOperationException("Ginger accessibility call failed (0x80010100)");
            }
        }
        public void VerifyResponse(string packet,Guid sessionId,string sessionRoot,uint processId,long startedUtcTicks,
            long mainHandle,long tableHandle,string documentNumber,string supplierName,int rowCount,long deadlineUtcTicks){
            GingerBaselineInput.Responses++;
            GingerBaselineInput.Check(sessionId,sessionRoot,processId,startedUtcTicks,mainHandle,tableHandle,
                documentNumber,supplierName,rowCount,deadlineUtcTicks);
            if(disposed || !verified || GingerBaselineInput.Reads!=1 || packet!="{\"ok\":true}" ||
               GingerBaselineInput.Mode=="bad-response")throw new InvalidDataException("synthetic-secret");
        }
        public void Dispose(){
            GingerBaselineInput.Disposals++;
            if(disposed)throw new InvalidDataException("synthetic-secret");
            disposed=true;
            if(GingerBaselineInput.Mode=="expiry-dispose")Thread.Sleep(400);
            if(GingerBaselineInput.Mode=="bad-dispose")throw new InvalidDataException("synthetic-secret");
            if(GingerBaselineInput.Mode=="rpc-dispose")throw GingerBaselineInput.Rpc();
            if(GingerBaselineInput.Mode=="rpc-and-cleanup")throw new InvalidDataException("synthetic-secret");
        }
    }
}
'@
function New-GingerBaselineTabSession {
    [CmdletBinding()]
    param([guid]$SessionId,[string]$SessionRoot,[uint32]$ProcessId,[long]$StartedUtcTicks,
          [long]$MainHandle,[long]$TableHandle,[string]$DocumentNumber,[string]$SupplierName,
          [int]$RowCount,[long]$DeadlineUtcTicks)
    [GingerBaselineInput]::Factories++
    [GingerBaselineInput]::Check($SessionId,$SessionRoot,$ProcessId,$StartedUtcTicks,$MainHandle,$TableHandle,
        $DocumentNumber,$SupplierName,$RowCount,$DeadlineUtcTicks)
    switch([GingerBaselineInput]::Mode){
        'missing-session' {return}
        'wrong-session' {return 'synthetic-secret'}
    }
    $testSession=[GingerMenuAccess+BaselineTabSession]::new()
    $testSession
    switch([GingerBaselineInput]::Mode){
        'expiry-factory' {[Threading.Thread]::Sleep(400)}
        'factory-throw' {throw 'synthetic-secret'}
        'factory-noise' {'synthetic-secret'}
        'factory-warning' {Write-Warning 'synthetic-secret'}
        'factory-info' {Write-Information 'synthetic-secret' -InformationAction Continue}
        'two-sessions' {[GingerMenuAccess+BaselineTabSession]::new()}
        'repeated-session' {$testSession}
    }
}
function Read-GingerBaselinePacket([GingerMenuAccess+BaselineTabSession]$Session){
    if([GingerBaselineInput]::Mode -eq 'rpc-noise'){17}
    if([GingerBaselineInput]::Mode -eq 'rpc-after-packet'){'{"ok":true}'}
    $Session.BeginRead()
    switch([GingerBaselineInput]::Mode){
        'missing-packet' {return}
        'wrong-packet' {return 19}
        'empty-packet' {return ' '}
        'array-packet' {return '[]'}
        'control-packet' {return ('{'+[char]10+'}')}
        'long-packet' {return ('{'+(' '*3999997)+'}')}
        'expiry-read' {[Threading.Thread]::Sleep(400)}
    }
    '{"ok":true}'
    switch([GingerBaselineInput]::Mode){
        'packet-throw' {throw 'synthetic-secret'}
        'packet-noise' {'synthetic-secret'}
        'packet-warning' {Write-Warning 'synthetic-secret'}
        'packet-info' {Write-Information 'synthetic-secret' -InformationAction Continue}
        'two-packets' {'{"ok":true}'}
    }
}
$cases=0
function Test-Bridge([string]$Mode,[int]$Sessions,[int]$Reads,[int]$Responses){
    $script:cases++
    $stream=[IO.MemoryStream]::new()
    [GingerBaselineInput]::Begin($Mode,$stream)
    $outcome=[Collections.Generic.List[object]]::new()
    $released=[Collections.Generic.List[int]]::new()
    $failure=$null
    try {
        Invoke-GingerBaselineRead -Source $stream *>&1 | ForEach-Object {
            $released.Add([GingerBaselineInput]::Disposals)
            $outcome.Add($_)
        }
    }catch{$failure=$_.Exception}finally{$stream.Dispose()}
    if($Mode -eq 'success'){
        if($failure -or $outcome.Count -ne 1 -or $outcome[0] -isnot [string] -or
           $outcome[0] -cne '{"ok":true}' -or $released[0] -ne 1){throw 'Missing, premature or altered output'}
    }elseif(!$failure -or $failure.Message -cne 'Ginger baseline read failed' -or
             $failure.ToString().Contains('synthetic-secret') -or $outcome.Count){
        throw "Unprotected response or exception in case $Mode"
    }
    if($failure){
        $numeric=$failure -is [Runtime.InteropServices.COMException] -and $failure.HResult -eq 0x80010100
        if($numeric -ne ($Mode -eq 'rpc') -or ($numeric -and $null -ne $failure.InnerException)){
            throw "Incorrect numeric refusal in case $Mode"
        }
    }
    $factories=if($Mode -in 'bad-input','rpc-input'){0}else{1}
    $requests=if($Mode -in 'bad-request','expiry-request'){1}else{$Reads}
    if([GingerBaselineInput]::Inputs -ne 1 -or [GingerBaselineInput]::Factories -ne $factories -or
       [GingerBaselineInput]::Sessions -ne $Sessions -or [GingerBaselineInput]::Disposals -ne $Sessions -or
       [GingerBaselineInput]::Requests -ne $requests -or [GingerBaselineInput]::Reads -ne $Reads -or
       [GingerBaselineInput]::Responses -ne $Responses){throw "Unexpected calls or disposal in case $Mode"}
}
Test-Bridge 'success' 1 1 1
foreach($mode in 'bad-input','rpc-input','missing-session','wrong-session'){Test-Bridge $mode 0 0 0}
foreach($mode in 'factory-throw','factory-noise','factory-warning','factory-info','repeated-session',
        'bad-request','expiry-factory','expiry-request'){
    Test-Bridge $mode 1 0 0
}
Test-Bridge 'two-sessions' 2 0 0
foreach($mode in 'missing-packet','empty-packet','wrong-packet','packet-throw','packet-noise','packet-warning',
        'rpc','rpc-noise','rpc-after-packet','rpc-and-cleanup','rpc-wrong-code','rpc-wrong-type','rpc-nested','rpc-text',
        'packet-info','two-packets','expiry-read','array-packet','control-packet','long-packet'){
    Test-Bridge $mode 1 1 0
}
foreach($mode in 'bad-response','bad-dispose','expiry-dispose','rpc-dispose'){Test-Bridge $mode 1 1 1}
Write-Output "PASS: $cases synthetic reader, cleanup and no-output-on-failure cases ($([IntPtr]::Size*8)-bit)"
