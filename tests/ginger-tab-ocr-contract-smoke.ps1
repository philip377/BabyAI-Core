# Static checks only. Never import the adapter or instantiate WinRT.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$scripts=Join-Path $PSScriptRoot '../scripts/windows'
$desktop=Join-Path $PSScriptRoot '../desktop/BabyAI.Desktop'
$name='ginger-tab-ocr.ps1'
$library='ginger-baseline-window.ps1'
$inputLibrary='ginger-baseline-input.ps1'
$path=Join-Path $scripts $name
$tokens=$null
$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
if($errors.Count -or !$ast){throw 'Memory OCR adapter is missing or does not parse'}
$source=$ast.Extent.Text -replace '(?m)^\s*(?:#|//).*$', ''
$compact=$source -replace '\s+',''
foreach($required in @('GenerateInMemory=$true','MemoryStream','Windows.Media.Ocr',
        'Func<byte[],CancellationToken,Task<string>>','GetRuntimeDirectory()','SystemDirectory',
        'WinMetadata','.winmd','ReferencedAssemblies')){
    if(!$compact.Contains($required)){throw "Missing OCR contract element: $required"}
}
# Guard against accidental dependencies, diagnostics and desktop interaction.
foreach($forbidden in @(
    'https?://|System\.Net\b|Invoke-(?:WebRequest|RestMethod)|WebClient|HttpClient',
    'DllImport|CopyFromScreen|GetWindowDC|BitBlt|SendInput|SendKeys|mouse_event|SetCursorPos',
    'Start-Process|Invoke-Expression|Get-Process|Add-Content|Set-Content|Out-File|Start-Transcript',
    'Write-(?:Host|Verbose|Debug|Information|Output|Warning)|(?:Console|Trace|Debug)\.Write',
    'FileStream|StreamWriter|File\]?\s*(?:::|\.)\s*(?:Write|Append|Open|Create)|StorageFile|\.Save\s*\(',
    '\$env:|\$PSScriptRoot|[a-z]:[\\/]|ginger-(?:windows-ocr|new-matching-tab|navigation|baseline-window)\.ps1')){
    if($source -match $forbidden){throw "Unexpected OCR dependency or output: $forbidden"}
}
# The only bridge to the adapter is an inert library, never a command-line mode.
$lib=[Management.Automation.Language.Parser]::ParseFile((Join-Path $scripts $library),[ref]$tokens,[ref]$errors)
if($errors.Count -or !$lib -or !$lib.EndBlock -or $lib.ParamBlock -or $lib.BeginBlock -or
   $lib.ProcessBlock -or $lib.DynamicParamBlock -or $lib.EndBlock.Traps){
    throw 'Expected a library of function definitions only'
}
$functions=@($lib.EndBlock.Statements)
foreach($function in $functions){
    if($function -isnot [Management.Automation.Language.FunctionDefinitionAst]){
        throw 'Top-level execution in baseline window library'
    }
}
$factory=@($functions | Where-Object Name -eq 'New-GingerBaselineTabSession')
if($factory.Count -ne 1 -or $functions.Count -ne 1){throw 'Expected one baseline session factory'}
$arguments=@($factory[0].Parameters)
if($factory[0].Body.ParamBlock){$arguments+=@($factory[0].Body.ParamBlock.Parameters)}
$allowed=@('SessionId','SessionRoot','ProcessId','StartedUtcTicks','MainHandle','TableHandle',
    'DocumentNumber','SupplierName','RowCount','DeadlineUtcTicks')
