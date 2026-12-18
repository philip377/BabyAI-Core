# Bundled desktop controller. Every transition consumes an explicit, fresh observation.
[CmdletBinding()]
param(
 [ValidateSet('Observe','Prepare','Select','Filter')][string]$Operation='Observe',
 [Parameter(Mandatory=$true)][string]$OutputDirectory,
 [string]$ExpectedDirectory,
 [int]$Position=0,
 [string]$Word,
 [switch]$Enabled,
 [string]$RecentDocumentFile,
 [switch]$AllowSelectedPrice,
 [switch]$ConfirmNavigation,
 [switch]$RequireFreshFilterContext,
 [switch]$AllowScanSearchReview
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if($RequireFreshFilterContext -and $Operation -ne 'Filter'){throw 'Fresh filter context is only valid for Filter'}
if($AllowScanSearchReview -and $Operation -eq 'Filter'){throw 'Filter input cannot return a scan-only row'}
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ginger-navigation.ps1'))
$openPriceList = & ([scriptblock]::Create($source.Substring(0,$source.IndexOf('$processes = @(')) + "`n" + '${function:Open-GingerPriceList}'))
$p=@(Get-Process Ginger4 -ErrorAction Stop | Where-Object MainWindowHandle -ne 0)
if($p.Count -ne 1 -or [IO.Path]::GetFileName($p[0].Path) -ine 'Ginger4.exe'){throw 'Exactly one Ginger process required'}
$window=$p[0].MainWindowHandle
$ownerId=[uint32]$p[0].Id
if(Test-Path -LiteralPath $OutputDirectory){throw 'Output exists; input retry prohibited'}
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$readClock=[Diagnostics.Stopwatch]::StartNew()
function Write-ReadStage([string]$Stage) {
 [pscustomobject]@{stage=$Stage;elapsed_ms=$readClock.ElapsedMilliseconds;time_utc=[DateTime]::UtcNow.ToString('o')} |
  ConvertTo-Json -Compress | Add-Content -LiteralPath (Join-Path $OutputDirectory 'read-progress.jsonl') -Encoding UTF8
}
function Invoke-NewMatchingTab($Document) {
 $tabDirectory=Join-Path $OutputDirectory 'matching-tab'
 $tabRaw=@(& (Join-Path $PSScriptRoot 'ginger-new-matching-tab.ps1') -ConfirmNavigation `
  -ExpectedProcessId $ownerId -ExpectedWindowHandle $window.ToInt64() `
  -ExpectedDocumentNumber $Document.Number -ExpectedSupplier $Document.Supplier -OutputDirectory $tabDirectory)
 $tab=ConvertFrom-Json -InputObject ($tabRaw -join [Environment]::NewLine)
 if($tab -isnot [pscustomobject] -or $tab.status -isnot [string] -or
    $tab.document_number_and_supplier_stable -isnot [bool] -or $tab.can_match -isnot [bool] -or
    ($tab.process_id -isnot [int] -and $tab.process_id -isnot [long]) -or
    ($tab.window_handle -isnot [int] -and $tab.window_handle -isnot [long]) -or
    $tab.document.Number -isnot [string] -or $tab.document.Supplier -isnot [string] -or $tab.diagnostics -isnot [string] -or
    $tab.status -cne 'new_matching_tab_visually_selected' -or $tab.document_number_and_supplier_stable -ne $true -or
    $tab.process_id -ne $ownerId -or $tab.window_handle -ne $window.ToInt64() -or $tab.can_match -ne $false -or
    $tab.document.Number -cne $Document.Number -or $tab.document.Supplier -cne $Document.Supplier -or
    $tab.diagnostics -cne $tabDirectory) {
  throw 'New matching tab returned a different context; no further input'
 }
 $tab | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'matching-tab-result.json') -Encoding UTF8
}
function Get-PreparationDocument($window,$ownerId,[bool]$AllowSelectedPrice,[ref]$opening,$recent=$null) {
  try { $document=[GingerMenuAccess]::ReadDocumentIdentity($window,$ownerId) }
  catch {
   if(-not $AllowSelectedPrice -or $_.Exception.GetBaseException().Message -cne 'Document identity unavailable'){throw}
   $restoringFromMenu = -not [GingerMenuAccess]::PricesVisible($window,$ownerId)
   if($restoringFromMenu){
    if($null -ne $recent -and ($recent.Process -ne $ownerId -or
       [string]::IsNullOrWhiteSpace($recent.Document) -or [string]::IsNullOrWhiteSpace($recent.Supplier))){
     throw 'Select the intended price in the current Ginger process'
    }
    $opening.Value=$true
    & $openPriceList $window $ownerId ([Collections.Generic.List[string]]::new())
   }
   $prices=[GingerMenuAccess]::ReadPrices($window,$ownerId)
   $selected=@($prices.Rows | Where-Object Selected)
   # No previous document: follow the user's included-price queue in visible order.
   # A single explicitly focused supplier remains the preferred target.
   if($null -eq $recent -and ($selected.Count -eq 0 -or
      ($selected.Count -eq 1 -and -not $selected[0].SupplierFocused))){
    $included=@($prices.Rows | Where-Object Included)
    if($included.Count -eq 0){throw 'No included supplier price available'}
    $target=$included[0]
    if([string]::IsNullOrWhiteSpace($target.Number) -or [string]::IsNullOrWhiteSpace($target.Supplier) -or
       @($prices.Rows | Where-Object Number -ceq $target.Number).Count -ne 1){throw 'Included price identity is ambiguous'}
    $opening.Value=$true
    $prices=[GingerMenuAccess]::SelectPrice($window,$ownerId,$prices,$target.Number,$true)
    $selected=@($prices.Rows | Where-Object Selected)
    if($selected.Count -ne 1 -or $selected[0].Number -cne $target.Number -or
       $selected[0].Supplier -cne $target.Supplier){throw 'Included price selection not verified'}
   }
   if($null -ne $recent -and ($restoringFromMenu -or $selected.Count -eq 0 -or ($selected.Count -eq 1 -and -not $selected[0].SupplierFocused))){
    if($recent.Process -ne $ownerId){throw 'Select the intended price in the current Ginger process'}
    $targets=@($prices.Rows | Where-Object Number -ceq $recent.Document)
    if($targets.Count -ne 1 -or -not $targets[0].Included -or $targets[0].Supplier -cne $recent.Supplier){throw 'Remembered price is ambiguous or missing'}
    $opening.Value=$true
    $prices=[GingerMenuAccess]::SelectPrice($window,$ownerId,$prices,$recent.Document,$true)
    $selected=@($prices.Rows | Where-Object Selected)
    if($selected.Count -ne 1 -or $selected[0].Number -cne $recent.Document -or $selected[0].Supplier -cne $recent.Supplier){throw 'Remembered selection not verified'}
   }
   if($selected.Count -ne 1 -or -not $selected[0].Included -or -not $selected[0].SupplierFocused -or
      [string]::IsNullOrWhiteSpace($selected[0].Number) -or [string]::IsNullOrWhiteSpace($selected[0].Supplier) -or
      @($prices.Rows | Where-Object Number -ceq $selected[0].Number).Count -ne 1){throw 'Select one unambiguous supplier price'}
   $opening.Value=$true
   [GingerMenuAccess]::OpenSelectedPrice($window,$ownerId,$prices,$selected[0].Number,$true)
   $document=$null
   $wait=[Diagnostics.Stopwatch]::StartNew()
   do {
    try {$document=[GingerMenuAccess]::ReadPriceDocument($window,$ownerId)} catch {
     if([GingerProductReadStoppedException]::IsTerminal($_.Exception.GetBaseException())){throw}
    }
    if($null -ne $document){break}
    Start-Sleep -Milliseconds 200
   } while($wait.Elapsed.TotalSeconds -lt 10)
   if($null -eq $document -or $document.Number -cne $selected[0].Number -or $document.Supplier -cne $selected[0].Supplier){
    throw 'Opened document could not be verified; do not retry'
   }
  }
  return $document
}
Write-ReadStage 'activate'
[GingerMenuAccess]::ActivateForRead($window,$ownerId)
Write-ReadStage $(if($Operation -eq 'Prepare'){'initial_document'}else{'initial_table'})
$openingSelectedPrice=$false
# Keep the original read failure before PowerShell formats or wraps stderr.
$initialReadProgress=[Action[string]]{param($stage) Write-ReadStage $stage}
if($Operation -eq 'Prepare' -and -not $ConfirmNavigation){throw 'Navigation confirmation required'}
try {
 if($Operation -eq 'Prepare') {
  $recent=$null
  if($AllowSelectedPrice -and $RecentDocumentFile){$recent=Get-Content -Raw -Encoding UTF8 -LiteralPath $RecentDocumentFile | ConvertFrom-Json}
  $document=Get-PreparationDocument $window $ownerId $AllowSelectedPrice ([ref]$openingSelectedPrice) $recent
 } else {
  $rows=[GingerMenuAccess]::ReadProductValuesWithProgress($window,$ownerId,$initialReadProgress)
 }
} catch {
 $initialFailure=$_.Exception.GetBaseException()
 $failureMessage=$initialFailure.Message
 if($failureMessage.Length -gt 8000){$failureMessage=$failureMessage.Substring(0,8000)}
 [pscustomobject]@{stage=$(if($Operation -eq 'Prepare'){'initial_document'}else{'initial_table'});operation=$Operation;error_type=$initialFailure.GetType().FullName;
  message=$failureMessage;navigation_started=$openingSelectedPrice;time_utc=[DateTime]::UtcNow.ToString('o')} |
  ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'initial-table-failure.json') -Encoding UTF8
 throw
}
if($Operation -eq 'Prepare') {
 [pscustomobject]@{operation='Prepare';document=$document;process_id=$ownerId;window_handle=$window.ToInt64();time_utc=[DateTime]::UtcNow.ToString('o')} | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'navigation-intent.json') -Encoding UTF8
 Write-ReadStage 'matching_tab'
 Invoke-NewMatchingTab $document
 Write-ReadStage 'matching_tab_verified'
 # The active tab can legitimately change the entire table. Establish the row
 # baseline only now; all later panel/search changes retain strict row guards.
 Write-ReadStage 'table_after_tab'
 $rows=[GingerMenuAccess]::ReadProductValuesWithProgress($window,$ownerId,$initialReadProgress)
 if($rows.Length -eq 0){throw 'Product rows missing after tab selection; no further input'}
 foreach($row in $rows) {
  if($row.Observation.DocumentNumber -cne $document.Number -or $row.Observation.Supplier -cne $document.Supplier) {
   throw 'Document changed after tab selection; no further input'
  }
 }
 $openedPanels=[GingerMenuAccess]::EnsureDocumentMatchingOpen($window,$ownerId,$document,$true)
 $recheckPreparedTable=$openedPanels -or $openingSelectedPrice
 $deadline=[Diagnostics.Stopwatch]::StartNew()
 do {
  try {
   $view=[GingerMenuAccess]::InspectMatching($window,$ownerId)
  } catch {
   if($_.Exception.GetBaseException() -isnot [GingerUiBusyException]){throw}
   if($deadline.Elapsed.TotalSeconds -ge 10){throw}
   $recheckPreparedTable=$true
   Start-Sleep -Milliseconds 200
   continue # Loading is observation-only; do not repeat navigation.
  }
  if($view.Status -cin @('panels_visible_empty','rows_observed_identity_unverified')){break}
  if($view.Status -cne 'panels_not_verified'){throw 'Unknown matching panel status'}
  $recheckPreparedTable=$true
  if($deadline.Elapsed.TotalSeconds -ge 10){throw 'Matching panels not verified after navigation; no retry'}
  Start-Sleep -Milliseconds 200
 } while($true)
 $afterDocument=[GingerMenuAccess]::ReadPriceDocument($window,$ownerId)
 if($afterDocument.Number -cne $document.Number -or $afterDocument.Supplier -cne $document.Supplier){throw 'Document changed during preparation'}
 # Keep the post-tab baseline if the panels were already open and stayed
 # observable. Search always ends with a complete table/selection recheck.
 if($recheckPreparedTable){
  Write-ReadStage 'prepared_table'
  $preparedRows=[GingerMenuAccess]::ReadProductValues($window,$ownerId)
  [GingerMenuAccess]::RequireSameProductRows($rows,$preparedRows,$true)
  $rows=$preparedRows
 }
}
if($Operation -in @('Select','Filter')) {
 if(-not $ConfirmNavigation -or -not $ExpectedDirectory){throw 'Confirmed observation required'}
 $before=Get-Content -LiteralPath (Join-Path $ExpectedDirectory 'before.json') -Raw -Encoding UTF8 | ConvertFrom-Json
 if($before.process_id -ne $ownerId){throw 'Process changed'}
 [GingerMenuAccess]::RequireSameProductRows([GingerProductRow[]]$before.rows,$rows,$true)
 [pscustomobject]@{operation=$Operation;position=$Position;word=$Word;enabled=[bool]$Enabled;time_utc=[DateTime]::UtcNow.ToString('o')} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputDirectory 'intent.json') -Encoding UTF8
 if($Operation -eq 'Select') {
  $rows=[GingerMenuAccess]::RestoreProductSelectionValuesWithProgress($window,$ownerId,$rows,$Position,$true,
   [Action[string]]{param($stage) Write-ReadStage $stage})
  Write-ReadStage 'table_after_input'
 } else {
  $searchPath=Join-Path $ExpectedDirectory 'search-context.json'
  $filterPath=Join-Path $ExpectedDirectory 'filter-context.json'
  if((Test-Path -LiteralPath $searchPath) -and (Test-Path -LiteralPath $filterPath)){throw 'Ambiguous search observation'}
  $expectedFilterOnly=Test-Path -LiteralPath $filterPath
  $contextPath=if($expectedFilterOnly){$filterPath}else{$searchPath}
  $expected=Get-Content -LiteralPath $contextPath -Raw -Encoding UTF8 | ConvertFrom-Json
  # The table and saved panels are separate files. Bind both to the current
  # selection before using either the simple or the model-assisted filter.
  $selected=@($rows | Where-Object Selected)
  if($selected.Count -ne 1){throw 'Exactly one selected product required'}
  if($expected.QueryWordsMatchSource -isnot [bool] -or -not $expected.QueryWordsMatchSource){
   throw 'Expected filter query does not describe source'
  }
  [GingerMenuAccess]::RequireSameSelectedProduct($selected[0].Observation,$expected.SearchWords.Source)
  if(-not $expectedFilterOnly){
   [GingerMenuAccess]::RequireSameSelectedProduct($selected[0].Observation,$expected.Products.Source)
  }
  if($RequireFreshFilterContext) {
   Write-ReadStage 'filter_context_recheck'
   # A model decision is bound to the observed result set, not just the query.
   # Do not accept a changed count/list, switch context types, or retry input.
   if($expectedFilterOnly) {
    $freshFilter=[GingerMenuAccess]::ReadFilterOnlyContext($window,$ownerId,700)
    if($expected.ProductRows -ne $freshFilter.ProductRows -or $expected.ProductPanelHandle -ne $freshFilter.ProductPanelHandle){
     throw 'Candidate metadata changed before filter; no input sent'
    }
    [GingerMenuAccess]::RequireSameCandidates([GingerCandidateSnapshot]$expected.SearchWords,$freshFilter.SearchWords)
   } else {
    $freshSearch=[GingerMenuAccess]::ReadSearchContext($window,$ownerId,700)
    [GingerMenuAccess]::RequireSameSearchContext([GingerSearchContext]$expected,$freshSearch)
   }
   Write-ReadStage 'filter_context_verified'
  }
  # Start does not imply input was sent: SetSearchWord still checks the target.
  # Verified means the star state was read back, not that product candidates or
  # a matching pair were verified. The final search/table checks remain below.
  Write-ReadStage 'filter_word_start'
  [void][GingerMenuAccess]::SetSearchWord($window,$ownerId,[GingerCandidateSnapshot]$expected.SearchWords,$Word,[bool]$Enabled,$true)
  Write-ReadStage 'filter_word_verified'
  Start-Sleep -Milliseconds 600
  Write-ReadStage 'table_after_input'
  $filteredRows=[GingerMenuAccess]::ReadProductValues($window,$ownerId)
  [GingerMenuAccess]::RequireSameProductRows($rows,$filteredRows,$true)
  $rows=$filteredRows
 }
}
$searchDeadline=[Diagnostics.Stopwatch]::StartNew()
$busyObservationRetried=$false
$pendingObservationRetried=$false
$priorMismatch=$false
$priorOverflowMismatch=$null
do {
 Write-ReadStage 'search_pair'
 # A product overflow permits only a separate, verified filter-only context.
 # It never represents an empty/truncated candidate list and cannot authorize a match.
 $filterOnly=$false
 try {
  try {
   $second=[GingerMenuAccess]::ReadSearchContext($window,$ownerId,700)
  } catch {
   if($_.Exception.GetBaseException() -isnot [GingerCandidateLimitException]){throw}
   Write-ReadStage 'search_filters_only'
   if($AllowScanSearchReview){
    $second=[GingerMenuAccess]::ReadFilterOnlyContext($window,$ownerId,700,$true)
   }else{
    $second=[GingerMenuAccess]::ReadFilterOnlyContext($window,$ownerId,700)
   }
   $filterOnly=$true
  }
 } catch {
  if($_.Exception.GetBaseException() -is [GingerSearchPendingException]) {
   # Discard the partial context. A stale query or a newly bounded product list
   # permits another observation only, never another Select/Filter/Prepare input.
   Write-ReadStage 'table_recheck'
   [GingerMenuAccess]::RequireSameProductRows($rows,[GingerMenuAccess]::ReadProductValues($window,$ownerId),$true)
   # A full read on a large price can already take over ten seconds. Permit
   # exactly one fresh read rather than expiring before the first retry. The
   # desktop session's process deadline still bounds the operation.
   if($pendingObservationRetried){throw 'Ginger search did not settle after one additional observation; no input retry'}
   $pendingObservationRetried=$true
   Write-ReadStage 'search_pending'
   Start-Sleep -Milliseconds 200
   continue
  }
  if($_.Exception.GetBaseException() -isnot [GingerUiBusyException]){throw}
  if($busyObservationRetried -or $searchDeadline.Elapsed.TotalSeconds -ge 10){throw}
  $busyObservationRetried=$true
  Write-ReadStage 'search_busy'
  Start-Sleep -Milliseconds 200
  # Discard the incomplete context. Repeat reads only, once; the original table
  # and selection must still pass the full comparison before anything is accepted.
  continue
 }
 Write-ReadStage 'table_recheck'
 [GingerMenuAccess]::RequireSameProductRows($rows,[GingerMenuAccess]::ReadProductValues($window,$ownerId),$true)
 # Identical outer table snapshots can hide a temporary selection change
 # during the panel reads. A foreign panel is never a retryable stale query.
 $selected=@($rows | Where-Object Selected)
 if($selected.Count -ne 1){throw 'Exactly one selected product required'}
 $selectedSource=$selected[0].Observation
 [GingerMenuAccess]::RequireSameSelectedProduct($selectedSource,$second.SearchWords.Source)
 if(-not $filterOnly){[GingerMenuAccess]::RequireSameSelectedProduct($selectedSource,$second.Products.Source)}
 if($Operation -eq 'Select' -and $selectedSource.ObservedRowPosition -ne $Position){throw 'Selected position changed'}
 if($second.QueryWordsMatchSource) {
  break
 }
 # A stable but stale panel is not completion. Only repeat observation;
 # never replay Select/Filter or accept candidates belonging to another source.
 # Keep rejected words separately from the accepted observation filenames. They
 # explain a stale panel/tokenization failure but can never authorize an action.
 [pscustomobject]@{status='rejected_source_query';operation=$Operation;process_id=$ownerId;
  source=$second.SearchWords.Source;words=@($second.SearchWords.Candidates);
  query_words_match_source=$false;can_match=$false;filter_only=$filterOnly;
  elapsed_ms=$searchDeadline.ElapsedMilliseconds;time_utc=[DateTime]::UtcNow.ToString('o')} |
  ConvertTo-Json -Depth 12 -Compress | Add-Content -LiteralPath (Join-Path $OutputDirectory 'search-source-mismatch.jsonl') -Encoding UTF8
 # The first full observation itself can exceed ten seconds on a real price.
 # Share the one-extra-read budget with pending overflow, rather than accepting
 # a stale result or retrying input. The outer process deadline still applies.
 if($AllowScanSearchReview){
  if($priorMismatch -and ($filterOnly -or $null -ne $priorOverflowMismatch)){
   if(-not $filterOnly -or $null -eq $priorOverflowMismatch -or
      $priorOverflowMismatch.ProductPanelHandle -ne $second.ProductPanelHandle -or
      $priorOverflowMismatch.ProductRows -ne $second.ProductRows){throw 'Overflow metadata changed between rejected queries'}
   [GingerMenuAccess]::RequireSameCandidates($priorOverflowMismatch.SearchWords,$second.SearchWords)
  }
  if($priorMismatch -and $selectedSource.LinkedProductText -cin @('<не указано','<не указано>')){
   # Navigation evidence only. No accepted search/filter context exists for this row.
   [pscustomobject]@{process_id=$ownerId;rows=$rows} | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'before.json') -Encoding UTF8
   Write-ReadStage 'source_query_mismatch_review'
   [pscustomobject]@{status='source_query_mismatch';directory=$OutputDirectory;source=$selectedSource;
    row_count=$rows.Length;process_id=$ownerId;query_words_match_source=$false;can_match=$false;search_completion_verified=$false} | ConvertTo-Json -Depth 8
   return
  }
  if($filterOnly){$priorOverflowMismatch=$second}
  $priorMismatch=$true
 }
 if($pendingObservationRetried){throw 'Search query differs from source after one additional observation; no input retry'}
 $pendingObservationRetried=$true
 Write-ReadStage 'search_pending'
 Start-Sleep -Milliseconds 200
} while($true)
Write-ReadStage 'verified'
$tableSnapshot=[ordered]@{process_id=$ownerId;rows=$rows}
if(-not $filterOnly){$tableSnapshot['saved_candidate_count']=@($second.Products.Candidates).Count}
[pscustomobject]$tableSnapshot | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'before.json') -Encoding UTF8
if($filterOnly) {
 $second | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'filter-context.json') -Encoding UTF8
} else {
 $second | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'search-context.json') -Encoding UTF8
}
# Emit a single explicitly typed observation; filter-only has no candidates field.
if($filterOnly) {
 [pscustomobject]@{status='needs_filters';directory=$OutputDirectory;source=$second.SearchWords.Source;candidate_count=$second.ProductRows;words=@($second.SearchWords.Candidates);row_count=$rows.Length;process_id=$ownerId;search_completion_verified=$false} | ConvertTo-Json -Depth 8
} else {
 [pscustomobject]@{status='observed';directory=$OutputDirectory;source=$second.Products.Source;candidates=@($second.Products.Candidates);words=@($second.SearchWords.Candidates);row_count=$rows.Length;process_id=$ownerId;search_completion_verified=$false} | ConvertTo-Json -Depth 8
}
