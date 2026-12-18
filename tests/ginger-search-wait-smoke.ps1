# Execute the production observation loop only: no desktop access or input.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
Add-Type @'
using System;
public class SourceRow {
 public string Title="Synthetic Aster 50 ml";
 public string LinkedProductText="<\u043d\u0435 \u0443\u043a\u0430\u0437\u0430\u043d\u043e>";
 public int ObservedRowPosition=3;
}
public class TableRow {
 public bool Selected=true;
 public SourceRow Observation=new SourceRow();
}
public class SearchWords {
 public SourceRow Source=GingerMenuAccess.OriginalRows[0].Observation;
 public string[] Candidates=new[]{"previous", "query"};
}
public class Context {
 public bool QueryWordsMatchSource;
 public long ProductRows=278,ProductPanelHandle=20;
 public SearchWords SearchWords=new SearchWords();
 public SearchWords Products=new SearchWords();
}
public class GingerUiBusyException : Exception { }
public class GingerCandidateLimitException : Exception { }
public class GingerSearchPendingException : InvalidOperationException {
 public GingerSearchPendingException(string message) : base(message) { }
}
public static class GingerMenuAccess {
 public static int Reads,FilterReads,Guards,ChangeRowsAtGuard,SlowFirstMilliseconds;
 public static TableRow[] OriginalRows=new[]{new TableRow()};
 public static string[] Full,Filter;
 public static string FullDefault,FilterDefault;
 public static void Reset(string[] full,string[] filter,string fullDefault,string filterDefault,int conflict,int slow) {
  Reads=FilterReads=Guards=0;Full=full;Filter=filter;
  FullDefault=fullDefault;FilterDefault=filterDefault;ChangeRowsAtGuard=conflict;SlowFirstMilliseconds=slow;
 }
 private static string Next(string[] sequence,int index,string fallback) {
  return index<sequence.Length?sequence[index]:fallback;
 }
 public static Context ReadSearchContext(IntPtr w,uint p,int pause) {
  if(pause!=700)throw new Exception("Settling pause removed");
  string next=Next(Full,Reads++,FullDefault);
  System.Threading.Thread.Sleep(pause+(Reads==1?SlowFirstMilliseconds:0));
  if(next=="busy")throw new GingerUiBusyException();
  if(next=="overflow")throw new GingerCandidateLimitException();
  if(next=="changed")throw new InvalidOperationException("Candidates changed");
  if(next=="other_row" || next=="other_products"){
   var result=new Context {QueryWordsMatchSource=true};
   result.Products.Source=new SourceRow {ObservedRowPosition=4};
   if(next=="other_row")result.SearchWords.Source=result.Products.Source;
   return result;
  }
  if(next!="ready" && next!="stale")throw new Exception("Unknown full fixture");
  return new Context {QueryWordsMatchSource=next=="ready"};
 }
 public static Context ReadFilterOnlyContext(IntPtr w,uint p,int pause,bool allowScanSearchReview=false) {
  if(pause!=700)throw new Exception("Filter settling pause removed");
  string next=Next(Filter,FilterReads++,FilterDefault);
  if(allowScanSearchReview && (next=="stale" || next=="count_changed" || next=="words_changed")) {
   var ctx=new Context {QueryWordsMatchSource=false};
   if(next=="count_changed")ctx.ProductRows++;
   if(next=="words_changed")ctx.SearchWords.Candidates[0]="different";
   return ctx;
  }
  if(next=="stale")throw new GingerSearchPendingException("Search words do not describe selected source");
  if(next=="bounded")throw new GingerSearchPendingException("Candidate list is within the read limit; complete observation required");
  if(next=="changed")throw new InvalidOperationException("Filter context changed");
  if(next=="other_row"){
   var result=new Context {QueryWordsMatchSource=true};
   result.SearchWords.Source=new SourceRow {ObservedRowPosition=4};
   return result;
  }
  if(next!="ready")throw new Exception("Unexpected filter-only fallback");
  return new Context {QueryWordsMatchSource=true};
 }
 public static object ReadProductValues(IntPtr w,uint p) {return new object();}
 public static void RequireSameSelectedProduct(SourceRow before,SourceRow after) {
  if(!Object.ReferenceEquals(before,after))throw new Exception("Stale selected source");
 }
 public static void RequireSameCandidates(SearchWords before,SearchWords after) {
  RequireSameSelectedProduct(before.Source,after.Source);
  if(String.Join("|",before.Candidates)!=String.Join("|",after.Candidates))throw new Exception("Different search words");
 }
 public static void RequireSameProductRows(object before,object after,bool selected) {
  if(!selected || !Object.ReferenceEquals(before,OriginalRows))throw new Exception("Original table/selection guard removed");
  Guards++;
  if(Guards==ChangeRowsAtGuard)throw new InvalidOperationException("Rows changed");
 }
}
'@
$source=Get-Content -LiteralPath (Join-Path $PSScriptRoot '../scripts/windows/ginger-desktop-step.ps1') -Raw
$start=$source.IndexOf('$searchDeadline=')
$lastStage="Write-ReadStage 'verified'"
$end=$source.IndexOf($lastStage, $start, [StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start){throw 'Production search loop boundaries missing'}
$fragment=$source.Substring($start,$end-$start+$lastStage.Length)
if($fragment -match 'RestoreProductSelection|SetSearchWord|OpenDocumentMatching|SendInput|Get-Process|Start-Process'){
 throw 'Observation loop unexpectedly contains input or process control'
}
$loop=[scriptblock]::Create($fragment)
$cases=0
function Require([bool]$Condition,[string]$Message) {if(-not $Condition){throw $Message}}
function Invoke-SearchFixture {
 param([string[]]$Full=@('ready'),[string[]]$Filter=@(),[string]$FullDefault='ready',
  [string]$FilterDefault='unexpected',[int]$ConflictGuard=0,[int]$SlowFirstMilliseconds=0,[string]$ExpectedError='',
  [switch]$AllowScanSearchReview, [switch]$ExpectReview,[switch]$WrongPosition)
 [GingerMenuAccess]::Reset($Full,$Filter,$FullDefault,$FilterDefault,$ConflictGuard,$SlowFirstMilliseconds)
 $window=[IntPtr]::Zero;$ownerId=[uint32]0;$rows=[GingerMenuAccess]::OriginalRows
 $Operation=if($WrongPosition){'Select'}else{'Observe'}
 $Position=2
 $OutputDirectory=Join-Path ([IO.Path]::GetTempPath()) ('babyai-search-wait-'+[Guid]::NewGuid().ToString('N'))
 [void][IO.Directory]::CreateDirectory($OutputDirectory)
 $stages=New-Object 'System.Collections.Generic.List[string]'
 function Write-ReadStage([string]$Stage) {
  Require ($Stage -in @('search_pair','table_recheck','verified','search_busy','search_filters_only','search_pending','source_query_mismatch_review')) 'Unexpected read stage'
  $stages.Add($Stage)
 }
 $failed=$false;$raw=$null;$elapsed=[Diagnostics.Stopwatch]::StartNew()
 try {$raw=& $loop} catch {
  $base=$_.Exception.GetBaseException()
  if(-not $ExpectedError -or ($base.Message -notmatch $ExpectedError -and $base.GetType().Name -notmatch $ExpectedError)){throw}
  $failed=$true
 } finally {
  $mismatchPath=Join-Path $OutputDirectory 'search-source-mismatch.jsonl'
  $mismatches=@()
  if(Test-Path -LiteralPath $mismatchPath) {
   $mismatches=@(Get-Content -LiteralPath $mismatchPath | ForEach-Object { ConvertFrom-Json -InputObject $_ })
   foreach($mismatch in $mismatches) {
    Require ($mismatch.status -ceq 'rejected_source_query' -and $mismatch.can_match -eq $false -and
     $mismatch.query_words_match_source -eq $false -and $mismatch.source.Title -ceq 'Synthetic Aster 50 ml' -and
     ((@($mismatch.words) -join '|') -ceq 'previous|query' -or
       ($ExpectedError -eq 'Different search words' -and (@($mismatch.words) -join '|') -ceq 'different|query'))) 'Rejected query diagnostic lost source, words or non-authorizing status'
   }
   [IO.File]::Delete($mismatchPath)
  }
  if($ExpectReview -and $null -ne $raw) {
   $review=ConvertFrom-Json -InputObject ($raw -join [Environment]::NewLine)
   Require ($review.status -ceq 'source_query_mismatch' -and $review.can_match -eq $false -and
    $review.query_words_match_source -eq $false -and $review.source.ObservedRowPosition -eq 3 -and
    !($review.PSObject.Properties.Name -contains 'candidates') -and !($review.PSObject.Properties.Name -contains 'words')) 'Unsafe scan-only observation'
   $before=Join-Path $OutputDirectory 'before.json'
   Require (Test-Path -LiteralPath $before -PathType Leaf) 'Scan-only result missing navigation evidence'
   [IO.File]::Delete($before)
  }
  # Any unexpected output (including an accepted search context) fails the fixture.
  [IO.Directory]::Delete($OutputDirectory,$false)
 }
 Require ($failed -eq [bool]$ExpectedError) 'Expected rejection did not occur'
 Require ($stages.Contains('verified') -eq (-not $failed -and -not $ExpectReview)) 'An incomplete context reached verified stage'
 Require ($stages.Contains('source_query_mismatch_review') -eq [bool]$ExpectReview) 'Wrong scan review outcome'
 $script:cases++
 [pscustomobject]@{Reads=[GingerMenuAccess]::Reads;Filters=[GingerMenuAccess]::FilterReads;
  Guards=[GingerMenuAccess]::Guards;Stages=$stages.ToArray();Seconds=$elapsed.Elapsed.TotalSeconds;Mismatches=$mismatches.Count}
}

# Both table guards see the original selection, but an intermediate panel may have
# belonged to another row with the very same title. Never publish or retry it.
foreach($mode in @('other_row','other_products')) {
 $switched=Invoke-SearchFixture -Full @($mode,'ready') -ExpectedError 'Stale selected source'
 Require ($switched.Reads -eq 1 -and $switched.Guards -eq 1 -and $switched.Mismatches -eq 0) 'Foreign full panel reached retry or review'
}
$null=Invoke-SearchFixture -WrongPosition -ExpectedError 'Selected position changed'
$switchedWide=Invoke-SearchFixture -Full @('overflow','ready') -Filter @('other_row') -ExpectedError 'Stale selected source' -AllowScanSearchReview
Require ($switchedWide.Reads -eq 1 -and $switchedWide.Filters -eq 1 -and $switchedWide.Guards -eq 1 -and $switchedWide.Mismatches -eq 0) 'Foreign filter-only panel reached retry or review'
$afterPending=Invoke-SearchFixture -Full @('overflow','other_row') -Filter @('bounded') -ExpectedError 'Stale selected source'
Require ($afterPending.Reads -eq 2 -and $afterPending.Guards -eq 2) 'Pending-to-full observation forgot the selected row'
try {
 [GingerMenuAccess]::OriginalRows[0].Selected=$false
 $null=Invoke-SearchFixture -ExpectedError 'Exactly one selected product required'
 [GingerMenuAccess]::OriginalRows=[TableRow[]]@([TableRow]::new(),[TableRow]::new())
 $null=Invoke-SearchFixture -ExpectedError 'Exactly one selected product required'
} finally {
 [GingerMenuAccess]::OriginalRows=[TableRow[]]@([TableRow]::new())
}

$normal=Invoke-SearchFixture -Full @('stale','ready')
Require ($normal.Reads -eq 2 -and $normal.Guards -eq 2 -and $normal.Filters -eq 0) 'Normal stale-to-fresh observation changed'
Require ($normal.Mismatches -eq 1) 'Rejected source query was not recorded separately'
$busy=Invoke-SearchFixture -Full @('busy','ready')
Require ($busy.Reads -eq 2 -and $busy.Guards -eq 1) 'One busy read did not recover'
$busyTwice=Invoke-SearchFixture -Full @('busy','busy','ready') -ExpectedError 'GingerUiBusyException'
Require ($busyTwice.Reads -eq 2) 'Busy retry exceeded its separate one-retry budget'
$busyConflict=Invoke-SearchFixture -Full @('busy','ready') -ConflictGuard 1 -ExpectedError 'Rows changed'
Require ($busyConflict.Reads -eq 2 -and $busyConflict.Guards -eq 1) 'Busy recovery accepted a changed table'

foreach($pending in @('stale','bounded')) {
 $ready=Invoke-SearchFixture -Full @('overflow','ready') -Filter @($pending)
 Require ($ready.Reads -eq 2 -and $ready.Filters -eq 1 -and $ready.Guards -eq 2) "$pending transition did not recheck original table and return to full reading"
 Require (@($ready.Stages | Where-Object {$_ -eq 'search_pending'}).Count -eq 1) "$pending transition was not reported exactly once"
 $guarded=Invoke-SearchFixture -Full @('overflow','ready') -Filter @($pending) -ConflictGuard 1 -ExpectedError 'Rows changed'
 Require ($guarded.Reads -eq 1 -and $guarded.Filters -eq 1 -and $guarded.Guards -eq 1) "$pending transition retried after the original table changed"
 $lateConflict=Invoke-SearchFixture -Full @('overflow','ready') -Filter @($pending) -ConflictGuard 2 -ExpectedError 'Rows changed'
 Require ($lateConflict.Reads -eq 2 -and $lateConflict.Guards -eq 2) "$pending retry skipped final table verification"
 $never=Invoke-SearchFixture -Full @() -Filter @() -FullDefault 'overflow' -FilterDefault $pending -ExpectedError 'Ginger search did not settle after one additional observation; no input retry'
 Require ($never.Reads -eq 2 -and $never.Filters -eq 2 -and $never.Guards -ge 1 -and $never.Guards -le 2) "$pending observation exceeded one additional read"
}
$wideReady=Invoke-SearchFixture -Full @('overflow','overflow') -Filter @('stale','ready')
Require ($wideReady.Reads -eq 2 -and $wideReady.Filters -eq 2 -and $wideReady.Guards -eq 2) 'A settled overflow context could not be observed'
$mixed=Invoke-SearchFixture -Full @('busy','overflow','ready') -Filter @('bounded')
Require ($mixed.Reads -eq 3 -and $mixed.Filters -eq 1 -and $mixed.Guards -eq 2) 'Busy and pending budgets interfered'
$mixedBusy=Invoke-SearchFixture -Full @('busy','overflow','busy','ready') -Filter @('stale') -ExpectedError 'GingerUiBusyException'
Require ($mixedBusy.Reads -eq 3 -and $mixedBusy.Filters -eq 1) 'Pending reset the busy retry budget'
$mixedPending=Invoke-SearchFixture -Full @('overflow','busy','overflow','ready') -Filter @('stale','bounded') -ExpectedError 'Ginger search did not settle after one additional observation; no input retry'
Require ($mixedPending.Reads -eq 3 -and $mixedPending.Filters -eq 2) 'Busy reset the pending retry budget'
$changed=Invoke-SearchFixture -Full @('changed','ready') -ExpectedError 'Candidates changed'
Require ($changed.Reads -eq 1 -and $changed.Guards -eq 0) 'Generic candidate conflict retried'
$changedFilter=Invoke-SearchFixture -Full @('overflow','ready') -Filter @('changed') -ExpectedError 'Filter context changed'
Require ($changedFilter.Reads -eq 1 -and $changedFilter.Filters -eq 1 -and $changedFilter.Guards -eq 0) 'Generic filter conflict retried'

$slow=Invoke-SearchFixture -Full @('overflow','ready') -Filter @('bounded') -SlowFirstMilliseconds 10100
Require ($slow.Seconds -ge 10 -and $slow.Reads -eq 2 -and $slow.Guards -eq 2) 'First expensive observation consumed the pending retry before it could read fresh data'
$slowStale=Invoke-SearchFixture -Full @('stale','ready') -SlowFirstMilliseconds 10100
Require ($slowStale.Seconds -ge 10 -and $slowStale.Reads -eq 2 -and $slowStale.Guards -eq 2 -and $slowStale.Mismatches -eq 1) 'Expensive stale query did not receive one guarded observation'
$staleConflict=Invoke-SearchFixture -Full @('stale','ready') -ConflictGuard 2 -ExpectedError 'Rows changed'
Require ($staleConflict.Reads -eq 2 -and $staleConflict.Guards -eq 2) 'Stale recovery accepted a changed source table'
$never=Invoke-SearchFixture -Full @() -FullDefault 'stale' -ExpectedError 'Search query differs from source after one additional observation; no input retry'
Require ($never.Reads -eq 2 -and $never.Guards -eq 2 -and $never.Mismatches -eq 2) 'Stale observation exceeded its one extra read or lost diagnostic evidence'
$scan=Invoke-SearchFixture -Full @('stale','stale') -AllowScanSearchReview -ExpectReview
Require ($scan.Reads -eq 2 -and $scan.Guards -eq 2 -and $scan.Mismatches -eq 2) 'Scan review lacks two independently guarded mismatches'
$wide=Invoke-SearchFixture -Full @('overflow','overflow') -Filter @('stale','stale') -AllowScanSearchReview -ExpectReview
Require ($wide.Reads -eq 2 -and $wide.Filters -eq 2 -and $wide.Guards -eq 2 -and $wide.Mismatches -eq 2) 'Repeated overflow mismatch cannot be silently promoted or halt scan'
$wideFresh=Invoke-SearchFixture -Full @('overflow','overflow') -Filter @('stale','ready') -AllowScanSearchReview
Require ($wideFresh.Reads -eq 2 -and $wideFresh.Filters -eq 2 -and $wideFresh.Guards -eq 2 -and $wideFresh.Mismatches -eq 1) 'A resolved mismatch must use the fresh context'
$null=Invoke-SearchFixture -Full @('overflow','overflow') -Filter @('stale','count_changed') -AllowScanSearchReview -ExpectedError 'Overflow metadata changed'
$null=Invoke-SearchFixture -Full @('overflow','overflow') -Filter @('stale','words_changed') -AllowScanSearchReview -ExpectedError 'Different search words'
$null=Invoke-SearchFixture -Full @('overflow','stale') -Filter @('stale') -AllowScanSearchReview -ExpectedError 'Overflow metadata changed'
$null=Invoke-SearchFixture -Full @('stale','overflow') -Filter @('stale') -AllowScanSearchReview -ExpectedError 'Overflow metadata changed'
$null=Invoke-SearchFixture -Full @('overflow','overflow') -Filter @('stale','stale') -AllowScanSearchReview -ConflictGuard 2 -ExpectedError 'Rows changed'
$conflict=Invoke-SearchFixture -Full @('stale','stale') -AllowScanSearchReview -ConflictGuard 2 -ExpectedError 'Rows changed'
Require ($conflict.Guards -eq 2 -and $conflict.Mismatches -eq 1) 'Changed table became skippable'
$pendingThenStale=Invoke-SearchFixture -Full @('overflow','stale','ready') -Filter @('bounded') -ExpectedError 'Search query differs from source after one additional observation; no input retry'
Require ($pendingThenStale.Reads -eq 2 -and $pendingThenStale.Guards -eq 2) 'Overflow pending and stale query received independent retry budgets'
$staleThenPending=Invoke-SearchFixture -Full @('stale','overflow','ready') -Filter @('bounded') -ExpectedError 'Ginger search did not settle after one additional observation; no input retry'
Require ($staleThenPending.Reads -eq 2 -and $staleThenPending.Guards -eq 2) 'Stale query and overflow pending received independent retry budgets'
"PASS: $cases production search-loop cases; slow/pending overflow transitions, hard conflicts and separate one-read budgets; no real UI or input"