$names=@(foreach($parameter in $arguments){if($null -ne $parameter){$parameter.Name.VariablePath.UserPath}})
if(Compare-Object $allowed $names){throw 'Unexpected session factory parameters'}
$body=$lib.Extent.Text -replace '(?m)^\s*(?:#|//).*$', ''
if($body -notmatch 'GingerTabImageSource' -or $body -notmatch 'GingerTabOcr(?:\]\s*::|\.)\s*ReadPng' -or
   $body -notmatch '\.ReadBoundPixels\s*,\s*\$images\.ReadLabel' -or $body -match 'ReadPacket|Read-GingerBaselinePacket'){
    throw 'Missing bound image source or in-memory OCR delegate'
}
foreach($helper in 'ginger-tab-imaging.ps1',$name){
    if($body -notmatch ('\$PSScriptRoot\b[^\r\n;]*[''"]'+[regex]::Escape($helper)+'[''"]')){
        throw "Expected a fixed packaged dependency: $helper"
    }
}
foreach($forbidden in @(
    'CopyFromScreen|PrintWindow|SendInput|SendKeys|mouse_event|SetCursorPos|ClickVerifiedTab|ActivateForRead',
    'Start-Process|Invoke-Expression|Invoke-(?:WebRequest|RestMethod)|System\.Net\b|ginger-match-once',
    'Out-File|Add-Content|Set-Content|Start-Transcript|File\]?\s*(?:::|\.)\s*(?:Write|Append|Create)|\.Save\s*\(')){
    if($body -match $forbidden){throw "Unexpected action in baseline window library: $forbidden"}
}
# The in-memory fixture replaces this one native copy. Keep its origin and
# size bounded in the production implementation as well.
$navigation=[IO.File]::ReadAllText((Join-Path $scripts 'ginger-navigation.ps1'))
$start=$navigation.IndexOf('private static bool CopyTabBits(',[StringComparison]::Ordinal)
$end=$navigation.IndexOf('private static GingerProductRow[] ReadStableProductRows(',[StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start){throw 'Missing native tab source boundary'}
$native=($navigation.Substring($start,$end-$start) -replace '(?m)//.*$', '') -replace '\s+',''
if($native -match 'CopyFromScreen|PrintWindow|GetDC\(|GetWindowDC|SendInput|CreateDC|StretchBlt|\.Save\(' -or
   [regex]::Matches($native,'BitBlt\(').Count -ne 1 -or
   [regex]::Matches($native,'GetDCEx\(').Count -ne 1 -or
   !$native.Contains('BitBlt(dest,0,0,width,height,dc,0,0,0x00CC0020)') -or
   !$native.Contains('GetDCEx(hwnd,IntPtr.Zero,0x1B)') -or
   !$native.Contains('intwidth=image.Width,height=image.Height;') -or
   !$native.Contains('privatebyte[]ReadTab(GingerTabCandidatet)')){
    throw 'Tab source must use only the verified child window at local origin'
}
[xml]$project=[IO.File]::ReadAllText((Join-Path $desktop 'BabyAI.Desktop.csproj'))
foreach($helper in $name,$library,$inputLibrary,'ginger-tab-imaging.ps1'){
    $entries=@(foreach($node in $project.SelectNodes('/Project/ItemGroup/Content')){
        foreach($part in $node.GetAttribute('Include').Split(';')){
            if($part.Trim().Replace('/','\') -ieq ('..\..\scripts\windows\'+$helper)){$node}
        }
    })
    if($entries.Count -ne 1 -or $entries[0].Link -cne 'Ginger\%(Filename)%(Extension)' -or
       $entries[0].CopyToOutputDirectory -cne 'PreserveNewest' -or
       $entries[0].CopyToPublishDirectory -cne 'PreserveNewest'){
        throw "Expected one Ginger build and publish binding: $helper"
    }
}
# Stdin is still a library only. Keep the receiver separate from the window
# factory, running jobs and all diagnostics until a verified caller exists.
$receiver=[IO.File]::ReadAllText((Join-Path $scripts $inputLibrary))
if($receiver -match 'Get-Process|Start-Process|DllImport|System\.Net|GingerMenuAccess|GingerTabOcr|New-GingerBaselineTabSession|Read-GingerBaselinePacket|OpenStandardInput|Write-Host|Out-File|Set-Content|FileStream|\$env:'){
    throw 'Baseline frame decoder must be isolated'
}
$sources=@(Get-ChildItem -LiteralPath $scripts -File | Where-Object Extension -in @('.ps1','.py'))+
    @(Get-ChildItem -LiteralPath $desktop -File -Filter '*.cs')
foreach($file in $sources){
    if($file.Name -eq $inputLibrary){continue}
    $code=[IO.File]::ReadAllText($file.FullName)
    if($code -match 'ginger-baseline-input\.ps1|\bGingerBaselineInput\b|new\s+GingerBaselineRequest\b'){
        throw "Unexpected active baseline input in $($file.Name)"
    }
}
# Neither library may be connected to an existing live entry point.
$callers=@(Get-ChildItem -LiteralPath $scripts -File | Where-Object {
    $_.Name -notin @($name,$library) -and $_.Extension -in @('.ps1','.py')
})+@(Get-ChildItem -LiteralPath $desktop -File -Filter '*.cs')
foreach($file in $callers){
    if([IO.File]::ReadAllText($file.FullName) -match 'ginger-(?:tab-ocr|baseline-window)\.ps1|New-GingerBaselineTabSession|\bGingerTabOcr\b'){
        throw "Unexpected live reference to the baseline window or OCR in $($file.Name)"
    }
}
Write-Output 'PASS: static memory OCR boundaries, isolation and packaging'
