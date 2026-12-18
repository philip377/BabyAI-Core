# Production writer orchestration/native dispatch compiled against synthetic reads/input.
# No driver import, UI, process lookup, model, or user-data path is used.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$navigation=Get-Content (Join-Path $PSScriptRoot '../scripts/windows/ginger-navigation.ps1') -Raw -Encoding UTF8
$writer=Get-Content (Join-Path $PSScriptRoot '../scripts/windows/ginger-match-once.ps1') -Raw -Encoding UTF8
function Definition([string]$Signature,[int]$Start=0) {
 $begin=$navigation.IndexOf($Signature,$Start,[StringComparison]::Ordinal)
 if($begin -lt 0){throw "Missing production definition: $Signature"}
 $opening=$navigation.IndexOf('{',$begin);$depth=0
 for($i=$opening;$i -lt $navigation.Length;$i++) {
  if($navigation[$i] -eq '{'){$depth++}
  elseif($navigation[$i] -eq '}'){$depth--;if($depth -eq 0){return $navigation.Substring($begin,$i-$begin+1)}}
 }
 throw 'Unclosed definition'
}
function Fragment([string]$Start,[string]$End) {
 $begin=$writer.IndexOf($Start,[StringComparison]::Ordinal);$finish=$writer.IndexOf($End,[StringComparison]::Ordinal)
 if($begin -lt 0 -or $finish -le $begin){throw 'Missing writer fragment'}
 return $writer.Substring($begin+$Start.Length,$finish-$begin-$Start.Length)
}
$types=@('public sealed class GingerSelectedProduct','public sealed class GingerProductRow','public sealed class GingerCatalogueCandidate','public sealed class GingerCandidateSnapshot','public sealed class GingerSearchContext') | ForEach-Object {Definition $_}
$types+=Definition 'public sealed class GingerProductReadStoppedException'
$stateGuard=Definition 'private static int RequireAccessibleState('
$methods=@('public static void RequireSameSelectedProduct(','public static void RequireSameProductRows(','private static bool SameBounds(','public static void RequireSameCandidates(','public static void RequireMatchingInputDeadline(') | ForEach-Object {Definition $_}
$invokeStart=$navigation.IndexOf('public static void RequireMatchingInputDeadline(')
$methods+=$stateGuard
$methods+=Definition 'public static void InvokeMatchingCandidate(' $invokeStart
$code=@'
using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
public interface IAccessible {object get_accState(object child);}
public sealed class Accessible : IAccessible {public object get_accState(object child){return GingerMenuAccess.Fault=="unknown-state"?null:(object)0;}}
public struct Point {public int X,Y;}
public struct MouseInput {public int X,Y;public uint Flags;}
public struct Input {public uint Type;public MouseInput Mouse;}
public static class Marshal {public static int SizeOf(Type type){return 32;}}
'@ + ($types -join "`n") + @'

