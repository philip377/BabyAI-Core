# Execute the production Prepare/input/read fragment against synthetic snapshots only.
# The live process lookup, driver import and activation are deliberately excluded.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
Add-Type @'
using System;
using System.Collections.Generic;
public class GingerUiBusyException : Exception { }
public class GingerCandidateLimitException : Exception { }
public class GingerSearchPendingException : InvalidOperationException {
 public GingerSearchPendingException(string message) : base(message) { }
}
public class GingerProductRow {
 public PrepareObservation Observation = new PrepareObservation();
 public int Snapshot { get; set; }
 public long Table { get; set; }
 public bool Selected { get; set; }
}
public class PrepareObservation {
 public string DocumentNumber="document",Supplier="supplier";
 public int ObservedRowPosition=2;
}
public class PreparePanel {public PrepareObservation Source=new PrepareObservation();}
public class GingerCandidateSnapshot {
 public string Marker { get; set; }
 public PrepareObservation Source { get; set; }
}
public class PrepareDocument { public string Number="document"; public string Supplier="supplier"; }
public class PrepareView { public string Status="rows_observed_identity_unverified"; }
public class PrepareSearchProducts : PreparePanel { public object[] Candidates=new object[17]; }
public class PrepareSearchContext {
 public bool QueryWordsMatchSource=true;
 public PreparePanel SearchWords=new PreparePanel();
 public PrepareSearchProducts Products=new PrepareSearchProducts();
}
public class PrepareFilterContext {
 public bool QueryWordsMatchSource=true;
 public PreparePanel SearchWords=new PreparePanel();
 public long ProductRows=278;
}
public static class GingerMenuAccess {
 public static int RowReads, DocumentReads, SearchReads, OpenInputs, SelectInputs, FilterInputs;
 public static int FirstSearchAtRowRead, ConflictRead, SelectionConflictRead;
 public static bool ChangeDocument,AlreadyOpen;
 public static string PanelStatus;
 public static bool Overflow, FilterContextConflict;
 public static string Pending;
 public static bool PendingThenOverflow,RepeatPending;
 public static string InitialFailure, PostTabFailure;
 public static bool WrongRowDocument,ForeignPanel;
 public static void RequireSameSelectedProduct(PrepareObservation row,PrepareObservation source) {
  if(row==null || source==null || row.ObservedRowPosition!=source.ObservedRowPosition ||
     row.DocumentNumber!=source.DocumentNumber || row.Supplier!=source.Supplier)
   throw new InvalidOperationException("Stale selected source");
 }
 public static int FilterContextReads;
 public static List<string> Guards=new List<string>();
 public static void Reset() {
  RowReads=DocumentReads=SearchReads=OpenInputs=SelectInputs=FilterInputs=FirstSearchAtRowRead=0;
  ConflictRead=SelectionConflictRead=0; ChangeDocument=false; Guards.Clear();
  Overflow=FilterContextConflict=false; FilterContextReads=0;
  Pending="";PendingThenOverflow=RepeatPending=false;
  InitialFailure=PostTabFailure=""; WrongRowDocument=false;
 }
 public static GingerProductRow[] ReadProductValuesWithProgress(IntPtr window,uint owner,Action<string> progress) {
  progress("product_1_document");
  var rows=ReadProductValues(window,owner);
  progress("product_2_cells");
  progress("product_compare");
  progress("product_done");
  return rows;
 }
 public static GingerProductRow[] ReadProductValues(IntPtr window,uint owner) {
  RowReads++;
  if(RowReads==1 && InitialFailure!="") throw new InvalidOperationException(InitialFailure);
  if(RowReads==1 && PostTabFailure!="") throw new InvalidOperationException(PostTabFailure);
  return new[] {new GingerProductRow {Snapshot=RowReads, Table=RowReads==ConflictRead?99:42,
   Observation=new PrepareObservation {Supplier=WrongRowDocument?"other supplier":"supplier"},
   Selected=RowReads!=SelectionConflictRead}};
 }
 public static PrepareDocument ReadDocumentIdentity(IntPtr window,uint owner) {
  DocumentReads++;
  if(InitialFailure!="") throw new InvalidOperationException(InitialFailure);
  return new PrepareDocument();
 }
 public static PrepareDocument ReadPriceDocument(IntPtr window,uint owner) {
  DocumentReads++;
  return new PrepareDocument {Number=ChangeDocument && DocumentReads>1?"changed":"document"};
 }
 public static bool EnsureDocumentMatchingOpen(IntPtr window,uint owner,PrepareDocument document,bool confirmed) {
  if(!confirmed) throw new Exception("Unconfirmed preparation");
  if(AlreadyOpen)return false;
  OpenInputs++;return true;
 }
 public static PrepareView InspectMatching(IntPtr window,uint owner) { return new PrepareView {Status=PanelStatus}; }
 public static void RequireSameProductRows(GingerProductRow[] before,GingerProductRow[] after,bool selected) {
  if(!selected) throw new Exception("Selection guard disabled");
  if(before.Length!=1 || after.Length!=1) throw new Exception("Unexpected row count");
  Guards.Add(before[0].Snapshot+":"+after[0].Snapshot);
  if(before[0].Table!=after[0].Table) throw new Exception("Table changed");
  if(before[0].Selected!=after[0].Selected) throw new Exception("Selection changed");
 }
 public static GingerProductRow[] RestoreProductSelectionValuesWithProgress(IntPtr window,uint owner,GingerProductRow[] rows,int position,bool confirmed,Action<string> progress) {
  if(!confirmed || position!=2 || rows[0].Snapshot!=1) throw new Exception("Wrong Select input");
  progress("select_recheck_table");progress("select_read_target");progress("select_dispatching");
  SelectInputs++;
  progress("select_verify_table");
  return ReadProductValues(window,owner);
 }
 public static void SetSearchWord(IntPtr window,uint owner,GingerCandidateSnapshot words,string word,bool enabled,bool confirmed) {
  if(!confirmed || !enabled || word!="needle" || words.Marker!="expected") throw new Exception("Wrong Filter input");
  FilterInputs++;
 }
 public static PrepareSearchContext ReadSearchContext(IntPtr window,uint owner,int pause) {
  if(pause!=700) throw new Exception("Settling pause removed");
  SearchReads++;
  if(SearchReads==1) FirstSearchAtRowRead=RowReads;
  if(Overflow || (Pending!="" && (SearchReads==1 || PendingThenOverflow || RepeatPending))) throw new GingerCandidateLimitException();
  var result=new PrepareSearchContext();
  if(ForeignPanel){result.SearchWords.Source.ObservedRowPosition++;result.Products.Source.ObservedRowPosition++;}
  return result;
 }
 public static PrepareFilterContext ReadFilterOnlyContext(IntPtr window,uint owner,int pause) {
  if(pause!=700) throw new Exception("Filter settling pause removed");
  FilterContextReads++;
  if(FilterContextConflict) throw new Exception("Filter context changed");
  if(Pending!="" && (FilterContextReads==1 || RepeatPending))
   throw new GingerSearchPendingException(Pending=="stale"?"Search words do not describe selected source":"Candidate list is within the read limit; complete observation required");
  var result=new PrepareFilterContext();
  if(ForeignPanel)result.SearchWords.Source.ObservedRowPosition++;
  return result;
 }
}
'@
$source=Get-Content -LiteralPath (Join-Path $PSScriptRoot '../scripts/windows/ginger-desktop-step.ps1') -Raw
$start=$source.IndexOf('# Keep the original read failure before PowerShell formats or wraps stderr.')
$end=$source.IndexOf('# Emit a single explicitly typed observation', $start)
if($start -lt 0 -or $end -le $start){throw 'Production Prepare/read boundaries missing'}
$fragmentText=$source.Substring($start,$end-$start)
if($fragmentText -match 'Get-Process|Add-Type|ActivateForRead|Start-Process|Invoke-Expression'){
 throw 'Production test fragment unexpectedly includes process or desktop setup'
}
$fragment=[scriptblock]::Create($fragmentText)
$ast=[Management.Automation.Language.Parser]::ParseInput($source,[ref]$null,[ref]$null)
$preparation=$ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-PreparationDocument'},$true)
. ([scriptblock]::Create($preparation.Extent.Text))
$temporaryRoot=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
$fixtureRoot=Join-Path $temporaryRoot ('babyai-ginger-prepare-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixtureRoot)
$caseNumber=0

function Require([bool]$Condition,[string]$Message) { if(-not $Condition){throw $Message} }
function Invoke-PrepareFixture {
 param([string]$Operation,[int]$ConflictRead=0,[int]$SelectionConflictRead=0,
  [bool]$ChangeDocument=$false,[bool]$ConfirmNavigation=$true,
  [int]$ExpectedProcess=7,[long]$ExpectedTable=42,[string]$ExpectedFailure='',
  [bool]$Overflow=$false,[bool]$FilterContextConflict=$false,[bool]$PreviousFilterOnly=$false,[bool]$AmbiguousContext=$false,
  [string]$Pending='',[bool]$PendingThenOverflow=$false,[bool]$RepeatPending=$false,[string]$InitialFailure='',
  [bool]$AlreadyOpen=$false,[string]$PanelStatus='rows_observed_identity_unverified',[string]$TabFailure='',[string]$PostTabFailure='',[bool]$WrongRowDocument=$false,
  [switch]$ForeignPanel)
 [GingerMenuAccess]::Reset()
 $openingSelectedPrice=$false
 $AllowSelectedPrice=$false
 $AllowScanSearchReview=$false
 $RecentDocumentFile=$null
 [GingerMenuAccess]::ConflictRead=$ConflictRead
 [GingerMenuAccess]::SelectionConflictRead=$SelectionConflictRead
 [GingerMenuAccess]::AlreadyOpen=$AlreadyOpen
 [GingerMenuAccess]::PanelStatus=$PanelStatus
 [GingerMenuAccess]::ChangeDocument=$ChangeDocument
 [GingerMenuAccess]::Overflow=$Overflow
 [GingerMenuAccess]::FilterContextConflict=$FilterContextConflict
 [GingerMenuAccess]::Pending=$Pending
 [GingerMenuAccess]::PendingThenOverflow=$PendingThenOverflow
 [GingerMenuAccess]::RepeatPending=$RepeatPending
 [GingerMenuAccess]::InitialFailure=$InitialFailure
 [GingerMenuAccess]::PostTabFailure=$PostTabFailure
 [GingerMenuAccess]::WrongRowDocument=$WrongRowDocument
 [GingerMenuAccess]::ForeignPanel=[bool]$ForeignPanel
 $script:caseNumber++
 $caseRoot=Join-Path $fixtureRoot $script:caseNumber
 $OutputDirectory=Join-Path $caseRoot 'output'
 $ExpectedDirectory=Join-Path $caseRoot 'expected'
 [void][IO.Directory]::CreateDirectory($OutputDirectory)
 [void][IO.Directory]::CreateDirectory($ExpectedDirectory)
 [pscustomobject]@{process_id=$ExpectedProcess;rows=@(@{Snapshot=0;Table=$ExpectedTable;Selected=$true})} |
  ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $ExpectedDirectory 'before.json') -Encoding UTF8
 $expectedName=if($PreviousFilterOnly){'filter-context.json'}else{'search-context.json'}
 $previous=[ordered]@{SearchWords=@{Marker='expected';Source=[PrepareObservation]::new()};QueryWordsMatchSource=$true}
 if(-not $PreviousFilterOnly){$previous.Products=@{Source=[PrepareObservation]::new()}}
 [pscustomobject]$previous |
  ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $ExpectedDirectory $expectedName) -Encoding UTF8
 if($AmbiguousContext){
  [pscustomobject]@{SearchWords=@{Marker='expected'}} |
   ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $ExpectedDirectory 'filter-context.json') -Encoding UTF8
 }
 $window=[IntPtr]::Zero; $ownerId=[uint32]7; $Position=2; $Word='needle'; $Enabled=$true
 $RequireFreshFilterContext=$false
 $stages=New-Object 'System.Collections.Generic.List[string]'
 $tabState=@{Calls=0}
 function Invoke-NewMatchingTab($Document) {
  $tabState.Calls++
  Require ($tabState.Calls -eq 1 -and [GingerMenuAccess]::RowReads -eq 0 -and [GingerMenuAccess]::OpenInputs -eq 0) 'Tab preparation repeated or required a table before tab selection'
  Require ($Document.Number -ceq 'document' -and $Document.Supplier -ceq 'supplier') 'Wrong tab identity'
  if($TabFailure -eq 'cancel'){throw [OperationCanceledException]::new('Synthetic tab cancel')}
  if($TabFailure -eq 'timeout'){throw [TimeoutException]::new('Synthetic tab timeout')}
  if($TabFailure){throw $TabFailure}
 }
 function Write-ReadStage([string]$Stage) {
  Require ($Stage -in @('matching_tab','matching_tab_verified','table_after_tab','product_1_document','product_2_cells','product_compare','product_done','select_recheck_table','select_read_target','select_dispatching','select_verify_table','prepared_table','filter_word_start','filter_word_verified','table_after_input','search_pair','table_recheck','verified','search_busy','search_filters_only','search_pending')) 'Unexpected read stage'
  $stages.Add($Stage)
 }
 $failed=$false
 try { & $fragment } catch {
  if(-not $ExpectedFailure -or $_.Exception.ToString() -notmatch $ExpectedFailure){throw}
  $failed=$true
 }
 Require ($failed -eq [bool]$ExpectedFailure) 'Expected rejection did not occur'
 $beforePath=Join-Path $OutputDirectory 'before.json'
 $saved=$null
 $initialFailurePath=Join-Path $OutputDirectory 'initial-table-failure.json'
 if($InitialFailure) {
  $initialReport=Get-Content -LiteralPath $initialFailurePath -Raw -Encoding UTF8 | ConvertFrom-Json
  $expectedInitialStage=if($Operation -eq 'Prepare'){'initial_document'}else{'initial_table'}
  Require ($initialReport.stage -eq $expectedInitialStage -and $initialReport.operation -eq $Operation) 'Initial read failure lost its stage/operation'
  $expectedMessage=if($InitialFailure.Length -gt 8000){$InitialFailure.Substring(0,8000)}else{$InitialFailure}
  Require ($initialReport.message -ceq $expectedMessage) 'Original bounded failure message was not preserved'
  Require ($initialReport.error_type -eq 'System.InvalidOperationException' -and -not $initialReport.navigation_started) 'Initial failure was incorrectly attributed to navigation'
  Require (-not (Test-Path -LiteralPath (Join-Path $OutputDirectory 'navigation-intent.json'))) 'Initial failure started preparation'
  Require (-not (Test-Path -LiteralPath (Join-Path $OutputDirectory 'intent.json'))) 'Initial failure started input'
 } else {
  Require (-not (Test-Path -LiteralPath $initialFailurePath)) 'A later failure was mislabeled as initial-table failure'
 }
 if($failed) {
  Require (-not (Test-Path -LiteralPath $beforePath)) 'Conflict produced an accepted snapshot'
  Require (-not (Test-Path -LiteralPath (Join-Path $OutputDirectory 'search-context.json'))) 'Conflict published a complete context'
  Require (-not (Test-Path -LiteralPath (Join-Path $OutputDirectory 'filter-context.json'))) 'Conflict published an incomplete context'
  Require (-not $stages.Contains('verified')) 'Conflict reached verified stage'
 } else {
  $saved=Get-Content -LiteralPath $beforePath -Raw -Encoding UTF8 | ConvertFrom-Json
  Require ($saved.process_id -eq $ownerId) 'Saved snapshot process changed'
  Require ($stages.Contains('verified')) 'Final verification did not run'
  $finalOverflow=$Overflow -or $PendingThenOverflow
  if($finalOverflow){Require (-not $saved.PSObject.Properties['saved_candidate_count']) 'Filter-only snapshot claimed a full list'}
  else{Require ($saved.saved_candidate_count -eq 17) 'Saved full-list count missing or incorrect'}
  Require ((Test-Path -LiteralPath (Join-Path $OutputDirectory 'search-context.json')) -eq (-not $finalOverflow)) 'Only a complete final observation may publish a full search context'
  Require ((Test-Path -LiteralPath (Join-Path $OutputDirectory 'filter-context.json')) -eq $finalOverflow) 'Filter-only context not published separately'
 }
 [pscustomobject]@{Saved=$saved;Stages=$stages.ToArray();Rows=[GingerMenuAccess]::RowReads;
  Documents=[GingerMenuAccess]::DocumentReads;Searches=[GingerMenuAccess]::SearchReads;
  SearchAtRow=[GingerMenuAccess]::FirstSearchAtRowRead;Opens=[GingerMenuAccess]::OpenInputs;
  Selects=[GingerMenuAccess]::SelectInputs;Filters=[GingerMenuAccess]::FilterInputs;
  FilterContexts=[GingerMenuAccess]::FilterContextReads;Guards=[GingerMenuAccess]::Guards.ToArray();Tabs=$tabState.Calls}
}

