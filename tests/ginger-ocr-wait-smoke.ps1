# Execute only the production pure Task/deadline functions. No WinRT assembly,
# native OCR, image, process lookup, screen capture or UI is loaded.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$script:checks=0
function Require([bool]$Condition,[string]$Message) {
    $script:checks++
    if(-not $Condition){throw $Message}
}
$sourcePath=Join-Path $PSScriptRoot '../scripts/windows/ginger-windows-ocr.ps1'
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($sourcePath,[ref]$tokens,[ref]$errors)
Require ($errors.Count -eq 0) 'Production OCR script did not parse'
foreach($name in 'Get-OcrRemainingMilliseconds','Wait-OcrTask') {
    $functions=@($ast.FindAll({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name},$true))
    Require ($functions.Count -eq 1) "Pure OCR function missing/duplicated: $name"
    $text=$functions[0].Extent.Text
    Require ($text -notmatch 'WindowsRuntime|Windows\.Storage|Windows\.Media|Add-Type|Get-Process|Start-Process|Invoke-Expression|\.Cancel\(|\.Dispose\(') 'Pure OCR wait unexpectedly acquired native/process/resource side effects'
    . ([scriptblock]::Create($text))
}
function Require-Failure([scriptblock]$Action,[Type]$Type,[string]$Message) {
    $failure=$null;$output=@()
    try {$output=@(& $Action)} catch {$failure=$_.Exception.GetBaseException()}
    Require ($null -ne $failure -and $Type.IsInstanceOfType($failure)) "Unexpected OCR failure type: $failure"
    Require ($failure.Message.Contains($Message)) "Unexpected OCR failure message: $($failure.Message)"
    Require ($output.Count -eq 0) 'Failed OCR wait emitted a result'
}

$completed=[Threading.Tasks.TaskCompletionSource[string]]::new()
$completed.SetResult('exact completed result')
$clock=[Diagnostics.Stopwatch]::StartNew()
$result=@(Wait-OcrTask $completed.Task $clock 2000 'completed')
Require ($result.Count -eq 1 -and $result[0] -ceq 'exact completed result') 'Completed task result changed or gained wait output'
Require ($clock.IsRunning) 'Wait reset/stopped the shared clock'

$faulted=[Threading.Tasks.TaskCompletionSource[string]]::new()
$faulted.SetException([InvalidOperationException]::new('synthetic original OCR failure'))
$clock=[Diagnostics.Stopwatch]::StartNew()
Require-Failure {Wait-OcrTask $faulted.Task $clock 2000 'faulted'} ([InvalidOperationException]) 'synthetic original OCR failure'
$cancelled=[Threading.Tasks.TaskCompletionSource[string]]::new()
$cancelled.SetCanceled()
$clock=[Diagnostics.Stopwatch]::StartNew()
Require-Failure {Wait-OcrTask $cancelled.Task $clock 2000 'cancelled'} ([Threading.Tasks.TaskCanceledException]) 'canceled'

# An unfinished Task never completes itself. A mistaken unbounded GetResult
# would hang this test; production must return its own typed timeout instead.
$pending=[Threading.Tasks.TaskCompletionSource[string]]::new()
$clock=[Diagnostics.Stopwatch]::StartNew()
Require-Failure {Wait-OcrTask $pending.Task $clock 60 'recognize-text'} ([TimeoutException]) 'recognize-text'
Require ($clock.ElapsedMilliseconds -ge 40 -and $clock.ElapsedMilliseconds -lt 5000) 'Pending OCR task did not honor its bounded wait'
Require (-not $pending.Task.IsCompleted) 'Wait fabricated completion or cancellation of an underlying task'
$pending.SetResult('completed later')

# Two stages spend one shared budget. The second must see the first stage's
# elapsed time, including non-await work, even when its own Task is complete.
$clock=[Diagnostics.Stopwatch]::StartNew()
$first=Wait-OcrTask $completed.Task $clock 80 'first-stage'
Require ($first -ceq 'exact completed result') 'First shared-budget stage failed'
[Threading.Thread]::Sleep(100)
Require-Failure {Wait-OcrTask $completed.Task $clock 80 'second-stage'} ([TimeoutException]) 'shared budget 80ms exhausted; no retry'
Require ($clock.ElapsedMilliseconds -ge 80) 'Second wait restarted the shared clock'

$stopped=[Diagnostics.Stopwatch]::new()
Require-Failure {Wait-OcrTask $completed.Task $stopped 100 'invalid-clock'} ([Management.Automation.RuntimeException]) 'Invalid local OCR deadline'
$clock=[Diagnostics.Stopwatch]::StartNew()
Require-Failure {Wait-OcrTask $completed.Task $clock 0 'invalid-budget'} ([Management.Automation.RuntimeException]) 'Invalid local OCR deadline'
Require-Failure {Wait-OcrTask $null $clock 100 'missing-task'} ([Management.Automation.RuntimeException]) 'task unavailable'

# Inspect production wiring without importing its WinRT-dependent Await body.
$source=[IO.File]::ReadAllText($sourcePath)
Require (@([regex]::Matches($source,'Stopwatch\]::StartNew\(')).Count -eq 1) 'OCR acquired a per-stage resettable deadline'
$awaitFunctions=@($ast.FindAll({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq 'Await'},$true))
Require ($awaitFunctions.Count -eq 1) 'Production WinRT adapter missing'
$awaitText=$awaitFunctions[0].Extent.Text
Require ($awaitText.IndexOf('Get-OcrRemainingMilliseconds',[StringComparison]::Ordinal) -lt $awaitText.IndexOf('& $StartOperation',[StringComparison]::Ordinal)) 'Expired deadline can start another native operation'
Require ($awaitText.Contains('Wait-OcrTask $task $ocrClock $ocrTimeoutMilliseconds $Stage')) 'WinRT adapter bypassed the bounded shared wait'
Require ($awaitText.Contains('$operation.Cancel()') -and -not $awaitText.Contains('.Close(')) 'OCR timeout lost cooperative cancellation or closes a running operation'
Require ($source.Contains('finally {if(-not $ocrState.MayHavePendingOperation){$bitmap.Dispose()}}') -and $source.Contains('finally {if(-not $ocrState.MayHavePendingOperation){$stream.Dispose()}}')) 'OCR can dispose inputs while the underlying operation is still pending'

# Both helpers must reach normal build and publish output under Ginger/.
[xml]$project=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../desktop/BabyAI.Desktop/BabyAI.Desktop.csproj'))
foreach($scriptName in 'ginger-new-matching-tab.ps1','ginger-windows-ocr.ps1','ginger-tab-imaging.ps1') {
    $entries=@($project.SelectNodes('/Project/ItemGroup/Content') | Where-Object {$_.Include -like ('*\'+$scriptName+'*')})
    Require ($entries.Count -eq 1) "Packaged script missing/duplicated: $scriptName"
    Require ($entries[0].Link -ceq 'Ginger\%(Filename)%(Extension)' -and $entries[0].CopyToOutputDirectory -ceq 'PreserveNewest' -and $entries[0].CopyToPublishDirectory -ceq 'PreserveNewest') "Script build/publish binding changed: $scriptName"
}
Write-Output "PASS: $script:checks OCR deadline/task and packaging checks; no WinRT, UI or model"