public static class GingerMenuAccess {
 public static string Fault="",Receipt="",StopName="";
 public static int Inputs,RowReads,CandidateReads,PointReads,PostReads,Restores,Activations;
 // Advance just the UTC clock for one case after the final synthetic hit-test.
 // Filesystem latency during claim creation cannot cause an earlier expiry.
 private static long UtcTicks(){return Fault=="claimed-expiry" && PointReads==2 ? DateTime.MaxValue.Ticks : DateTime.UtcNow.Ticks;}
 public static void Reset(string fault){Fault=fault;Inputs=RowReads=CandidateReads=PointReads=PostReads=Restores=Activations=0;}
 public static GingerSelectedProduct Source(int position) {
  return new GingerSelectedProduct {TableHandle=101,ObservedRowPosition=position,DocumentNumber="doc",
   Supplier="supplier",Title="Source "+position+(Fault=="star" || Fault=="star-prepare"?" *":Fault=="mark"?" \u041c\u0410\u0420\u041a\u0410":""),
   PriceText="35",LinkedProductText="<\u043d\u0435 \u0443\u043a\u0430\u0437\u0430\u043d\u043e"};
 }
 public static GingerProductRow[] Rows() {
  return new[]{new GingerProductRow {Observation=Source(1),Selected=true,Target=new Accessible()},new GingerProductRow {Observation=Source(2),Target=new Accessible()}};
 }
 public static GingerCandidateSnapshot Candidates() {
  return new GingerCandidateSnapshot {Source=Source(1),PanelHandle=202,Candidates=new[]{new GingerCatalogueCandidate {
   ObservedPosition=1,Title="Exact candidate",DescriptionText="description",DefaultAction="\u0434\u0432\u043e\u0439\u043d\u043e\u0439 \u0449\u0435\u043b\u0447\u043e\u043a",
   Bounds=new[]{10,20,100,20},ActionOwner=new Accessible(),ActionChild=1}}};
 }
 public static GingerProductRow[] ReadProductValues(IntPtr root,uint owner) {
  RowReads++;var rows=Rows();
  if(Inputs>0) {
   PostReads++;
   if(Fault=="post-timeout"){Thread.Sleep(1100);return rows;}
   if(Fault=="post-error")throw new InvalidOperationException("synthetic post read failed");
   if(Fault=="post-capacity")throw new GingerProductReadStoppedException("Ginger x86 address budget exhausted");
   if(Fault=="post-rpc")throw new System.Runtime.InteropServices.COMException("synthetic RPC failure",unchecked((int)0x80010100));
   rows[0].Observation.LinkedProductText="Exact candidate";
   if(Fault=="post-source")rows[0].Observation.Title="changed";
   if(Fault=="post-document")rows[0].Observation.DocumentNumber="changed";
   if(Fault=="post-other-link")rows[1].Observation.LinkedProductText="other";
  } else {
   if(Fault=="source" && RowReads==1)rows[0].Observation.Title="changed";
   if(Fault=="selection" && RowReads==2)rows[0].Selected=false;
  }
  return rows;
 }
 public static GingerCandidateSnapshot ReadMatchingCandidates(IntPtr root,uint owner) {
  CandidateReads++;var result=Candidates();
  if(Fault=="candidate" && CandidateReads==2)result.Candidates[0].Title="changed";
  return result;
 }
 public static GingerSearchContext ReadSearchContext(IntPtr root,uint owner) {
  return new GingerSearchContext {Products=Candidates(),SearchWords=Candidates(),QueryWordsMatchSource=Fault!="query"};
 }
 public static void ActivateForRead(IntPtr root,uint owner){Activations++;}
 public static GingerSelectedProduct RestoreProductSelection(IntPtr root,uint owner,GingerProductRow[] rows,int position,bool confirm){Restores++;return Source(position);}
 private static string Normalize(string text){return text.Trim().ToLowerInvariant();}
 public static void RequireForeground(IntPtr root,uint owner){if(Fault=="foreground")throw new InvalidOperationException("foreground");}
 public static void RequireActiveBlueSource(IntPtr root,uint owner,GingerProductRow[] rows,int position){if(Fault=="blue")throw new InvalidOperationException("blue");}
 private static Point CandidatePoint(IntPtr root,uint owner,GingerCandidateSnapshot snapshot,GingerCatalogueCandidate candidate) {
  PointReads++;if(Fault=="hit")throw new InvalidOperationException("hit");
  if(Fault=="late-expiry" && PointReads==2)Thread.Sleep(550);
  if(Fault=="stop-before" && PointReads==2)using(var stop=EventWaitHandle.OpenExisting(StopName)){stop.Set();}
  return new Point {X=Fault=="moved" && PointReads==2?31:30,Y=30};
 }
 private static int GetSystemMetrics(int code){return code==76 || code==77?0:1000;}
 private static uint SendInput(uint count,Input[] values,int size) {
  Inputs++;
  if(Fault=="expiry-after-input")Thread.Sleep(1100);
  if(Fault=="stop-after")using(var stop=EventWaitHandle.OpenExisting(StopName)){stop.Set();}
  if(Fault=="phase-write") {
   var path=Path.Combine(Receipt,"match-progress.jsonl");
   File.Move(path,path+".before-input");Directory.CreateDirectory(path);
  }
  return Fault=="partial"?2U:count;
 }
'@ + (($methods -join "`n").Replace('DateTime.UtcNow.Ticks','UtcTicks()')) + "`n}"
Add-Type -TypeDefinition $code
$script:checks=0
function Check([bool]$Value,[string]$Message){$script:checks++;if(-not $Value){throw $Message}}
# Execute the actual parameter validation/deadline parser only; stop before helpers/import.
$preamble=[scriptblock]::Create($writer.Substring(0,$writer.IndexOf('# Begin writer phase helpers.'))+"`n[pscustomobject]@{utc_ticks=`$matchingDeadlineTicks;input_ticks=`$inputDeadlineTimestamp}")
foreach($case in @(
 @{Name='manual';Args=@{};Valid=$true},
 @{Name='utc';Args=@{MatchingDeadlineUtc=[DateTime]::UtcNow.AddMinutes(1).ToString('O')};Valid=$true},
 @{Name='expired';Args=@{MatchingDeadlineUtc=[DateTime]::UtcNow.AddMinutes(-1).ToString('O')};Valid=$false},
 @{Name='offset';Args=@{MatchingDeadlineUtc=[DateTimeOffset]::Now.AddMinutes(1).ToString('O')};Valid=$false},
 @{Name='empty';Args=@{MatchingDeadlineUtc=''};Valid=$false},
 @{Name='invalid';Args=@{MatchingDeadlineUtc='tomorrow'};Valid=$false},
 @{Name='pre-zero';Args=@{PreInputTimeoutSeconds=0};Valid=$false},
 @{Name='pre-unbounded';Args=@{PreInputTimeoutSeconds=721};Valid=$false},
 @{Name='invalid-parent';Args=@{ParentInputDeadlineTimestamp=0L};Valid=$false},
 @{Name='confirmed-without-stop';Args=@{ConfirmMatch=$true};Valid=$false},
 @{Name='post-zero';Args=@{ReconciliationTimeoutSeconds=0};Valid=$false},
 @{Name='post-unbounded';Args=@{ReconciliationTimeoutSeconds=181};Valid=$false}
)) {
 $argsForCase=$case.Args;$errorSeen=$null;$value=$null
 try {$value=& $preamble -ObservationDirectory 'not-read' -ReceiptDirectory 'not-created' -CandidateTitle 'synthetic' @argsForCase} catch {$errorSeen=$_}
 Check (($null -eq $errorSeen) -eq $case.Valid) "Deadline parser $($case.Name): $errorSeen"
 if($case.Valid) {
  Check ($value.input_ticks -gt [Diagnostics.Stopwatch]::GetTimestamp()) 'Finite future pre-input deadline'
  if($case.Name -eq 'utc'){Check ($value.utc_ticks -eq [DateTime]::Parse($case.Args.MatchingDeadlineUtc).ToUniversalTime().Ticks) 'Exact UTC deadline preserved'}
  else {Check ($value.utc_ticks -eq 0) 'Manual operation has no batch deadline'}
 }
}
$root=[IntPtr]1;$ownerId=[uint32]2
$StopEventName='Local\BabyAI-Ginger-Stop-'+[Guid]::NewGuid().ToString('N')
$stopSignal=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$StopEventName)
[GingerMenuAccess]::StopName=$StopEventName
# Model time already spent in the parent and child without waiting minutes. The
# guard below is the actual native writer with fresh source/candidate/hit checks.
foreach($elapsed in @(175,721)) {
 $frequency=[Diagnostics.Stopwatch]::Frequency
 $parentCutoff=[Diagnostics.Stopwatch]::GetTimestamp()+(720L-$elapsed)*$frequency
 $grant=[DateTime]::UtcNow.AddMinutes(48)
 $budget=& $preamble -ObservationDirectory 'not-read' -ReceiptDirectory 'not-created' -CandidateTitle 'synthetic' -ParentInputDeadlineTimestamp $parentCutoff -StopEventName $StopEventName -MatchingDeadlineUtc $grant.ToString('O')
 Check ($budget.input_ticks -eq $parentCutoff -and $budget.utc_ticks -eq $grant.Ticks) 'Child renewed parent or grant deadline'
 [GingerMenuAccess]::Reset('')
 $errorSeen=$null
 try {[GingerMenuAccess]::InvokeMatchingCandidate($root,$ownerId,[GingerMenuAccess]::Rows(),[GingerMenuAccess]::Candidates(),1,'Exact candidate',$true,$budget.input_ticks,$budget.utc_ticks,$StopEventName)} catch {$errorSeen=$_}
 if($elapsed -eq 175) {
  Check ($null -eq $errorSeen -and [GingerMenuAccess]::Inputs -eq 1) 'Slow guarded row with 48 minutes of authorization failed at the old 150-second limit'
  Check ([GingerMenuAccess]::RowReads -eq 2 -and [GingerMenuAccess]::CandidateReads -eq 2 -and [GingerMenuAccess]::PointReads -eq 2) 'Slow preparation skipped fresh guards'
 } else {
  Check ($null -ne $errorSeen -and [GingerMenuAccess]::Inputs -eq 0) 'Expired technical cutoff dispatched input'
 }
}
foreach($fault in @('','expired','utc-expired','late-expiry','source','selection','candidate','unknown-state','foreground','blue','hit','moved','partial','stop-before','missing-stop')) {
 [GingerMenuAccess]::Reset($fault)
 [void]$stopSignal.Reset()
 $signalName=if($fault -eq 'missing-stop'){'Local\BabyAI-Ginger-Stop-'+[Guid]::NewGuid().ToString('N')}else{$StopEventName}
 $ticks=[Diagnostics.Stopwatch]::GetTimestamp()+[Diagnostics.Stopwatch]::Frequency*30L
 $utc=0L
 if($fault -eq 'expired'){$ticks=1L}
 if($fault -eq 'utc-expired'){$utc=[DateTime]::UtcNow.AddSeconds(-1).Ticks}
 if($fault -eq 'late-expiry'){$ticks=[Diagnostics.Stopwatch]::GetTimestamp()+[long]([Diagnostics.Stopwatch]::Frequency/2)}
 $errorSeen=$null
 try {[GingerMenuAccess]::InvokeMatchingCandidate($root,$ownerId,[GingerMenuAccess]::Rows(),[GingerMenuAccess]::Candidates(),1,'Exact candidate',$true,$ticks,$utc,$signalName)} catch {$errorSeen=$_}
 Check (($null -eq $errorSeen) -eq ($fault -eq '')) "Native outcome $fault : $errorSeen"
 Check ([GingerMenuAccess]::Inputs -eq $(if($fault -in @('','partial')){1}else{0})) "Native input count $fault"
 if($fault -eq 'late-expiry'){Check ([GingerMenuAccess]::PointReads -eq 2) 'Expiry must occur after final hit guard'}
 if($fault -eq 'stop-before'){Check ([GingerMenuAccess]::PointReads -eq 2 -and $errorSeen.ToString().Contains('Matching stopped before dispatch')) 'Stop at final hit guard was lost'}
 if($fault -eq 'missing-stop'){Check ([GingerMenuAccess]::RowReads -eq 0 -and $errorSeen.ToString().Contains('Matching stop signal unavailable')) 'Parent signal absent but preparation continued'}
 if($fault -eq 'partial'){Check ($errorSeen.ToString().Contains('outcome unknown')) 'Partial dispatch is unknown, never retried'}
 if($fault -eq 'unknown-state'){Check ($errorSeen.ToString().Contains('state unavailable') -and [GingerMenuAccess]::PointReads -eq 0) 'Unknown candidate state reached target geometry'}
}
$temp=[IO.Path]::Combine([IO.Path]::GetTempPath(),'ginger-writer-smoke-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$oldLocal=$env:LOCALAPPDATA
$phaseCode=Fragment '# Begin writer phase helpers.' '# End writer phase helpers.'
$core=[scriptblock]::Create((Fragment '# Begin bounded matching orchestration.' '# End bounded matching orchestration.'))
try {
 $env:LOCALAPPDATA=$temp
 # Pure synthetic clock pauses: native guard expiry tests above use the real clock.
 function Start-Sleep {param([int]$Milliseconds)}
 foreach($fault in @('','star','star-prepare','mark','query','post-source','post-document','post-other-link','post-error','post-capacity','post-rpc','post-timeout','phase-write','phase-before','expired','expiry-after-input','stop-before','claimed-expiry','stop-after','prepared-only','partial')) {
  $case=Join-Path $temp ([Guid]::NewGuid().ToString('N'));[void][IO.Directory]::CreateDirectory($case)
  # Each case has an isolated claim root; no access to the real AppData.
  $env:LOCALAPPDATA=$case
  $ReceiptDirectory=Join-Path $case 'receipt';[void][IO.Directory]::CreateDirectory($ReceiptDirectory)
  if($fault -eq 'phase-before'){[void][IO.Directory]::CreateDirectory((Join-Path $ReceiptDirectory 'match-progress.jsonl'))}
  [GingerMenuAccess]::Reset($fault);[GingerMenuAccess]::Receipt=$ReceiptDirectory
  [void]$stopSignal.Reset()
  $window=[IntPtr]1;$ConfirmMatch=$fault -notin @('prepared-only','star-prepare');$CandidateTitle='Exact candidate'
  $expectedRows=[pscustomobject]@{process_id=2;rows=[GingerMenuAccess]::Rows()}
  $expectedContext=[pscustomobject]@{Products=[GingerMenuAccess]::Candidates()}
  $inputDeadlineTimestamp=[Diagnostics.Stopwatch]::GetTimestamp()+30L*[Diagnostics.Stopwatch]::Frequency
  if($fault -eq 'expired'){$inputDeadlineTimestamp=1L}
  # Only post-timeout tests the one-second clock. The other cases use the
  # writer's normal budget so slow CI journal I/O cannot skip the first read.
  $ReconciliationTimeoutSeconds=if($fault -eq 'post-timeout'){1}else{180}
  $matchingDeadlineTicks=0L;$writerClock=[Diagnostics.Stopwatch]::StartNew()
  if($fault -eq 'claimed-expiry'){$matchingDeadlineTicks=[DateTime]::UtcNow.AddMinutes(48).Ticks}
  if($fault -eq 'expiry-after-input'){$matchingDeadlineTicks=[DateTime]::UtcNow.AddSeconds(1).Ticks}
  . ([scriptblock]::Create($phaseCode))
  $errorSeen=$null;$answer=$null
  try {$answer=& $core} catch {$errorSeen=$_}
  $success=$fault -in @('','phase-write','expiry-after-input','stop-after','prepared-only')
  Check (($null -eq $errorSeen) -eq $success) "Writer outcome $fault : $errorSeen"
  $excluded=$fault -in @('star','star-prepare','mark')
  if($excluded){
   Check ([GingerMenuAccess]::Restores -eq 0 -and -not (Test-Path (Join-Path $ReceiptDirectory 'selection-intent.json'))) "Excluded source focused: $fault"
   Check (-not (Test-Path (Join-Path $case 'BabyAI/ginger-matching-claims'))) "Excluded source reserved: $fault"
  }
  $expectedInputs=if($excluded -or $fault -in @('query','expired','phase-before','prepared-only','stop-before','claimed-expiry')){0}else{1}
  Check ([GingerMenuAccess]::Inputs -eq $expectedInputs) "Writer dispatch count $fault"
  Check ((Test-Path (Join-Path $ReceiptDirectory 'result.json')) -eq ($fault -in @('','phase-write','expiry-after-input','stop-after'))) "Writer verified receipt $fault"
  if($fault -eq 'phase-write'){
   Check ([IO.Directory]::Exists((Join-Path $ReceiptDirectory 'match-progress.jsonl')) -and [GingerMenuAccess]::PostReads -eq 1) 'Journal failure after dispatch must still allow one verified readback'
  }
  if($fault -eq 'stop-after'){Check ($stopSignal.WaitOne(0) -and [GingerMenuAccess]::PostReads -eq 1) 'Stop after dispatch interrupted first readback'}
  if($fault -eq 'post-timeout'){Check ([GingerMenuAccess]::PostReads -eq 1) 'Reconciliation deadline stops subsequent reads'}
  if($fault -eq 'post-error'){Check ([GingerMenuAccess]::PostReads -eq 8) 'Read errors bounded to eight read-only attempts'}
  if($fault -in @('post-capacity','post-rpc')){
   Check ([GingerMenuAccess]::PostReads -eq 1 -and $errorSeen.ToString().Contains('Matching dispatched once; result unresolved')) 'Terminal read failure retried or lost unresolved outcome'
  }
  if($fault -eq 'partial'){Check ([GingerMenuAccess]::PostReads -eq 0) 'Unknown invocation does not claim a result'}
  if($expectedInputs -eq 1){Check ((@(Get-ChildItem (Join-Path $case 'BabyAI/ginger-matching-claims') -File)).Count -eq 1) 'Dispatched claim retained'}
  if($fault -in @('stop-before','claimed-expiry')) {
   $reason=if($fault -eq 'stop-before'){'Matching stopped before dispatch'}else{'Matching authorization expired before dispatch'}
   Check ($errorSeen.Exception.GetBaseException().Message.Contains($reason) -and [GingerMenuAccess]::PointReads -eq 2) "First attempt did not stop at the final guard: $fault"
   $claimRoot=Join-Path $case 'BabyAI/ginger-matching-claims'
   $claims=@(Get-ChildItem -LiteralPath $claimRoot -File)
   Check ($claims.Count -eq 1) "No unique claim retained before dispatch: $fault"
   $originalPath=$claims[0].FullName
   $originalHash=(Get-FileHash -LiteralPath $originalPath).Hash
   $originalClaim=Get-Content -LiteralPath $originalPath -Raw -Encoding UTF8 | ConvertFrom-Json
   Check ($originalClaim.status -ceq 'reserved_no_retry' -and $originalClaim.receipt -ceq $ReceiptDirectory) 'Claim does not identify first receipt'

   # Same source and AppData, independent receipt, valid time and no Stop. Only
   # the actual durable claim can prevent this otherwise successful second run.
   $ReceiptDirectory=Join-Path $case 'second-receipt';[void][IO.Directory]::CreateDirectory($ReceiptDirectory)
   [void]$stopSignal.Reset();[GingerMenuAccess]::Reset('');[GingerMenuAccess]::Receipt=$ReceiptDirectory
   $inputDeadlineTimestamp=[Diagnostics.Stopwatch]::GetTimestamp()+30L*[Diagnostics.Stopwatch]::Frequency
   $matchingDeadlineTicks=[DateTime]::UtcNow.AddMinutes(48).Ticks
   $writerClock=[Diagnostics.Stopwatch]::StartNew();$secondError=$null
   try {& $core | Out-Null} catch {$secondError=$_.Exception.GetBaseException()}
   Check ($secondError -is [IO.IOException] -and ($secondError.HResult -band 65535) -in @(80,183)) 'Repeat must fail at exclusive claim creation'
   Check ((Test-Path -LiteralPath (Join-Path $ReceiptDirectory 'before.json')) -and -not (Test-Path -LiteralPath (Join-Path $ReceiptDirectory 'intent.json'))) 'Repeat stopped outside the claim boundary'
   Check ([GingerMenuAccess]::Inputs -eq 0 -and [GingerMenuAccess]::PointReads -eq 0 -and -not (Test-Path -LiteralPath (Join-Path $ReceiptDirectory 'result.json'))) 'Second receipt dispatched or certified a match'
   $claims=@(Get-ChildItem -LiteralPath $claimRoot -File)
   Check ($claims.Count -eq 1 -and $claims[0].FullName -ceq $originalPath -and (Get-FileHash -LiteralPath $originalPath).Hash -ceq $originalHash) 'Repeat changed or replaced the original claim contents'
  }
  if($fault -eq '') {
   $phases=@(Get-Content (Join-Path $ReceiptDirectory 'match-progress.jsonl') | ForEach-Object {ConvertFrom-Json $_})
   Check (($phases.stage -join ',') -eq 'preparation_started,initial_table_started,initial_table_verified,source_focus_started,source_blue_verified,search_context_started,invoke_started,input_submitted,post_read_started,post_read_finished,result_verified') 'Actual production phase ordering'
   Check (($answer | ConvertFrom-Json).status -eq 'matched_verified') 'Only verified result returned'
  }
 }
} finally {
 $stopSignal.Dispose()
 $env:LOCALAPPDATA=$oldLocal
 $resolved=[IO.Path]::GetFullPath($temp)
 $expectedPrefix=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\ginger-writer-smoke-'
 if(-not $resolved.StartsWith($expectedPrefix,[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe test cleanup path'}
 Remove-Item -LiteralPath $resolved -Recurse -Force
}
Write-Output "PASS: $script:checks writer deadline, actual native guards and reconciliation checks (synthetic only)"
