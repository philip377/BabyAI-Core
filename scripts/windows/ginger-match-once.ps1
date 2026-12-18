# One explicit pair, durable receipt, no retries and no document close/save.
[CmdletBinding()]
param(
 [Parameter(Mandatory=$true)][string]$ObservationDirectory,
 [Parameter(Mandatory=$true)][string]$ReceiptDirectory,
 [Parameter(Mandatory=$true)][string]$CandidateTitle,
 [switch]$ConfirmMatch,
 [ValidateRange(1,720)][int]$PreInputTimeoutSeconds=720,
 [ValidateRange(1,180)][int]$ReconciliationTimeoutSeconds=180,
 [long]$ParentInputDeadlineTimestamp,
 [ValidatePattern('^Local\\BabyAI-Ginger-Stop-[0-9a-f]{32}$')][string]$StopEventName,
 [string]$MatchingDeadlineUtc
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$writerClock=[Diagnostics.Stopwatch]::StartNew()
$inputDeadlineTimestamp=[Diagnostics.Stopwatch]::GetTimestamp()+[long]$PreInputTimeoutSeconds*[Diagnostics.Stopwatch]::Frequency
if(($ConfirmMatch -or $PSBoundParameters.ContainsKey('ParentInputDeadlineTimestamp')) -and -not $StopEventName){throw 'Matching stop signal unavailable before dispatch; no matching input sent'}
if($PSBoundParameters.ContainsKey('ParentInputDeadlineTimestamp')) {
 if($ParentInputDeadlineTimestamp -le 0){throw 'Invalid parent input deadline'}
 $inputDeadlineTimestamp=[Math]::Min($inputDeadlineTimestamp,$ParentInputDeadlineTimestamp)
}
$matchingDeadlineTicks=0L
if($PSBoundParameters.ContainsKey('MatchingDeadlineUtc')) {
 $parsedDeadline=[DateTime]::MinValue
 if(-not [DateTime]::TryParseExact($MatchingDeadlineUtc,'O',[Globalization.CultureInfo]::InvariantCulture,[Globalization.DateTimeStyles]::RoundtripKind,[ref]$parsedDeadline) -or $parsedDeadline.Kind -ne [DateTimeKind]::Utc){throw 'Matching deadline must be an exact UTC timestamp'}
 $matchingDeadlineTicks=$parsedDeadline.Ticks
 if($parsedDeadline -le [DateTime]::UtcNow){throw [TimeoutException]::new('Matching authorization expired before preparation; no matching input sent')}
}
# Begin writer phase helpers.
function Write-MatchPhase([string]$Stage,[bool]$AfterInput=$false,[int]$Attempt=0) {
 try {
  $line=([pscustomobject]@{stage=$Stage;elapsed_ms=$writerClock.ElapsedMilliseconds;time_utc=[DateTime]::UtcNow.ToString('o');attempt=$Attempt} | ConvertTo-Json -Compress)+[Environment]::NewLine
  $bytes=[Text.UTF8Encoding]::new($false).GetBytes($line)
  $stream=[IO.File]::Open((Join-Path $ReceiptDirectory 'match-progress.jsonl'),[IO.FileMode]::Append,[IO.FileAccess]::Write,[IO.FileShare]::Read)
  try {$stream.Write($bytes,0,$bytes.Length);$stream.Flush($true)} finally {$stream.Dispose()}
 } catch {if(-not $AfterInput){throw}}
}
function Assert-MatchAllowed([string]$SourceTitle,[string]$CandidateTitle) {
 if ($SourceTitle -match '(?:^|\s)\*(?=\s|$)') {
  throw 'Позиция с отдельной меткой * исключена из сопоставления'
 }
 if ($CandidateTitle -match '\bмарка\b' -or $SourceTitle -match '\bмарка\b') {
  throw 'Позиция с пометкой МАРКА отложена; сопоставление не выполнено'
 }
}
function Assert-MatchInputBudget {
 [GingerMenuAccess]::RequireMatchingInputDeadline($inputDeadlineTimestamp,$matchingDeadlineTicks,$StopEventName)
}
# End writer phase helpers.
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-navigation.ps1'))
& ([scriptblock]::Create($source.Substring(0,$source.IndexOf('$processes = @('))))
$expectedRows=Get-Content (Join-Path $ObservationDirectory 'before.json') -Raw | ConvertFrom-Json
$expectedContext=Get-Content (Join-Path $ObservationDirectory 'search-context.json') -Raw | ConvertFrom-Json
$targets=@(Get-Process Ginger4 -ErrorAction Stop | Where-Object MainWindowHandle -ne 0)
if($targets.Count -ne 1 -or $targets[0].Id -ne $expectedRows.process_id){throw 'Observed process changed'}
$window=$targets[0].MainWindowHandle
$ownerId=[uint32]$targets[0].Id
if(Test-Path -LiteralPath $ReceiptDirectory){throw 'Receipt already exists; automatic retry forbidden'}
[void][IO.Directory]::CreateDirectory($ReceiptDirectory)
# Exclusive reservation: even an uncertain failed invocation consumes this receipt.
$reservation=[IO.File]::Open((Join-Path $ReceiptDirectory 'reservation.lock'),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try {
 # Begin bounded matching orchestration.
 Write-MatchPhase 'preparation_started'
 Assert-MatchInputBudget
 [GingerMenuAccess]::ActivateForRead($window,$ownerId)
 Write-MatchPhase 'initial_table_started'
 $rows=[GingerMenuAccess]::ReadProductValues($window,$ownerId)
 [GingerMenuAccess]::RequireSameProductRows([GingerProductRow[]]$expectedRows.rows,$rows,$true)
 Write-MatchPhase 'initial_table_verified'
 if($ConfirmMatch) {
  $selected=@($rows | Where-Object Selected)
  if($selected.Count -ne 1){throw 'Exactly one source row required'}
  Assert-MatchAllowed $selected[0].Observation.Title $CandidateTitle
  $sourcePosition=$selected[0].Observation.ObservedRowPosition
  [pscustomobject]@{position=$sourcePosition;action='focus_source_only'} | ConvertTo-Json | Set-Content (Join-Path $ReceiptDirectory 'selection-intent.json') -Encoding UTF8
  Assert-MatchInputBudget
  Write-MatchPhase 'source_focus_started'
  [void][GingerMenuAccess]::RestoreProductSelection($window,$ownerId,$rows,$sourcePosition,$true)
  $rows=[GingerMenuAccess]::ReadProductValues($window,$ownerId)
  [GingerMenuAccess]::RequireActiveBlueSource($window,$ownerId,$rows,$sourcePosition)
  Write-MatchPhase 'source_blue_verified'
 }
 Assert-MatchInputBudget
 Write-MatchPhase 'search_context_started'
 $context=[GingerMenuAccess]::ReadSearchContext($window,$ownerId)
 if(-not $context.QueryWordsMatchSource){throw 'Search query does not describe selected source'}
 [GingerMenuAccess]::RequireSameCandidates([GingerCandidateSnapshot]$expectedContext.Products,$context.Products)
 Assert-MatchAllowed $context.Products.Source.Title $CandidateTitle
 $pair=@($context.Products.Candidates | Where-Object Title -CEQ $CandidateTitle)
 if($pair.Count -ne 1){throw 'Exact unique candidate required'}
 $position=$context.Products.Source.ObservedRowPosition
 [pscustomobject]@{rows=$rows;context=$context;process_id=$ownerId} | ConvertTo-Json -Depth 12 | Set-Content (Join-Path $ReceiptDirectory 'before.json') -Encoding UTF8
 if(-not $ConfirmMatch){
  [pscustomobject]@{status='prepared_only';source_position=$position;candidate=$CandidateTitle;input_sent=$false} | ConvertTo-Json
  return
 }
 Assert-MatchInputBudget
 # Stable per-source claim, independent of output directory or candidate choice.
 # No automatic recovery: a crash after reservation requires explicit reconciliation.
 $claimRoot=Join-Path $env:LOCALAPPDATA 'BabyAI/ginger-matching-claims'
 [void][IO.Directory]::CreateDirectory($claimRoot)
 $identity=@($ownerId,$context.Products.Source.TableHandle,$context.Products.Source.DocumentNumber,$context.Products.Source.Supplier,$position,$context.Products.Source.Title) | ConvertTo-Json -Compress
 $sha=[Security.Cryptography.SHA256]::Create()
 try {$key=([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($identity)))).Replace('-','').ToLowerInvariant()} finally {$sha.Dispose()}
 $claimPath=Join-Path $claimRoot ($key+'.json')
 $claim=[IO.File]::Open($claimPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
 try {
  $payload=[Text.Encoding]::UTF8.GetBytes(([pscustomobject]@{identity=$identity;receipt=$ReceiptDirectory;candidate=$CandidateTitle;status='reserved_no_retry'} | ConvertTo-Json))
  $claim.Write($payload,0,$payload.Length)
  $claim.Flush($true)
 } finally {$claim.Dispose()}
 [pscustomobject]@{source=$context.Products.Source;candidate=$CandidateTitle;time_utc=[DateTime]::UtcNow.ToString('o');authorization='Explicit desktop confirmation for this pair or this authorized pass';status='dispatch_intent_no_retry'} | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $ReceiptDirectory 'intent.json') -Encoding UTF8
 # Invocation begins with fresh native guards; this phase does NOT prove input.
 Write-MatchPhase 'invoke_started'
 [GingerMenuAccess]::InvokeMatchingCandidate($window,$ownerId,$rows,$context.Products,$pair[0].ObservedPosition,$CandidateTitle,$true,$inputDeadlineTimestamp,$matchingDeadlineTicks,$StopEventName)
 $reconciliationClock=[Diagnostics.Stopwatch]::StartNew()
 Write-MatchPhase 'input_submitted' $true
 Start-Sleep -Milliseconds 600
 $after=$null
 $lastReadError=$null
 for($readAttempt=0;$readAttempt -lt 8;$readAttempt++) {
  if($reconciliationClock.Elapsed.TotalSeconds -ge $ReconciliationTimeoutSeconds){break}
  Write-MatchPhase 'post_read_started' $true ($readAttempt+1)
  try {
   $observed=[GingerMenuAccess]::ReadProductValues($window,$ownerId)
   Write-MatchPhase 'post_read_finished' $true ($readAttempt+1)
   if($observed.Length -eq $rows.Length -and $observed[$position-1].Observation.LinkedProductText -ceq $CandidateTitle){$after=$observed;break}
  } catch {
   $lastReadError=$_
   $cause=$_.Exception.GetBaseException()
   if([GingerProductReadStoppedException]::IsTerminal($cause)) {
    # A safety stop or RPC_E_SYS_CALL_FAILED is not a slow table update. Keep
    # the existing claim and unresolved outcome, without another UI read.
    throw "Matching dispatched once; result unresolved. Product read stopped ($($cause.GetType().Name), HRESULT=$($cause.HResult)). Do not repeat."
   }
  }
  Start-Sleep -Milliseconds 500
 }
 if($null -eq $after){throw 'Matching dispatched once; result unresolved. Read-only reconciliation required; do not repeat.'}
 $after | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $ReceiptDirectory 'after.json') -Encoding UTF8
 if($rows.Length -ne $after.Length){throw 'Post-action table size changed; outcome requires inspection'}
 for($i=0;$i -lt $rows.Length;$i++) {
  $old=$rows[$i].Observation
  $new=$after[$i].Observation
  foreach($field in @('TableHandle','ObservedRowPosition','DocumentNumber','Supplier','Title','PriceText')) {
   if($old.$field -cne $new.$field){throw "Post-action source/table changed: $field"}
  }
  if($old.ObservedRowPosition -eq $position) {
   if($new.LinkedProductText -cne $CandidateTitle){throw 'Matching result not exact; do not repeat action'}
  } elseif($old.LinkedProductText -cne $new.LinkedProductText){throw 'Another product link changed; inspect manually'}
 }
 $verified=[pscustomobject]@{status='matched_verified';source_position=$position;candidate=$CandidateTitle;verified_in_ginger=$true;document_closed=$false}
 $verified | ConvertTo-Json | Set-Content (Join-Path $ReceiptDirectory 'result.json') -Encoding UTF8
 Write-MatchPhase 'result_verified' $true
 $verified | ConvertTo-Json
 # End bounded matching orchestration.
} catch {
 ($_ | Out-String) | Set-Content (Join-Path $ReceiptDirectory 'failure.txt') -Encoding UTF8
 throw
} finally {$reservation.Dispose()}
