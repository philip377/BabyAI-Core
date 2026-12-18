# Execute only the production parameter/preflight prefix, before driver import.
# Get-Process is synthetic. The only child process runs a temporary argument echo
# script; no Ginger driver, OCR, window, screen capture or model is loaded.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/windows/ginger-new-matching-tab.ps1'))
$boundary='$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot ''ginger-navigation.ps1''))'
$end=$source.IndexOf($boundary,[StringComparison]::Ordinal)
if($end -lt 0){throw 'Production preflight boundary missing'}
$prefix=$source.Substring(0,$end)
if($prefix -match 'GingerMenuAccess|Add-Type|ActivateForRead|Start-Process|CopyFromScreen|DllImport|Invoke-Expression'){
    throw 'Preflight fragment unexpectedly includes native or input setup'
}
$paramEnd=$prefix.IndexOf('Set-StrictMode',[StringComparison]::Ordinal)
if($paramEnd -lt 0){throw 'Production parameter boundary missing'}
$paramOnly=$prefix.Substring(0,$paramEnd)
$temporaryRoot=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
$fixtureRoot=Join-Path $temporaryRoot ('babyai-tab-binding-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixtureRoot)
$script:checks=0;$script:cases=0
$utf8=[Text.UTF8Encoding]::new($true)
$fixtureScript=Join-Path $fixtureRoot 'preflight-only.ps1'
$ocrPath=Join-Path $fixtureRoot 'ginger-windows-ocr.ps1'
[IO.File]::WriteAllText($fixtureScript,$prefix,$utf8)
[IO.File]::WriteAllText($ocrPath,"throw 'The OCR fixture must never execute'",$utf8)
function Require([bool]$Condition,[string]$Message) {
    $script:checks++
    if(-not $Condition){throw $Message}
}
function New-Arguments {
    return @{ConfirmNavigation=$true;ExpectedProcessId=[uint32]707;ExpectedWindowHandle=[long]4660;
        ExpectedDocumentNumber='Doc-A';ExpectedSupplier='Supplier-A';OutputDirectory=(Join-Path $fixtureRoot ([Guid]::NewGuid().ToString('N')))}
}
function Get-Process {
    [CmdletBinding()]
    param([uint32]$Id)
    $mockState.Reads++
    $mockState.QueriedIds.Add($Id)
    # Even a regression in a path guard must not write outside this test fixture.
    $resolved=[IO.Path]::GetFullPath($mockState.Output)
    if(-not $resolved.StartsWith($fixtureRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){
        throw 'Synthetic process guard: unscoped output path'
    }
    if($Id -ne 707 -or $mockState.Mode -eq 'missing'){throw 'Synthetic process not found'}
    if($mockState.Mode -eq 'empty'){return}
    if($mockState.Mode -eq 'receipt-race') {
        [void][IO.Directory]::CreateDirectory($resolved)
        [IO.File]::WriteAllText((Join-Path $resolved 'navigation-intent.json'),'existing-intent')
    }
    $path=if($mockState.Mode -eq 'wrong-exe'){'C:\synthetic\Other.exe'}else{'C:\synthetic\Ginger4.exe'}
    $handle=if($mockState.Mode -eq 'wrong-window'){[IntPtr]4661}else{[IntPtr]4660}
    $item=[pscustomobject]@{Id=[uint32]707;Path=$path;MainWindowHandle=$handle}
    if($mockState.Mode -eq 'duplicate'){return @($item,$item)}
    return $item
}
function Invoke-BindingCase([string]$Name,[hashtable]$Overrides=@{},[string]$Omit='',[bool]$Accept=$false) {
    $script:cases++
    $arguments=New-Arguments
    foreach($key in $Overrides.Keys){$arguments[$key]=$Overrides[$key]}
    if($Omit){$arguments.Remove($Omit)}
    # A hostless runspace cannot prompt for missing mandatory parameters. Only
    # the actual parameter block executes, followed by a constant success token.
    $shell=[PowerShell]::Create()
    try {
        [void]$shell.AddScript($paramOnly+"`n'BOUND'").AddParameters($arguments)
        $bound=@();$failed=$false
        try {$bound=@($shell.Invoke());$failed=$shell.HadErrors}catch{$failed=$true}
        if($Accept){Require (-not $failed -and $bound.Count -eq 1 -and [string]$bound[0] -ceq 'BOUND') "$Name rejected valid parameters"}
        else{Require ($failed -and $bound.Count -eq 0) "$Name accepted invalid/missing parameters"}
    } finally {$shell.Dispose()}
}
function Invoke-PreflightCase {
    param([string]$Name,[hashtable]$Overrides=@{},[string]$Mode='normal',[string]$Failure='',
        [int]$Reads=0,[switch]$AllowExisting)
    $script:cases++
    $arguments=New-Arguments
    foreach($key in $Overrides.Keys){$arguments[$key]=$Overrides[$key]}
    $mockState=@{Reads=0;QueriedIds=[Collections.Generic.List[uint32]]::new();Mode=$Mode;Output=$arguments.OutputDirectory}
    $errorMessage=$null;$failureException=$null;$raw=@()
    try{$raw=@(& $fixtureScript @arguments)}catch{$failureException=$_.Exception.GetBaseException();$errorMessage=$failureException.Message}
    Require ($mockState.Reads -eq $Reads) "$Name crossed process lookup at the wrong stage ($($mockState.Reads) / $Reads): $errorMessage"
    if($Reads -gt 0){Require ($mockState.QueriedIds[0] -eq $arguments.ExpectedProcessId) "$Name did not query the exact caller process"}
    if($Failure) {
        Require ($null -ne $errorMessage -and ($Failure -eq '*' -or $errorMessage.Contains($Failure))) "$Name failed unexpectedly: $errorMessage"
        if($Mode -eq 'receipt-race') {Require ($failureException -is [IO.IOException] -and ($failureException.HResult -band 0xffff) -in 80,183) "$Name did not fail at exclusive receipt creation"}
        Require ($raw.Count -eq 0) "$Name emitted a success value after refusal"
        if(-not $AllowExisting -and [IO.Path]::GetFullPath($arguments.OutputDirectory).StartsWith($fixtureRoot+'\',[StringComparison]::OrdinalIgnoreCase)){
            Require (-not (Test-Path -LiteralPath $arguments.OutputDirectory)) "$Name created an output directory before its guard"
        }
    } else {
        Require ($null -eq $errorMessage) "$Name failed: $errorMessage"
        $receiptPath=Join-Path $arguments.OutputDirectory 'navigation-intent.json'
        Require (Test-Path -LiteralPath $receiptPath -PathType Leaf) "$Name lost its durable intent"
        $receipt=[IO.File]::ReadAllText($receiptPath)|ConvertFrom-Json
        Require ($receipt.operation -ceq 'SelectNewMatchingTab' -and $receipt.can_match -eq $false) "$Name created an unexpected authority"
        Require ($receipt.process_id -eq $arguments.ExpectedProcessId -and $receipt.window_handle -eq $arguments.ExpectedWindowHandle) "$Name lost process/window identity"
        Require ($receipt.document.Number -ceq $arguments.ExpectedDocumentNumber -and $receipt.document.Supplier -ceq $arguments.ExpectedSupplier) "$Name lost document identity"
        $parsedTime=[DateTimeOffset]::MinValue
        Require ([DateTimeOffset]::TryParse([string]$receipt.time_utc,[ref]$parsedTime)) "$Name lost its timestamp"
        $exclusive=[IO.File]::Open($receiptPath,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::None)
        $exclusive.Dispose()
        Require ($raw.Count -eq 0) "$Name unexpectedly ran beyond the preflight prefix"
    }
    return $arguments.OutputDirectory
}
try {
    Require ($prefix.Contains('[IO.FileMode]::CreateNew') -and $prefix.Contains('$intent.Flush($true)')) 'Production intent lost exclusive creation or durable flush'
    foreach($parameter in 'ExpectedProcessId','ExpectedWindowHandle','ExpectedDocumentNumber','ExpectedSupplier','OutputDirectory'){
        Invoke-BindingCase "missing $parameter" -Omit $parameter
    }
    foreach($value in 0,-1,'not-a-pid',4294967296){Invoke-BindingCase "invalid PID $value" @{ExpectedProcessId=$value}}
    foreach($value in 0,-1,'not-a-window'){Invoke-BindingCase "invalid HWND $value" @{ExpectedWindowHandle=$value}}
    foreach($parameter in 'ExpectedDocumentNumber','ExpectedSupplier','OutputDirectory'){
        foreach($value in $null,''){$arguments=@{};$arguments[$parameter]=$value;Invoke-BindingCase "empty $parameter" $arguments}
    }
    Invoke-BindingCase 'maximum numeric binding' @{ExpectedProcessId=[uint32]::MaxValue;ExpectedWindowHandle=[long]::MaxValue} -Accept $true
    [void](Invoke-PreflightCase 'confirmation absent/false' @{ConfirmNavigation=$false} -Failure 'confirmation required')
    foreach($parameter in 'ExpectedDocumentNumber','ExpectedSupplier'){
        foreach($value in '   ',('x'*513)){
            $arguments=@{};$arguments[$parameter]=$value
            [void](Invoke-PreflightCase "invalid document $parameter" $arguments -Failure 'Expected document identity required')
        }
    }
    foreach($path in 'relative-output','C:drive-relative',($fixtureRoot.Substring(2)+'\root-relative'),('\\?\'+$fixtureRoot+'\device'),('\\.\'+$fixtureRoot+'\device')){
        [void](Invoke-PreflightCase "nonabsolute $path" @{OutputDirectory=$path} -Failure 'Absolute output directory required')
    }
    $existingDirectory=Join-Path $fixtureRoot 'existing'
    [void][IO.Directory]::CreateDirectory($existingDirectory)
    $existingFile=Join-Path $fixtureRoot 'existing-file'
    [IO.File]::WriteAllText($existingFile,'keep')
    foreach($path in $existingDirectory,$existingFile){[void](Invoke-PreflightCase 'existing output' @{OutputDirectory=$path} -Failure 'Output exists' -AllowExisting)}
    [IO.File]::Delete($ocrPath)
    [void](Invoke-PreflightCase 'missing OCR dependency' -Failure 'Local Windows OCR script unavailable')
    [IO.File]::WriteAllText($ocrPath,"throw 'The OCR fixture must never execute'",$utf8)
    [void](Invoke-PreflightCase 'different caller PID' @{ExpectedProcessId=[uint32]708} -Failure 'Synthetic process not found' -Reads 1)
    [void](Invoke-PreflightCase 'missing process' -Mode missing -Failure 'Synthetic process not found' -Reads 1)
    foreach($mode in 'empty','duplicate','wrong-exe','wrong-window'){
        [void](Invoke-PreflightCase $mode -Mode $mode -Failure 'Caller Ginger process or window changed' -Reads 1)
    }
    $happy=Invoke-PreflightCase 'bound durable intent' -Reads 1
    $receiptPath=Join-Path $happy 'navigation-intent.json'
    $originalHash=(Get-FileHash -LiteralPath $receiptPath -Algorithm SHA256).Hash
    [void](Invoke-PreflightCase 'repeat refuses directory reuse' @{OutputDirectory=$happy} -Failure 'Output exists' -AllowExisting)
    Require ((Get-FileHash -LiteralPath $receiptPath -Algorithm SHA256).Hash -ceq $originalHash) 'Repeat overwrote the previous intent'
    $race=Join-Path $fixtureRoot 'receipt-race'
    [void](Invoke-PreflightCase 'exclusive intent race' @{OutputDirectory=$race} -Mode receipt-race -Failure '*' -Reads 1 -AllowExisting)
    Require ([IO.File]::ReadAllText((Join-Path $race 'navigation-intent.json')) -ceq 'existing-intent') 'CreateNew race overwrote another caller intent'

    # Extract only the pure production transport function, never queue setup.
    $queuePath=Join-Path $PSScriptRoot '../scripts/windows/ginger-queue-step.ps1'
    $parseTokens=$null;$parseErrors=$null
    $ast=[Management.Automation.Language.Parser]::ParseFile($queuePath,[ref]$parseTokens,[ref]$parseErrors)
    Require ($parseErrors.Count -eq 0) 'Queue production script did not parse'
    $functions=@($ast.FindAll({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq 'New-BoundTabCommand'},$true))
    Require ($functions.Count -eq 1) 'Unique production transport function missing'
    . ([scriptblock]::Create($functions[0].Extent.Text))
    $stubPath=Join-Path $fixtureRoot "argument echo ' quoted.ps1"
    $stubBody=@'
[pscustomobject]@{confirmed=[bool]$ConfirmNavigation;process_id=$ExpectedProcessId;window_handle=$ExpectedWindowHandle;number=$ExpectedDocumentNumber;supplier=$ExpectedSupplier;output=$OutputDirectory} | ConvertTo-Json -Compress
'@
    [IO.File]::WriteAllText($stubPath,$paramOnly+$stubBody,$utf8)
    $injectionMarker=Join-Path $fixtureRoot 'INJECTION-MUST-NOT-EXIST'
    $literal='$([IO.File]::WriteAllText('''+$injectionMarker.Replace("'","''")+''',''executed''))'
    $number='Номер "42" '+[char]96+' '+$literal+"`r`nстрока 2"
    $supplier='Поставщик "ООО" ''марка'' '+[char]96+' '+$literal+"`r`nконец"
    $outputWithSpaces=Join-Path $fixtureRoot 'directory with spaces and кавычки'
    $encoded=New-BoundTabCommand $stubPath ([uint32]::MaxValue) ([long]9223372036854775806) $number $supplier $outputWithSpaces
    $decoded=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($encoded))
    Require (-not $decoded.Contains($literal) -and -not $decoded.Contains($supplier) -and -not $decoded.Contains($stubPath)) 'Transport interpolated source values into executable code'
    $powershell=Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
    $oldEncoding=[Console]::OutputEncoding
    try {
        # The parent production controller uses this encoding; the child fixture
        # intentionally adds no encoding setup, just like the real tab helper.
        [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
        $raw=@(& $powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand $encoded 2> (Join-Path $fixtureRoot 'transport-stderr.txt'))
        Require ($LASTEXITCODE -eq 0) 'Synthetic native argument transport failed'
        $echo=($raw -join "`n")|ConvertFrom-Json
    } finally {[Console]::OutputEncoding=$oldEncoding}
    $script:cases++
    Require ($echo.confirmed -eq $true -and $echo.process_id -eq [uint32]::MaxValue -and $echo.window_handle -eq [long]9223372036854775806) 'Transport lost switch or exact integer identity'
    Require ($echo.number -ceq $number -and $echo.supplier -ceq $supplier -and $echo.output -ceq $outputWithSpaces) 'Transport lost literal quotes/backticks/CRLF/Cyrillic/path data'
    Require (-not (Test-Path -LiteralPath $injectionMarker)) 'Transport executed a literal source expression'
    Require (-not (Test-Path -LiteralPath $outputWithSpaces)) 'Echo fixture unexpectedly performed navigation output work'
    Write-Output "PASS: $script:cases binding/transport scenarios, $script:checks checks; production preflight and encoded argument transport, no native UI"
} finally {
    $cleanup=[IO.Path]::GetFullPath($fixtureRoot)
    if([IO.Path]::GetDirectoryName($cleanup) -cne $temporaryRoot -or -not [IO.Path]::GetFileName($cleanup).StartsWith('babyai-tab-binding-',[StringComparison]::Ordinal)){
        throw 'Unexpected tab binding cleanup path'
    }
    if(Test-Path -LiteralPath $cleanup){
        $entries=@(Get-Item -LiteralPath $cleanup)+@(Get-ChildItem -LiteralPath $cleanup -Recurse -Force)
        foreach($entry in $entries){if(($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Unexpected tab binding fixture reparse point'}}
        Remove-Item -LiteralPath $cleanup -Recurse -Force
    }
}
