# Run the actual Desktop tab-call function against a temporary echo/result stub.
# No driver import, process lookup, native OCR, screen capture or UI is executed.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$script:checks=0;$script:cases=0
function Require([bool]$Condition,[string]$Message) {
    $script:checks++
    if(-not $Condition){throw $Message}
}
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '../scripts/windows/ginger-desktop-step.ps1'),[ref]$tokens,[ref]$errors)
Require ($errors.Count -eq 0) 'Desktop production script did not parse'
$functions=@($ast.FindAll({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq 'Invoke-NewMatchingTab'},$true))
Require ($functions.Count -eq 1) 'Unique production tab-call function missing'
$functionText=$functions[0].Extent.Text
Require ($functionText -notmatch 'GingerMenuAccess|Get-Process|Add-Type|Start-Process|CopyFromScreen|DllImport|Invoke-Expression') 'Tab-call fixture unexpectedly contains native/process setup'
$temporaryRoot=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
$fixtureRoot=Join-Path $temporaryRoot ('babyai-desktop-tab-call-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixtureRoot)
$utf8=[Text.UTF8Encoding]::new($true)
$runnerPath=Join-Path $fixtureRoot 'production-function.ps1'
$runnerPrelude=@'
param([hashtable]$State)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$ownerId=$State.OwnerId
$window=[IntPtr]$State.WindowHandle
$OutputDirectory=$State.OutputDirectory
'@
[IO.File]::WriteAllText($runnerPath,$runnerPrelude+[Environment]::NewLine+$functionText+"`nInvoke-NewMatchingTab `$State.Document",$utf8)
$stub=@'
[CmdletBinding()]
param(
    [switch]$ConfirmNavigation,
    [Parameter(Mandatory=$true)][uint32]$ExpectedProcessId,
    [Parameter(Mandatory=$true)][long]$ExpectedWindowHandle,
    [Parameter(Mandatory=$true)][string]$ExpectedDocumentNumber,
    [Parameter(Mandatory=$true)][string]$ExpectedSupplier,
    [Parameter(Mandatory=$true)][string]$OutputDirectory
)
$State.Calls++
$State.Captured=[pscustomobject]@{Confirmed=[bool]$ConfirmNavigation;OwnerId=$ExpectedProcessId;
    WindowHandle=$ExpectedWindowHandle;Number=$ExpectedDocumentNumber;Supplier=$ExpectedSupplier;OutputDirectory=$OutputDirectory}
if($State.Mode -ceq 'failure'){throw [InvalidOperationException]::new('synthetic tab helper failure')}
if($State.Mode -ceq 'cancel'){throw [OperationCanceledException]::new('synthetic tab helper cancellation')}
if($State.Mode -ceq 'timeout'){throw [TimeoutException]::new('synthetic tab helper timeout')}
if($State.Mode -ceq 'malformed'){return '{not valid json'}
if($State.Mode -ceq 'empty'){return}
if($State.Mode -ceq 'multiple'){return @('{}','{}')}
$result=[ordered]@{status='new_matching_tab_visually_selected';document_number_and_supplier_stable=$true;
    process_id=$ExpectedProcessId;window_handle=$ExpectedWindowHandle;can_match=$false;
    document=[ordered]@{Number=$ExpectedDocumentNumber;Supplier=$ExpectedSupplier};diagnostics=$OutputDirectory;clicked=$true}
foreach($key in $State.Overrides.Keys){$result[$key]=$State.Overrides[$key]}
foreach($key in $State.Remove){$result.Remove($key)}
return ($result|ConvertTo-Json -Depth 8)
'@
[IO.File]::WriteAllText((Join-Path $fixtureRoot 'ginger-new-matching-tab.ps1'),$stub,$utf8)
$injectionMarker=Join-Path $fixtureRoot 'INJECTION-MUST-NOT-EXIST'
$literal='$([IO.File]::WriteAllText('''+$injectionMarker.Replace("'","''")+''',''executed''))'
$document=[pscustomobject]@{Number=('Прайс "42" '+[char]96+' '+$literal+"`r`nстрока");Supplier=('ООО "Поставщик" ''марка'' '+[char]96+' '+$literal)}
# Keep the truncation check on x64. A 32-bit IntPtr cannot hold a 33-bit fixture.
$fixtureHandle=if([IntPtr]::Size -eq 8){[long]4294967313}else{[long]2147483633}
function Invoke-TabCallCase {
    param([string]$Name,[hashtable]$Overrides=@{},[string[]]$Remove=@(),[string]$Mode='normal',
        [bool]$Accept=$false,[Type]$ErrorType=$null,[string]$ErrorMessage='')
    $script:cases++
    $directory=Join-Path $fixtureRoot ("case $script:cases with spaces")
    [void][IO.Directory]::CreateDirectory($directory)
    $state=@{OwnerId=[uint32]4294967294;WindowHandle=$fixtureHandle;Document=$document;
        OutputDirectory=$directory;Calls=0;Captured=$null;Mode=$Mode;Overrides=$Overrides;Remove=$Remove}
    $failure=$null;$raw=@()
    try {$raw=@(& $runnerPath -State $state)} catch {$failure=$_.Exception.GetBaseException()}
    Require ($state.Calls -eq 1) "$Name skipped or repeated the helper call"
    Require ($state.Captured.Confirmed -eq $true) "$Name omitted explicit navigation confirmation"
    Require ($state.Captured.OwnerId -is [uint32] -and $state.Captured.OwnerId -eq $state.OwnerId) "$Name changed the typed caller PID"
    Require ($state.Captured.WindowHandle -is [long] -and $state.Captured.WindowHandle -eq $state.WindowHandle) "$Name truncated the caller HWND"
    Require ($state.Captured.Number -ceq $document.Number -and $state.Captured.Supplier -ceq $document.Supplier) "$Name altered literal document identity"
    Require ($state.Captured.OutputDirectory -ceq (Join-Path $directory 'matching-tab')) "$Name called a different diagnostic directory"
    Require ($raw.Count -eq 0) "$Name leaked helper output as a successful wrapper result"
    $receiptPath=Join-Path $directory 'matching-tab-result.json'
    if($Accept) {
        Require ($null -eq $failure) "$Name failed: $failure"
        Require (Test-Path -LiteralPath $receiptPath -PathType Leaf) "$Name omitted its accepted receipt"
        $receipt=[IO.File]::ReadAllText($receiptPath)|ConvertFrom-Json
        Require ($receipt.status -ceq 'new_matching_tab_visually_selected' -and $receipt.can_match -is [bool] -and $receipt.can_match -eq $false) "$Name saved an invalid result/authority"
        Require ($receipt.document_number_and_supplier_stable -is [bool] -and $receipt.document_number_and_supplier_stable -eq $true) "$Name lost the verified document flag"
        Require ($receipt.process_id -eq $state.OwnerId -and $receipt.window_handle -eq $state.WindowHandle) "$Name saved the wrong process/window"
        Require ($receipt.document.Number -ceq $document.Number -and $receipt.document.Supplier -ceq $document.Supplier) "$Name saved the wrong document"
        Require ($receipt.diagnostics -ceq $state.Captured.OutputDirectory -and $receipt.clicked -eq $true) "$Name altered the accepted helper evidence"
        Require (@(Get-ChildItem -LiteralPath $directory -File).Count -eq 1) "$Name saved an unexpected extra result"
    } else {
        Require ($null -ne $failure) "$Name accepted an invalid/failed helper result"
        if($null -ne $ErrorType){Require ($ErrorType.IsInstanceOfType($failure)) "$Name changed the original failure type: $failure"}
        if($ErrorMessage){Require ($failure.Message.Contains($ErrorMessage)) "$Name changed the original failure message: $failure"}
        Require (-not (Test-Path -LiteralPath $receiptPath)) "$Name saved a receipt after rejection"
        Require (@(Get-ChildItem -LiteralPath $directory -File).Count -eq 0) "$Name saved other successful-result evidence after rejection"
    }
    Require (-not (Test-Path -LiteralPath $injectionMarker)) "$Name evaluated literal document text"
}
try {
    Invoke-TabCallCase 'accepted exact context and Unicode' -Accept $true
    Invoke-TabCallCase 'helper failure' -Mode failure -ErrorType ([InvalidOperationException]) -ErrorMessage 'synthetic tab helper failure'
    Invoke-TabCallCase 'helper cancellation' -Mode cancel -ErrorType ([OperationCanceledException]) -ErrorMessage 'synthetic tab helper cancellation'
    Invoke-TabCallCase 'helper timeout' -Mode timeout -ErrorType ([TimeoutException]) -ErrorMessage 'synthetic tab helper timeout'
    foreach($mode in 'malformed','empty','multiple'){Invoke-TabCallCase "invalid JSON $mode" -Mode $mode}
    foreach($status in 'other_status','NEW_MATCHING_TAB_VISUALLY_SELECTED',$null,$true){Invoke-TabCallCase 'invalid status' @{status=$status}}
    foreach($owner in 7,'4294967294',$null,4294967294.5){Invoke-TabCallCase 'invalid process owner' @{process_id=$owner}}
    foreach($handle in 7,([string]$fixtureHandle),$null,($fixtureHandle+0.5)){Invoke-TabCallCase 'invalid window owner' @{window_handle=$handle}}
    foreach($value in $true,'false',0,$null){Invoke-TabCallCase 'invalid can_match' @{can_match=$value}}
    foreach($value in $false,'true',1,$null){Invoke-TabCallCase 'invalid stability flag' @{document_number_and_supplier_stable=$value}}
    foreach($field in 'Number','Supplier') {
        foreach($value in 'different',$null,7) {
            $changed=@{Number=$document.Number;Supplier=$document.Supplier};$changed[$field]=$value
            Invoke-TabCallCase "invalid document $field" @{document=$changed}
        }
    }
    Invoke-TabCallCase 'changed document case' @{document=@{Number=$document.Number.ToUpperInvariant();Supplier=$document.Supplier}}
    foreach($value in 'different path',$null,7){Invoke-TabCallCase 'invalid diagnostic path' @{diagnostics=$value}}
    foreach($field in 'status','process_id','window_handle','can_match','document','document_number_and_supplier_stable','diagnostics'){
        Invoke-TabCallCase "missing $field" -Remove @($field)
    }
    Write-Output "PASS: $script:cases Desktop tab-call scenarios, $script:checks checks; production wrapper, synthetic helper only"
} finally {
    $cleanup=[IO.Path]::GetFullPath($fixtureRoot)
    if([IO.Path]::GetDirectoryName($cleanup) -cne $temporaryRoot -or -not [IO.Path]::GetFileName($cleanup).StartsWith('babyai-desktop-tab-call-',[StringComparison]::Ordinal)){
        throw 'Unexpected Desktop tab-call cleanup path'
    }
    if(Test-Path -LiteralPath $cleanup){
        $entries=@(Get-Item -LiteralPath $cleanup)+@(Get-ChildItem -LiteralPath $cleanup -Recurse -Force)
        foreach($entry in $entries){if(($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Unexpected Desktop tab-call fixture reparse point'}}
        Remove-Item -LiteralPath $cleanup -Recurse -Force
    }
}