try {
 foreach($operation in @('Prepare','Observe','Select','Filter')) {
  foreach($initialFailure in @('Supplier price document table not verified; matching_tables=0; headers=[Товар | Цена]',
    'Supplier price document table not verified; matching_tables=2; headers=[Название в прайсе | Цена | Товар]',
    ('Supplier price document table not verified; '+('x'*9000)))) {
   $initial=Invoke-PrepareFixture -Operation $operation -InitialFailure $initialFailure -ExpectedFailure 'Supplier price document table not verified'
   Require ($initial.Rows -eq [int]($operation -ne 'Prepare') -and $initial.Documents -eq [int]($operation -eq 'Prepare') -and $initial.Searches+$initial.FilterContexts+$initial.Tabs -eq 0) "$operation repeated the failed initial read or reached search"
   Require ($initial.Opens+$initial.Selects+$initial.Filters -eq 0) "$operation issued input after the initial read failure"
   $started=if($operation -eq 'Prepare'){''}else{'product_1_document'}
   Require (($initial.Stages -join ',') -ceq $started) "$operation continued after the initial read failure"
  }
 }
 foreach($status in @('panels_visible_empty','rows_observed_identity_unverified')){
  $ready=Invoke-PrepareFixture -Operation Prepare -AlreadyOpen $true -PanelStatus $status
  Require ($ready.Opens -eq 0 -and $ready.Rows -eq 2 -and $ready.SearchAtRow -eq 1) 'Already-open Prepare repeated the panel snapshot'
  Require (($ready.Guards -join ',') -eq '1:2' -and $ready.Documents -eq 2) 'Already-open Prepare omitted final identity or row guard'
 }
 $changed=Invoke-PrepareFixture -Operation Prepare -AlreadyOpen $true -SelectionConflictRead 2 -ExpectedFailure 'Selection changed'
 Require ($changed.Opens -eq 0 -and $changed.Rows -eq 2) 'Lost final selection guard on open panels'
 $unknown=Invoke-PrepareFixture -Operation Prepare -AlreadyOpen $true -PanelStatus 'new status' -ExpectedFailure 'Unknown matching panel status'
 Require ($unknown.Searches -eq 0 -and $unknown.Opens -eq 0) 'Unknown panel state accepted'
 $prepared=Invoke-PrepareFixture -Operation Prepare
 Require ($prepared.Rows -eq 3 -and $prepared.SearchAtRow -eq 2) 'Prepare repeated the already verified post-navigation read'
 Require ($prepared.Saved.rows[0].Snapshot -eq 2) 'Prepare saved the initial or redundant snapshot instead of the prepared snapshot'
 Require (($prepared.Guards -join ',') -eq '1:2,2:3') 'Prepare or final source/selection comparison missing'
 Require ($prepared.Documents -eq 2 -and $prepared.Opens -eq 1 -and $prepared.Searches -eq 1) 'Prepare repeated input or skipped document verification'
 Require ($prepared.Tabs -eq 1) 'Prepare omitted the bound tab selection'
 $readStages='product_1_document,product_2_cells,product_compare,product_done'
 Require (($prepared.Stages -join ',') -eq "matching_tab,matching_tab_verified,table_after_tab,$readStages,prepared_table,search_pair,table_recheck,verified") 'Prepare stages omit the tab-before-table order'
 foreach($tabFailure in @('Exact new matching tab label not uniquely recognized','cancel','timeout')) {
  $blocked=Invoke-PrepareFixture -Operation Prepare -TabFailure $tabFailure -ExpectedFailure ($tabFailure -replace '^cancel$','Synthetic tab cancel' -replace '^timeout$','Synthetic tab timeout')
  Require ($blocked.Tabs -eq 1 -and $blocked.Rows+$blocked.Opens+$blocked.Searches -eq 0) 'Failed tab was retried or reached table/panel/search'
 }
 $wrongRow=Invoke-PrepareFixture -Operation Prepare -WrongRowDocument $true -ExpectedFailure 'Document changed after tab selection'
 Require ($wrongRow.Tabs -eq 1 -and $wrongRow.Rows -eq 1 -and $wrongRow.Opens+$wrongRow.Searches -eq 0) 'Rows of another document reached panel navigation'
 $noTable=Invoke-PrepareFixture -Operation Prepare -PostTabFailure 'Supplier price document table not verified' -ExpectedFailure 'Supplier price document table not verified'
 Require ($noTable.Tabs -eq 1 -and $noTable.Rows -eq 1 -and $noTable.Opens+$noTable.Searches -eq 0) 'Unverified table was retried or used'
 Require ($noTable.Stages[-1] -ceq 'product_1_document') 'Failed post-tab read reported a completed pair'

 foreach($operation in @('Select','Filter')) {
  $result=Invoke-PrepareFixture -Operation $operation
  Require ($result.Rows -eq 3 -and $result.SearchAtRow -eq 2 -and $result.Saved.rows[0].Snapshot -eq 2) "$operation must read fresh rows after input"
  $expectedGuards=if($operation -eq 'Filter'){'0:1,1:2,2:3'}else{'0:1,2:3'}
  Require (($result.Guards -join ',') -eq $expectedGuards) "$operation removed an expected/final table guard"
  $expectedStages=if($operation -eq 'Filter'){'filter_word_start,filter_word_verified,table_after_input,search_pair,table_recheck,verified'}else{'select_recheck_table,select_read_target,select_dispatching,select_verify_table,table_after_input,search_pair,table_recheck,verified'}
  Require (($result.Stages -join ',') -eq "$readStages,$expectedStages") "$operation omitted its post-input stage"
  Require ($result.Opens -eq 0 -and $result.Selects -eq [int]($operation -eq 'Select') -and $result.Filters -eq [int]($operation -eq 'Filter')) "$operation repeated or mixed input"
 }
 foreach($operation in @('Prepare','Select','Filter','Observe')) {
  foreach($wide in @($false,$true)) {
   $foreign=Invoke-PrepareFixture -Operation $operation -ForeignPanel -Overflow $wide -ExpectedFailure 'Stale selected source'
   Require ($foreign.Searches -eq 1 -and $foreign.FilterContexts -eq [int]$wide -and
    $foreign.Selects -eq [int]($operation -eq 'Select') -and $foreign.Filters -eq [int]($operation -eq 'Filter') -and
    $foreign.Opens -eq [int]($operation -eq 'Prepare')) "$operation retried a foreign panel or repeated input"
  }
 }
 $moved=Invoke-PrepareFixture -Operation Filter -SelectionConflictRead 2 -ExpectedFailure 'Selection changed'
 $changedTable=Invoke-PrepareFixture -Operation Filter -ConflictRead 2 -ExpectedFailure 'Table changed'
 foreach($conflictDuringFilter in @($moved,$changedTable)){
  Require ($conflictDuringFilter.Rows -eq 2 -and $conflictDuringFilter.Filters -eq 1 -and $conflictDuringFilter.Searches -eq 0) 'Changed table or selection after filter was reused'
 }
 $observed=Invoke-PrepareFixture -Operation Observe
 Require (($observed.Stages -join ',') -eq "$readStages,search_pair,table_recheck,verified") 'Observe lost the initial read progress or repeated it'
 Require ($observed.Rows -eq 2 -and $observed.SearchAtRow -eq 1 -and $observed.Saved.rows[0].Snapshot -eq 1) 'Observe must retain the original no-input snapshot'
 Require ($observed.Opens+$observed.Selects+$observed.Filters -eq 0) 'Observe performed input'

 $conflict=Invoke-PrepareFixture -Operation Prepare -ConflictRead 2 -ExpectedFailure 'Table changed'
 Require ($conflict.Rows -eq 2 -and $conflict.Searches -eq 0 -and $conflict.Opens -eq 1) 'Prepared-table conflict was retried or reached search'
 $selectionConflict=Invoke-PrepareFixture -Operation Prepare -SelectionConflictRead 2 -ExpectedFailure 'Selection changed'
 Require ($selectionConflict.Rows -eq 2 -and $selectionConflict.Searches -eq 0) 'Preparation lost the selection guard'
 $documentConflict=Invoke-PrepareFixture -Operation Prepare -ChangeDocument $true -ExpectedFailure 'Document changed during preparation'
 Require ($documentConflict.Rows -eq 1 -and $documentConflict.Searches -eq 0 -and $documentConflict.Opens -eq 1) 'Changed document reached prepared table read'
 foreach($operation in @('Prepare','Select','Filter')) {
  $finalConflict=Invoke-PrepareFixture -Operation $operation -ConflictRead 3 -ExpectedFailure 'Table changed'
  Require ($finalConflict.Rows -eq 3 -and $finalConflict.Searches -eq 1) "$operation skipped the final table conflict check"
  $unconfirmed=Invoke-PrepareFixture -Operation $operation -ConfirmNavigation $false -ExpectedFailure 'confirmation required|Confirmed observation required'
  Require ($unconfirmed.Rows -eq [int]($operation -ne 'Prepare') -and $unconfirmed.Searches -eq 0 -and $unconfirmed.Opens+$unconfirmed.Selects+$unconfirmed.Filters+$unconfirmed.Tabs -eq 0) "$operation acted without confirmation"
 }
 foreach($operation in @('Select','Filter')) {
  $wrongProcess=Invoke-PrepareFixture -Operation $operation -ExpectedProcess 99 -ExpectedFailure 'Process changed'
  Require ($wrongProcess.Selects+$wrongProcess.Filters -eq 0 -and $wrongProcess.Rows -eq 1) "$operation accepted another process"
  $wrongTable=Invoke-PrepareFixture -Operation $operation -ExpectedTable 99 -ExpectedFailure 'Table changed'
  Require ($wrongTable.Selects+$wrongTable.Filters -eq 0 -and $wrongTable.Rows -eq 1) "$operation acted on a changed table"
 }
 foreach($operation in @('Prepare','Select','Filter','Observe')) {
  $overflow=Invoke-PrepareFixture -Operation $operation -Overflow $true
  Require ($overflow.Searches -eq 1 -and $overflow.FilterContexts -eq 1) "$operation retried the full candidate list"
  Require ($overflow.Opens -eq [int]($operation -eq 'Prepare') -and $overflow.Selects -eq [int]($operation -eq 'Select') -and $overflow.Filters -eq [int]($operation -eq 'Filter')) "$operation repeated input after overflow"
  Require ($overflow.Stages -contains 'table_recheck' -and $overflow.Stages -contains 'search_filters_only') "$operation lost final source verification"
 }
 $filterNext=Invoke-PrepareFixture -Operation Filter -PreviousFilterOnly $true
 Require ($filterNext.Filters -eq 1 -and $filterNext.Searches -eq 1) 'Filter-only predecessor cannot feed one guarded additive filter'
 $ambiguous=Invoke-PrepareFixture -Operation Filter -AmbiguousContext $true -ExpectedFailure 'Ambiguous search observation'
 Require ($ambiguous.Filters -eq 0 -and $ambiguous.Searches -eq 0) 'Ambiguous context permitted input'
 $overflowConflict=Invoke-PrepareFixture -Operation Select -Overflow $true -ConflictRead 3 -ExpectedFailure 'Table changed'
 Require ($overflowConflict.Selects -eq 1 -and $overflowConflict.FilterContexts -eq 1) 'Overflow conflict repeated selection'
 $filterConflict=Invoke-PrepareFixture -Operation Select -Overflow $true -FilterContextConflict $true -ExpectedFailure 'Filter context changed'
 Require ($filterConflict.Selects -eq 1 -and $filterConflict.Searches -eq 1 -and $filterConflict.FilterContexts -eq 1) 'Filter-only conflict repeated input or observation'
 foreach($operation in @('Select','Filter')) {
  foreach($pending in @('stale','bounded')) {
   foreach($remainWide in @($false,$true)) {
    $settled=Invoke-PrepareFixture -Operation $operation -Pending $pending -PendingThenOverflow $remainWide -PreviousFilterOnly ($operation -eq 'Filter')
    Require ($settled.Selects -eq [int]($operation -eq 'Select') -and $settled.Filters -eq [int]($operation -eq 'Filter') -and $settled.Opens -eq 0) "$operation repeated input after $pending observation"
    Require ($settled.Searches -eq 2 -and $settled.FilterContexts -eq (1+[int]$remainWide) -and $settled.Rows -eq 4) "$operation did not re-observe the pending search exactly once"
    $expectedGuards=if($operation -eq 'Filter'){'0:1,1:2,2:3,2:4'}else{'0:1,2:3,2:4'}
    Require (($settled.Guards -join ',') -eq $expectedGuards -and $settled.Saved.rows[0].Snapshot -eq 2) "$operation lost original selection/table guards around pending retry"
    Require (@($settled.Stages | Where-Object {$_ -eq 'search_pending'}).Count -eq 1) "$operation failed to report the pending observation"
   }
   $beforeRetry=Invoke-PrepareFixture -Operation $operation -Pending $pending -ConflictRead 3 -ExpectedFailure 'Table changed'
   Require ($beforeRetry.Searches -eq 1 -and $beforeRetry.Rows -eq 3 -and $beforeRetry.Selects+$beforeRetry.Filters -eq 1) "$operation repeated reading/input after a table conflict at pending boundary"
   $selectionBeforeRetry=Invoke-PrepareFixture -Operation $operation -Pending $pending -SelectionConflictRead 3 -ExpectedFailure 'Selection changed'
   Require ($selectionBeforeRetry.Searches -eq 1 -and $selectionBeforeRetry.Selects+$selectionBeforeRetry.Filters -eq 1) "$operation accepted changed selection during pending observation"
   $afterRetry=Invoke-PrepareFixture -Operation $operation -Pending $pending -ConflictRead 4 -ExpectedFailure 'Table changed'
   Require ($afterRetry.Searches -eq 2 -and $afterRetry.Rows -eq 4 -and $afterRetry.Selects+$afterRetry.Filters -eq 1) "$operation skipped the final table guard after pending retry"
   $neverReady=Invoke-PrepareFixture -Operation $operation -Pending $pending -RepeatPending $true -ExpectedFailure 'Ginger search did not settle after one additional observation; no input retry'
   Require ($neverReady.Searches -eq 2 -and $neverReady.FilterContexts -eq 2 -and $neverReady.Selects+$neverReady.Filters -eq 1) "$operation exceeded one pending retry or repeated input"
  }
 }
 "PASS: $script:caseNumber production Prepare/Select/Filter/Observe cases including pending overflow transitions; no real UI"
} finally {
 $cleanupPath=[IO.Path]::GetFullPath($fixtureRoot)
 $cleanupPrefix=$temporaryRoot+[IO.Path]::DirectorySeparatorChar+'babyai-ginger-prepare-'
 if(-not $cleanupPath.StartsWith($cleanupPrefix,[StringComparison]::OrdinalIgnoreCase)) {throw 'Unsafe fixture cleanup path'}
 if(Test-Path -LiteralPath $cleanupPath) {
  if((Get-Item -LiteralPath $cleanupPath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Unexpected fixture reparse point'}
  Remove-Item -LiteralPath $cleanupPath -Recurse -Force
 }
}
